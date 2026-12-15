namespace AutomationStudioWpf.Runtime;

/// <summary>Text-only, bounded diagnostics. Reads existing values without
/// evaluating any graph node and without retaining contexts or images.</summary>
internal sealed record DebugValues(IReadOnlyDictionary<string, string> Inputs,
    IReadOnlyDictionary<string, string> Outputs, IReadOnlyList<string> Variables)
{
    public static DebugValues Capture(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, bool before)
    {
        var inputs = new Dictionary<string, string>();
        foreach (var wire in plan.Index.GetNonExecutionInputs(node.Id).Take(16))
        {
            var input = wire;
            for (int i = 0; i < 64 && plan.Index.GetNode(input.SourceNodeId)?.NodeKind == Graph.NodeKind.Reroute; i++)
            {
                if (plan.Index.GetInputConnection(input.SourceNodeId, "in") is not { } prior) break;
                input = prior;
            }
            inputs[wire.TargetPinName] = context.TryGetRaw(input.SourceNodeId, input.SourcePinName, out var value)
                ? Preview(value) : before ? "待求值" : "未输出";
        }
        var outputs = before ? new Dictionary<string, string>() :
            context.GetNodeOutputs(node.Id).Where(p => !p.Key.StartsWith("__", StringComparison.Ordinal)).Take(16)
                .ToDictionary(p => p.Key, p => Preview(p.Value), StringComparer.Ordinal);
        return new(inputs, outputs, context.Variables.Preview());
    }

    internal static string Preview(object value)
    {
        string text = RuntimeContext.FormatValue(value);
        if (text.Length > 128) text = text[..128] + "…";
        return text.ReplaceLineEndings(" ");
    }

    public string Describe()
    {
        var lines = new List<string>();
        if (Inputs.Count > 0) lines.Add("输入   " + string.Join("  ·  ", Inputs.Select(p => $"{p.Key}: {p.Value}")));
        if (Outputs.Count > 0) lines.Add("输出   " + string.Join("  ·  ", Outputs.Select(p => $"{p.Key}: {p.Value}")));
        if (Variables.Count > 0) lines.Add("变量   " + string.Join("  ·  ", Variables));
        return string.Join(Environment.NewLine, lines);
    }
}
