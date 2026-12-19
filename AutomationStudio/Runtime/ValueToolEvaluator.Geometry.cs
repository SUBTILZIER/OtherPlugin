using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

internal static partial class ValueToolEvaluator
{
    private sealed partial class Evaluation
    {
        private object? Geometry()
        {
            switch (node.NodeKind)
            {
                case NodeKind.PointAdd:
                case NodeKind.PointDot:
                case NodeKind.PointCross:
                case NodeKind.PointDistanceSquared:
                    return VectorOperation(node.NodeKind, Need<Point>("a"), Need<Point>("b"));
                case NodeKind.PointScale:
                    {
                        Point p = Need<Point>("point");
                        double scale = Real("scale");
                        return new Point(Pixel(p.X * scale), Pixel(p.Y * scale));
                    }
                case NodeKind.PointRotate:
                    {
                        Point p = Need<Point>("point"), center = Need<Point>("pivot");
                        double x = (double)p.X - center.X, y = (double)p.Y - center.Y;
                        var (sin, cos) = Math.SinCos(Real("angle") % 360 * (Math.PI / 180));
                        return new Point(Pixel(center.X + cos * x - sin * y), Pixel(center.Y + sin * x + cos * y));
                    }
                case NodeKind.RectIntersects:
                    {
                        Rectangle a = Need<Rectangle>("a"), b = Need<Rectangle>("b");
                        return a.X < (long)b.X + b.Width && b.X < (long)a.X + a.Width &&
                               a.Y < (long)b.Y + b.Height && b.Y < (long)a.Y + a.Height;
                    }
                case NodeKind.PointEqual: return Need<Point>("a") == Need<Point>("b");
                case NodeKind.PointNearlyEqual:
                case NodeKind.PointSubtract:
                case NodeKind.PointLerp:
                case NodeKind.PointAngle:
                    {
                        Point a = Need<Point>("a"), b = Need<Point>("b");
                        double dx = (double)b.X - a.X, dy = (double)b.Y - a.Y;
                        if (node.NodeKind == NodeKind.PointAngle) return Math.Atan2(dy, dx) * (180 / Math.PI);
                        if (node.NodeKind == NodeKind.PointSubtract) return new Point(checked(a.X - b.X), checked(a.Y - b.Y));
                        if (node.NodeKind == NodeKind.PointNearlyEqual) return double.Hypot(dx, dy) <= Real("tolerance");
                        double t = Real("alpha");
                        return new Point(Interpolate(a.X, b.X, t), Interpolate(a.Y, b.Y, t));
                    }
                case NodeKind.MakeRect: return new Rectangle(Int("x"), Int("y"), Int("width"), Int("height"));
                case NodeKind.BreakRect:
                case NodeKind.RectCenter:
                    {
                        var r = Need<Rectangle>("rect");
                        if (node.NodeKind == NodeKind.RectCenter)
                            return new Point(checked(r.X + r.Width / 2), checked(r.Y + r.Height / 2));
                        Set("x", r.X); Set("y", r.Y); Set("width", r.Width); Set("height", r.Height);
                        return null;
                    }
                case NodeKind.ColorEqual:
                case NodeKind.ColorNearlyEqual:
                case NodeKind.ColorDistance:
                case NodeKind.ColorLerp:
                    {
                        Color a = Need<Color>("a"), b = Need<Color>("b");
                        int r = a.R - b.R, g = a.G - b.G, blue = a.B - b.B;
                        if (node.NodeKind == NodeKind.ColorDistance) return Math.Sqrt(r * r + g * g + blue * blue);
                        if (node.NodeKind == NodeKind.ColorLerp)
                        {
                            double t = Real("alpha");
                            return Color.FromArgb(Interpolate(a.R, b.R, t), Interpolate(a.G, b.G, t), Interpolate(a.B, b.B, t));
                        }
                        int delta = node.NodeKind == NodeKind.ColorEqual ? 0 : Int("tolerance");
                        return Math.Abs(r) <= delta && Math.Abs(g) <= delta && Math.Abs(blue) <= delta;
                    }
                case NodeKind.BreakPoint:
                    {
                        Point point = Need<Point>("point");
                        Set("x", point.X); Set("y", point.Y);
                        return null;
                    }
                case NodeKind.OffsetPoint:
                    {
                        Point point = Need<Point>("point");
                        return new Point(checked(point.X + Int("dx")), checked(point.Y + Int("dy")));
                    }
                case NodeKind.PointDistance:
                    {
                        Point a = Need<Point>("a"), b = Need<Point>("b");
                        return double.Hypot((double)a.X - b.X, (double)a.Y - b.Y);
                    }
                case NodeKind.PointInRect:
                    {
                        Point p = Need<Point>("point");
                        Rectangle r = Need<Rectangle>("rect");
                        return p.X >= r.X && p.Y >= r.Y && p.X < (long)r.X + r.Width && p.Y < (long)r.Y + r.Height;
                    }
                case NodeKind.MakeColor: return Color.FromArgb(Int("r"), Int("g"), Int("b"));
                case NodeKind.BreakColor:
                    {
                        Color color = Need<Color>("color");
                        Set("r", (int)color.R); Set("g", (int)color.G); Set("b", (int)color.B);
                        return null;
                    }
                default: throw new FormatException("未注册的数据运算。");
            }
        }

        private object? Time()
        {
            switch (node.NodeKind)
            {
                case NodeKind.DurationText:
                    {
                        double duration = Read("duration") switch
                        {
                            int i => i,
                            long l => l,
                            double d when double.IsFinite(d) => d,
                            float f when float.IsFinite(f) => f,
                            _ => throw new FormatException("时长需要有效数值。")
                        };
                        double milliseconds = Need<bool>("milliseconds") ? duration : DecimalRounding.Milliseconds(duration);
                        if (!double.IsFinite(milliseconds) || Math.Abs(milliseconds) > 9_007_199_254_740_991d)
                            throw new FormatException("时长过大，超出毫秒精度范围。");
                        long total = (long)Math.Round(Math.Abs(milliseconds), MidpointRounding.AwayFromZero);
                        string sign = milliseconds < 0 && total != 0 ? "-" : "";
                        return FormattableString.Invariant($"{sign}{total / 60000:D2}:{total / 1000 % 60:D2}.{total % 1000:D3}");
                    }
                case NodeKind.Now: return DateTimeOffset.Now;
                case NodeKind.UtcNow: return DateTimeOffset.UtcNow;
                case NodeKind.TextToDate:
                    {
                        bool ok = DateTimeOffset.TryParseExact(Text().Trim(), DateFormats, Culture, DateTimeStyles.AssumeUniversal, out var date);
                        Set("valid", ok);
                        return ok ? date : null;
                    }
                case NodeKind.MakeDate: return ComposeDate(Int);
                case NodeKind.BreakDate:
                    {
                        var t = Need<DateTimeOffset>("time");
                        Set("year", t.Year); Set("month", t.Month); Set("day", t.Day);
                        Set("hour", t.Hour); Set("minute", t.Minute); Set("second", t.Second); Set("ms", t.Millisecond);
                        Set("offset", (int)t.Offset.TotalMinutes); Set("weekday", t.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)t.DayOfWeek);
                        return null;
                    }
                case NodeKind.DateAddSeconds:
                    {
                        var start = Need<DateTimeOffset>("time");
                        long ticks = DecimalRounding.DateTicks(Real("seconds"));
                        try { return start.AddTicks(ticks); }
                        catch (ArgumentException) { throw new FormatException("日期加减后的时间超出范围。"); }
                    }
                case NodeKind.DateDiffSeconds: return (Need<DateTimeOffset>("end") - Need<DateTimeOffset>("start")).TotalSeconds;
                default: throw new FormatException("未注册的数据运算。");
            }
        }
    }
}
