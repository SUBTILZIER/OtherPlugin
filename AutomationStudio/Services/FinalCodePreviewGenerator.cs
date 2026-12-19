using System.Text;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal sealed partial class FinalCodePreviewGenerator
{
    private const int MaxDepth = 64;
    private const int MaxLines = 4000;
    private const int MaxExpressionSteps = 20000;
    private const int MaxCharacters = 512 * 1024;

    public FinalCodePreviewResult Generate(
        GraphExecutionPlan plan,
        string assetName,
        GraphAssetKind graphKind,
        IReadOnlyDictionary<string, GraphExecutionPlan>? functionPlans = null,
        IReadOnlyDictionary<string, string>? functionNames = null,
        IReadOnlyDictionary<string, RuntimeCustomEventTarget>? customEvents = null)
    {
        var builder = new StringBuilder();
        var state = new GenerationState(
            functionPlans ?? new Dictionary<string, GraphExecutionPlan>(StringComparer.Ordinal),
            functionNames ?? new Dictionary<string, string>(StringComparer.Ordinal),
            customEvents ?? new Dictionary<string, RuntimeCustomEventTarget>(StringComparer.Ordinal));

        try
        {
            AppendLine(builder, $"# asset: {assetName}");
            AppendLine(builder, $"# graph kind: {graphKind}");
            if (plan.Nodes.Any(n => GraphCore.NumericCatalog.Find(n.NodeKind) is not null))
                AppendLine(builder, "# 同一步共用的输入只求值一次（v := 值）；不同步骤或下一轮会重新求值。");
            AppendLine(builder, string.Empty);

            foreach (var declaration in plan.Variables)
            {
                string literal = ArrayKinds.IsArray(declaration.Type) || declaration.Type is PinKind.Integer or PinKind.Float or PinKind.Boolean
                    ? declaration.Literal : Quote(declaration.Literal);
                EmitLine(builder, state, 0, $"var {declaration.Scope}.{declaration.Name}: {declaration.Type} = {literal};");
            }
            var entries = plan.Nodes.Where(node => node.NodeKind is NodeKind.Start or NodeKind.FunctionEntry or NodeKind.CustomEvent).ToList();
            if (entries.Count == 0)
            {
                AppendLine(builder, "# no entry node");
                return new FinalCodePreviewResult(builder.ToString().TrimEnd(), null);
            }

            foreach (var entry in entries)
            {
                if (state.LineCount >= MaxLines)
                    break;

                if (entry.NodeKind == NodeKind.FunctionEntry)
                {
                    EmitChain(plan, "current", entry, "exec_out", builder, state, 0, new HashSet<string>(StringComparer.Ordinal));
                }
                else
                {
                    EmitLine(builder, state, 0, DescribeEntry(entry));
                    EmitNextChain(plan, "current", entry, "exec_out", builder, state, 0, new HashSet<string>(StringComparer.Ordinal));
                }

                EmitLine(builder, state, 0, string.Empty);
            }

            if (state.LineCount >= MaxLines || state.ExpressionSteps > MaxExpressionSteps || builder.Length >= MaxCharacters)
                AppendLine(builder, "# 预览已截断，运行不受影响。");
            return new FinalCodePreviewResult(builder.ToString().TrimEnd(), null);
        }
        catch (Exception ex)
        {
            return new FinalCodePreviewResult(builder.Length == 0 ? "# final code preview failed" : builder.ToString().TrimEnd(), ex.Message);
        }
    }

    private static string DescribeEntry(GraphRuntimeNode node) => node.NodeKind switch
    {
        NodeKind.Start => $"start {FormatNode(node)}",
        NodeKind.FunctionEntry => $"function {FormatNode(node)}",
        NodeKind.CustomEvent => $"event {FormatNode(node)}",
        _ => FormatNode(node),
    };

    private string DescribeNode(GraphRuntimeNode node, GraphExecutionPlan plan, GenerationState state)
    {
        return node.NodeKind switch
        {
            NodeKind.PrintLog => $"print({ResolveStringInputExpression(plan, node, "message", node.PrintLogMessage ?? string.Empty, state)})",
            NodeKind.Delay => $"delay_ms({ResolveValueExpression(plan, node, "delay_ms", node.DelayMs.ToString(), state)})",
            NodeKind.MouseClick => FormatRepeat(node, $"mouse_{FormatMode(node.OperationMode)}({FormatMouseButton(node.MouseButton)}, position: {ResolveVectorInputExpression(plan, node, "position", node.PositionX, node.PositionY, state)})"),
            NodeKind.MouseMove => $"mouse_move({ResolveVectorInputExpression(plan, node, "position", node.PositionX, node.PositionY, state)})",
            NodeKind.GetMousePosition => "get_mouse_position() -> position, result",
            NodeKind.Keyboard => FormatRepeat(node, $"keyboard_{FormatMode(node.OperationMode)}({Quote(node.Key ?? string.Empty)})"),
            NodeKind.ScrollWheel => $"scroll({node.ScrollAction})",
            NodeKind.StartProgram => $"start_program({Quote(node.ProgramPath ?? string.Empty)})",
            NodeKind.KeyChord => FormatRepeat(node, $"key_chord_{FormatMode(node.OperationMode)}({Quote(node.Text ?? string.Empty)})"),
            NodeKind.SelectWindow => $"select_window({ResolveStringInputExpression(plan, node, "process_name", node.ProcessName ?? string.Empty, state)})",
            NodeKind.WaitWindow => $"wait_window({ResolveStringInputExpression(plan, node, "process_name", node.Text ?? string.Empty, state)}, {WaitOptions(plan, node, state)})",
            NodeKind.CloseWindow => $"close_window({ResolveStringInputExpression(plan, node, "process_name", node.Text ?? string.Empty, state)})",
            NodeKind.WindowExists => $"window_exists({ResolveStringInputExpression(plan, node, "process_name", node.Text ?? string.Empty, state)})",
            NodeKind.GetForegroundWindow => "get_foreground_window()",
            NodeKind.FindImage or NodeKind.WaitImage or NodeKind.WaitImageDisappear => DescribeImageNode(plan, node, state),
            NodeKind.ShowMessage => $"show_message({ResolveStringInputExpression(plan, node, "text", node.Text ?? string.Empty, state)})",
            NodeKind.SaveScreenshot => $"save_screenshot({ResolveStringInputExpression(plan, node, "path", node.Text ?? string.Empty, state)})",
            NodeKind.Increment or NodeKind.Decrement when node.Variable is { } counter =>
                $"{(node.NodeKind == NodeKind.Increment ? "++" : "--")}{counter.Scope}.{counter.Name}",
            NodeKind.SetVariable when node.Variable is { } variable =>
                $"{variable.Scope}.{variable.Name} = {ResolveValueExpression(plan, node, "input",
                    ArrayKinds.IsArray(variable.Type) || variable.Type is PinKind.Integer or PinKind.Float or PinKind.Boolean ? variable.Literal : Quote(variable.Literal), state)}",
            NodeKind.GetVariable or NodeKind.Compare or NodeKind.BooleanAnd or NodeKind.BooleanOr or NodeKind.BooleanNot or NodeKind.StringConcat => ResolvePureNodeExpression(plan, node, state, 0, new HashSet<string>(StringComparer.Ordinal)),
            _ => FormatNode(node),
        };
    }

    private string WaitOptions(GraphExecutionPlan plan, GraphRuntimeNode node, GenerationState state)
    {
        string timeout = ResolveValueExpression(plan, node, GraphCore.WaitInputs.Timeout,
            GraphCore.WaitInputs.TimeoutOrDefault(node.Number).ToString(), state);
        string interval = ResolveValueExpression(plan, node, GraphCore.WaitInputs.Interval,
            GraphCore.WaitInputs.IntervalOrDefault(node.NodeKind, node.Number2).ToString(), state);
        return $"timeout_ms: {timeout}, interval_ms: {interval}";
    }

    private string DescribeImageNode(GraphExecutionPlan plan, GraphRuntimeNode node, GenerationState state)
    {
        bool wait = node.NodeKind != NodeKind.FindImage;
        string operation = node.NodeKind switch
        {
            NodeKind.WaitImage => "wait_image",
            NodeKind.WaitImageDisappear => "wait_image_disappear",
            _ => "find_image",
        };
        string target = ResolveStringInputExpression(plan, node, "image_path", (wait ? node.Text : node.ImagePath) ?? "", state);
        bool manual = wait ? string.Equals(node.Text2, nameof(ImageSearchSourceMode.ManualImage), StringComparison.OrdinalIgnoreCase)
            : node.ImageSearchSourceMode == ImageSearchSourceMode.ManualImage;
        string source = manual ? ResolveStringInputExpression(plan, node, "source_image_path",
            (wait ? node.Text3 : node.SourceImagePath) ?? "", state) : "screen";
        int fallback = GraphCore.WaitInputs.ThresholdOrDefault(wait ? node.Number3 : node.SimilarityThresholdPercent);
        string timing = wait ? ", " + WaitOptions(plan, node, state) : "";
        string threshold = ResolveValueExpression(plan, node, GraphCore.WaitInputs.Threshold, fallback.ToString(), state);
        string region = plan.Index.HasInputConnection(node.Id, GraphCore.WaitInputs.Region)
            ? ", region: " + ResolveValueExpression(plan, node, GraphCore.WaitInputs.Region, "none", state)
            : node.UseFindImageRegion ? FormattableString.Invariant($", region: ({node.FindImageRegionX}, {node.FindImageRegionY}, {node.FindImageRegionWidth}, {node.FindImageRegionHeight})") : "";
        return $"{operation}(target: {target}, source: {source}{timing}, threshold_percent: {threshold}{region})";
    }

    private static string NormalizeCompareOp(string? op) => GraphCore.ValueComparison.Resolve(op).Symbol;

    private static string FormatNode(GraphRuntimeNode node) =>
        string.IsNullOrWhiteSpace(node.NodeNumber) ? node.Title : $"{node.Title} {node.NodeNumber}";

    private static string FormatRepeat(GraphRuntimeNode node, string expression)
    {
        int interval = Math.Max(1, node.TriggerIntervalMs);
        return node.TriggerCount switch
        {
            1 when interval == 1000 => expression,
            0 => $"repeat_forever(interval: {interval}ms) {{ {expression}; }}",
            _ => $"repeat({Math.Max(1, node.TriggerCount)}, interval: {interval}ms) {{ {expression}; }}",
        };
    }

    private static string FormatMode(PressReleaseMode mode) => mode switch
    {
        PressReleaseMode.Press => "press",
        PressReleaseMode.Release => "release",
        PressReleaseMode.Click => "click",
        _ => "click",
    };

    private static string FormatMouseButton(MouseButton button) => button switch
    {
        MouseButton.Left => "left",
        MouseButton.Right => "right",
        MouseButton.Middle => "middle",
        MouseButton.XButton1 => "xbutton1",
        MouseButton.XButton2 => "xbutton2",
        _ => "left",
    };

    private static string OutputReference(GraphRuntimeNode node) =>
        string.IsNullOrWhiteSpace(node.NodeNumber) ? node.Id : node.NodeNumber;

    private static string ParameterLabel(GraphRuntimeParameter parameter) =>
        string.IsNullOrWhiteSpace(parameter.Name) ? parameter.Id : parameter.Name;

    private static string GetOutputLabel(GraphRuntimeNode node, string pinName)
    {
        var parameters = node.NodeKind == NodeKind.FunctionCall ? node.OutputParameters : node.Parameters;
        return parameters.FirstOrDefault(p => p.Id == pinName) is { } parameter ? ParameterLabel(parameter) : pinName;
    }

    private static string Quote(string value) => $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n")}\"";

    private static string FormatPoint(double x, double y) => GraphCore.PixelCoordinates.TryCreate(x, y, out var point)
        ? RuntimeContext.FormatValue(point) : throw new InvalidOperationException(GraphCore.PixelCoordinates.Error);

    private static string FormatVectorDefault(string value) => GraphCore.PixelCoordinates.TryParse(value, out var point)
        ? RuntimeContext.FormatValue(point) : throw new InvalidOperationException(GraphCore.PixelCoordinates.Error);

    private static void AppendLine(StringBuilder builder, string line) => builder.AppendLine(line);

    private static void EmitLine(StringBuilder builder, GenerationState state, int depth, string line)
    {
        if (state.LineCount >= MaxLines) return;
        if (builder.Length + line.Length > MaxCharacters)
        {
            state.LineCount = MaxLines;
            return;
        }

        if (string.IsNullOrEmpty(line))
        {
            builder.AppendLine();
            state.LastLineWasBlank = true;
        }
        else
        {
            builder.Append(' ', Math.Max(0, depth) * 4);
            builder.AppendLine(line);
            state.LastLineWasBlank = false;
        }

        state.LineCount++;
    }

    private static void EmitBlankLine(StringBuilder builder, GenerationState state)
    {
        if (state.LastLineWasBlank)
            return;

        EmitLine(builder, state, 0, string.Empty);
    }

    private sealed class GenerationState(
        IReadOnlyDictionary<string, GraphExecutionPlan> functionPlans,
        IReadOnlyDictionary<string, string> functionNames,
        IReadOnlyDictionary<string, RuntimeCustomEventTarget> customEvents)
    {
        private readonly Dictionary<GraphExecutionPlan, Dictionary<string, int>> _users = new(ReferenceEqualityComparer.Instance);
        public Dictionary<string, string> Locals { get; } = new(StringComparer.Ordinal);
        public int ExpressionSteps;
        public int Users(GraphExecutionPlan plan, string sourceId)
        {
            if (!_users.TryGetValue(plan, out var counts))
                _users[plan] = counts = plan.Connections.Where(c => c.SourcePinKind != PinKind.Execution)
                    .GroupBy(c => c.SourceNodeId).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            return counts.GetValueOrDefault(sourceId);
        }

        public IReadOnlyDictionary<string, GraphExecutionPlan> FunctionPlans { get; } = functionPlans;
        public IReadOnlyDictionary<string, string> FunctionNames { get; } = functionNames;
        public IReadOnlyDictionary<string, RuntimeCustomEventTarget> CustomEvents { get; } = customEvents;
        public HashSet<string> CallStack { get; } = new(StringComparer.Ordinal);
        public int LineCount { get; set; }
        public bool LastLineWasBlank { get; set; }
    }
}

internal sealed record FinalCodePreviewResult(string Text, string? ErrorMessage);
