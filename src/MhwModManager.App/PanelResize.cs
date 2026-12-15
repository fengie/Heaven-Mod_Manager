using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MhwModManager.Core;

namespace MhwModManager.App;

// The parent retains its normal grid/dock slot. A smaller viewport never changes
// the child's bindings, template, scroll owner, selection or virtualization.
public sealed class ResizePane : Decorator
{
    private const double Rail = 10;
    private readonly Grip bottom, right, corner;
    private double? width, height;
    private Size viewport;
    private Point origin, grab;
    private Size start;
    private (double? Width, double? Height) previous;
    private double? originalLimit;

    private void UpdateLimit()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (Child is not FrameworkElement child) return;
        originalLimit ??= child.MaxHeight;
        if (double.IsFinite(originalLimit.Value))
            child.SetCurrentValue(MaxHeightProperty, height.HasValue ? double.PositiveInfinity : originalLimit.Value);
    }
    public double InitialHeight { get; set; } = double.NaN;
    public double WindowFraction { get; set; } = 1;

    public ResizePane()
    {
        using var trace = MasterDebugLog.BeginMethod();
        bottom = CreateGrip(false, true, "height", Cursors.SizeNS);
        right = CreateGrip(true, false, "width", Cursors.SizeWE);
        corner = CreateGrip(true, true, "width and height", Cursors.SizeNWSE);
    }

    private Grip CreateGrip(bool x, bool y, string axis, Cursor cursor)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var grip = new Grip(x, y) { Cursor = cursor, Focusable = true, IsTabStop = false, Template = null,
            ToolTip = $"Drag to resize {axis} · Arrow keys to adjust · Double-click to reset" };
        AutomationProperties.SetName(grip, $"Resize panel {axis}");
        grip.SetResourceReference(Control.ForegroundProperty, "Muted");
        grip.MouseEnter += (_, _) => grip.InvalidateVisual();
        grip.MouseLeave += (_, _) => grip.InvalidateVisual();
        grip.DragStarted += (_, e) =>
        {
            start = viewport;
            previous = (width, height);
            grab = new Point(e.HorizontalOffset, e.VerticalOffset);
            origin = grip.TranslatePoint(grab, this);
        };
        grip.DragDelta += (_, e) =>
        {
            // Thumb deltas are relative to the moving grip. Measure from the
            // original pointer in pane coordinates so clamping never accumulates.
            var delta = grip.TranslatePoint(grab + new Vector(e.HorizontalChange, e.VerticalChange), this) - origin;
            Resize(x, y, start.Width + delta.X, start.Height + delta.Y);
        };
        grip.DragCompleted += (_, e) =>
        {
            if (e.Canceled) { (width, height) = previous; UpdateLimit(); InvalidateMeasure(); }
        };
        grip.PreviewMouseDoubleClick += (_, e) => { ResetSize(); e.Handled = true; };
        grip.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Home) ResetSize();
            else if (e.Key == Key.Escape && grip.IsDragging) grip.CancelDrag();
            else if (x && e.Key is Key.Left or Key.Right)
                Resize(true, false, viewport.Width + (e.Key == Key.Left ? -16 : 16), 0);
            else if (y && e.Key is Key.Up or Key.Down)
                Resize(false, true, 0, viewport.Height + (e.Key == Key.Up ? -16 : 16));
            else return;
            e.Handled = true;
        };
        AddVisualChild(grip);
        return grip;
    }

    // An inner card must not trap the wheel at either end of a scrolling page.
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        using var trace = MasterDebugLog.BeginMethod();
        base.OnPreviewMouseWheel(e);
        if (e.Handled || Child is not ScrollViewer viewer ||
            (e.Delta > 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight)) return;
        // Leave nested grids, lists and text editors in charge of their own scrolling.
        for (var node = e.OriginalSource as Visual; node != null && node != viewer;
             node = VisualTreeHelper.GetParent(node) as Visual)
            if (node is ScrollViewer) return;
        for (var parent = VisualTreeHelper.GetParent(this); parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer outer) continue;
            outer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                { RoutedEvent = Mouse.MouseWheelEvent });
            e.Handled = true;
            return;
        }
    }

    private void ResetSize()
    {
        using var trace = MasterDebugLog.BeginMethod();
        width = height = null;
        UpdateLimit();
        InvalidateMeasure();
    }

    private void Resize(bool x, bool y, double w, double h)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (x) width = Math.Clamp(w, Math.Min(200, ActualWidth), ActualWidth);
        if (y) height = Math.Clamp(h, 64, HeightLimit());
        UpdateLimit();
        InvalidateMeasure();
    }

    private double HeightLimit()
    {
        using var trace = MasterDebugLog.BeginMethod();
        var window = Window.GetWindow(this);
        return WindowFraction < 1 && window is { ActualHeight: > 0 }
            ? Math.Max(64, window.ActualHeight * WindowFraction) : 8192;
    }

    protected override int VisualChildrenCount
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return base.VisualChildrenCount + 3;
        }
    }

    protected override Visual GetVisualChild(int index)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return (index - base.VisualChildrenCount) switch
        {
            0 => bottom, 1 => right, 2 => corner, _ => base.GetVisualChild(index)
        };
    }

    protected override Size MeasureOverride(Size constraint)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (Child is null || Child.Visibility == Visibility.Collapsed) return default;
        var w = Math.Max(0, constraint.Width - Rail);
        var h = Math.Max(0, constraint.Height - Rail);
        var requested = height ?? InitialHeight;
        var cap = height.HasValue ? HeightLimit() : double.PositiveInfinity;
        Child.Measure(new Size(Math.Min(w, width ?? w),
            Math.Min(h, Math.Min(cap, double.IsNaN(requested) ? h : requested))));
        if (Child is ScrollViewer { Content: UIElement { Visibility: Visibility.Collapsed } }) return default;
        bottom.Measure(new Size(52, Rail));
        right.Measure(new Size(Rail, 52));
        corner.Measure(new Size(Rail, Rail));
        return new Size(Math.Min(w, width ?? Child.DesiredSize.Width) + Rail,
            Math.Min(h, Math.Min(cap, double.IsNaN(requested) ? Child.DesiredSize.Height : requested)) + Rail);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var w = Math.Max(0, Math.Min(arrangeSize.Width - Rail, width ?? double.PositiveInfinity));
        var h = Math.Max(0, Math.Min(arrangeSize.Height - Rail, height.HasValue ? Math.Min(height.Value, HeightLimit()) : double.PositiveInfinity));
        if (Child is null || Child.Visibility == Visibility.Collapsed ||
            Child is ScrollViewer { Content: UIElement { Visibility: Visibility.Collapsed } }) w = h = 0;
        viewport = new Size(w, h);
        Child?.Arrange(new Rect(viewport));
        var show = w >= 32 && h >= 18;
        bottom.Arrange(show ? new Rect(Math.Max(0,(w-52)/2),h,Math.Min(w,52),Rail) : default);
        right.Arrange(show ? new Rect(w,Math.Max(0,(h-52)/2),Rail,Math.Min(h,52)) : default);
        corner.Arrange(show ? new Rect(w,h,Rail,Rail) : default);
        return arrangeSize;
    }

    private sealed class Grip(bool x, bool y) : Thumb
    {
        protected override void OnRender(DrawingContext dc)
        {
            using var trace = MasterDebugLog.BeginMethod();
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var ink = new Pen(Foreground, IsMouseOver || IsDragging ? 3 : 2);
            if (x && y)
            {
                dc.DrawLine(ink, new Point(2,8), new Point(8,2));
                dc.DrawLine(ink, new Point(6,8), new Point(8,6));
            }
            else if (x) dc.DrawLine(ink, new Point(5,4), new Point(5,ActualHeight-4));
            else dc.DrawLine(ink, new Point(4,5), new Point(ActualWidth-4,5));
        }
    }
}
