using System.Text;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal sealed partial class FinalCodePreviewGenerator
{
    private void EmitNextChain(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode sourceNode, string sourcePinName, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        if (plan.Index.GetExecutionConnection(sourceNode.Id, sourcePinName) is null)
            return;
        EmitBlankLine(builder, state);
        EmitChain(plan, scopeKey, sourceNode, sourcePinName, builder, state, depth, stack);
    }

    // Follow long linear chains iteratively. Only nested branches, loops and
    // calls use recursion; each restores the active path when it returns.
    private void EmitChain(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode sourceNode, string sourcePinName,
        StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        if (depth > MaxDepth)
        {
            EmitLine(builder, state, depth, "# 预览嵌套深度达到上限");
            return;
        }
        var entered = new List<string>();
        try
        {
            while (state.LineCount < MaxLines && plan.Index.GetExecutionConnection(sourceNode.Id, sourcePinName) is { } connection)
            {
                if (plan.Index.GetNode(connection.TargetNodeId) is not { } node)
                {
                    EmitLine(builder, state, depth, $"# broken exec link: {FormatNode(sourceNode)}.{sourcePinName} -> {connection.TargetNodeId}");
                    break;
                }

                string key = $"{scopeKey}:{node.Id}";
                if (!stack.Add(key))
                {
                    EmitLine(builder, state, depth, $"# loop detected: {FormatNode(node)}");
                    break;
                }
                entered.Add(key);
                sourceNode = node;
                sourcePinName = "exec_out";
                state.Locals.Clear();
                if (node.Disabled)
                {
                    EmitLine(builder, state, depth, $"# 已禁用：{node.Title}");
                    continue;
                }
                switch (node.NodeKind)
                {
                    case var k when GraphCore.FlowCatalog.Find(k) is { } flow:
                        if (!EmitFlow(plan,scopeKey,node,flow,connection.TargetPinName,builder,state,depth,stack)) return;
                        break;
                    case NodeKind.Reroute:
                        sourcePinName = "out";
                        continue;
                    case NodeKind.If:
                        EmitIf(plan, scopeKey, node, builder, state, depth, stack);
                        return;
                    case NodeKind.LoopBreak:
                    case NodeKind.LoopContinue:
                        EmitLine(builder, state, depth, node.NodeKind == NodeKind.LoopBreak ? "break;" : "continue;");
                        return;
                    case NodeKind.ForRange:
                    case NodeKind.ForEachLoop:
                        EmitIndexedLoop(plan, scopeKey, node, builder, state, depth, stack);
                        sourcePinName = "exec_completed";
                        break;
                    case NodeKind.ForLoop:
                        EmitFor(plan, scopeKey, node, builder, state, depth, stack);
                        sourcePinName = "exec_completed";
                        break;
                    case NodeKind.WhileLoop:
                        EmitWhile(plan, scopeKey, node, builder, state, depth, stack);
                        sourcePinName = "exec_completed";
                        break;
                    case NodeKind.ToDo:
                        EmitToDo(plan, node, builder, state, depth);
                        if (!node.ReturnAfterTarget) return;
                        break;
                    case NodeKind.MultiThread:
                        EmitMultiThread(plan, scopeKey, node, builder, state, depth, stack);
                        return;
                    case NodeKind.FunctionCall:
                        EmitFunctionCall(plan, node, builder, state, depth, stack);
                        break;
                    case NodeKind.CustomEventCall:
                        EmitCustomEventCall(plan, scopeKey, node, builder, state, depth, stack);
                        break;
                    case NodeKind.Start:
                    case NodeKind.CustomEvent:
                        EmitLine(builder, state, depth, $"# {FormatNode(node)}");
                        break;
                    case NodeKind.FunctionEntry:
                        continue;
                    case NodeKind.FunctionReturn:
                        string values = FormatParameterAssignments(plan, node, state);
                        EmitLine(builder, state, depth, string.IsNullOrWhiteSpace(values) ? "return;" : $"return {values};");
                        return;
                    default:
                        string prefix = state.Users(plan, node.Id) > 0 ? $"{OutputReference(node)} = " : "";
                        EmitLine(builder, state, depth, prefix + DescribeNode(node, plan, state));
                        break;
                }
                if (plan.Index.GetExecutionConnection(sourceNode.Id, sourcePinName) is not null)
                    EmitBlankLine(builder, state);
            }
        }
        finally { foreach (var key in entered) stack.Remove(key); }
    }

    private bool EmitFlow(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, GraphCore.FlowSpec spec,
        string entry, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        var fields = spec.Defaults(node.ValueInputs);
        string name = OutputReference(node);
        string Argument(GraphCore.FlowField f)
        {
            string raw = fields[f.Name];
            string value = f.Type == PinKind.String ? Quote(raw) : f.Type == PinKind.Boolean ? raw.ToLowerInvariant() : raw;
            return f.Wired ? ResolveValueExpression(plan,node,f.Name,value,state) : value;
        }
        void Line(string value) => EmitLine(builder,state,depth,value);
        void Sub(string key, string label)
        {
            EmitLine(builder,state,depth+1,label + " {");
            EmitChain(plan,scopeKey,node,key,builder,state,depth+2,stack);
            EmitLine(builder,state,depth+1,"}");
        }
        if (entry != "exec_in")
        {
            Line($"{name}.{entry.Replace("exec_", "")}();");
            return false;
        }
        string args = string.Join(", ",spec.Settings.Select(f => $"{f.Name}: {Argument(f)}"));
        var count = spec.Count(fields);
        if (node.NodeKind == NodeKind.Sequence || spec.IsSwitch || node.NodeKind == NodeKind.MultiGate)
        {
            Line($"{name} = {spec.TypeKey}({args}) {{");
            for (int i = 0; i < count && state.LineCount < MaxLines; i++)
            {
                string label = node.NodeKind switch
                {
                    NodeKind.SwitchString => "case " + Quote(fields[GraphCore.FlowSpec.Case(i)]),
                    NodeKind.SwitchInteger => "case " + fields[GraphCore.FlowSpec.Case(i)],
                    NodeKind.Sequence => $"then {i+1}",
                    _ => $"case {i}"
                };
                Sub(GraphCore.FlowSpec.Path(i), label);
            }
            if (spec.IsSwitch) Sub("exec_default","default");
            Line("}");
            return node.NodeKind == NodeKind.Sequence;
        }
        Line($"{name} = {spec.TypeKey}({args});");
        if (node.NodeKind == NodeKind.FlipFlop)
        {
            Sub("exec_a",$"if ({name}.is_a)");
            Sub("exec_b","else");
        }
        else if (node.NodeKind == NodeKind.WaitUntil)
        {
            Sub("exec_out",$"if ({name}.result)");
            Sub("exec_timeout","else # timeout");
        }
        else Sub("exec_out",$"if ({name}.passed)");
        return false;
    }

    private void EmitIf(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        EmitLine(builder, state, depth, $"if ({ResolveValueExpression(plan, node, "condition", node.ConditionValue ? "true" : "false", state)}) {{");
        EmitChain(plan, scopeKey, node, "exec_true", builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "} else {");
        EmitChain(plan, scopeKey, node, "exec_false", builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
    }

    private void EmitIndexedLoop(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node,
        StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        string output = OutputReference(node);
        string source;
        if (node.NodeKind == NodeKind.ForEachLoop)
        {
            var items = ResolveValueExpression(plan, node, "items", node.ValueInputs?.GetValueOrDefault("items") ?? "[]", state);
            source = $"({output}.index, {output}.item) in enumerate(snapshot({items}))";
        }
        else
        {
            var bounds = GraphCore.IterationCatalog.RangeInputs.Select(arg => ResolveValueExpression(plan, node,
                arg.Name, NumericDefault(node, arg), state));
            source = $"{output}.index in range_inclusive({string.Join(", ", bounds)})";
        }
        EmitLine(builder, state, depth, $"{output}.count = 0;");
        EmitLine(builder, state, depth, $"{output}.condition_exit = false;");
        EmitLine(builder, state, depth, $"for ({source}) {{");
        state.Locals.Clear();
        if (node.ConditionValue || plan.Index.HasInputConnection(node.Id, "end_condition"))
        {
            string stop = ResolveValueExpression(plan, node, "end_condition", node.ConditionValue ? "true" : "false", state);
            EmitLine(builder, state, depth + 1, $"if ({stop}) {{ {output}.condition_exit = true; break; }}");
        }
        EmitLine(builder, state, depth + 1, $"{output}.count++;");
        EmitChain(plan, scopeKey, node, "exec_loop_body", builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
    }

    private void EmitFor(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        string endCondition = ResolveValueExpression(plan, node, "end_condition", node.ConditionValue ? "true" : "false", state);
        state.Locals.Clear(); // Loop count is sampled at entry, condition on each iteration.
        string count = ResolveValueExpression(plan, node, "loop_count", node.LoopCount.ToString(), state);
        var output = OutputReference(node);
        EmitLine(builder, state, depth, $"{output}.condition_exit = false;");
        EmitLine(builder, state, depth, $"for ({output}.index in range({count})) {{");
        EmitLine(builder, state, depth + 1, $"if ({endCondition}) {{ {output}.condition_exit = true; break; }}");
        EmitChain(plan, scopeKey, node, "exec_loop_body", builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
    }

    private void EmitWhile(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        string condition = ResolveValueExpression(plan, node, "condition", node.ConditionValue ? "true" : "false", state);
        state.Locals.Clear();
        string limit = node.WhileLoopMode == WhileLoopMode.Infinite ? "infinite" :
            ResolveValueExpression(plan, node, "max_iterations", (node.MaxIterations > 0 ? node.MaxIterations : 10000).ToString(), state);
        var output = OutputReference(node);
        EmitLine(builder, state, depth, $"{output}.condition_exit = false;");
        EmitLine(builder, state, depth, $"while (true; max_iterations = {limit}) {{");
        EmitLine(builder, state, depth + 1, $"if ({condition}) {{ {output}.condition_exit = true; break; }}");
        EmitChain(plan, scopeKey, node, "exec_loop_body", builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
    }

    private void EmitToDo(GraphExecutionPlan plan, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth)
    {
        EmitLine(builder, state, depth, $"goto {ResolveToDoTarget(plan, node)};");
        if (node.ReturnAfterTarget)
            EmitLine(builder, state, depth, "# return after target");
    }

    private void EmitMultiThread(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        int threadCount = Math.Clamp(node.ThreadOutputCount, MultiThreadNodeViewModel.MinimumThreadOutputCount, MaxLines);
        EmitLine(builder, state, depth, $"result = parallel_wait_all {{ // {FormatNode(node)}");
        for (int i = 1; i <= threadCount; i++)
        {
            string pinName = MultiThreadNodeViewModel.ThreadOutputPinName(i);
            if (plan.Index.GetExecutionConnection(node.Id, pinName) is null)
                continue;
            EmitLine(builder, state, depth + 1, $"thread {i} {{");
            EmitChain(plan, scopeKey, node, pinName, builder, state, depth + 2, stack);
            EmitLine(builder, state, depth + 1, "}");
        }
        EmitLine(builder, state, depth, "}");
        EmitLine(builder, state, depth, "if (result) {");
        EmitNextChain(plan, scopeKey, node, MultiThreadNodeViewModel.CompletedPinName, builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "} else {");
        EmitNextChain(plan, scopeKey, node, MultiThreadNodeViewModel.FailedPinName, builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
    }

    private void EmitFunctionCall(GraphExecutionPlan callerPlan, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        string functionId = node.FunctionId ?? string.Empty;
        string functionName = state.FunctionNames.TryGetValue(functionId, out string? name) ? name : FormatNode(node);
        string arguments = FormatParameterAssignments(callerPlan, node, state);
        if (string.IsNullOrWhiteSpace(functionId) || !state.FunctionPlans.TryGetValue(functionId, out var functionPlan))
        {
            EmitLine(builder, state, depth, $"call {functionName}({arguments}); # function not found");
            return;
        }

        string callStackKey = $"function:{functionId}";
        if (!state.CallStack.Add(callStackKey))
        {
            EmitLine(builder, state, depth, $"call {functionName}({arguments}); # recursive call omitted");
            return;
        }

        try
        {
            var entry = functionPlan.Index.FirstNode(NodeKind.FunctionEntry);
            if (entry is null)
            {
                EmitLine(builder, state, depth, $"call {functionName}({arguments}); # invalid function graph");
                return;
            }
            string receiver = node.OutputParameters.Count > 0 ? $"{OutputReference(node)} = " : "";
            EmitLine(builder, state, depth, $"{receiver}function_call {functionName}({arguments}) {{");
            EmitChain(functionPlan, callStackKey, entry, "exec_out", builder, state, depth + 1, stack);
            EmitLine(builder, state, depth, "}");
        }
        finally { state.CallStack.Remove(callStackKey); }
    }

    private void EmitCustomEventCall(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, HashSet<string> stack)
    {
        string eventId = node.CustomEventId ?? string.Empty;
        string arguments = FormatParameterAssignments(plan, node, state);
        GraphExecutionPlan eventPlan = plan;
        GraphRuntimeNode? entry = null;
        if (!string.IsNullOrWhiteSpace(eventId) && state.CustomEvents.TryGetValue(eventId, out var target))
        {
            eventPlan = target.Plan;
            entry = eventPlan.Index.GetNode(target.EntryNodeId);
        }
        entry ??= string.IsNullOrWhiteSpace(eventId) ? null : plan.Index.GetCustomEvent(eventId);
        if (entry is null)
        {
            EmitLine(builder, state, depth, $"event_call {FormatNode(node)}({arguments}); # custom event not found");
            return;
        }

        string callStackKey = $"{scopeKey}:custom_event:{eventId}";
        if (!state.CallStack.Add(callStackKey))
        {
            EmitLine(builder, state, depth, $"event_call {FormatNode(node)}({arguments}); # recursive event omitted");
            return;
        }

        try
        {
            EmitLine(builder, state, depth, $"event_call {FormatNode(entry)}({arguments}) {{");
            EmitChain(eventPlan, $"custom_event:{eventId}", entry, "exec_out", builder, state, depth + 1, stack);
            EmitLine(builder, state, depth, "}");
        }
        finally { state.CallStack.Remove(callStackKey); }
    }
}
