using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal sealed partial class FinalCodePreviewGenerator
{
    private string ResolveValueExpression(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, string fallback, GenerationState state, HashSet<string>? pureStack = null)
    {
        GraphRuntimeConnection? connection = plan.Index.GetInputConnection(node.Id, pinName);
        if (connection is null)
            return fallback;
        pureStack ??= new HashSet<string>(StringComparer.Ordinal);
        return ResolveSourceExpression(plan, connection.SourceNodeId, connection.SourcePinName, connection.SourcePinKind, state, 0, pureStack);
    }

    private string ResolveStringInputExpression(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, string fallback, GenerationState state, HashSet<string>? pureStack = null)
    {
        GraphRuntimeConnection? connection = plan.Index.GetInputConnection(node.Id, pinName);
        if (connection is null)
            return Quote(fallback);
        pureStack ??= new HashSet<string>(StringComparer.Ordinal);
        return ResolveSourceExpression(plan, connection.SourceNodeId, connection.SourcePinName, connection.SourcePinKind, state, 0, pureStack);
    }

    private string ResolveVectorInputExpression(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, double fallbackX, double fallbackY, GenerationState state, HashSet<string>? pureStack = null)
    {
        GraphRuntimeConnection? connection = plan.Index.GetInputConnection(node.Id, pinName, PinKind.Vector2D);
        if (connection is null)
            return FormatPoint(fallbackX, fallbackY);
        pureStack ??= new HashSet<string>(StringComparer.Ordinal);
        return ResolveSourceExpression(plan, connection.SourceNodeId, connection.SourcePinName, connection.SourcePinKind, state, 0, pureStack);
    }

    private string ResolveSourceExpression(GraphExecutionPlan plan, string sourceNodeId, string sourcePinName, PinKind sourcePinKind, GenerationState state, int depth, HashSet<string> pureStack)
    {
        if (depth > MaxDepth || ++state.ExpressionSteps > MaxExpressionSteps)
            return "# expression limit";
        GraphRuntimeNode? sourceNode = plan.Index.GetNode(sourceNodeId);
        if (sourceNode is null)
            return $"{sourceNodeId}.{sourcePinName}";
        if (pureStack.Count >= MaxDepth) return "# depth limit";
        if (sourceNode.NodeKind == NodeKind.Reroute && sourcePinKind != PinKind.Execution)
        {
            if (!pureStack.Add(sourceNode.Id)) return "# reroute cycle";
            try { return ResolveValueExpression(plan, sourceNode, "in", "missing", state, pureStack); }
            finally { pureStack.Remove(sourceNode.Id); }
        }
        if (sourceNode.NodeKind is NodeKind.FunctionEntry or NodeKind.CustomEvent)
            return $"arg.{GetOutputLabel(sourceNode, sourcePinName)}";
        if (NodeTraits.IsPure(sourceNode.NodeKind))
        {
            string member = GraphCore.ValueToolCatalog.Find(sourceNode.NodeKind)?.Outputs.Length > 1
                ? "." + sourcePinName : "";
            if (state.Locals.TryGetValue(sourceNode.Id, out var local)) return local + member;
            if (!pureStack.Add(sourceNode.Id)) return "# pure cycle";
            try
            {
                string expression = ResolvePureNodeExpression(plan, sourceNode, state, depth + 1, pureStack);
                // Shared subexpressions are evaluated once per action. Inlining
                // both legs of a diamond duplicates random reads and grows 2^N.
                if (state.Users(plan, sourceNode.Id) < 2) return expression + member;
                if (NodeTraits.IsRandomSource(sourceNode.NodeKind))
                    expression = $"sample_once_per_pass({Quote(sourceNode.Id)}, () => {expression})";
                string name = $"v{state.Locals.Count + 1}";
                state.Locals.Add(sourceNode.Id, name);
                return $"({name} := {expression})" + member;
            }
            finally { pureStack.Remove(sourceNode.Id); }
        }
        // A wire from an executable node carries the already produced result.
        // Expanding that node here would depict a second call/mouse move/read.
        return $"{OutputReference(sourceNode)}.{GetOutputLabel(sourceNode, sourcePinName)}";
    }

    private string ResolvePureNodeExpression(GraphExecutionPlan plan, GraphRuntimeNode node, GenerationState state, int depth, HashSet<string> pureStack)
    {
        if (depth > MaxDepth)
            return "# depth limit";
        if (GraphCore.BlueprintOperator.Find(node.NodeKind) is { } op)
        {
            string Operand(string key)
            {
                var raw = node.ValueInputs?.GetValueOrDefault(key);
                string literal = op.Type switch
                {
                    PinKind.Boolean => raw?.ToLowerInvariant() ?? "false",
                    PinKind.String => Quote(raw ?? ""),
                    _ => NumberText.Literal(node.NumericInputs?.GetValueOrDefault(key) ?? 0, op.Type)
                };
                return ResolveValueExpression(plan, node, key, literal, state, pureStack);
            }
            var left = Operand("a");
            var right = Operand("b");
            return op.IgnoreCase ? $"{op.Key}({left}, {right})" : $"({left} {op.Symbol} {right})";
        }
        return node.NodeKind switch
        {
            NodeKind.Compare => $"{ResolveStringInputExpression(plan, node, "left", node.Text ?? string.Empty, state, pureStack)} {NormalizeCompareOp(node.Text3)} {ResolveStringInputExpression(plan, node, "right", node.Text2 ?? string.Empty, state, pureStack)}",
            NodeKind.BooleanAnd => string.Join(" AND ", GetVariadicPinNames(node).Select(pin => ResolveValueExpression(plan, node, pin, GetVariadicBoolFallback(node, pin), state, pureStack))),
            NodeKind.BooleanOr => string.Join(" OR ", GetVariadicPinNames(node).Select(pin => ResolveValueExpression(plan, node, pin, GetVariadicBoolFallback(node, pin), state, pureStack))),
            NodeKind.BooleanNot => $"NOT {ResolveValueExpression(plan, node, "value", node.Flag ? "true" : "false", state, pureStack)}",
            _ when GraphCore.ValueToolCatalog.Find(node.NodeKind, node.ArrayKind, node.ValueInputs?.Count ?? 0) is { } tool =>
                ToolExpression(plan, node, tool, state, pureStack),
            _ when GraphCore.NumericCatalog.Find(node.NodeKind) is { } math =>
                $"{math.TypeKey}({string.Join(", ", math.Arguments.Select(input => ResolveValueExpression(plan, node,
                    input.Name, NumericDefault(node, input), state, pureStack)))})",
            NodeKind.GetVariable when node.Variable is { } variable => $"{variable.Scope}.{variable.Name}",
            NodeKind.StringConcat => string.Join(" + ", GetVariadicPinNames(node).Select(pin => ResolveStringInputExpression(plan, node, pin, GetVariadicFallback(node, pin), state, pureStack))),
            _ => node.Title,
        };
    }

    private string ToolExpression(GraphExecutionPlan plan, GraphRuntimeNode node, GraphCore.ValueTool tool,
        GenerationState state, HashSet<string> stack)
    {
        string Default(string key, string initial) => node.ValueInputs?.GetValueOrDefault(key) ?? initial;
        if (node.NodeKind == NodeKind.FormatText)
        {
            var arguments = new List<string> { Quote(node.Text ?? "") };
            var pattern = node.Pattern ?? GraphCore.TextPattern.Parse(node.Text ?? "");
            foreach (var name in pattern.Names)
            {
                string key = GraphCore.TextPattern.Pin(name);
                arguments.Add($"{Quote(name)}: {ResolveValueExpression(plan, node, key, Quote(Default(key, "")), state, stack)}");
            }
            return $"format_text({string.Join(", ", arguments)})";
        }
        string Argument(GraphCore.ValueInput input)
        {
            string value = Default(input.Name, input.Initial);
            string literal = input.Kind switch
            {
                PinKind.Integer or PinKind.Float => value,
                _ when ArrayKinds.IsArray(input.Kind) => value,
                PinKind.Boolean => value is "1" or "True" or "true" ? "true" : "false",
                _ => Quote(value)
            };
            return ResolveValueExpression(plan, node, input.Name, literal, state, stack);
        }
        return $"{tool.TypeKey}({string.Join(", ", tool.Arguments.Select(Argument))})";
    }

    private static string NumericDefault(GraphRuntimeNode node, GraphCore.NumberInput input)
    {
        double value = node.NumericInputs?.GetValueOrDefault(input.Name, input.Initial) ?? input.Initial;
        return input.Kind == PinKind.Boolean ? value == 1 ? "true" : "false" :
            NumberText.Literal(value, input.Kind);
    }

    private static IEnumerable<string> GetVariadicPinNames(GraphRuntimeNode node)
    {
        int count = Math.Clamp(node.VariadicInputCount, 2, MaxLines);
        for (int i = 1; i <= count; i++)
            yield return CommonNodeViewModel.VariadicInputName(i);
    }

    private static string GetVariadicFallback(GraphRuntimeNode node, string pinName)
    {
        if (node.VariadicInputDefaults.TryGetValue(pinName, out string? value))
            return value;
        return pinName switch { "left" => node.Text ?? string.Empty, "right" => node.Text2 ?? string.Empty, _ => string.Empty };
    }

    private static string GetVariadicBoolFallback(GraphRuntimeNode node, string pinName) =>
        bool.TryParse(GetVariadicFallback(node, pinName), out bool parsed) && parsed ? "true" : "false";

    private static string ResolveToDoTarget(GraphExecutionPlan plan, GraphRuntimeNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.TargetNodeTitle) && !string.IsNullOrWhiteSpace(node.TargetNodeNumber))
            return $"{node.TargetNodeTitle} {node.TargetNodeNumber}";
        if (!string.IsNullOrWhiteSpace(node.TargetNodeId) && plan.Index.GetNode(node.TargetNodeId) is { } target)
            return $"{target.Title} {target.NodeNumber}";
        return "<invalid_todo_target>";
    }

    private string FormatParameterAssignments(GraphExecutionPlan plan, GraphRuntimeNode node, GenerationState state)
    {
        return string.Join(", ", node.Parameters.Select(parameter =>
            $"{ParameterLabel(parameter)}={ResolveParameterInputExpression(plan, node, parameter, state, new HashSet<string>(StringComparer.Ordinal))}"));
    }

    private string ResolveParameterInputExpression(GraphExecutionPlan plan, GraphRuntimeNode node, GraphRuntimeParameter parameter, GenerationState state, HashSet<string> pureStack) =>
        ResolveTypedInputExpression(plan, node, parameter.Id, parameter.Type, parameter.DefaultValue, state, pureStack);

    private string ResolveTypedInputExpression(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, GraphParameterType type, string fallback, GenerationState state, HashSet<string> pureStack)
    {
        GraphRuntimeConnection? connection = plan.Index.GetInputConnection(node.Id, pinName);
        if (connection is not null)
            return ResolveSourceExpression(plan, connection.SourceNodeId, connection.SourcePinName, connection.SourcePinKind, state, 0, pureStack);
        return type switch
        {
            GraphParameterType.Boolean => bool.TryParse(fallback, out bool value) && value ? "true" : "false",
            GraphParameterType.Vector2D => FormatVectorDefault(fallback),
            GraphParameterType.Color => $"Color({Quote(fallback)})",
            GraphParameterType.Rect => $"Rect({Quote(fallback)})",
            GraphParameterType.DateTime => $"DateTime({Quote(fallback)})",
            GraphParameterType.Integer or GraphParameterType.Real => fallback,
            _ when ArrayKinds.IsArray(GraphParameterDefinition.PinFor(type)) => fallback,
            _ => Quote(fallback),
        };
    }
}
