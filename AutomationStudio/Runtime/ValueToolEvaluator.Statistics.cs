using AutomationStudioWpf.Graph;
using System.Drawing;

namespace AutomationStudioWpf.Runtime;

internal static partial class ValueToolEvaluator
{
    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd HH:mm:ssK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm"
    ];

    private static DateTimeOffset ComposeDate(Func<string, int> read)
    {
        try
        {
            return new DateTimeOffset(read("year"), read("month"), read("day"), read("hour"), read("minute"),
                read("second"), read("ms"), TimeSpan.FromMinutes(read("offset")));
        }
        catch (ArgumentException) { throw new FormatException("日期时间不存在或超出范围，请检查年月日和 UTC 时差。"); }
    }

    private static int Pixel(double n) => checked((int)Math.Round(n, MidpointRounding.AwayFromZero));

    private static object VectorOperation(NodeKind kind, Point a, Point b) => kind switch
    {
        NodeKind.PointAdd => new Point(checked(a.X + b.X), checked(a.Y + b.Y)),
        NodeKind.PointDot => (double)((Int128)a.X * b.X + (Int128)a.Y * b.Y),
        NodeKind.PointCross => (double)((Int128)a.X * b.Y - (Int128)a.Y * b.X),
        NodeKind.PointDistanceSquared => ((double)a.X - b.X) * ((double)a.X - b.X) + ((double)a.Y - b.Y) * ((double)a.Y - b.Y),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static object? Aggregate(NodeKind operation, ArrayValue data, Action<string, object> set)
    {
        bool integer = data.Kind == PinKind.IntegerArray;
        bool average = operation is NodeKind.IntegerArrayAverage or NodeKind.FloatArrayAverage;
        bool sum = operation is NodeKind.IntegerArraySum or NodeKind.FloatArraySum;
        if (!sum)
        {
            set("valid", data.Count != 0);
            if (data.Count == 0)
            {
                if (!average) set("index", -1);
                return null;
            }
        }
        if (!sum && !average)
        {
            bool maximum = operation is NodeKind.IntegerArrayMax or NodeKind.FloatArrayMax;
            int best = 0;
            for (int i = 1; i < data.Count; i++)
            {
                int comparison = ((IComparable)data[i]).CompareTo(data[best]);
                if (maximum ? comparison > 0 : comparison < 0) best = i;
            }
            set("index", best);
            return data[best];
        }

        if (integer)
        {
            long value = 0;
            for (int i = 0; i < data.Count; i++) value += (int)data[i];
            if (average) return (double)value / data.Count;
            return checked((int)value);
        }

        // Compensated sum. If the intermediate sum overflows, normalize by
        // the largest magnitude first (mean of two MaxValues is still finite).
        double Total(double scale)
        {
            double total = 0, compensation = 0;
            for (int i = 0; i < data.Count; i++)
            {
                double x = (double)data[i] / scale;
                double next = total + x;
                compensation += Math.Abs(total) >= Math.Abs(x) ? (total - next) + x : (x - next) + total;
                total = next;
            }
            return total + compensation;
        }
        double result = Total(1);
        if (double.IsFinite(result)) return average ? result / data.Count : result;
        double largest = 0;
        for (int i = 0; i < data.Count; i++) largest = Math.Max(largest, Math.Abs((double)data[i]));
        result = Total(largest) / (average ? data.Count : 1) * largest;
        if (!double.IsFinite(result)) throw new FormatException("数组求和结果超出浮点范围。");
        return result;
    }
}
