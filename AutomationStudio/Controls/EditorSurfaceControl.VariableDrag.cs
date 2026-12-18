using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    // Keep the gesture local to its source surface, including detached editors.
    // Preview models never enter the graph, consume IDs, or create undo entries.
    private sealed class VariableGesture(FrameworkElement source, VariableBinding binding,
        GraphListItemViewModel graph, Point origin, Window host)
    {
        public FrameworkElement Source { get; } = source;
        public VariableBinding Binding { get; } = binding;
        public GraphListItemViewModel Graph { get; } = graph;
        public Window Host { get; } = host;
        public Point Origin { get; } = origin;
        public Point Last { get; set; } = origin;
        public bool Moving { get; set; }
        public VariableNodeViewModel? Read;
        public VariableNodeViewModel? Write;

        public VariableNodeViewModel Preview(bool write) => write
            ? Write ??= new VariableNodeViewModel("preview-set", NodeKind.SetVariable, Binding)
            : Read ??= new VariableNodeViewModel("preview-get", NodeKind.GetVariable, Binding);
    }

    private VariableGesture? _variableGesture;

    private void VariableRow_Down(object sender, MouseButtonEventArgs e)
    {
        if (!CanEditVariables || sender is not FrameworkElement { DataContext: VariableRow row } source) return;
        if (e.ClickCount == 2)
        {
            CancelVariableDrag();
            e.Handled = true;
            SelectVariable(row.Binding, rename: true);
            return;
        }
        if (!BeginVariableDrag(source, e.GetPosition(GraphViewport))) SelectVariable(row.Binding);
        e.Handled = true;
    }

    internal bool BeginVariableDrag(FrameworkElement source, Point point)
    {
        CancelVariableDrag();
        if (!CanEditVariables || !source.IsVisible || !source.IsEnabled ||
            source.DataContext is not VariableRow row || !VariableList.IsAncestorOf(source) ||
            SurfaceContext?.ActiveAssetController?.ActiveItem is not { } graph ||
            Window.GetWindow(this) is not { } host || !source.CaptureMouse()) return false;
        _variableGesture = new(source, row.Binding, graph, point, host);
        host.Deactivated += VariableHost_Deactivated;
        InputManager.Current.PreProcessInput += VariableDrag_Key;
        return true;
    }

    private void VariableRow_Move(object sender, MouseEventArgs e)
    {
        if (_variableGesture?.Source != sender) return;
        if (e.LeftButton != MouseButtonState.Pressed) CancelVariableDrag();
        else UpdateVariableDrag(e.GetPosition(GraphViewport), Keyboard.Modifiers);
        e.Handled = true;
    }

    // Alt may arrive as SystemKey. Do not rely on mouse movement to update
    // the preview, or on a keyboard focus change having reached the canvas.
    private void VariableDrag_Key(object sender, PreProcessInputEventArgs e)
    {
        if (_variableGesture is not { } drag || e.StagingItem.Input is not KeyEventArgs key) return;
        bool pressed = key.RoutedEvent == Keyboard.PreviewKeyDownEvent;
        if (!pressed && key.RoutedEvent != Keyboard.PreviewKeyUpEvent) return;
        var actual = key.Key == Key.System ? key.SystemKey : key.Key;
        if (actual == Key.Escape && pressed)
        {
            key.Handled = true;
            CancelVariableDrag();
            return;
        }
        if (actual is not (Key.LeftAlt or Key.RightAlt)) return;
        key.Handled = true;
        bool alt = pressed || Keyboard.IsKeyDown(actual == Key.LeftAlt ? Key.RightAlt : Key.LeftAlt);
        UpdateVariableDrag(drag.Last, alt ? ModifierKeys.Alt : ModifierKeys.None);
    }

    private bool CanContinueVariableDrag(VariableGesture drag) => CanEditVariables && IsVisible &&
        drag.Source.IsMouseCaptured && drag.Source.IsVisible &&
        ReferenceEquals(drag.Graph, SurfaceContext?.ActiveAssetController?.ActiveItem);

    private bool IsVariableDropPoint(Point point)
    {
        // Hit test the visual tree, not Mouse.DirectlyOver (captured by the row).
        var local = GraphViewport.TranslatePoint(point, EditorGrid);
        var hit = EditorGrid.InputHitTest(local) as DependencyObject;
        while (hit is not null)
        {
            if (ReferenceEquals(hit, GraphViewport) || ReferenceEquals(hit, GraphSurface)) return true;
            if (hit is FrameworkElement { DataContext: NodeBaseViewModel or PinViewModel or ConnectionViewModel or ConnectionPathViewModel })
                return false;
            hit = hit is FrameworkContentElement text ? text.Parent : VisualTreeHelper.GetParent(hit);
        }
        return false;
    }

    internal void UpdateVariableDrag(Point point, ModifierKeys modifiers)
    {
        if (_variableGesture is not { } drag) return;
        if (!CanContinueVariableDrag(drag)) { CancelVariableDrag(); return; }
        drag.Last = point;
        if (!drag.Moving && Math.Abs(point.X - drag.Origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - drag.Origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        drag.Moving = true;
        bool write = (modifiers & ModifierKeys.Alt) != 0;
        var preview = drag.Preview(write);
        if (!ReferenceEquals(VariableGhostCard.Content, preview))
        {
            VariableGhostCard.ContentTemplate ??= (DataTemplate)GraphNodeItems.Resources[new DataTemplateKey(typeof(NodeBaseViewModel))];
            VariableGhostCard.Content = preview;
            VariableGhost.Width = preview.Width;
            VariableGhost.Height = preview.Height;
            VariableGhostOutline.RadiusX = VariableGhostOutline.RadiusY = write ? 7 : 22;
        }

        var center = GraphViewport.TranslatePoint(point, EditorGrid);
        // The visual scales around its own center, not its upper-left corner.
        Canvas.SetLeft(VariableGhost, center.X - preview.Width / 2);
        Canvas.SetTop(VariableGhost, center.Y - preview.Height / 2);
        var valid = IsVariableDropPoint(point);
        VariableGhostOutline.Stroke = (System.Windows.Media.Brush)FindResource(!valid ? "LogErrorBrush" :
            write ? "VariableWriteStrokeBrush" : "VariableReadTextBrush");
        VariableGhost.Opacity = valid ? .9 : .52;
        drag.Source.Cursor = valid ? Cursors.Arrow : Cursors.No;
        VariableGhost.Visibility = Visibility.Visible;
    }

    private void VariableRow_Up(object sender, MouseButtonEventArgs e)
    {
        if (_variableGesture?.Source != sender) return;
        e.Handled = true;
        FinishVariableDrag(e.GetPosition(GraphViewport), Keyboard.Modifiers);
    }

    internal void FinishVariableDrag(Point point, ModifierKeys modifiers)
    {
        if (_variableGesture is not { } drag) return;
        bool active = CanContinueVariableDrag(drag);
        // Moving is latched only after a move crosses the native drag threshold.
        // Capture can change the coordinate origin; do not classify the gesture twice.
        bool click = !drag.Moving;
        bool drop;
        try { drop = active && drag.Moving && IsVariableDropPoint(point); }
        finally { CancelVariableDrag(); }
        if (!active || SurfaceContext is not { } ctx || !ReferenceEquals(drag.Graph, ctx.ActiveAssetController?.ActiveItem)) return;
        if (click)
        {
            drag.Source.Focus();
            SelectVariable(drag.Binding);
        }
        else if (drop)
        {
            AddVariable(drag.Binding, (modifiers & ModifierKeys.Alt) != 0, ctx.ViewportToGraph(point), fromDrag: true);
            GraphViewport.Focus();
        }
    }

    private void VariableHost_Deactivated(object? sender, EventArgs e) => CancelVariableDrag();

    private void VariableRow_LostCapture(object sender, MouseEventArgs e)
    {
        if (_variableGesture?.Source == sender) CancelVariableDrag();
    }

    private void CancelVariableDrag()
    {
        if (_variableGesture is not { } drag) return;
        _variableGesture = null;
        InputManager.Current.PreProcessInput -= VariableDrag_Key;
        drag.Host.Deactivated -= VariableHost_Deactivated;
        VariableGhost.Visibility = Visibility.Collapsed;
        VariableGhostCard.Content = null;
        drag.Source.Cursor = Cursors.Hand;
        if (drag.Source.IsMouseCaptured) drag.Source.ReleaseMouseCapture();
    }
}
