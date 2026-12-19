using System.Text;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using PreviewPath = System.Collections.Generic.HashSet<(string Scope, string Node, string Entry)>;

namespace AutomationStudioWpf.Services;

internal sealed partial class FinalCodePreviewGenerator
{
    private void EmitNextChain(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode sourceNode, string sourcePinName, StringBuilder builder, GenerationState state, int depth, PreviewPath stack)
    {
        if (plan.Index.GetExecutionConnection(sourceNode.Id, sourcePinName) is null)
            return;
        EmitBlankLine(builder, state);
        EmitChain(plan, scopeKey, sourceNode, sourcePinName, builder, state, depth, stack);
    }

    // Follow long linear chains iteratively. Only nested branches, loops and
    // calls use recursion; each restores the active path when it returns.
    private void EmitChain(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode sourceNode, string sourcePinName,
        StringBuilder builder, GenerationState state, int depth, PreviewPath stack, GraphRuntimeNode? jumpTarget = null)
    {
        if (depth > MaxDepth)
        {
            EmitLine(builder, state, depth, "# 预览嵌套深度达到上限");
            return;
        }
        var entered = new List<(string, string, string)>();
        // A direct ToDo jump enters the target on its normal execution port.
        GraphRuntimeConnection? first = jumpTarget == null ? null :
            new(sourceNode.Id, "exec_jump", PinKind.Execution, jumpTarget.Id, "exec_in", PinKind.Execution);
        try
        {
            while (state.LineCount < MaxLines && (first ?? FlowSemantics.Edge(plan, sourceNode.Id, sourcePinName)) is { } connection)
            {
                first = null;
                if (plan.Index.GetNode(connection.TargetNodeId) is not { } node)
                {
                    EmitLine(builder, state, depth, $"# broken exec link: {FormatNode(sourceNode)}.{sourcePinName} -> {connection.TargetNodeId}");
                    break;
                }

                if (state.ReturnBefore == (scopeKey, node.Id))
                {
                    EmitLine(builder, state, depth, $"return_to({OutputReference(node)});");
                    return;
                }
                // An open, close or reset entry has different effects from
                // the normal port of the same node. It is not a back edge.
                var key = (scopeKey, node.Id, connection.TargetPinName);
                if (!stack.Add(key))
                {
                    EmitLine(builder, state, depth, $"reenter({OutputReference(node)}); # 回接「{node.Title}」，不重复展开");
                    break;
                }
                entered.Add(key);
                sourceNode = node;
                sourcePinName = FlowSemantics.Out;
                state.Locals.Clear();
                if (node.Disabled)
                {
                    EmitLine(builder, state, depth, $"# 已禁用：{node.Title}");
                    if (state.Users(plan, node.Id) > 0)
                        EmitLine(builder, state, depth, $"{OutputReference(node)} = skipped(result: false);");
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
                        sourcePinName = FlowSemantics.Completed;
                        break;
                    case NodeKind.ForLoop:
                        EmitFor(plan, scopeKey, node, builder, state, depth, stack);
                        sourcePinName = FlowSemantics.Completed;
                        break;
                    case NodeKind.WhileLoop:
                        EmitWhile(plan, scopeKey, node, builder, state, depth, stack);
                        sourcePinName = FlowSemantics.Completed;
                        break;
                    case NodeKind.ToDo:
                        if (!EmitToDo(plan, scopeKey, node, builder, state, depth, stack)) return;
                        break;
                    case NodeKind.MultiThread:
                        EmitMultiThread(plan, scopeKey, node, builder, state, depth, stack);
                        return;
                    case NodeKind.FunctionCall:
                    case NodeKind.CustomEventCall:
                        if (!EmitCall(plan, node, builder, state, depth, stack)) return;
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
                        if (SkipReason(plan, node) is { } reason)
                        {
                            EmitLine(builder, state, depth, $"{prefix}skip(reason: {Quote(reason)}, result: false)");
                            break;
                        }
                        EmitLine(builder, state, depth, prefix + DescribeNode(node, plan, state));
                        if (FlowSemantics.IsUnlimited(node))
                        {
                            if (node.NodeKind != NodeKind.MouseClick || !plan.Index.HasInputConnection(node.Id, "position"))
                                return;
                            EmitLine(builder, state, depth, "# 仅在上游坐标缺失、跳过点击时继续；停止持续触发会取消本次运行。");
                        }
                        break;
                }
                if (plan.Index.GetExecutionConnection(sourceNode.Id, sourcePinName) is not null)
                    EmitBlankLine(builder, state);
            }
        }
        finally { foreach (var key in entered) stack.Remove(key); }
    }

    private bool EmitFlow(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, GraphCore.FlowSpec spec,
        string entry, StringBuilder builder, GenerationState state, int depth, PreviewPath stack)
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
        if (node.NodeKind == NodeKind.WaitUntil)
        {
            // Read the timing parameters once; each probe then samples a
            // new condition. No expression in the condition can be hoisted.
            string Timing(string pin) => Argument(spec.Settings.First(f => f.Name == pin));
            var timeout = Timing(GraphCore.WaitInputs.Timeout);
            var interval = Timing(GraphCore.WaitInputs.Interval);
            state.Locals.Clear();
            var probe = Timing("condition");
            Line($"{name} = {spec.TypeKey}(timeout_ms: {timeout}, interval_ms: {interval}, condition: () => {probe});");
            Line("# 仅接受时限内的结果；timeout_ms 为 0 时不限时。");
            Sub(FlowSemantics.Wait(true), $"if ({name}.result)");
            Sub(FlowSemantics.Wait(false), "else /* timeout */");
            return false;
        }
        string args = string.Join(", ",spec.Settings.Select(f => $"{f.Name}: {Argument(f)}"));
        var count = spec.Count(fields);
        if (node.NodeKind == NodeKind.Sequence)
        {
            Line($"{name} = {spec.TypeKey}({args}) {{");
            foreach (var (i, pin) in FlowSemantics.Sequence(plan, node, count)) Sub(pin, $"then {i + 1}");
            Line("}");
            return true;
        }
        if (spec.IsSwitch || node.NodeKind == NodeKind.MultiGate)
        {
            Line($"{name} = {spec.TypeKey}({args}) {{");
            for (int i = 0; i < count && state.LineCount < MaxLines; i++)
            {
                string label = node.NodeKind switch
                {
                    NodeKind.SwitchString => "case " + Quote(fields[GraphCore.FlowSpec.Case(i)]),
                    NodeKind.SwitchInteger => "case " + fields[GraphCore.FlowSpec.Case(i)],
                    _ => $"case {i}"
                };
                Sub(GraphCore.FlowSpec.Path(i), label);
            }
            if (spec.IsSwitch) Sub("exec_default","default");
            Line("}");
            return false;
        }
        Line($"{name} = {spec.TypeKey}({args});");
        if (node.NodeKind == NodeKind.FlipFlop)
        {
            Sub("exec_a",$"if ({name}.is_a)");
            Sub("exec_b","else");
        }
        else Sub(FlowSemantics.Out,$"if ({name}.passed)");
        return false;
    }

    private void EmitIf(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, PreviewPath stack)
    {
        EmitLine(builder, state, depth, $"if ({ResolveValueExpression(plan, node, "condition", node.ConditionValue ? "true" : "false", state)}) {{");
        EmitChain(plan, scopeKey, node, FlowSemantics.Branch(true), builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "} else {");
        EmitChain(plan, scopeKey, node, FlowSemantics.Branch(false), builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
    }

    private void EmitIndexedLoop(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node,
        StringBuilder builder, GenerationState state, int depth, PreviewPath stack)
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
        EmitChain(plan, scopeKey, node, FlowSemantics.Body, builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
        EmitLastIteration(plan, node, builder, state, depth);
    }

    private void EmitFor(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, PreviewPath stack)
    {
        string endCondition = ResolveValueExpression(plan, node, "end_condition", node.ConditionValue ? "true" : "false", state);
        state.Locals.Clear(); // Loop count is sampled at entry, condition on each iteration.
        string count = ResolveValueExpression(plan, node, "loop_count", Math.Max(1, node.LoopCount).ToString(), state);
        var output = OutputReference(node);
        EmitLine(builder, state, depth, $"{output}.condition_exit = false;");
        EmitLine(builder, state, depth, $"for ({output}.index in range({count})) {{");
        EmitLine(builder, state, depth + 1, $"if ({endCondition}) {{ {output}.condition_exit = true; break; }}");
        EmitChain(plan, scopeKey, node, FlowSemantics.Body, builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
        EmitLastIteration(plan, node, builder, state, depth);
    }

    private void EmitWhile(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, PreviewPath stack)
    {
        string condition = ResolveValueExpression(plan, node, "condition", node.ConditionValue ? "true" : "false", state);
        state.Locals.Clear();
        string limit = node.WhileLoopMode == WhileLoopMode.Infinite ? "infinite" :
            ResolveValueExpression(plan, node, "max_iterations", (node.MaxIterations > 0 ? node.MaxIterations : 10000).ToString(), state);
        var output = OutputReference(node);
        EmitLine(builder, state, depth, $"{output}.condition_exit = false;");
        string guard = node.WhileLoopMode == WhileLoopMode.Infinite ? "" : ", on_limit: fail";
        EmitLine(builder, state, depth, $"while (true; index: {output}.index, max_iterations: {limit}{guard}) {{");
        EmitLine(builder, state, depth + 1, $"if ({condition}) {{ {output}.condition_exit = true; break; }}");
        EmitChain(plan, scopeKey, node, FlowSemantics.Body, builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
        if (node.WhileLoopMode != WhileLoopMode.Infinite)
            EmitLine(builder, state, depth, "# 达到上限即失败，不再检查下一轮条件，也不进入「完成」。");
        EmitLastIteration(plan, node, builder, state, depth);
    }

    private static void EmitLastIteration(GraphExecutionPlan plan, GraphRuntimeNode node,
        StringBuilder builder, GenerationState state, int depth)
    {
        if (!node.ConditionValue && !plan.Index.HasInputConnection(node.Id, FlowSemantics.Condition(node.NodeKind)))
            return;
        string name = OutputReference(node);
        string output = node.NodeKind == NodeKind.ForEachLoop ? $"({name}.index, {name}.item)" : $"{name}.index";
        EmitLine(builder, state, depth, $"if ({name}.condition_exit) {output} = last_executed_or_unset();");
    }

    private bool EmitToDo(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder,
        GenerationState state, int depth, PreviewPath stack)
    {
        string mode = node.ReturnAfterTarget ? "call_target" : "goto_target";
        if (plan.Index.StaticJump(node) == null)
        {
            // An unknown wired target is a runtime lookup, not a fallback
            // to an old picker selection. Never evaluate variables here.
            var title = ResolveStringInputExpression(plan, node, "target_title", node.TargetNodeTitle, state);
            var number = ResolveStringInputExpression(plan, node, "target_number", node.TargetNodeNumber, state);
            EmitLine(builder, state, depth, $"{mode}(title: {title}, number: {number}); # 运行时定位");
            return node.ReturnAfterTarget;
        }
        var targets = GraphCore.GraphValidator.FindStaticToDoTargets(plan, node);
        if (targets.Count != 1 || targets[0].Id == node.Id)
        {
            EmitLine(builder, state, depth, $"fail({Quote("ToDo 目标无效：" + FormatNode(node))});");
            return false;
        }

        var target = targets[0];
        var boundary = state.ReturnBefore;
        if (node.ReturnAfterTarget) state.ReturnBefore = (scopeKey, node.Id);
        try
        {
            EmitLine(builder, state, depth, $"{mode}({Quote(FormatNode(target))}) {{");
            EmitChain(plan, scopeKey, node, "exec_jump", builder, state, depth + 1, stack, target);
            EmitLine(builder, state, depth, "}");
        }
        finally { state.ReturnBefore = boundary; }
        return node.ReturnAfterTarget;
    }

    private void EmitMultiThread(GraphExecutionPlan plan, string scopeKey, GraphRuntimeNode node, StringBuilder builder, GenerationState state, int depth, PreviewPath stack)
    {
        int threadCount = Math.Clamp(node.ThreadOutputCount, MultiThreadNodeViewModel.MinimumThreadOutputCount, MaxLines);
        var result = $"{OutputReference(node)}.result";
        EmitLine(builder, state, depth, $"{result} = parallel_wait_all {{ // {FormatNode(node)}");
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
        EmitLine(builder, state, depth, $"if ({result}) {{");
        EmitNextChain(plan, scopeKey, node, MultiThreadNodeViewModel.CompletedPinName, builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "} else {");
        if (FlowSemantics.Edge(plan, node.Id, MultiThreadNodeViewModel.FailedPinName) == null)
            EmitLine(builder, state, depth + 1, "fail_parallel();");
        else EmitNextChain(plan, scopeKey, node, MultiThreadNodeViewModel.FailedPinName, builder, state, depth + 1, stack);
        EmitLine(builder, state, depth, "}");
    }

    private bool EmitCall(GraphExecutionPlan caller, GraphRuntimeNode node, StringBuilder builder,
        GenerationState state, int depth, PreviewPath stack)
    {
        if (!FlowCall.Resolve(caller, node, state.Assets, out var call, out var error))
        {
            EmitLine(builder, state, depth, $"fail({Quote(error)});");
            return false;
        }
        if (call.Enter(state.CallStack, node.Title) is { } recursion)
        {
            EmitLine(builder, state, depth, $"fail({Quote(recursion)});");
            return false;
        }
        try
        {
            string arguments = FormatParameterAssignments(caller, node, state);
            string receiver = node.OutputParameters.Count > 0 ? $"{OutputReference(node)} = " : "";
            string operation = call.Return == null ? $"event_call {FormatNode(call.Entry)}" :
                $"function_call {state.FunctionNames.GetValueOrDefault(call.Key.Id, FormatNode(node))}";
            EmitLine(builder, state, depth, $"{receiver}{operation}({arguments}) {{");
            EmitChain(call.Plan, $"{call.Key.Kind}:{call.Key.Id}", call.Entry, FlowSemantics.Out, builder, state, depth + 1, stack);
            if (call.Return is { } ret && ret.Parameters.Count > 0 &&
                !call.Plan.Connections.Any(c => c.TargetNodeId == ret.Id && c.TargetPinKind == PinKind.Execution))
            {
                state.Locals.Clear();
                EmitLine(builder, state, depth + 1, $"return {FormatParameterAssignments(call.Plan, ret, state)}; # 隐式返回");
            }
            EmitLine(builder, state, depth, "}");
            return true;
        }
        finally { state.CallStack.Remove(call.Key); }
    }
}
