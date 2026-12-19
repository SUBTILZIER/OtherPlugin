using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.GraphCore;

/// <summary>Pin names and compatibility defaults for older graphs. In a saved
/// graph a zero timeout was explicitly unlimited; a zero poll interval had a
/// different fallback for image and window nodes.</summary>
internal static class WaitInputs
{
    internal const string Timeout = "timeout_ms";
    internal const string Interval = "interval_ms";
    internal const string Threshold = "threshold_percent";
    internal const string Region = "region";
    internal const string Elapsed = "elapsed_ms";

    public static bool IsWait(NodeKind kind) =>
        kind is NodeKind.WaitImage or NodeKind.WaitImageDisappear or NodeKind.WaitWindow;

    public static int TimeoutOrDefault(double value) => value switch
    {
        0 => 0,
        > 0 and <= int.MaxValue => Math.Max(1, (int)value),
        _ => 5000,
    };

    public static int MinimumInterval(NodeKind kind) => kind == NodeKind.WaitWindow ? 50 : 1;
    public static int IntervalOrDefault(NodeKind kind, double value) => value is > 0 and <= int.MaxValue
        ? Math.Max(MinimumInterval(kind), (int)value) : kind == NodeKind.WaitWindow ? 50 : 200;

    public static int ThresholdOrDefault(double value) => value is >= 1 and <= 100 ? (int)value : 80;
}
