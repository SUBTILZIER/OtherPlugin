using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

/// <summary>Frozen text-only rows. Exporting never reads the graph or evaluates a pin.</summary>
internal sealed record TraceEntry(long RunId, long Step, string Location, string GraphId,
    string NodeId, string Number, string Node, string State, string Status, string Message,
    string? NextPin, double OffsetMs, double DurationMs, string Values,
    int? Iteration = null, string? LoopExit = null)
{
    internal static TraceEntry From(ExecutionStep step, string location, string label) =>
        new(step.RunId, step.RunStep, location, step.GraphId, step.NodeId, step.Number,
            step.Title, step.State.ToString(), label, step.Message, step.NextPin,
            step.Offset.TotalMilliseconds, step.Duration.TotalMilliseconds, step.Values?.Describe() ?? "",
            step.Iteration, step.LoopExit?.ToString());
}

internal static class TraceExport
{
    // Escape user-controlled formulas (including ones hidden after spaces or tabs)
    // without changing the original plain-text values in JSON or in the journal.
    private static string Field(string? value)
    {
        var text = value ?? "";
        var trimmed = text.AsSpan().TrimStart();
        if (!trimmed.IsEmpty && "=+-@＝＋－＠".Contains(trimmed[0])) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    internal static string Csv(TraceEntry row) =>
        string.Join(",", row.RunId, row.Step, Field(row.Location), Field(row.GraphId), Field(row.NodeId),
            Field(row.Number), Field(row.Node), Field(row.State), Field(row.Status), Field(row.Message),
            Field(row.NextPin), row.OffsetMs.ToString(CultureInfo.InvariantCulture),
            row.DurationMs.ToString(CultureInfo.InvariantCulture), Field(row.Values),
            row.Iteration?.ToString(CultureInfo.InvariantCulture), Field(row.LoopExit));

    internal static void Write(string path, bool csv, IReadOnlyList<TraceEntry> steps)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (csv)
                {
                    using var writer = new StreamWriter(file, new UTF8Encoding(true));
                    writer.WriteLine("批次,步骤,位置,图表ID,节点ID,编号,节点,状态码,状态,消息,出口,起点毫秒,耗时毫秒,取值,循环轮次,循环结束原因");
                    foreach (var step in steps) writer.WriteLine(Csv(step));
                }
                else JsonSerializer.Serialize(file, steps, new JsonSerializerOptions
                {
                    WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                });
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
