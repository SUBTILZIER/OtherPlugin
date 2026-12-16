using System.ComponentModel;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Geometry = System.Windows.Media.Geometry;
using BezierSegment = System.Windows.Media.BezierSegment;
using LineSegment = System.Windows.Media.LineSegment;
using PathGeometry = System.Windows.Media.PathGeometry;

namespace AutomationStudioWpf.Graph;

public sealed class ConnectionPathViewModel : ObservableObject, IDisposable
{
    private const int BezierHitSampleCount = 32;
    private bool _disposed;
    private bool _pathUpdateQueued;
    private bool _isSelected;
    private bool _wasExecuted;
    private bool _isDropTarget;
    public bool IsDropTarget
    {
        get => _isDropTarget;
        internal set
        {
            if (!SetProperty(ref _isDropTarget, value)) return;
            OnPropertyChanged(nameof(StrokeThickness));
            OnPropertyChanged(nameof(OutlineThickness));
        }
    }
    public bool WasExecuted
    {
        get => _wasExecuted;
        internal set => SetProperty(ref _wasExecuted, value);
    }
    private Geometry? _pathGeometry;
    private List<ConnectionSplinePlanner.EdgeSpan>? _segmentOwners;
    private IDisposable? _pendingPathUpdate;
    private readonly IRenderUpdateScheduler _renderUpdateScheduler;

    public ConnectionPathViewModel(IReadOnlyList<ConnectionViewModel> connections)
        : this(connections, RenderUpdateScheduler.CreateDefault())
    {
    }

    internal ConnectionPathViewModel(
        IReadOnlyList<ConnectionViewModel> connections,
        IRenderUpdateScheduler renderUpdateScheduler)
    {
        Connections = connections;
        _renderUpdateScheduler = renderUpdateScheduler ?? throw new ArgumentNullException(nameof(renderUpdateScheduler));
        StrokeBrush = connections.Count > 0 ? connections[0].StrokeBrush : PinBrushes.ForKind(PinKind.Execution);

        foreach (var pin in Connections.SelectMany(connection => new[] { connection.SourcePin, connection.TargetPin }).Distinct())
        {
            pin.PropertyChanged += PinPropertyChanged;
            pin.Owner.PropertyChanged += NodePropertyChanged;
        }
    }

    public IReadOnlyList<ConnectionViewModel> Connections { get; }

    public Brush StrokeBrush { get; }
    public bool IsExecutionPath => Connections.Count > 0 && Connections[0].SourcePin.IsExecution;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(SelectionOpacity));
                OnPropertyChanged(nameof(StrokeThickness));
                OnPropertyChanged(nameof(OutlineThickness));
                OnPropertyChanged(nameof(SelectionThickness));
            }
        }
    }

    public double SelectionOpacity => IsSelected ? 1.0 : 0.0;

    public double StrokeThickness => IsSelected || IsDropTarget ? 4.0 : IsExecutionPath ? 2.7 : 2.4;

    public double OutlineThickness => StrokeThickness + 2;

    public double SelectionThickness => StrokeThickness + 6.0;

    public Geometry PathGeometry => _pathGeometry ??= BuildPathGeometry();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _pendingPathUpdate?.Dispose();
        _pendingPathUpdate = null;
        _pathUpdateQueued = false;

        foreach (var pin in Connections.SelectMany(connection => new[] { connection.SourcePin, connection.TargetPin }).Distinct())
        {
            pin.PropertyChanged -= PinPropertyChanged;
            pin.Owner.PropertyChanged -= NodePropertyChanged;
        }
    }

    public ConnectionViewModel FindNearestConnection(Point graphPoint)
    {
        if (Connections.Count == 0)
        {
            throw new InvalidOperationException("Connection path has no backing connections.");
        }

        if (Connections.Count == 1) return Connections[0];
        if (PathGeometry is PathGeometry geometry &&
            TryFindNearestGeometryConnection(geometry, graphPoint, out var geometryConnection))
        {
            return geometryConnection;
        }

        return FindNearestStraightConnection(graphPoint);
    }

    private bool TryFindNearestGeometryConnection(PathGeometry geometry, Point graphPoint, out ConnectionViewModel connection)
    {
        connection = Connections[0];
        double nearestDistanceSquared = double.MaxValue;
        int segmentIndex = 0, nearestSegment = -1;

        foreach (var figure in geometry.Figures)
        {
            Point start = figure.StartPoint;
            foreach (var segment in figure.Segments)
            {
                Point end;
                double distanceSquared;
                if (segment is BezierSegment bezier)
                {
                    end = bezier.Point3;
                    distanceSquared = DistanceToBezierSquared(graphPoint, start, bezier);
                }
                else if (segment is LineSegment line)
                {
                    end = line.Point;
                    distanceSquared = DistanceToSegmentSquared(graphPoint, start, end);
                }
                else
                {
                    continue;
                }

                if (distanceSquared < nearestDistanceSquared)
                {
                    nearestSegment = segmentIndex;
                    nearestDistanceSquared = distanceSquared;
                }

                start = end;
                segmentIndex++;
            }
        }

        if (_segmentOwners is null || nearestSegment < 0 || nearestSegment >= _segmentOwners.Count) return false;
        var span = _segmentOwners[nearestSegment];
        connection = FindNearestStraightConnection(graphPoint, span.First, span.Last);
        return true;
    }

    private ConnectionViewModel FindNearestStraightConnection(Point graphPoint, int first = 0, int last = int.MaxValue)
    {
        ConnectionViewModel nearest = Connections[first];
        double nearestDistance = double.MaxValue;
        for (int i = first; i < Connections.Count && i <= last; ++i)
        {
            var connection = Connections[i];
            Point start = ConnectionSplinePlanner.GetAbsolutePinAnchor(connection.SourcePin);
            Point end = ConnectionSplinePlanner.GetAbsolutePinAnchor(connection.TargetPin);
            double distance = ConnectionSplinePlanner.DistanceToSegment(graphPoint, start, end);
            if (distance < nearestDistance)
            {
                nearest = connection;
                nearestDistance = distance;
            }
        }

        return nearest;
    }

    private static double DistanceToBezierSquared(Point point, Point start, BezierSegment bezier)
    {
        Point previous = start;
        double nearest = double.MaxValue;
        for (int i = 1; i <= BezierHitSampleCount; i++)
        {
            double t = i / (double)BezierHitSampleCount;
            Point current = Cubic(start, bezier.Point1, bezier.Point2, bezier.Point3, t);
            nearest = Math.Min(nearest, DistanceToSegmentSquared(point, previous, current));
            previous = current;
        }

        return nearest;
    }

    private static Point Cubic(Point p0, Point p1, Point p2, Point p3, double t)
    {
        double u = 1.0 - t;
        double tt = t * t;
        double uu = u * u;
        double uuu = uu * u;
        double ttt = tt * t;
        return new Point(
            uuu * p0.X + 3.0 * uu * t * p1.X + 3.0 * u * tt * p2.X + ttt * p3.X,
            uuu * p0.Y + 3.0 * uu * t * p1.Y + 3.0 * u * tt * p2.Y + ttt * p3.Y);
    }

    private static double DistanceToSegmentSquared(Point point, Point start, Point end)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double lengthSquared = dx * dx + dy * dy;
        if (lengthSquared <= double.Epsilon)
        {
            return DistanceSquared(point, start);
        }

        double t = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared;
        t = Math.Clamp(t, 0.0, 1.0);
        Point projection = new(start.X + dx * t, start.Y + dy * t);
        return DistanceSquared(point, projection);
    }

    private static double DistanceSquared(Point first, Point second)
    {
        double dx = second.X - first.X;
        double dy = second.Y - first.Y;
        return dx * dx + dy * dy;
    }

    private void NodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NodeBaseViewModel.X) or nameof(NodeBaseViewModel.Y) or nameof(NodeBaseViewModel.Height))
        {
            QueuePathGeometryRefresh();
        }
    }

    private void PinPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PinViewModel.AnchorPoint))
        {
            QueuePathGeometryRefresh();
        }
    }

    private void QueuePathGeometryRefresh()
    {
        if (_disposed || _pathUpdateQueued)
            return;

        _pathUpdateQueued = true;
        IDisposable? request = _renderUpdateScheduler.Schedule(RefreshPathGeometry);
        if (_pathUpdateQueued)
            _pendingPathUpdate = request;
        else
            request?.Dispose();
        if (request is null)
            _pathUpdateQueued = false;
    }

    private void RefreshPathGeometry()
    {
        _pendingPathUpdate = null;
        _pathUpdateQueued = false;
        if (_disposed)
            return;

        _pathGeometry = BuildPathGeometry();
        OnPropertyChanged(nameof(PathGeometry));
    }

    private Geometry BuildPathGeometry()
    {
        if (Connections.Count == 0) return ConnectionSplinePlanner.BuildGeometry([]);
        var first = Connections[0];
        if (Connections.Count == 1)
            return ConnectionSplinePlanner.BuildPinConnectionGeometry(first.SourcePin, first.TargetPin);

        // Follow the actual connection chain. Each intermediate target is a
        // reroute, whose input and output coincide at the centre of the handle.
        var points = new List<Point>(Connections.Count + 3)
        {
            ConnectionSplinePlanner.GetAbsolutePinAnchor(first.SourcePin)
        };
        points.AddRange(Connections.Select(c => ConnectionSplinePlanner.GetAbsolutePinAnchor(c.TargetPin)));

        // Provide short, horizontal approaches when manual handles lie outside
        // the cards. These two visual guides must never become logical edges.
        bool lead = first.SourcePin.Owner is not RerouteNodeViewModel && points[1].X - points[0].X > 36;
        bool trail = Connections[^1].TargetPin.Owner is not RerouteNodeViewModel && points[^1].X - points[^2].X > 36;
        if (lead) points.Insert(1, new Point(points[0].X + 23, points[0].Y));
        if (trail) points.Insert(points.Count - 1, new Point(points[^1].X - 23, points[^1].Y));
        var path = ConnectionSplinePlanner.BuildGeometry(points, _segmentOwners ??= []);
        if (lead || trail)
        {
            int Edge(int i) => Math.Clamp(i - (lead ? 1 : 0), 0, Connections.Count - 1);
            for (int i = 0; i < _segmentOwners.Count; i++)
            {
                var span = _segmentOwners[i];
                _segmentOwners[i] = new(Edge(span.First), Edge(span.Last));
            }
        }
        return path;
    }
}
