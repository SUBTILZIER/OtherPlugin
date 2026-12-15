using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfMouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Interaction;

public sealed class CanvasPanZoomController
{
    private readonly FrameworkElement _viewport;
    private readonly ScaleTransform _zoomTransform;
    private readonly TranslateTransform _panTransform;
    private readonly GraphEditorService _editorService;
    private readonly Action<string> _setStatus;

    private bool _isPanning;
    private bool _fitMode;
    private Point _panStart;
    private Point _panStartOffset;
    private double _zoomLevel = 1.0;

    public CanvasPanZoomController(
        FrameworkElement viewport,
        ScaleTransform zoomTransform,
        TranslateTransform panTransform,
        GraphEditorService editorService,
        Action<string> setStatus)
    {
        _viewport = viewport;
        _zoomTransform = zoomTransform;
        _panTransform = panTransform;
        _editorService = editorService;
        _setStatus = setStatus;
    }

    public bool IsPanning => _isPanning;
    public double ZoomLevel => _zoomLevel;
    public void ResetView()
    {
        _fitMode = false;
        SetView(1, 0, 0);
        _setStatus("已重置画布视图 · 100%");
    }

    public void ResetZoom() => ZoomAt(new Point(_viewport.ActualWidth / 2, _viewport.ActualHeight / 2), 1);

    internal static double WheelZoom(double current, int delta) =>
        Math.Clamp(current * Math.Pow(1.12, delta / 120.0), 0.1, 2.5);

    private void SetView(double zoom, double x, double y)
    {
        _zoomLevel = zoom;
        _zoomTransform.ScaleX = _zoomTransform.ScaleY = zoom;
        _panTransform.X = x;
        _panTransform.Y = y;
    }

    private void ZoomAt(Point pivot, double next)
    {
        _fitMode = false;
        var before = ViewportToGraph(pivot);
        SetView(next, pivot.X - before.X * next, pivot.Y - before.Y * next);
        _setStatus($"缩放 {next:P0}");
    }

    public void Reveal(NodeBaseViewModel node)
    {
        _fitMode = false;
        double zoom = Math.Min(1, Math.Min(_viewport.ActualWidth / (node.Width + 64),
            _viewport.ActualHeight / (node.Height + 64)));
        zoom = Math.Max(0.1, zoom);
        SetView(zoom, _viewport.ActualWidth / 2 - (node.X + node.Width / 2) * zoom,
            _viewport.ActualHeight / 2 - (node.Y + node.Height / 2) * zoom);
    }

    public void EdgePan(Point viewportPosition)
    {
        double width = _viewport.ActualWidth;
        double height = _viewport.ActualHeight;
        if (width <= 0 || height <= 0) return;

        const double edgeZone = 30.0;
        const double speedCoefficient = 0.15;
        const double speedPower = 0.6;
        const double maxSpeed = 1;

        double panX = 0, panY = 0;

        if (viewportPosition.X <= edgeZone)
        {
            double dist = edgeZone - viewportPosition.X;
            panX = Math.Max(-maxSpeed, -speedCoefficient * Math.Pow(dist, speedPower));
        }
        else if (viewportPosition.X >= width - edgeZone)
        {
            double dist = viewportPosition.X - width + edgeZone;
            panX = Math.Min(maxSpeed, speedCoefficient * Math.Pow(dist, speedPower));
        }

        if (viewportPosition.Y <= edgeZone)
        {
            double dist = edgeZone - viewportPosition.Y;
            panY = Math.Max(-maxSpeed, -speedCoefficient * Math.Pow(dist, speedPower));
        }
        else if (viewportPosition.Y >= height - edgeZone)
        {
            double dist = viewportPosition.Y - height + edgeZone;
            panY = Math.Min(maxSpeed, speedCoefficient * Math.Pow(dist, speedPower));
        }

        if (panX == 0 && panY == 0) return;
        _fitMode = false;
        _panTransform.X -= panX;
        _panTransform.Y -= panY;
    }

    public Point ViewportToGraph(Point viewportPoint)
    {
        return new Point(
            (viewportPoint.X - _panTransform.X) / _zoomLevel,
            (viewportPoint.Y - _panTransform.Y) / _zoomLevel);
    }

    public bool BeginPan(WpfMouseButtonEventArgs e)
    {
        return BeginPan(e.GetPosition(_viewport));
    }

    public bool BeginPan(Point startPoint)
    {
        _fitMode = false;
        _isPanning = true;
        _panStart = startPoint;
        _panStartOffset = new Point(_panTransform.X, _panTransform.Y);
        _viewport.Focus();
        Mouse.Capture(_viewport);
        return true;
    }

    public bool MovePan(WpfMouseEventArgs e)
    {
        if (!_isPanning)
            return false;

        var current = e.GetPosition(_viewport);
        _panTransform.X = _panStartOffset.X + current.X - _panStart.X;
        _panTransform.Y = _panStartOffset.Y + current.Y - _panStart.Y;
        return true;
    }

    public bool EndPan()
    {
        if (!_isPanning)
            return false;

        _isPanning = false;
        Mouse.Capture(null);
        return true;
    }

    public void Zoom(WpfMouseWheelEventArgs e) =>
        ZoomAt(e.GetPosition(_viewport), WheelZoom(_zoomLevel, e.Delta));

    public void FitGraphToView() => FitGraph(report: true);

    internal void ViewportResized(SizeChangedEventArgs e)
    {
        if (e.NewSize.Width < 1 || e.NewSize.Height < 1) return;
        if (_fitMode)
            FitGraph(report: false);
        else if (e.PreviousSize.Width > 1 && e.PreviousSize.Height > 1 && !_isPanning)
        {
            _panTransform.X += (e.NewSize.Width - e.PreviousSize.Width) / 2;
            _panTransform.Y += (e.NewSize.Height - e.PreviousSize.Height) / 2;
        }
    }

    private void FitGraph(bool report)
    {
        if (_editorService.Nodes.Count == 0 || _viewport.ActualWidth <= 0 || _viewport.ActualHeight <= 0)
            return;

        _fitMode = true;
        double left = _editorService.Nodes.Min(n => n.X);
        double top = _editorService.Nodes.Min(n => n.Y);
        double right = _editorService.Nodes.Max(n => n.X + n.Width);
        double bottom = _editorService.Nodes.Max(n => n.Y + n.Height);

        double width = Math.Max(1, right - left);
        double height = Math.Max(1, bottom - top);
        const double padding = 0.045;
        double viewWidth = _viewport.ActualWidth * (1.0 - padding * 2.0);
        double viewHeight = _viewport.ActualHeight * (1.0 - padding * 2.0);

        double zoom = Math.Clamp(Math.Min(viewWidth / width, viewHeight / height), 0.1, 1.0);
        // Leave room to grow to the right on a fresh graph instead of zooming one node to 250%.
        double startX = _editorService.Nodes.Count == 1 && _viewport.ActualWidth > width * 2
            ? _viewport.ActualWidth * 0.16 : (_viewport.ActualWidth - width * zoom) / 2;
        SetView(zoom, startX - left * zoom, (_viewport.ActualHeight - height * zoom) / 2 - top * zoom);
        if (report) _setStatus("已缩放到节点全览。");
    }
}
