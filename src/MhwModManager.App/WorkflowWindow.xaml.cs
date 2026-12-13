using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Microsoft.Data.Sqlite;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.App;

public partial class WorkflowWindow : Window
{
    private readonly AppServices services;
    private Dictionary<string, (bool enabled, int priority)> stage;
    private PlannerSnapshot? snapshot;
    private IReadOnlyList<EffectiveAsset> assets = [];
    private bool busy;
    private SqliteConnection? changeObserver;
    private long snapshotVersion=-1;
    private readonly Dictionary<int,long> pageVersions=[];
    private bool restoringRule;
    private string folderPrefix = "";
    private string? recipePath;
    private string? vortexHandoffPath;
    private string? editingRule;
    private (string older, string newer)? reviewedUpdate;
    public IReadOnlyDictionary<string, (bool enabled, int priority)>? RequestedStage { get; private set; }
    public bool DeploymentChoicesChanged { get; private set; }
    public bool AppliedMigration { get; private set; }

    public WorkflowWindow(AppServices services, Dictionary<string, (bool enabled, int priority)> stage)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        this.services = services; this.stage = stage;
        InitializeComponent();
        Loaded += async (_, _) => await RunAsync(RefreshAsync);
        Closing += OnClosing;
        Closed += (_,_) => changeObserver?.Dispose();
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (busy) { e.Cancel = true; Status.Text = "Wait for the current operation to finish."; }
    }
    private async Task RunAsync(Func<Task> action)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (busy) return;
        var previousStatus=Status.Text;
        busy = true; Tabs.IsEnabled = false; Status.Text = "Working…";
        try { await action(); }
        catch (Exception ex) { MasterDebugLog.Write("WORKFLOW", ex.ToString()); Status.Text = ex.Message; }
        finally { busy = false; Tabs.IsEnabled = true; if(Status.Text=="Working…") Status.Text=previousStatus; }
    }
    private async Task RefreshAsync()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        pageVersions.Clear();
        snapshotVersion=-1;
        await ReadPageAsync();
    }

    private async void PageChanged(object sender, SelectionChangedEventArgs e)
    {
        using var trace=MasterDebugLog.BeginMethod();
        if (!IsLoaded || !ReferenceEquals(e.OriginalSource,Tabs)) return;
        await RunAsync(ReadPageAsync);
    }

    private async Task ReadPageAsync()
    {
        using var trace=MasterDebugLog.BeginMethod();
        changeObserver ??= await services.Database.OpenAsync();
        using var revision=changeObserver.CreateCommand();
        revision.CommandText="PRAGMA data_version";
        var version=Convert.ToInt64(await revision.ExecuteScalarAsync(),System.Globalization.CultureInfo.InvariantCulture);
        var tab=Tabs.SelectedIndex;
        if (tab==7) { ShowAdapterDetails(); return; }
        if (pageVersions.TryGetValue(tab,out var shown) && shown==version) return;
        if (tab==2)
        {
            await ReadProfilesAsync();
            ProfileDiff.Clear();
        }
        else if (tab==1)
        {
            if (recipePath is not null)
                RecipeRows.ItemsSource=(await services.Recipe.PreviewAsync(recipePath)).Matches;
            else if (vortexHandoffPath is not null)
                RecipeRows.ItemsSource=(await new VortexInteropService(services.Database, services.Paths.Game).PreviewAsync(vortexHandoffPath)).Matches;
        }
        else
        {
            if (snapshot is null || snapshotVersion!=version)
            {
                snapshot=await services.Database.LoadPlannerSnapshotAsync();
                snapshotVersion=version;
            }
            var mods=snapshot.Mods.OrderBy(m=>m.DisplayName,StringComparer.OrdinalIgnoreCase).ToArray();
            switch(tab)
            {
                case 0:
                    var path=(Files.SelectedItem as EffectiveAsset)?.Path;
                    assets=await Task.Run(()=>WorkflowAnalysis.Explore(WorkflowAnalysis.WithState(snapshot,stage),services.Planner));
                    BuildFolders();
                    FilterFiles();
                    Explanation.Clear();
                    if (path is not null) Files.SelectedItem=assets.FirstOrDefault(a=>PathRules.Comparer.Equals(a.Path,path));
                    break;
                case 3:
                    SetMods(LeftMod,mods);
                    SetMods(RightMod,mods);
                    var selectedRule=(RuleRows.SelectedItem as ConflictRule)?.Id;
                    restoringRule=true;
                    try
                    {
                        RuleRows.ItemsSource=snapshot.Rules;
                        RuleRows.SelectedItem=snapshot.Rules.FirstOrDefault(rule=>rule.Id==selectedRule);
                    }
                    finally { restoringRule=false; }
                    break;
                case 4:
                    SetMods(GraphMod,mods);
                    if (GraphCanvas.Children.Count>0)
                    {
                        if (GraphMod.SelectedItem is null) GraphCanvas.Children.Clear();
                        else GraphClick(GraphMod,new RoutedEventArgs());
                    }
                    break;
                case 5:
                    SetMods(OldMod,mods);
                    SetMods(NewMod,mods);
                    reviewedUpdate=null;
                    UpgradeButton.IsEnabled=false;
                    UpdateDetails.Clear();
                    break;
                case 6:
                    var trust=new List<object>();
                    foreach(var mod in mods)
                    {
                        var history=await services.Trust.GetAsync(mod.Id);
                        trust.Add(new { Mod = mod.DisplayName, SuccessfulLaunches = history?.SuccessfulLaunches, FailureAssociations = history?.FailedLaunches, Rollbacks = history?.Rollbacks, LastSuccess = history?.LastSuccess, LastFailure = history?.LastFailure });
                    }
                    TrustRows.ItemsSource=trust;
                    break;
            }
        }
        pageVersions[tab]=version;
        if (tab==0) Status.Text=$"{assets.Count} indexed game file(s) are available for inspection.";
    }

    private static void SetMods(ComboBox box, IReadOnlyList<ModDescriptor> mods)
    {
        using var trace=MasterDebugLog.BeginMethod();
        var id=(box.SelectedItem as ModDescriptor)?.Id;
        box.ItemsSource=mods;
        box.SelectedItem=mods.FirstOrDefault(m=>m.Id==id);
    }

    private async Task ReadProfilesAsync()
    {
        using var trace=MasterDebugLog.BeginMethod();
        var profiles=await services.Profiles.ListAsync();
        foreach(var box in new[] { ParentProfile,ProfileA,ProfileB })
        {
            var id=(box.SelectedItem as ProfileSummary)?.Id;
            box.ItemsSource=profiles;
            box.SelectedItem=profiles.FirstOrDefault(p=>p.Id==id);
        }
    }

    private void ShowAdapterDetails()
    {
        using var trace=MasterDebugLog.BeginMethod();
        var adapter = GameAdapters.Resolve(services.Paths.Game); var game = services.Paths.Game;
        AdapterDetails.Text = $"{adapter.DisplayName} ({adapter.Id})\n\nExecutable: {adapter.Executable(game)}\nMod roots: {string.Join(", ", adapter.ModRoots(game))}\nNexus domain: {adapter.NexusDomain(game) ?? "none"}\nSave paths: {string.Join(", ", adapter.SavePaths(game))}\nMHW conflict semantics: {adapter.SupportsMhwConflictSemantics}\n\n" + string.Join("\n", adapter.Validate(game).Select(v => $"{v.Code}: {v.Message}"));
    }
    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (Files is not null) FilterFiles();
    }
    private void FilterFiles()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var term = PathFilter.Text.Trim();
        Files.ItemsSource = assets.Where(a => a.Path.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase) && (term.Length == 0 || a.Path.Contains(term, StringComparison.OrdinalIgnoreCase) || a.Providers.Any(m => m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)))).ToArray();
    }
    private void BuildFolders()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selectedPrefix=folderPrefix;
        Folders.Items.Clear(); folderPrefix = "";
        var all = new TreeViewItem { Header = "All files in pending setup", Tag = "", IsExpanded = true }; Folders.Items.Add(all);
        var folders = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase) { [""] = all };
        foreach (var asset in assets)
        {
            var segments = asset.Path.Split('\\'); var path = "";
            foreach (var segment in segments.SkipLast(1))
            {
                var parent = folders[path]; path += segment + "\\";
                if (folders.ContainsKey(path)) continue;
                var node = new TreeViewItem { Header = segment, Tag = path }; folders[path] = node; parent.Items.Add(node);
            }
        }
        if (folders.TryGetValue(selectedPrefix,out var previouslySelected))
        {
            folderPrefix=selectedPrefix;
            previouslySelected.IsSelected=true;
        }
    }
    private void FolderSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        folderPrefix = (e.NewValue as TreeViewItem)?.Tag as string ?? ""; FilterFiles();
    }
    private void FileSelected(object sender, SelectionChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (Files.SelectedItem is not EffectiveAsset asset) return;
        Explanation.Text = $"{asset.Path}\nPlanned provider: {asset.WinnerName ?? "No deployable winner"}\nPlanned SHA-256: {asset.Sha256 ?? "none"}\nRecorded applied provider: {asset.AppliedProviderName ?? "None"}\nRecorded applied SHA-256: {asset.AppliedDigest ?? "none"}\n\n" + string.Join("\n", asset.Evidence.Select(x => $"{(x.Decisive ? "Decision" : "Context")} · {x.Source}: {x.Description}"));
    }
    private async void OpenRecipe(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var dialog = new OpenFileDialog { Filter = "Portable mod lists|*.ummpack;*.mhwrecipe;*.json" };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync(async () => { recipePath = null; vortexHandoffPath = null; var preview = await services.Recipe.PreviewAsync(dialog.FileName); RecipeRows.ItemsSource = preview.Matches; recipePath = dialog.FileName; Status.Text = $"{preview.Matches.Count(m => m.CanRestore)}/{preview.Matches.Count} entries can be restored. Inspect unresolved entries before saving."; });
    }
    private async void ExportRecipe(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var dialog = new SaveFileDialog { Filter = "Portable mod list|*.mhwrecipe|Universal Mod Manager list|*.ummpack", FileName = "mod-list.mhwrecipe" };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync(async () => { await services.Recipe.ExportAsync(dialog.FileName); Status.Text = "Exported the current mod list: " + dialog.FileName; });
    }

    private async void OpenVortexHandoff(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var dialog = new OpenFileDialog { Filter = "Vortex handoff|*.vortexhandoff.json|JSON files|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync(async () =>
        {
            recipePath = null;
            vortexHandoffPath = null;
            var service = new VortexInteropService(services.Database, services.Paths.Game);
            var preview = await service.PreviewAsync(dialog.FileName);
            RecipeRows.ItemsSource = preview.Matches;
            vortexHandoffPath = dialog.FileName;
            Status.Text = $"{preview.Matches.Count(match => match.CanRestore)}/{preview.Matches.Count} Vortex handoff entries can be restored. Missing, ambiguous, or hash-mismatched packages stay disabled.";
        });
    }

    private async void ExportVortexHandoff(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var support = VortexInteropContract.TryGetGame(services.Paths.Game);
        if (support is null)
        {
            Status.Text = "Vortex handoff is not configured for this game profile.";
            return;
        }

        var dialog = new SaveFileDialog
        {
            Filter = "Vortex handoff|*.vortexhandoff.json",
            FileName = "vortex-handoff.vortexhandoff.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync(async () =>
        {
            var service = new VortexInteropService(services.Database, services.Paths.Game);
            await service.ExportAsync(dialog.FileName);
            Status.Text = "Exported a credential-free Vortex handoff: " + dialog.FileName;
        });
    }

    private async void ImportVortexHandoff(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () =>
        {
            if (vortexHandoffPath is null)
                throw new InvalidOperationException("Open and review a Vortex handoff first.");

            await EnsureNewProfileNameAsync(RecipeName.Text);
            var service = new VortexInteropService(services.Database, services.Paths.Game);
            var id = await service.ImportAsProfileAsync(vortexHandoffPath, RecipeName.Text);
            await RefreshAsync();
            await ReadProfilesAsync();
            ProfileB.SelectedItem = ((IReadOnlyList<ProfileSummary>)ProfileB.ItemsSource)
                .First(profile => profile.Id == id);
            Status.Text = "Saved the matched Vortex handoff as a profile. Missing or uncertain packages remain disabled; live game files are unchanged until you apply the profile.";
        });
    }
    private async void ImportRecipe(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () =>
        {
            if (recipePath is null) throw new InvalidOperationException("Open a mod list first.");
            await EnsureNewProfileNameAsync(RecipeName.Text);
            var id = await services.Recipe.ImportAsync(recipePath, RecipeName.Text);
            await RefreshAsync(); await ReadProfilesAsync(); ProfileB.SelectedItem = ((IReadOnlyList<ProfileSummary>)ProfileB.ItemsSource).First(p => p.Id == id);
            Status.Text = "Saved the matched mods as a profile. Missing or uncertain matches stay disabled. Use Profiles & Compare when you are ready to load it.";
        });
    }
    private async void RestoreRecipeFamilies(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () =>
        {
            if (recipePath is null) throw new InvalidOperationException("Open and review a mod list first.");
            var count = await services.Recipe.RestoreFamiliesAsync(recipePath); DeploymentChoicesChanged |= count > 0; await RefreshAsync();
            Status.Text = $"Restored {count} known mod relationship(s). Existing local rules were kept; review File Decisions before applying changes.";
        });
    }
    private async Task EnsureNewProfileNameAsync(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if ((await services.Profiles.ListAsync()).Any(p => StringComparer.OrdinalIgnoreCase.Equals(p.Name, name.Trim()))) throw new InvalidOperationException("Choose a new profile name to preserve existing loadouts.");
    }
    private void ClearParent(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ParentProfile.SelectedItem = null;
    }
    private async void SaveProfile(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () => { await EnsureNewProfileNameAsync(ProfileName.Text); await services.Profiles.SaveAsync(ProfileName.Text, stage, (ParentProfile.SelectedItem as ProfileSummary)?.Id); await RefreshAsync(); Status.Text = "Saved the pending setup. A child profile stores only what differs from its parent."; });
    }
    private async void CompareProfiles(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () =>
        {
            if (ProfileA.SelectedItem is not ProfileSummary a || ProfileB.SelectedItem is not ProfileSummary b) throw new InvalidOperationException("Choose both profiles.");
            var left = await services.Profiles.LoadAsync(a.Id); var right = await services.Profiles.LoadAsync(b.Id);
            var current = await services.Database.LoadPlannerSnapshotAsync();
            var diff = await Task.Run(() => WorkflowAnalysis.Compare(current, services.Planner, left, right));
            ProfileDiff.Text = $"{a.Name} → {b.Name}\n{diff.Mods.Count(m => !m.BeforeEnabled && m.AfterEnabled)} enabled · {diff.Mods.Count(m => m.BeforeEnabled && !m.AfterEnabled)} disabled · {diff.Mods.Count(m => m.BeforePriority != m.AfterPriority)} load-order changes\n{diff.ProviderChanges.Count} file choices change · {diff.IntroducedConflicts.Count} conflicts introduced · {diff.ResolvedConflicts.Count} resolved · {diff.ChangedArmorComponents.Count} armor components change\n\n" + string.Join("\n", diff.Mods.Select(m => $"{m.Name}: {(m.BeforeEnabled ? "Enabled" : "Disabled")} → {(m.AfterEnabled ? "Enabled" : "Disabled")}; load order {m.BeforePriority} → {m.AfterPriority}")) + "\n\nNew conflicts:\n" + string.Join("\n", diff.IntroducedConflicts) + "\n\nChanged file choices:\n" + string.Join("\n", diff.ProviderChanges);
            ProfileDiff.Text += "\n\nExact provider transitions:\n" + string.Join("\n", diff.ProviderTransitions.Select(change =>
                $"{change.Path}: {change.BeforeName} [{change.BeforeId ?? "none"}] → {change.AfterName} [{change.AfterId ?? "none"}]. {change.Reason}")) +
                "\n\nUnavailable enabled packages:\n" + string.Join("\n", diff.UnavailableMods.Select(mod =>
                $"{mod.Name} [{mod.ModId}]: {mod.Reason}; left={mod.BeforeEnabled}, right={mod.AfterEnabled}"));
            Status.Text = $"Comparison uses current captured files and global rules. Left blocked: {diff.BeforeBlocked}; right blocked: {diff.AfterBlocked}. Missing packages are not restored automatically.";
        });
    }
    private async void StageProfile(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () => { if (ProfileB.SelectedItem is not ProfileSummary p) throw new InvalidOperationException("Choose the right profile."); stage = new(await services.Profiles.LoadAsync(p.Id), StringComparer.OrdinalIgnoreCase); RequestedStage = stage; await RefreshAsync(); Status.Text = "Close this window to stage the selected profile, then review and Apply Mod Changes explicitly."; });
    }
    private void RuleSelected(object sender, SelectionChangedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (restoringRule || RuleRows.SelectedItem is not ConflictRule rule || snapshot is null) return;
        editingRule = rule.Id; RuleReason.Text = rule.Reason; RulePath.Text = rule.PathPattern ?? "";
        RuleKindBox.SelectedIndex = rule.Kind switch { RuleKind.Incompatible => 1, RuleKind.ExactWinner => 2, _ => 0 };
        LeftMod.SelectedItem = snapshot.Mods.FirstOrDefault(m => m.Id == (rule.LeftModId == rule.WinnerModId ? rule.RightModId : rule.LeftModId));
        RightMod.SelectedItem = snapshot.Mods.FirstOrDefault(m => m.Id == (rule.WinnerModId ?? rule.RightModId));
    }
    private void NewRule(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        editingRule = null; RuleRows.SelectedItem = null; RulePath.Text = ""; RuleReason.Text = "User compatibility decision";
    }
    private async void SaveRule(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () =>
        {
            if (RightMod.SelectedItem is not ModDescriptor right) throw new InvalidOperationException("Choose a winner / second mod.");
            var left = LeftMod.SelectedItem as ModDescriptor;
            var editor = new RulesEditorService(services.Database);
            switch (RuleKindBox.SelectedIndex)
            {
                case 3: await editor.SaveProviderAsync(RulePath.Text, right.Id); break;
                case 4:
                    if (left is null) throw new InvalidOperationException("Choose the base mod.");
                    await services.Database.ChainManualFamilyAsync(left.Id, [left.Id], [[right.Id]], string.IsNullOrWhiteSpace(RulePath.Text) ? left.DisplayName : RulePath.Text); break;
                case 5:
                    if (left is null || left.Id == right.Id) throw new InvalidOperationException("Choose two different mods.");
                    stage[right.Id] = (stage.GetValueOrDefault(right.Id, (right.Enabled, right.Priority)).Item1, checked(stage.GetValueOrDefault(left.Id, (left.Enabled, left.Priority)).Item2 + 1));
                    RequestedStage = stage; break;
                default:
                    var kind = RuleKindBox.SelectedIndex == 1 ? RuleKind.Incompatible : RuleKindBox.SelectedIndex == 2 ? RuleKind.ExactWinner : RuleKind.Overlay;
                    await editor.SaveAsync(new(editingRule ?? Guid.NewGuid().ToString("N"), kind, kind == RuleKind.ExactWinner ? RuleScope.ExactPath : RuleScope.ModPair, left?.Id, right.Id, kind == RuleKind.Incompatible ? null : right.Id, kind == RuleKind.ExactWinner ? RulePath.Text : null, RuleReason.Text, true, DateTimeOffset.UtcNow)); break;
            }
            DeploymentChoicesChanged = true;
            editingRule = null; await RefreshAsync(); Status.Text = "Saved. Manager will check these choices when you close this window.";
        });
    }
    private async void DeleteRule(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () => { if (RuleRows.SelectedItem is not ConflictRule r) throw new InvalidOperationException("Select a rule."); await new RulesEditorService(services.Database).RemoveAsync(r.Id); DeploymentChoicesChanged = true; editingRule = null; await RefreshAsync(); });
    }
    private async void ClearProvider(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () => { await new RulesEditorService(services.Database).SaveProviderAsync(RulePath.Text, null); DeploymentChoicesChanged = true; await RefreshAsync(); });
    }
    private void GraphClick(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (snapshot is null || GraphMod.SelectedItem is not ModDescriptor focus) return;
        GraphCanvas.Children.Clear();
        var related = snapshot.Rules.Where(r => r.LeftModId == focus.Id || r.RightModId == focus.Id || r.WinnerModId == focus.Id).ToArray();
        var ids = related.SelectMany(r => new[] { r.LeftModId, r.RightModId, r.WinnerModId }).Where(id => id is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in snapshot.Mods.Where(m => focus.FamilyId is not null && m.FamilyId == focus.FamilyId)) ids.Add(m.Id);
        ids.Add(focus.Id);
        var nodes = snapshot.Mods.Where(m => ids.Contains(m.Id)).Take(50).ToArray();
        GraphCanvas.Height = Math.Max(600, nodes.Length * 85); var positions = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < nodes.Length; i++) positions[nodes[i].Id] = new(nodes[i].Id == focus.Id ? 70 : 580, nodes[i].Id == focus.Id ? 80 : i * 85 + 50);
        foreach (var r in related)
        {
            var winner = r.WinnerModId ?? r.RightModId; var loser = r.LeftModId == winner ? r.RightModId : r.LeftModId;
            if (loser is null || winner is null || !positions.TryGetValue(loser, out var from) || !positions.TryGetValue(winner, out var to)) continue;
            DrawEdge(from, to, r.Kind == RuleKind.Incompatible ? "Bad" : "Accent", r.Kind.ToString());
        }
        foreach (var node in nodes.Where(m => m.Id != focus.Id && focus.FamilyId is not null && m.FamilyId == focus.FamilyId)) DrawEdge(positions[focus.Id], positions[node.Id], "Info", "Family");
        var cycle = RuleGraph.FindCycle(snapshot.Rules)?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (var node in nodes)
        {
            var caption = new TextBlock { Text = node.DisplayName + "\n" + (node.FamilyRole ?? "Package"), TextWrapping = TextWrapping.Wrap };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            var border = new Border { Width = 270, Height = 64, Padding = new Thickness(10), BorderThickness = new Thickness(2), Child = caption };
            border.SetResourceReference(Border.BackgroundProperty, "Panel2");
            border.SetResourceReference(Border.BorderBrushProperty, cycle.Contains(node.Id) ? "Bad" : "Edge");
            Canvas.SetLeft(border, positions[node.Id].X); Canvas.SetTop(border, positions[node.Id].Y); GraphCanvas.Children.Add(border);
        }
        Status.Text = $"Showing {nodes.Length} related packages (up to 50). Red node borders indicate an explicit overlay cycle.";
    }
    private void DrawEdge(Point from, Point to, string colorKey, string label)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var start = new Point(from.X + 135, from.Y + 32); var end = new Point(to.X + 135, to.Y + 32);
        var direction = end - start;
        if (direction.Length < 1) return;
        direction.Normalize();
        var offset = Math.Min(135 / Math.Max(Math.Abs(direction.X), 0.001), 32 / Math.Max(Math.Abs(direction.Y), 0.001));
        start += direction * offset; end -= direction * offset;
        var line = new Line { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y, StrokeThickness = 2 };
        line.SetResourceReference(Shape.StrokeProperty, colorKey);
        GraphCanvas.Children.Add(line);
        if (label == "Overlay")
        {
            var perpendicular = new Vector(-direction.Y, direction.X);
            var arrow = new Polygon { Points = [end, end - direction * 12 + perpendicular * 5, end - direction * 12 - perpendicular * 5] };
            arrow.SetResourceReference(Shape.FillProperty, colorKey);
            GraphCanvas.Children.Add(arrow);
        }
        var text = new TextBlock { Text = label };
        text.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
        text.SetResourceReference(TextBlock.BackgroundProperty, "Bg");
        Canvas.SetLeft(text, (start.X + end.X) / 2); Canvas.SetTop(text, (start.Y + end.Y) / 2); GraphCanvas.Children.Add(text);
    }
    private async void PreviewUpgrade(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () =>
        {
            reviewedUpdate = null; UpgradeButton.IsEnabled = false;
            if (OldMod.SelectedItem is not ModDescriptor old || NewMod.SelectedItem is not ModDescriptor newer) throw new InvalidOperationException("Choose old and replacement packages.");
            var preview = await new UpdateMigrationService(services.Database, services.Planner, services.Executor).PreviewAsync(old.Id, newer.Id);
            var d = preview.Diff;
            UpdateDetails.Text = $"{old.DisplayName} → {newer.DisplayName}\n\n{d.Unchanged} unchanged · {d.Changed} modified · {d.Removed} removed · {d.Added} added\n{d.StructuralChanged} structural changes · {d.TextureChanged} texture changes\nPriority: preserve {old.Priority}\nRules transferable: {preview.TransferableRules}/{preview.TotalRules}\n\n" + string.Join("\n", preview.Warnings) + "\n\n" + string.Join("\n", preview.Plan.Conflicts.Where(c => c.Blocking).Select(c => c.Explanation)) + "\n\nUpgrade deploys the preview through the existing transaction journal. Family/rule transfer and supersession commit with the files; Undo restores both.";
            reviewedUpdate = (old.Id, newer.Id); UpgradeButton.IsEnabled = !preview.Plan.IsBlocked; Status.Text = preview.Plan.IsBlocked ? "Resolve the conflicts before applying this update." : "Update preview ready. The update changes installed files; apply or discard any other pending changes first.";
        });
    }
    private async void Upgrade(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunAsync(async () =>
        {
            if (reviewedUpdate is not { } reviewed || OldMod.SelectedItem is not ModDescriptor old || NewMod.SelectedItem is not ModDescriptor newer || old.Id != reviewed.older || newer.Id != reviewed.newer) throw new InvalidOperationException("Preview this pair first.");
            var current = await services.Database.GetModsAsync();
            if (current.Any(m => stage.TryGetValue(m.Id, out var value) && value != (m.Enabled, m.Priority))) throw new InvalidOperationException("Apply or discard your pending mod changes before updating.");
            var processes = System.Diagnostics.Process.GetProcessesByName(services.Paths.Game.ProcessName);
            try { if (processes.Length > 0) throw new InvalidOperationException("Close the game before upgrading."); }
            finally { foreach (var process in processes) process.Dispose(); }
            var result = await new UpdateMigrationService(services.Database, services.Planner, services.Executor).UpgradeAsync(old.Id, newer.Id);
            if (!result.Success) throw result.Exception ?? new InvalidOperationException(result.Message);
            AppliedMigration = true; RequestedStage = null;
            stage = (await services.Database.GetModsAsync()).ToDictionary(m => m.Id, m => (m.Enabled, m.Priority), StringComparer.OrdinalIgnoreCase);
            await RefreshAsync(); Status.Text = result.Message + " The older package was replaced, but its source files remain available for Undo.";
        });
    }
}
