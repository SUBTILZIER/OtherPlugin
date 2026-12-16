using System.Globalization;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Interaction;

/// <summary>Both views use the very same preview batch, never the live runtime.</summary>
internal sealed class NumberSamples
{
    internal readonly record struct Bar(double Fraction, string Hint);
    public IReadOnlyList<Bar> Sequence { get; }
    public IReadOnlyList<Bar> Frequency { get; }
    public string Summary { get; }
    public string Low { get; }
    public string High { get; }

    public NumberSamples(IReadOnlyList<object> values)
    {
        if (values.Count == 0) throw new ArgumentException("缺少预览样本。", nameof(values));
        var numbers = values.Select(v => Convert.ToDouble(v, CultureInfo.InvariantCulture)).ToArray();
        double min = numbers.Min(), max = numbers.Max(), unit = Math.Max(Math.Abs(min), Math.Abs(max));
        double mean = unit == 0 ? 0 : Math.Clamp(numbers.Average(v => v / unit), -1, 1) * unit;
        bool boolean = values[0] is bool;
        Low = boolean ? "False" : $"{min:G5}";
        High = boolean ? "True" : $"{max:G5}";
        Summary = boolean
            ? $"{values.Count} 次中 {numbers.Count(v => v > 0)} 次为真"
            : $"{values.Count} 次取值   {Low} ～ {High}   ·   平均 {mean:G5}";

        double Position(double n)
        {
            if (boolean) return n;
            if (min == max) return .5;
            if (double.IsFinite(max - min)) return Math.Clamp((n - min) / (max - min), 0, 1);
            return Math.Clamp((n / unit - min / unit) / (max / unit - min / unit), 0, 1);
        }

        Sequence = numbers.Select((n, i) =>
            new Bar(Position(n), $"第 {i + 1} 次   {RuntimeContext.FormatValue(values[i])}")).ToList();

        var distinct = numbers.GroupBy(value => value).OrderBy(g => g.Key).ToList();
        List<(string Label, int Count)> buckets = [];
        if (boolean)
        {
            buckets.Add(("False", numbers.Count(v => v == 0)));
            buckets.Add(("True", numbers.Count(v => v > 0)));
        }
        else if (distinct.Count <= 12)
            buckets.AddRange(distinct.Select(g => (g.Key.ToString("G"), g.Count())));
        else
        {
            const int bins = 10;
            int[] counts = new int[bins];
            foreach (var n in numbers) counts[Math.Min(bins - 1, (int)(Position(n) * bins))]++;
            double Edge(int index) => min * (1 - index / (double)bins) + max * (index / (double)bins);
            for (int i = 0; i < bins; i++)
                buckets.Add(($"[{Edge(i):G6}, {Edge(i + 1):G6}{(i + 1 == bins ? "]" : ")")}", counts[i]));
        }
        int peak = buckets.Max(b => b.Count);
        Frequency = buckets.Select(b =>
            new Bar(b.Count / (double)peak, $"{b.Label}   ·   {b.Count} 次  ({b.Count / (double)values.Count:P1})")).ToList();
    }
}
