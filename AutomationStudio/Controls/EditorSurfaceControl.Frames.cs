using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using Point = System.Windows.Point;
using Cursors = System.Windows.Input.Cursors;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private FrameTransform? _transform;
    private FrameHandle _frameHandle;
    private GraphFileModel? _beforeFrame;
    private Point _frameStart;
    private bool _frameMoved;
    private bool _drawingArmed;
    private bool _syncFrame;
    private bool _frameCursor;
    private string? _gestureGraph;
    internal bool HasFrameGesture => _frameHandle != FrameHandle.None;
    internal bool IsDrawingFrame => _drawingArmed;
    internal bool HasFrameSelection => Session?.EditorService.SelectedFrameId is not null;

    internal void BeginFrameDrawing()
    {
        if (IsExecutionFrozen || SurfaceContext is not { } ctx) return;
        CancelFrameGesture();
        ctx.SelectNode(null);
        GraphViewport.Focus();
        _drawingArmed = true;
        UpdateFirstStep();
        FrameDrawHint.Visibility = Visibility.Visible;
        SetFrameCursor(FrameHandle.Draw);
        ctx.ShowStatus("拖动鼠标框出注释区域，也可单击放置一个空框。Esc 取消。");
    }

    private void SetFrameCursor(FrameHandle handle)
    {
        if (handle == FrameHandle.None)
        {
            if (_frameCursor) GraphViewport.ClearValue(CursorProperty);
            _frameCursor = false;
            return;
        }
        _frameCursor = true;
        GraphViewport.Cursor = handle switch
        {
            FrameHandle.Draw => Cursors.Cross,
            FrameHandle.Title => Cursors.SizeAll,
            FrameHandle.Left or FrameHandle.Right => Cursors.SizeWE,
            FrameHandle.Top or FrameHandle.Bottom => Cursors.SizeNS,
            (FrameHandle.Left | FrameHandle.Top) or (FrameHandle.Right | FrameHandle.Bottom) => Cursors.SizeNWSE,
            _ => Cursors.SizeNESW
        };
    }

    internal void HoverFrame(Point graphPoint, bool blank)
    {
        if (_drawingArmed || HasFrameGesture) return;
        var hit = !blank || IsExecutionFrozen || Session is null || !AnnotationCanvas.HasFrames
            ? FrameHandle.None : AnnotationCanvas.Hit(graphPoint, GraphZoomTransform.ScaleX).Part;
        SetFrameCursor(hit);
    }

    internal bool BeginFrame(Point p, bool blank, bool alt, bool doubleClick = false, bool capture = true)
    {
        if (IsExecutionFrozen || SurfaceContext is not { } ctx || Session is null || HasFrameGesture ||
            ctx.PinConnectionController.IsConnecting || (!blank && !_drawingArmed)) return false;
        var graph = Session.EditorService;
        var hit = AnnotationCanvas.Hit(p, GraphZoomTransform.ScaleX);
        bool draw = _drawingArmed || (blank && alt && hit.Part == FrameHandle.None);
        if (!draw && hit.Frame is null) return false;
        GraphViewport.Focus();
        ctx.NodeDragSelectionController.SetCanvasFocusActive(true);
        ctx.NodeDragSelectionController.ClearSelection();
        ctx.PinConnectionController.ClearSelectedConnectionPath();
        _gestureGraph = ctx.ActiveAssetController?.ActiveItem?.Id;
        _frameStart = p;
        _frameMoved = false;
        _frameHandle = draw ? FrameHandle.Draw : hit.Part;
        _drawingArmed = false;
        FrameDrawHint.Visibility = draw ? Visibility.Visible : Visibility.Collapsed;
        if (!draw && hit.Frame is { } frame)
        {
            graph.SelectedFrameId = frame.Id;
            if (doubleClick && hit.Part == FrameHandle.Title)
            {
                _frameHandle = FrameHandle.None;
                ctx.LoadInspector(null);
                FocusFrameTitle();
                return true;
            }
            _transform = new FrameTransform(graph, frame, hit.Part, alt);
        }
        ctx.LoadInspector(null);
        DisplayFrameInfo(null);
        SetFrameCursor(_frameHandle);
        if (capture)
        {
            if (!GraphViewport.CaptureMouse()) { CancelFrameGesture(); return true; }
            GraphViewport.LostMouseCapture += FrameCaptureLost;
        }
        return true;
    }

    internal void UpdateFrame(Point p)
    {
        if (!HasFrameGesture || Session is null || SurfaceContext is not { } ctx) return;
        if (IsExecutionFrozen || _gestureGraph != ctx.ActiveAssetController?.ActiveItem?.Id)
        {
            CancelFrameGesture();
            return;
        }
        var delta = p - _frameStart;
        if (!_frameMoved && !Interaction.NodeDragSelectionController.BeyondDragThreshold(delta * GraphZoomTransform.ScaleX)) return;
        _frameMoved = true;
        if (_frameHandle == FrameHandle.Draw)
        {
            var rect = new Rect(_frameStart, p);
            AnnotationCanvas.Preview = new("preview", $"注释框   {rect.Width:0} × {rect.Height:0}", rect.X, rect.Y, rect.Width, rect.Height, 5);
            return;
        }
        _beforeFrame ??= ctx.CommandService.Capture();
        _transform?.Apply(new Vector(Math.Round(delta.X), Math.Round(delta.Y)));
        if (GraphFrames.Find(Session.EditorService, _transform?.Id) is { } active)
            FrameSize.Text = $"{active.Width:0} × {active.Height:0}";
    }

    internal bool EndFrame(Point p)
    {
        if (!HasFrameGesture || Session is null || SurfaceContext is not { } ctx) return false;
        UpdateFrame(p);
        if (!HasFrameGesture) return true;
        var graph = Session.EditorService;
        bool draw = _frameHandle == FrameHandle.Draw;
        if (draw)
        {
            var area = _frameMoved ? new Rect(_frameStart, p) : new Rect(p.X - 10, p.Y - 12, 360, 200);
            int children = GraphFrames.All(graph).Count(f => area.Contains(f.Bounds));
            var frame = GraphFrames.New(area, children % GraphFrames.Brushes.Length,
                GraphFrames.UniqueTitle(graph, children > 0 ? "分组" : "注释"));
            ctx.CommandService.Execute("绘制注释框", () => GraphFrames.Put(graph, frame));
            graph.SelectedFrameId = frame.Id;
            ctx.MarkLayoutDirty();
        }
        else if (_beforeFrame is not null && _frameMoved)
        {
            string label = _frameHandle == FrameHandle.Title ? "移动注释框" : "调整注释框大小";
            ctx.CommandService.RecordApplied(label, _beforeFrame, ctx.CommandService.Capture());
            ctx.MarkLayoutDirty();
        }
        ResetFrameGesture();
        ctx.LoadInspector(null);
        DisplayFrameInfo(null);
        ctx.ShowStatus("已选中注释框 · 拖标题移动，拖边缘或角点缩放，双击标题改名，Delete 仅移除框。");
        return true;
    }

    private void FrameCaptureLost(object sender, System.Windows.Input.MouseEventArgs e) => CancelFrameGesture();
    private void ResetFrameGesture()
    {
        GraphViewport.LostMouseCapture -= FrameCaptureLost;
        if (HasFrameGesture && GraphViewport.IsMouseCaptured) GraphViewport.ReleaseMouseCapture();
        _frameHandle = FrameHandle.None;
        _transform = null;
        _frameMoved = _drawingArmed = false;
        _beforeFrame = null;
        _gestureGraph = null;
        FrameDrawHint.Visibility = Visibility.Collapsed;
        AnnotationCanvas.Preview = null;
        UpdateFirstStep();
        SetFrameCursor(FrameHandle.None);
    }

    internal bool CancelFrameGesture()
    {
        if (!HasFrameGesture && !_drawingArmed) return false;
        if (_frameMoved && _gestureGraph == SurfaceContext?.ActiveAssetController?.ActiveItem?.Id)
            _transform?.Cancel();
        ResetFrameGesture();
        DisplayFrameInfo(_displayed);
        return true;
    }

    private void DisplayFrameInfo(NodeBaseViewModel? node)
    {
        if (_syncFrame || Session is null) return;
        var graph = Session.EditorService;
        _syncFrame = true;
        try
        {
            var all = GraphFrames.All(graph).ToArray();
            var active = all.FirstOrDefault(f => f.Id == graph.SelectedFrameId);
            var choices = all.Where(f => f == active || (node is not null && f.Includes(node)) ||
                    (active is not null && (active.Includes(f) || f.Includes(active))))
                .OrderBy(f => f.Width * f.Height).ToArray();
            var frame = active ?? choices.FirstOrDefault();
            if (!Equals(AnnotationTitle.Tag, frame?.Id)) CloseFrameColorPicker();
            AnnotationCanvas.Selected = active?.Id;
            AnnotationTools.Visibility = frame is null ? Visibility.Collapsed : Visibility.Visible;
            AnnotationTitle.Tag = frame?.Id;
            if (AnnotationTitle.Text != (frame?.Text ?? "")) AnnotationTitle.Text = frame?.Text ?? "";
            FrameChoice.ItemsSource = choices;
            FrameChoice.SelectedItem = frame;
            FrameChoice.Visibility = choices.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            FrameOptions.Visibility = active is null ? Visibility.Collapsed : Visibility.Visible;
            if (frame is null) return;
            FrameSize.Text = $"{frame.Width:0} × {frame.Height:0}";
            ShowFrameSwatch(AnnotationCanvas.PaintPreview ?? frame);
            CarryGroup.IsChecked = frame.MoveContents;
            var nodes = graph.Nodes.Count(frame.Includes);
            var frames = all.Count(frame.Includes);
            FrameContents.Text = $"框内 {nodes} 个节点 · {frames} 个内框";
            SelectGroup.IsEnabled = nodes != 0;
            FitGroup.IsEnabled = nodes + frames > 0;
            if (active is not null && node is null)
            {
                NodeBasicsSection.Visibility = Visibility.Collapsed;
                ScriptPropertiesSummaryHost.Visibility = Visibility.Collapsed;
                InspectorScrollViewer.ScrollToTop();
            }
        }
        finally { _syncFrame = false; }
    }

    private void FocusFrameTitle()
    {
        if (!InspectorOpen) SetPanel(false, true);
        AnnotationTitle.BringIntoView();
        AnnotationTitle.Focus();
        AnnotationTitle.SelectAll();
    }

    private void FrameChoice_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncFrame || IsExecutionFrozen || FrameChoice.SelectedItem is not GraphCommentFrame frame || Session is null) return;
        Session.EditorService.SelectedFrameId = frame.Id;
        DisplayFrameInfo(_displayed);
    }

    private FrameColorPicker? _frameColorPicker;

    private void ShowFrameSwatch(GraphCommentFrame frame)
    {
        if (frame.CustomColor is null)
            FrameColorSwatch.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, GraphFrames.Brushes[frame.Tone]);
        else
            FrameColorSwatch.Background = FramePaint.BrushFor(frame, this);
    }

    private void FrameColor_Click(object sender, RoutedEventArgs e)
    {
        if (AnnotationTitle.Tag is string id) ShowFrameColors(id);
    }

    private void ShowFrameColors(string id)
    {
        if (IsExecutionFrozen || !FrameColor.IsVisible || Session is null || !Equals(AnnotationTitle.Tag, id) ||
            GraphFrames.Find(Session.EditorService, id) is not { } frame) return;

        var menu = NewMenu(FrameColor);
        for (int index = 0; index < GraphFrames.Colors.Length; index++)
        {
            int i = index;
            var option = Option(menu, GraphFrames.Colors[i],
                () => EditFrame(id, "设置注释颜色", current => FramePaint.Preset(current, i)));
            var glyph = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12 };
            glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, GraphFrames.Brushes[i]);
            option.Icon = glyph;
            option.IsChecked = frame.CustomColor is null && frame.Tone == i;
        }
        menu.Items.Add(new System.Windows.Controls.Separator());
        var custom = Option(menu, "自定义颜色…", () =>
            Dispatcher.InvokeAsync(() => OpenFrameColorPicker(id), System.Windows.Threading.DispatcherPriority.Input));
        custom.IsChecked = frame.CustomColor is not null;
        custom.Icon = new System.Windows.Shapes.Ellipse
        {
            Width = 14, Height = 14, StrokeThickness = 4,
            Stroke = frame.CustomColor is null
                ? new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromRgb(255, 120, 85), System.Windows.Media.Color.FromRgb(75, 100, 240), 45)
                : FramePaint.BrushFor(frame, this),
        };
        menu.IsOpen = true;
    }

    private void CloseFrameColorPicker()
    {
        _frameColorPicker?.Close();
    }

    internal void OpenFrameColorPicker(string id)
    {
        if (IsExecutionFrozen || !FrameColor.IsVisible || Session is null || !Equals(AnnotationTitle.Tag, id) ||
            GraphFrames.Find(Session.EditorService, id) is not { } frame) return;
        CloseFrameColorPicker();
        var graph = Session.EditorService;
        int fill = (int)Math.Round(FramePaint.Opacity(frame, AnnotationCanvas.Selected == id) * 100);
        var picker = SurfaceContext?.CreateFramePicker(FramePaint.BrushFor(frame, this).Color, fill, FrameColor);
        if (picker is null) return;
        _frameColorPicker = picker;
        GraphCommentFrame Draft(GraphCommentFrame current) => picker.IsOriginal ? current : current with
        {
            CustomColor = AppThemeService.ToHex(picker.SelectedColor),
            FillOpacityPercent = picker.FillPercent
        };

        picker.PreviewChanged += () =>
        {
            if (_frameColorPicker != picker) return;
            var draft = Draft(frame);
            AnnotationCanvas.PaintPreview = picker.IsOriginal ? null : draft;
            ShowFrameSwatch(draft);
        };
        picker.Dismissed += back =>
        {
            picker.Close();
            if (back) Dispatcher.InvokeAsync(() => ShowFrameColors(id));
        };
        picker.Applied += () =>
        {
            picker.Close();
            if (Session?.EditorService == graph && Equals(AnnotationTitle.Tag, id))
                EditFrame(id, "自定义注释颜色", Draft);
        };
        picker.Closed += (_, _) =>
        {
            if (_frameColorPicker != picker) return;
            _frameColorPicker = null;
            AnnotationCanvas.PaintPreview = null;
            if (Session?.EditorService == graph && Equals(AnnotationTitle.Tag, id) &&
                GraphFrames.Find(graph, id) is { } current) ShowFrameSwatch(current);
        };
        picker.Show();
    }

    private void CarryGroup_Click(object sender, RoutedEventArgs e)
    {
        if (AnnotationTitle.Tag is string id)
            EditFrame(id, "切换注释框移动方式", frame => frame with { MoveContents = CarryGroup.IsChecked == true });
    }

    private void FitGroup_Click(object sender, RoutedEventArgs e)
    {
        if (Session is null || AnnotationTitle.Tag is not string id) return;
        var graph = Session.EditorService;
        EditFrame(id, "贴合框内内容", frame =>
        {
            var area = GraphFrames.Enclose(graph.Nodes.Where(frame.Includes), GraphFrames.All(graph).Where(frame.Includes));
            return area.IsEmpty ? frame : frame.WithBounds(area);
        });
    }

    private void EditFrame(string id, string label, Func<GraphCommentFrame, GraphCommentFrame?> change)
    {
        if (IsExecutionFrozen || Session is null || SurfaceContext is not { } ctx || _syncFrame) return;
        var graph = Session.EditorService;
        if (GraphFrames.Find(graph, id) is not { } before) return;
        var frame = change(before);
        if (before == frame) { DisplayFrameInfo(_displayed); return; }
        ctx.CommandService.Execute(label, () =>
        {
            if (frame is null) GraphFrames.Remove(graph, id);
            else GraphFrames.Put(graph, frame);
        });
        ctx.MarkLayoutDirty();
        if (frame is null) ctx.LoadInspector(_displayed);
        DisplayFrameInfo(_displayed);
    }
}
