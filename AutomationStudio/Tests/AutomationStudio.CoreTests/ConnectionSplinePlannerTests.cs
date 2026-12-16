using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Graph;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ConnectionSplinePlannerTests
{
    [TestMethod]
    public void DirectSplineKeepsControlsInsideEndpointBounds()
    {
        var geometry = ConnectionSplinePlanner.BuildGeometry([new Point(0, 0), new Point(120, 420)]);
        var segment = (BezierSegment)geometry.Figures[0].Segments.Single();

        Assert.IsTrue(segment.Point1.X is >= 0 and <= 120);
        Assert.IsTrue(segment.Point1.Y is >= 0 and <= 420);
        Assert.IsTrue(segment.Point2.X is >= 0 and <= 120);
        Assert.IsTrue(segment.Point2.Y is >= 0 and <= 420);
    }

    [TestMethod]
    public void TallDirectSplineLeavesHorizontalPinsBeforeTurning()
    {
        var geometry = ConnectionSplinePlanner.BuildGeometry([new Point(0, 0), new Point(180, 600)]);
        var segment = (BezierSegment)geometry.Figures[0].Segments.Single();

        Assert.AreEqual(0, segment.Point1.Y, 0.001);
        Assert.AreEqual(600, segment.Point2.Y, 0.001);
    }

    [TestMethod]
    public void RoutedSplineDoesNotReverseRouteToAvoidCrossing()
    {
        var geometry = ConnectionSplinePlanner.BuildGeometry(
        [
            new Point(0, 0),
            new Point(100, 100),
            new Point(0, 100),
            new Point(100, 0),
        ]);

        var samples = SampleGeometry(geometry);
        for (int first = 0; first < samples.Count - 1; first++)
        {
            for (int second = first + 2; second < samples.Count - 1; second++)
            {
                Assert.IsFalse(SegmentsCrossProperly(
                    samples[first], samples[first + 1], samples[second], samples[second + 1]));
            }
        }
    }

    [TestMethod]
    public void RoundedCornersRetainLogicalEdgeIdentityAcrossMovementAndSelection()
    {
        static RerouteNodeViewModel Route(string name, double x, double y) =>
            new(name, PinKind.Execution) { X = x - 10, Y = y - 10 };
        var p1 = Route("1", 80, 100);
        var p2 = Route("2", 350, 100);
        var p3 = Route("3", 350, 380);
        var p4 = Route("4", 620, 380);
        var p5 = Route("5", 620, 640);
        using var a = new ConnectionViewModel(p1.FindPin("out")!, p2.FindPin("in")!);
        using var b = new ConnectionViewModel(p2.FindPin("out")!, p3.FindPin("in")!);
        using var c = new ConnectionViewModel(p3.FindPin("out")!, p4.FindPin("in")!);
        using var d = new ConnectionViewModel(p4.FindPin("out")!, p5.FindPin("in")!);
        using var path = new ConnectionPathViewModel([a, b, c, d], ImmediateRenderUpdateScheduler.Instance);
        Assert.AreSame(a, path.FindNearestConnection(new(185, 101)));
        Assert.AreSame(b, path.FindNearestConnection(new(352, 195)));
        Assert.AreSame(c, path.FindNearestConnection(new(505, 380)));
        Assert.AreSame(d, path.FindNearestConnection(new(620, 410)));
        Assert.AreSame(a, path.FindNearestConnection(new(335, 102)));
        Assert.AreSame(b, path.FindNearestConnection(new(348, 115)));
        var before = path.PathGeometry;
        var handle = new Pen(Brushes.Black, 10);
        Assert.IsTrue(before.StrokeContains(handle, new Point(350, 100)));
        Assert.IsTrue(before.StrokeContains(handle, new Point(350, 380)));
        Assert.IsTrue(before.StrokeContains(handle, new Point(620, 380)));
        path.IsSelected = true;
        path.WasExecuted = true;
        Assert.AreSame(before, path.PathGeometry);
        p3.X += 50;
        Assert.AreNotSame(before, path.PathGeometry);
        Assert.AreSame(b, path.FindNearestConnection(new(375, 240)));
        Assert.AreSame(c, path.FindNearestConnection(new(502, 381)));
    }

    [TestMethod]
    [DataRow(100d, 40d, 315d, 350d)]
    [DataRow(600d, 100d, 100d, 100d)]
    [DataRow(300d, 30d, 300d, 260d)]
    [DataRow(300d, 340d, 300d, 60d)]
    public void SteepAndBackwardsLinksReachPinsFromOutsideTheCard(double x, double y, double endX, double endY)
    {
        var start = new StartNodeViewModel("s") { X = x, Y = y };
        var delay = new DelayNodeViewModel("d") { X = endX, Y = endY };
        var a = start.FindPin("exec_out")!;
        var b = delay.FindPin("exec_in")!;
        var wire = (PathGeometry)ConnectionSplinePlanner.BuildPinConnectionGeometry(a, b);
        var points = SampleGeometry(wire);
        Assert.AreEqual(ConnectionSplinePlanner.GetAbsolutePinAnchor(a), points[0]);
        Assert.AreEqual(ConnectionSplinePlanner.GetAbsolutePinAnchor(b), points[^1]);
        Assert.IsTrue(points[1].X > x + start.Width);
        Assert.IsTrue(points[^2].X < endX);
        Assert.IsTrue(points.Skip(1).SkipLast(1).All(p =>
            !new Rect(x, y, start.Width, start.Height).Contains(p) &&
            !new Rect(endX, endY, delay.Width, delay.Height).Contains(p)));
        Assert.IsTrue(wire.IsFrozen);
    }

    [TestMethod]
    public void SpanMappingCoversEverySegmentEvenWithRepeatedAndCrossingPoints()
    {
        var random = new Random(701);
        for (int round = 0; round < 300; round++)
        {
            var points = Enumerable.Range(0, 13)
                .Select(_ => new Point(100 * random.Next(7), 100 * random.Next(7))).ToArray();
            var spans = new List<ConnectionSplinePlanner.EdgeSpan>();
            var path = ConnectionSplinePlanner.BuildGeometry(points, spans);
            Assert.AreEqual(path.Figures[0].Segments.Count, spans.Count);
            Assert.IsTrue(spans.All(x => x.First >= 0 && x.First <= x.Last && x.Last < points.Length - 1));
        }
    }

    private static List<Point> SampleGeometry(PathGeometry geometry)
    {
        List<Point> samples = [];
        foreach (var figure in geometry.Figures)
        {
            Point start = figure.StartPoint;
            if (samples.Count == 0)
                samples.Add(start);

            foreach (var segment in figure.Segments)
            {
                if (segment is LineSegment line)
                {
                    samples.Add(line.Point);
                    start = line.Point;
                    continue;
                }

                if (segment is not BezierSegment bezier)
                    continue;

                for (int index = 1; index <= 20; index++)
                {
                    double t = index / 20.0;
                    samples.Add(Cubic(start, bezier.Point1, bezier.Point2, bezier.Point3, t));
                }

                start = bezier.Point3;
            }
        }

        return samples;
    }

    private static Point Cubic(Point p0, Point p1, Point p2, Point p3, double t)
    {
        double u = 1 - t;
        return new Point(
            u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X,
            u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y);
    }

    private static bool SegmentsCrossProperly(Point a, Point b, Point c, Point d)
    {
        double abC = Cross(a, b, c);
        double abD = Cross(a, b, d);
        double cdA = Cross(c, d, a);
        double cdB = Cross(c, d, b);
        return OppositeSigns(abC, abD) && OppositeSigns(cdA, cdB);
    }

    private static double Cross(Point a, Point b, Point c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static bool OppositeSigns(double first, double second) =>
        first > 0.001 && second < -0.001 || first < -0.001 && second > 0.001;
}
