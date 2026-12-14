using MhwModManager.Core;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MhwModManager.App.ViewModels;

namespace MhwModManager.App;

public partial class MainWindow:Window
{
    public MainWindow()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        InitializeComponent();
        DataContext=new MainWindowViewModel(App.Services);
        FailureAlert.Observe(App.Services.Telemetry);
        _ = App.Services.Settings.ObserveFailuresAsync(App.Services.Telemetry);
        Activated+=(_,_)=>{ if(DataContext is MainWindowViewModel vm){vm.ResumeDeferredDiscovery();vm.RefreshAfterReturningToManager();} };
        Closing+=OnClosing;
        Closed+=OnClosed;
        OutfitSearchBox.TextChanged += (_, _) => FilterOutfits(OutfitGrid, OutfitSearchBox.Text);
        PreviewKeyDown+=OnPreviewKeyDown;
        SourceInitialized+=OnSourceInitialized;
        if (Application.Current is App app && app.Appearance is { } appearance)
        {
            AppearancePicker.SelectedValue = appearance.Mode;
            AppearancePicker.SelectionChanged += (_, _) =>
            {
                if (AppearancePicker.SelectedValue is not string mode || mode == appearance.Mode) return;
                if (!appearance.Save(mode))
                {
                    AppearancePicker.SelectedValue = appearance.Mode;
                    MessageBox.Show(this, "Could not save appearance. Check the Manager State folder.", "Appearance");
                    return;
                }
                OnSourceInitialized(this, EventArgs.Empty);
            };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnSystemAppearanceChanged;
            Closed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnSystemAppearanceChanged;
        }
    }

    public Task InitializeAsync()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ((MainWindowViewModel)DataContext).InitializeAsync();
    }

    public async Task ReplaceGameSessionAsync(AppServices next, Action commit)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(commit);
        if (DataContext is not MainWindowViewModel previousViewModel)
            throw new InvalidOperationException("Cannot switch game without an active view model.");

        // The WPF window and process identity survive. A candidate may fail to initialize;
        // in that case restore the old bindings and do not touch the persisted active game.
        var replacement = new MainWindowViewModel(next);
        try
        {
            DataContext = replacement;
            await replacement.InitializeAsync();
            commit();
        }
        catch
        {
            DataContext = previousViewModel;
            try { await replacement.StopPageReadsAsync(); }
            finally { replacement.Dispose(); }
            throw;
        }

        FailureAlert.Observe(next.Telemetry);
        _ = next.Settings.ObserveFailuresAsync(next.Telemetry);
        // This is after commit; failures during old-session cleanup must not roll back the
        // new active window/database to a disposed previous session.
        try
        {
            try { await previousViewModel.StopPageReadsAsync(); }
            finally { previousViewModel.Dispose(); }
        }
        catch (Exception ex)
        {
            MasterDebugLog.Write("GAME-SWITCH", "Previous game view-model disposal failed after commit.", ex);
        }
        ConfigureWorkspaceLayout();
        replacement.StartProgramUpdater();
    }

    public void StartProgramUpdater()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ((MainWindowViewModel)DataContext).StartProgramUpdater();
    }


    private void OnSystemAppearanceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs args)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        Dispatcher.InvokeAsync(() =>
        {
            if (IsLoaded && Application.Current is App app && app.Appearance.Mode == "Device")
            {
                app.Appearance.Refresh();
                OnSourceInitialized(this, EventArgs.Empty);
            }
        });
    }

    private void OnSourceInitialized(object? sender,EventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var handle=new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if(handle==IntPtr.Zero)return;

        var enabled=Application.Current is App app && app.Appearance?.IsLight == true ? 0 : 1;
        const int useImmersiveDarkMode=20;
        const int useImmersiveDarkModeBefore20H1=19;
        if(DwmSetWindowAttribute(handle,useImmersiveDarkMode,ref enabled,sizeof(int))!=0)
            _=DwmSetWindowAttribute(handle,useImmersiveDarkModeBefore20H1,ref enabled,sizeof(int));
    }

    #pragma warning disable SYSLIB1054 // This single blittable System32 call avoids enabling unsafe code for the WPF app just to use LibraryImport.
    [DllImport("dwmapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(nint hwnd,int dwAttribute,ref int pvAttribute,int cbAttribute);
    #pragma warning restore SYSLIB1054

    private void OnWindowLoaded(object sender,RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ConfigureWorkspaceLayout();
        AnimateElement(RootLayout,0.94,0,6,170);
    }

    private ColumnDefinition? workspaceSidebarColumn;
    private GridSplitter? workspaceSidebarSplitter;
    private WorkspaceTabPanel? workspaceHeaderPanel;
    private WorkspaceModColumns? workspaceModColumns;
    private WorkspaceDetailsDock modDetailsDock;
    private double modDetailsWidth = WorkspaceLayout.DefaultModDetailsWidth;

    private void ConfigureWorkspaceLayout()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (DataContext is not MainWindowViewModel vm) return;
        MainTabs.ApplyTemplate();
        var template = MainTabs.Template;
        if (template?.FindName("PART_NavigationWidth", MainTabs) is not ColumnDefinition column ||
            template.FindName("PART_NavigationSplitter", MainTabs) is not GridSplitter splitter ||
            template.FindName("PART_NavigationHeaderPanel", MainTabs) is not WorkspaceTabPanel headers) return;
        if (!ReferenceEquals(workspaceSidebarSplitter, splitter))
        {
            if (workspaceSidebarSplitter is not null)
            {
                workspaceSidebarSplitter.DragCompleted -= OnWorkspaceSplitterCompleted;
                workspaceSidebarSplitter.KeyUp -= OnWorkspaceSplitterKeyUp;
            }
            workspaceSidebarSplitter = splitter;
            workspaceSidebarSplitter.DragCompleted += OnWorkspaceSplitterCompleted;
            workspaceSidebarSplitter.KeyUp += OnWorkspaceSplitterKeyUp;
        }
        if (!ReferenceEquals(workspaceHeaderPanel, headers))
        {
            if (workspaceHeaderPanel is not null) workspaceHeaderPanel.OrderChanged -= OnWorkspaceOrderChanged;
            workspaceHeaderPanel = headers;
            workspaceHeaderPanel.OrderChanged += OnWorkspaceOrderChanged;
        }
        workspaceSidebarColumn = column;
        var layout = vm.ReadWorkspaceLayout();
        ApplyWorkspaceLayout(layout);
        if (workspaceModColumns is null)
        {
            workspaceModColumns = new WorkspaceModColumns(ModLibraryGrid);
            workspaceModColumns.Apply(layout.ModColumns);
            ModLibraryGrid.ColumnReordered += (_, _) => PersistWorkspaceLayout();
            ModLibraryGrid.AddHandler(Thumb.DragCompletedEvent,
                new DragCompletedEventHandler(OnWorkspaceModColumnResizeCompleted), handledEventsToo: true);
        }
    }

    private void ApplyWorkspaceLayout(WorkspaceLayout layout)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        layout = WorkspaceLayout.Normalize(layout);
        if (workspaceSidebarColumn is not null) workspaceSidebarColumn.Width = new GridLength(layout.SidebarWidth);
        workspaceHeaderPanel?.SetOrder(layout.NavigationOrder);
        ModToolsRow.Height = layout.ModToolsHeight is double height ? new GridLength(height) : GridLength.Auto;
        modDetailsDock = layout.ModDetailsDock;
        modDetailsWidth = layout.ModDetailsWidth;
        ModDetailsDockChoice.SelectedValue = modDetailsDock.ToString();
        ArrangeModDetails();
    }

    private void PersistWorkspaceLayout()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (DataContext is not MainWindowViewModel vm ||
            workspaceSidebarColumn is null || workspaceHeaderPanel is null) return;
        var width = workspaceSidebarColumn.Width.IsAbsolute ? workspaceSidebarColumn.Width.Value : workspaceSidebarColumn.ActualWidth;
        var height = ModToolsRow.Height.IsAbsolute ? (double?)ModToolsRow.Height.Value : null;
        var layout = WorkspaceLayout.Normalize(new WorkspaceLayout(workspaceHeaderPanel.Order, width, height)
        {
            ModColumns = workspaceModColumns?.Capture() ?? [],
            ModDetailsDock = modDetailsDock,
            ModDetailsWidth = modDetailsWidth
        });
        var saved = vm.ReadWorkspaceLayout();
        if (saved.SidebarWidth != layout.SidebarWidth || saved.ModToolsHeight != layout.ModToolsHeight ||
            saved.ModDetailsDock != layout.ModDetailsDock || saved.ModDetailsWidth != layout.ModDetailsWidth ||
            !saved.NavigationOrder.SequenceEqual(layout.NavigationOrder) ||
            !saved.ModColumns.SequenceEqual(layout.ModColumns))
            vm.SaveWorkspaceLayout(layout);
    }

    private void OnWorkspaceModColumnResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!e.Canceled && e.OriginalSource is Thumb { TemplatedParent: DataGridColumnHeader })
            PersistWorkspaceLayout();
    }

    private void OnWorkspaceOrderChanged(object? sender, EventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        PersistWorkspaceLayout();
    }

    private void OnWorkspaceSplitterCompleted(object sender, DragCompletedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (e.Canceled) return;
        RememberModDetailsWidth(sender);
        PersistWorkspaceLayout();
    }

    private void OnWorkspaceSplitterKeyUp(object sender, KeyEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        RememberModDetailsWidth(sender);
        PersistWorkspaceLayout();
    }

    private void RememberModDetailsWidth(object splitter)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!ReferenceEquals(splitter, ModDetailsSplitter) || !ModDetailsSplitter.IsVisible) return;
        var details = modDetailsDock == WorkspaceDetailsDock.Left ? ModLeftColumn : ModRightColumn;
        modDetailsWidth = details.Width.IsAbsolute ? details.Width.Value : details.ActualWidth;
    }

    private void OnModDetailsDockChanged(object sender, SelectionChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (ModDetailsDockChoice?.SelectedValue is not string value ||
            !Enum.TryParse<WorkspaceDetailsDock>(value, out var dock) || dock == modDetailsDock) return;
        modDetailsDock = dock;
        ArrangeModDetails();
        PersistWorkspaceLayout();
    }

    private void OnModDockSizeChanged(object sender, SizeChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (e.WidthChanged) ArrangeModDetails();
    }

    private bool bottomDetailsCollapsed;
    private GridLength expandedDetailsHeight = new(2, GridUnitType.Star);

    private void OnToggleBottomDetails(object sender, RoutedEventArgs e)
    {
        using var trace = MasterDebugLog.BeginMethod();
        bottomDetailsCollapsed = !bottomDetailsCollapsed;
        ArrangeModDetails();
    }

    internal static void SizeBottomDetails(RowDefinition list, RowDefinition details, bool belowList,
        bool collapsed, ref GridLength expandedHeight)
    {
        using var trace = MasterDebugLog.BeginMethod();
        // A row splitter updates both star weights. Retain the list weight and
        // restore its matching details weight after collapse or a selection gap.
        if (details.Height.IsStar) expandedHeight = details.Height;
        list.MinHeight = belowList && !collapsed ? 90 : 0;
        details.MinHeight = belowList && !collapsed ? 88 : 0;
        details.Height = !belowList ? new GridLength(0) : collapsed ? GridLength.Auto : expandedHeight;
    }

    private void ArrangeModDetails()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (ModLibraryGrid is null || ModDetailsPane is null) return;
        var singleSelection = ModLibraryGrid.SelectedItems.Count == 1;
        var width = WorkspaceLayout.FitModDetails(modDetailsDock, modDetailsWidth, ModDockGrid.ActualWidth, singleSelection);
        var docked = width.HasValue;
        var belowList = singleSelection && !docked;
        var onLeft = !docked || modDetailsDock == WorkspaceDetailsDock.Left;
        var detailsColumn = onLeft ? ModLeftColumn : ModRightColumn;
        var libraryColumn = onLeft ? ModRightColumn : ModLeftColumn;
        Grid.SetColumn(ModLibraryRegion, onLeft ? 2 : 0);
        Grid.SetColumn(ModDetailsPane, docked && !onLeft ? 2 : 0);
        Grid.SetColumnSpan(ModDetailsPane, docked ? 1 : 3);
        Grid.SetRow(ModDetailsPane, docked ? 0 : 1);
        SizeBottomDetails(ModDockGrid.RowDefinitions[0], ModDetailsBottomRow, belowList,
            bottomDetailsCollapsed, ref expandedDetailsHeight);
        ModBottomToggle.Visibility = belowList ? Visibility.Visible : Visibility.Collapsed;
        ModBottomToggle.Content = bottomDetailsCollapsed ? "Show details" : "Collapse details";
        ModBottomSplitter.Visibility = belowList && !bottomDetailsCollapsed ? Visibility.Visible : Visibility.Collapsed;
        ModDetailsPane.Margin = belowList ? new Thickness(0, 30, 0, 0) : new Thickness(0);
        detailsColumn.MinWidth = docked ? WorkspaceLayout.MinimumModDetailsWidth : 0;
        detailsColumn.MaxWidth = WorkspaceLayout.MaximumModDetailsWidth;
        detailsColumn.Width = new GridLength(width.GetValueOrDefault());
        libraryColumn.MinWidth = docked ? WorkspaceLayout.MinimumDockedLibraryWidth : 0;
        libraryColumn.MaxWidth = double.PositiveInfinity;
        libraryColumn.Width = new GridLength(1, GridUnitType.Star);
        ModDividerColumn.Width = new GridLength(docked ? WorkspaceLayout.ModDetailsDividerWidth : 0);
        ModDetailsPane.Visibility = docked || (belowList && !bottomDetailsCollapsed) ? Visibility.Visible : Visibility.Collapsed;
        ModDetailsSplitter.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnResetWorkspaceLayout(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        bottomDetailsCollapsed = false;
        ModDockGrid.RowDefinitions[0].Height = new GridLength(3, GridUnitType.Star);
        ModDetailsBottomRow.Height = expandedDetailsHeight = new GridLength(2, GridUnitType.Star);
        ApplyWorkspaceLayout(WorkspaceLayout.Default);
        workspaceModColumns?.Apply(WorkspaceLayout.Default.ModColumns);
        PersistWorkspaceLayout();
    }

    private bool synchronizingModSelection;

    private void OnModLibrarySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (synchronizingModSelection || sender is not DataGrid grid || !ReferenceEquals(e.OriginalSource, grid)) return;
        ArrangeModDetails();
        if (grid.DataContext is MainWindowViewModel vm) vm.ReplaceBulkSelection(grid.SelectedItems);
    }

    private void OnSelectAllVisibleMods(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        synchronizingModSelection = true;
        try
        {
            ModLibraryGrid.UnselectAll();
            foreach (var row in ModLibraryGrid.Items.OfType<ModRowViewModel>().Where(row => row.CanStage))
                ModLibraryGrid.SelectedItems.Add(row);
        }
        finally
        {
            synchronizingModSelection = false;
            ArrangeModDetails();
            if (ModLibraryGrid.DataContext is MainWindowViewModel vm)
            {
                vm.ReplaceBulkSelection(ModLibraryGrid.SelectedItems);
                vm.ReportSelectionLimits(ModLibraryGrid.Items.OfType<ModRowViewModel>());
            }
        }
    }

    private void OnDeselectAllMods(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ModLibraryGrid.UnselectAll();
        if (ModLibraryGrid.DataContext is MainWindowViewModel vm) vm.ReplaceBulkSelection(ModLibraryGrid.SelectedItems);
    }

    private void OnMainTabSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(!ReferenceEquals(e.Source,MainTabs)||!IsLoaded)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(() =>
        {
            if(MainTabs.Template.FindName("PART_SelectedContentHost",MainTabs) is FrameworkElement content)
                AnimateElement(content,0.78,10,0,155);
        }));
    }

    private void OnBusyOverlayIsVisibleChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(e.NewValue is not true)
        {
            ResetBusyMotion();
            return;
        }

        AnimateElement(BusyOverlay,0.42,0,0,130);
        if(BusyDialogCard.RenderTransform is not ScaleTransform scale)return;
        if(!UiMotion.AnimationsEnabled||!SystemParameters.ClientAreaAnimation)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
            scale.ScaleX=1;
            scale.ScaleY=1;
            return;
        }

        var duration=new Duration(TimeSpan.FromMilliseconds(155));
        var easing=new CubicEase{EasingMode=EasingMode.EaseOut};
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation{From=0.975,To=1,Duration=duration,EasingFunction=easing},HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation{From=0.975,To=1,Duration=duration,EasingFunction=easing},HandoffBehavior.SnapshotAndReplace);
    }

    private static void AnimateElement(FrameworkElement element,double fromOpacity,double fromX,double fromY,int durationMs)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var translate=element.RenderTransform as TranslateTransform;
        if(translate is null)
        {
            translate=new TranslateTransform();
            element.RenderTransform=translate;
        }

        if(!UiMotion.AnimationsEnabled||!SystemParameters.ClientAreaAnimation)
        {
            element.BeginAnimation(UIElement.OpacityProperty,null);
            translate.BeginAnimation(TranslateTransform.XProperty,null);
            translate.BeginAnimation(TranslateTransform.YProperty,null);
            element.Opacity=1;
            translate.X=0;
            translate.Y=0;
            return;
        }

        var duration=new Duration(TimeSpan.FromMilliseconds(durationMs));
        var easing=new CubicEase{EasingMode=EasingMode.EaseOut};
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation{From=fromOpacity,To=1,Duration=duration,EasingFunction=easing},HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation{From=fromX,To=0,Duration=duration,EasingFunction=easing},HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation{From=fromY,To=0,Duration=duration,EasingFunction=easing},HandoffBehavior.SnapshotAndReplace);
    }

    private void ResetBusyMotion()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        BusyOverlay.BeginAnimation(UIElement.OpacityProperty,null);
        BusyOverlay.Opacity=1;
        if(BusyOverlay.RenderTransform is TranslateTransform translate)
        {
            translate.BeginAnimation(TranslateTransform.XProperty,null);
            translate.BeginAnimation(TranslateTransform.YProperty,null);
            translate.X=0;
            translate.Y=0;
        }

        if(BusyDialogCard.RenderTransform is not ScaleTransform scale)return;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
        scale.ScaleX=1;
        scale.ScaleY=1;
    }

    private static string[] SupportedModDropPaths(IDataObject data)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!data.GetDataPresent(DataFormats.FileDrop)
            || data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];
        return paths.Where(path => !string.IsNullOrWhiteSpace(path)
            && (Directory.Exists(path) || (File.Exists(path)
                && Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".rar" or ".7z" or ".zipmod")))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2049).ToArray();
    }

    private void OnWindowPreviewDragOver(object sender, DragEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (e.Data.GetDataPresent(WorkspaceTabPanel.DragFormat, false)) return;
        e.Effects = SupportedModDropPaths(e.Data).Length > 0
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowPreviewDrop(object sender, DragEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (e.Data.GetDataPresent(WorkspaceTabPanel.DragFormat, false)) return;
        e.Handled = true;
        var paths = SupportedModDropPaths(e.Data);
        if (paths.Length == 0 || DataContext is not MainWindowViewModel vm) return;
        try
        {
            await vm.ImportModPathsAsync(paths);
        }
        catch (Exception ex)
        {
            MasterDebugLog.Write("MOD-INTAKE", "Drag-and-drop intake failed.", ex);
            vm.StatusText = "Could not import dropped mods: " + ex.Message;
        }
    }

    private void RevealSearchResult()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (ModLibraryGrid.SelectedItems.Count != 1 || ModLibraryGrid.SelectedItem is not ModRowViewModel row ||
            !ReferenceEquals(DockedModDetails.Content, row) || MatchingPart(row, ModSearchBox.Text) is not { } part)
            return;
        if (bottomDetailsCollapsed && ModBottomToggle.IsVisible)
        {
            bottomDetailsCollapsed = false;
            ArrangeModDetails();
        }
        DockedModDetails.UpdateLayout();
        RevealPart(DockedModDetails, part);
    }

    internal static ModPartRowViewModel? MatchingPart(ModRowViewModel row, string search)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var query = search.Trim();
        if (!row.IsComposite || query.Length == 0) return null;
        return row.Parts.FirstOrDefault(p => string.Equals(p.Label, query, StringComparison.OrdinalIgnoreCase))
            ?? row.Parts.FirstOrDefault(p => p.Label.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    internal static void RevealPart(DependencyObject root, ModPartRowViewModel part)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.TryPop(out var current))
        {
            if (current is CheckBox box && ReferenceEquals(box.DataContext, part))
            {
                box.BringIntoView();
                return;
            }
            for (var i = VisualTreeHelper.GetChildrenCount(current) - 1; i >= 0; i--)
                pending.Push(VisualTreeHelper.GetChild(current, i));
        }
    }

    internal static void FilterOutfits(DataGrid grid, string text)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var query = text.Trim();
        grid.Items.Filter = query.Length == 0 ? null : item => item is OutfitRow row &&
            (row.Armor.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.ModelId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Providers.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Options.Any(option => option.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsFindShortcut(Key key, ModifierKeys modifiers)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return key == Key.F && modifiers == ModifierKeys.Control;
    }

    internal static bool HandleOutfitKey(Key key, ModifierKeys modifiers, TextBox search, DataGrid grid)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!search.IsVisible) return false;
        if (IsFindShortcut(key, modifiers))
        {
            search.Focus();
            search.SelectAll();
            return true;
        }
        if (modifiers != ModifierKeys.None || !search.IsKeyboardFocusWithin) return false;
        if (key == Key.Escape)
        {
            search.Clear();
            return true;
        }
        if (key != Key.Return) return false;
        if (grid.Items.Count > 0)
        {
            grid.SelectedItem = grid.Items[0];
            grid.ScrollIntoView(grid.SelectedItem);
        }
        return true;
    }

    private void OnPreviewKeyDown(object sender,KeyEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (HandleOutfitKey(e.Key, Keyboard.Modifiers, OutfitSearchBox, OutfitGrid))
        {
            e.Handled = true;
            return;
        }
        // Let the existing Enter binding filter and select before inspecting the rendered row.
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && ModSearchBox.IsKeyboardFocusWithin)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RevealSearchResult));
        if (!IsFindShortcut(e.Key, Keyboard.Modifiers)) return;
        if(DataContext is MainWindowViewModel vm)vm.SelectedTab=1;
        ModSearchBox.Focus();
        ModSearchBox.SelectAll();
        e.Handled=true;
    }

    private void OnClosed(object? sender,EventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        PersistWorkspaceLayout();
        FailureAlert.Observe(null);
        if(DataContext is IDisposable disposable)disposable.Dispose();
    }

    private bool drainingPageReads;

    private async void OnClosing(object? sender,CancelEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(DataContext is not MainWindowViewModel vm)return;
        if(!vm.CriticalOperation)
        {
            if(drainingPageReads){e.Cancel=true;return;}
            if(!vm.PageReadsInProgress)return;
            e.Cancel=true;
            drainingPageReads=true;
            try
            {
                var pendingReads = vm.StopPageReadsAsync();
                await Dispatcher.Yield(DispatcherPriority.Background);
                await pendingReads;
            }
            catch(Exception ex)
            {
                MasterDebugLog.Write("SHUTDOWN","Could not finish session reads.",ex);
                vm.StatusText="Could not finish closing: "+ex.Message;
                return;
            }
            finally { drainingPageReads=false; }
            Close();
            return;
        }
        e.Cancel=true;
        MessageBox.Show(this,"A transactional or startup operation is still running. Closing now would emulate a process crash, so the normal Close action is blocked until it reaches a commit or rollback point.","Operation in progress",MessageBoxButton.OK,MessageBoxImage.Information);
    }
}
