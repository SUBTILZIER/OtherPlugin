using System.Collections.Immutable;
using System.Numerics;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    // Interpret the same ports, gate transitions and structured exits as the
    // executor, substituting sets of possible outcomes for unknown parameters.
    // Never infer a variable from its default, evaluate an adapter, or draw RNG.
    private sealed partial class PathAnalysis(RuntimeAssetLibrary? assets, LoopBounds? bounds,
        GateRead? read = null)
    {
        // A script with an independent stop key still needs a valid call
        // graph. This pass never mistakes an input policy for a compile error.
        private bool CheckingStructure => bounds == null;
        private readonly HashSet<CallId> _calls = [];
        private readonly Dictionary<CallId, GraphValidationIssue> _recurrences = [];
        private readonly HashSet<ReturnJump> _jumps = [];
        internal GraphValidationIssue? StructuralIssue { get; private set; }

        private readonly record struct GateId(int Scope, string Id);

        // Keep separate histories until their contents agree. In particular a
        // later open/reset must not retroactively enable a previous visit.
        private sealed class Gates(ImmutableDictionary<GateId, FlowMemory> values, int hash) : IEquatable<Gates>
        {
            internal static readonly Gates Empty = new(ImmutableDictionary<GateId, FlowMemory>.Empty, 0);
            private readonly ImmutableDictionary<GateId, FlowMemory> _values = values;
            internal FlowMemory Get(GateId id, FlowMemory initial) => _values.GetValueOrDefault(id, initial);

            internal Gates Set(GateId id, FlowMemory value)
            {
                int next = hash;
                if (_values.TryGetValue(id, out var old))
                {
                    if (old == value) return this;
                    next ^= HashCode.Combine(id, old);
                }
                return new(_values.SetItem(id, value), next ^ HashCode.Combine(id, value));
            }

            internal Gates Join(Gates original, Gates peer)
            {
                if (ReferenceEquals(original, peer)) return this;
                if (ReferenceEquals(original, this)) return peer;
                var result = this;
                foreach (var (id, value) in peer._values)
                    if (!original._values.TryGetValue(id, out var old) || value != old)
                        result = result.Set(id, value);
                return result;
            }

            public override int GetHashCode() => hash;
            public override bool Equals(object? obj) => obj is Gates g && Equals(g);
            public bool Equals(Gates? other) => ReferenceEquals(this, other) ||
                other != null && hash == other.GetHashCode() && _values.Count == other._values.Count &&
                _values.All(p => other._values.TryGetValue(p.Key, out var v) && p.Value == v);
        }

        // Pressed is the subset last explicitly pressed in this worker. Held
        // also includes inherited keys. A sibling doing nothing must not undo
        // a mandatory up, nor may an ambiguous re-press be silently discarded.
        private readonly record struct State(Gates Gates, BigInteger Held, BigInteger Pressed,
            bool Sent = false, FlowSignal Signal = FlowSignal.Normal, BigInteger Written = default,
            BigInteger Entries = default, bool GatePassed = false);
        private readonly record struct Visit(string Id, string Port, State State);
        // Worker outputs are transactional, but gates remember every visit.
        // A sibling can fail immediately before or after any gate transition.
        private sealed class WorkerHistory(Gates initial, int rootDepth = -1)
        {
            internal readonly HashSet<Gates> Prefixes = [initial];
            internal readonly HashSet<Gates> Faults = [];
            internal readonly HashSet<string> Actions = new(StringComparer.Ordinal);
            internal readonly HashSet<string> Terminals = new(StringComparer.Ordinal);
            internal readonly int RootDepth = rootDepth;
        }

        private readonly record struct Frame(GraphExecutionPlan Plan, FlowFrames Blocks, int Scope = 0, int Depth = 0,
            string? Stop = null, WorkerHistory? History = null, IndexCursor? Indices = null,
            ImmutableHashSet<string>? Forks = null);
        private readonly Dictionary<string, int> _locals = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(int Parent, string Id, int Worker), int> _workers = [];
        private int _remaining = 100_000;
        private int _inputVersion;

        private sealed class UnsafePath(string detail) : Exception(detail);

        // Distinguish a real fault site from an interruption point. A lone
        // infallible worker cannot visit the failure pin. With peers it may
        // still be interrupted after any gate transition.
        private enum Risk { None, Possible, Certain }

        private Risk RecordEffect(GraphExecutionPlan plan, GraphRuntimeNode n, ref State state)
        {
            if (n.NodeKind is NodeKind.SetVariable or NodeKind.Increment or NodeKind.Decrement &&
                n.Variable is { Scope: VariableScope.Local } binding)
            {
                if (!_locals.TryGetValue(binding.Name, out var bit)) _locals[binding.Name] = bit = _locals.Count;
                BigInteger mask = BigInteger.One << bit;
                bool untouched = (state.Written & mask).IsZero;
                state = state with { Written = state.Written | mask };
                // Local frames are private to calls, and a fork receives a
                // copy. Only the first access before any write has a provable
                // arithmetic result. Do not infer arbitrary variable conditions.
                if (untouched && n.NodeKind != NodeKind.SetVariable && binding.Type is PinKind.Integer or PinKind.Float)
                {
                    var declaration = plan.Variables.FirstOrDefault(v => v.Scope == binding.Scope &&
                        v.Name.Equals(binding.Name, StringComparison.OrdinalIgnoreCase)) ?? binding;
                    if (declaration.Type != binding.Type) return Risk.Possible;
                    try
                    {
                        FlowSemantics.Step(n.NodeKind, binding, RuntimeVariables.Parse(declaration));
                        return Risk.None;
                    }
                    catch (OverflowException) { return Risk.Certain; }
                    catch (FormatException) { return Risk.Certain; }
                }
            }
            // Reading a declared local Boolean is safe even though its
            // current value (and therefore the selected arm) is unknown.
            if (n.NodeKind == NodeKind.If && Source(plan, n, "condition") is
                { NodeKind: NodeKind.GetVariable, Variable: { Type: PinKind.Boolean, Scope: VariableScope.Local } flag }
                && plan.Variables.Any(v => v.Type == flag.Type && VariableDefinitions.Same(v, flag)))
                return Risk.None;
            return n.NodeKind switch
            {
                NodeKind.Start or NodeKind.Reroute or NodeKind.DoOnce or NodeKind.Gate or
                NodeKind.FlipFlop or NodeKind.MultiGate or NodeKind.Sequence or NodeKind.LoopBreak or
                NodeKind.LoopContinue or NodeKind.MultiThread => Risk.None,
                NodeKind.ForLoop or NodeKind.WhileLoop or NodeKind.DoN or NodeKind.If or
                NodeKind.SwitchInteger or NodeKind.SwitchString or NodeKind.PrintLog or NodeKind.Delay
                    when !plan.Index.GetNonExecutionInputs(n.Id).Any() => Risk.None,
                _ => Risk.Possible
            };
        }

        private void Charge()
        {
            if (--_remaining < 0) throw new UnsafePath(CheckingStructure
                ? "执行路径过多，尚未排除回接或递归，请简化分支或拆分图表"
                : "路径过多，未能证明输入有界");
        }

        internal string? Inspect(GraphExecutionPlan main, string start)
        {
            try
            {
                if (read == null && !TraceReachable(main, start) && !CheckingStructure) return null;
                if (FlowSemantics.Edge(main, start, FlowSemantics.Out) is { } entry)
                    Run(new(main, new FlowFrames()), new(entry.TargetNodeId, entry.TargetPinName, new(Gates.Empty, 0, 0)));
                return null;
            }
            catch (UnsafePath issue) { return issue.Message; }
            catch (FormatException) { return "流程参数无效，请先编译检查"; }
            catch (OverflowException) { return "流程参数越界，请先编译检查"; }
        }

        // Flat chains are walked iteratively. Only a real call, loop, sequence,
        // returning jump or fork enters another frame. An empty port returns
        // to its immediate caller with the current holds and signal intact.
        private HashSet<State> Follow(Frame frame, GraphRuntimeNode n, string pin, State state)
        {
            if (state.Signal != FlowSignal.Normal ||
                FlowSemantics.Edge(frame.Plan, n.Id, pin) is not { } edge) return [state];
            return Run(frame with { Depth = frame.Depth + 1 }, new(edge.TargetNodeId, edge.TargetPinName, state));
        }

        private HashSet<State> Run(Frame frame, Visit first)
        {
            if (frame.Depth - _calls.Count > 96 || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new UnsafePath(CheckingStructure
                    ? "流程嵌套过深，请减少嵌套层级或拆分图表"
                    : "流程嵌套过深，未能证明输入有界");
            var plan = frame.Plan;
            // A repeated visit in *this* path is a back edge. A completed
            // visit reached by another arm is just a join, not a failed worker.
            var pending = new Stack<(Visit Node, bool Leave, bool Sent)>();
            var seen = new Dictionary<Visit, Vertex>();
            var pathStack = new List<Vertex>();
            var finished = new List<Vertex>();
            bool cyclic = false;
            var exits = new HashSet<State>();
            pending.Push((first, false, false));
            while (pending.TryPop(out var item))
            {
                var visit = item.Node;
                if (item.Leave)
                {
                    var done = pathStack[^1];
                    done.Depth = -1;
                    finished.Add(done);
                    pathStack.RemoveAt(pathStack.Count - 1);
                    continue;
                }
                Charge();
                var (id, port, state) = visit;
                var parent = pathStack.Count == 0 ? null : pathStack[^1];
                if (id == frame.Stop)
                {
                    if (parent != null) parent.Leaves = true;
                    exits.Add(state with { Signal = FlowSignal.JumpReturn });
                    continue;
                }
                if (plan.Index.GetNode(id) is not { } n) continue;
                if (read != null && id == read.Consumer)
                {
                    if (state.GatePassed) throw new UnsafePath("存在门控已放行的路径");
                    read.Reached = true;
                    continue;
                }
                bool known = seen.TryGetValue(visit, out var vertex);
                vertex ??= new Vertex(visit, pathStack.Count);
                if (parent != null) (vertex.From ??= []).Add((parent, item.Sent));
                bool cycle = known && vertex.Depth >= 0;
                if (cycle || pathStack.Count >= FlowSemantics.MaxChainSteps)
                {
                    if (cycle) cyclic = true;
                    else
                    {
                        if (CheckingStructure)
                            FailStructure(plan, n, $"「{Label(n)}」所在的执行链超过 {FlowSemantics.MaxChainSteps} 步。");
                        if (!CheckingStructure && (state.Sent || !state.Held.IsZero))
                            throw new UnsafePath(Label(n) + "（执行链过长）");
                        if (parent != null) parent.Leaves = true;
                    }
                    if (frame.History != null)
                    {
                        // A dynamic arm can stay in the cycle until the real
                        // chain limit. Any gate phase on that path can survive.
                        frame.History.Faults.Add(state.Gates);
                        if (cycle)
                            for (int i = vertex.Depth; i < pathStack.Count; i++)
                            {
                                Charge();
                                frame.History.Faults.Add(pathStack[i].Visit.State.Gates);
                            }
                    }
                    continue;
                }
                if (known) continue;
                seen.Add(visit, vertex);
                pathStack.Add(vertex);
                pending.Push((visit, true, false));
                // Actions in child frames belong to the specific exit they
                // reached. A Break path must not mark a sibling back edge.
                bool priorInput = state.Sent;
                state = state with { Sent = false };
                State Cumulative(State exit) => priorInput ? exit with { Sent = true } : exit;

                void Route(string? pin, State result)
                {
                    if (result.Signal != FlowSignal.Normal || pin == null ||
                        FlowSemantics.Edge(plan, id, pin) is not { } edge)
                    {
                        vertex.Leaves = true;
                        if (result.Signal == FlowSignal.Normal && frame.History?.RootDepth == frame.Depth)
                            frame.History.Terminals.Add(id);
                        exits.Add(Cumulative(result));
                    }
                    else pending.Push((new(edge.TargetNodeId, edge.TargetPinName, Cumulative(result)), false, result.Sent));
                }

                if (plan.Index.IsJoin(id) && _slices.TryGetValue(plan, out var sites) && sites.InWorkers.Contains(id))
                    state = state with { Entries = state.Entries | EntryBit(id) };
                frame.History?.Actions.Add(id);
                if (n.Disabled) { Route(FlowSemantics.Out, state); continue; }
                if (frame.History != null || n.NodeKind is NodeKind.SetVariable or NodeKind.Increment or NodeKind.Decrement)
                {
                    var risk = RecordEffect(plan, n, ref state);
                    if (risk != Risk.None) frame.History?.Faults.Add(state.Gates);
                    if (risk == Risk.Certain) continue;
                }
                if (!CheckingStructure && UnboundedWait(plan, n, frame.Indices))
                {
                    if (!state.Held.IsZero) throw new UnsafePath(Label(n) + "（按住后无限等待）");
                    exits.Add(Cumulative(state with { Signal = FlowSignal.Waiting }));
                }
                if (!CheckingStructure && Sends(plan, n))
                {
                    if (FlowSemantics.IsUnlimited(n)) throw new UnsafePath(Label(n));
                    _inputVersion++;
                    state = state with { Held = UpdateHolds(n, state.Held),
                        Pressed = UpdateHolds(n, state.Pressed), Sent = true };
                }

                switch (n.NodeKind)
                {
                    case NodeKind.LoopBreak:
                    case NodeKind.LoopContinue:
                    case NodeKind.FunctionReturn:
                        vertex.Leaves = true;
                        exits.Add(Cumulative(state with { Signal = FlowSemantics.Signal(n.NodeKind) }));
                        break;
                    case NodeKind.If:
                    case NodeKind.SwitchInteger:
                    case NodeKind.SwitchString:
                        if (SelectedPath(plan, n, frame.Indices) is { } selected)
                        {
                            Route(selected, state);
                            break;
                        }
                        if (n.NodeKind == NodeKind.If)
                        {
                            Route(FlowSemantics.Branch(true), state);
                            Route(FlowSemantics.Branch(false), state);
                        }
                        else
                        {
                            int count = FlowCatalog.Find(n.NodeKind)!.Count(n.ValueInputs);
                            for (int i = 0; i < count; i++) Route(FlowSpec.Path(i), state);
                            Route("exec_default", state);
                        }
                        break;
                    case NodeKind.WaitUntil:
                        bool? match = WaitCondition(plan, n, frame.Indices);
                        if (match != false) Route(FlowSemantics.Wait(true), state);
                        // Even a successful wired query can finish after the deadline.
                        if ((match != true || plan.Index.HasInputConnection(n.Id, "condition")) &&
                            Whole(plan, n, WaitInputs.Timeout, 5000) != 0)
                            Route(FlowSemantics.Wait(false), state);
                        break;
                    case NodeKind.Sequence:
                    case NodeKind.ForLoop:
                    case NodeKind.WhileLoop:
                    case NodeKind.ForRange:
                    case NodeKind.ForEachLoop:
                        string exit = n.NodeKind == NodeKind.Sequence ? FlowSemantics.Out : FlowSemantics.Completed;
                        foreach (var path in Block(frame, n, state)) Route(exit, path);
                        break;
                    case NodeKind.MultiThread:
                        if (FlowFrames.ParallelError(n, frame.Forks) is { } forkIssue)
                            FailStructure(plan, n, forkIssue);
                        Join(frame with { Forks = (frame.Forks ?? ImmutableHashSet<string>.Empty).Add(n.Id) }, n, state, Route);
                        break;
                    case NodeKind.FunctionCall:
                    case NodeKind.CustomEventCall:
                        // A single-graph query must allow calls to return.
                        // The callee has fresh gates; it cannot open ours.
                        if (assets == null) { Route(FlowSemantics.Out, state); break; }
                        if (!FlowCall.Resolve(plan, n, assets, out var call, out _)) break;
                        if (call.Enter(_calls, n.Title) is { } issue)
                        {
                            if (CheckingStructure)
                            {
                                if (!_calls.Contains(call.Key)) FailStructure(plan, n, issue);
                                // A recursive arm cannot return. Defer the
                                // verdict to the frame that owns the call.
                                _recurrences.TryAdd(call.Key, new(GraphValidationSeverity.Error,
                                    issue + "。请改用循环，或移除回调。") { NodeId = id, GraphId = plan.GraphId });
                            }
                            break;
                        }
                        try
                        {
                            var invocation = new Frame(call.Plan, new FlowFrames(), Depth: frame.Depth);
                            var startState = state with { Gates = Gates.Empty, Written = 0, Entries = 0 };
                            var results = Follow(invocation, call.Entry, FlowSemantics.Out, startState);
                            if (_recurrences.Remove(call.Key, out var recurrence))
                            {
                                if (results.Count == 0)
                                {
                                    StructuralIssue = recurrence;
                                    throw new UnsafePath(recurrence.Message);
                                }
                                StructuralIssue ??= recurrence with { Severity = GraphValidationSeverity.Warning,
                                    Message = "动态路径可能触发：" + recurrence.Message };
                            }
                            foreach (var path in results)
                            {
                                var signal = path.Signal == FlowSignal.Return ? FlowSignal.Normal : path.Signal;
                                Route(FlowSemantics.Out, path with { Gates = state.Gates, Signal = signal,
                                    Written = state.Written, Entries = state.Entries });
                            }
                        }
                        finally { _calls.Remove(call.Key); }
                        break;
                    case NodeKind.ToDo:
                        foreach (var target in plan.Index.PossibleTargets(n))
                        {
                            Charge();
                            if (target.Id == n.Id) continue;
                            var start = new Visit(target.Id, "exec_in", state);
                            if (!n.ReturnAfterTarget) pending.Push((start with { State = Cumulative(state) }, false, state.Sent));
                            else
                            {
                                var jump = new ReturnJump(plan.Index, id, target.Id);
                                if (jump.Enter(_jumps) is { } problem) FailStructure(plan, n, problem);
                                try
                                {
                                    foreach (var path in Run(frame with { Depth = frame.Depth + 1, Stop = id }, start))
                                        Route(FlowSemantics.Out, path with { Signal = FlowSemantics.LeaveJump(path.Signal) });
                                }
                                finally { _jumps.Remove(jump); }
                            }
                        }
                        break;
                    case NodeKind.Reroute:
                        Route("out", state);
                        break;
                    default:
                        if (FlowCatalog.Find(n.NodeKind) is not { } spec) Route(FlowSemantics.Out, state);
                        else
                        {
                            if (CanIgnoreGate(frame, n)) { Route(null, state); break; }
                            var defaults = spec.Defaults(n.ValueInputs);
                            var rule = GateRule.Read(n.NodeKind, spec.Count(defaults), name => defaults[name]);
                            var key = new GateId(frame.Scope, id);
                            var current = state.Gates.Get(key, rule.Initial);
                            int? limit = n.NodeKind == NodeKind.DoN ? KnownGateLimit(plan, n) : 0;
                            int choices = rule.Choices(current, port);
                            // Unused random ports leading to the same *entry*
                            // are interchangeable: the count still advances,
                            // and an index wire remains dynamic. Never combine
                            // e.g. Open and Close merely by destination node.
                            HashSet<(string?, string?)>? destinations = choices > 1 ? [] : null;
                            void Apply(int bound, int choice)
                            {
                                var transition = rule.Advance(current, port, bound, choice);
                                if (destinations != null && transition.Pin is { } output)
                                {
                                    var link = FlowSemantics.Edge(plan, id, output);
                                    if (!destinations.Add((link?.TargetNodeId, link?.TargetPinName))) return;
                                }
                                // A dynamic limit admits both outcomes on every
                                // visit. Its counter is not a proof of progress.
                                var gates = limit.HasValue ? state.Gates.Set(key, transition.Memory) : state.Gates;
                                frame.History?.Prefixes.Add(gates);
                                Route(transition.Pin, state with { Gates = gates,
                                    GatePassed = id == read?.Gate ? transition.Pin != null : state.GatePassed });
                            }
                            if (limit == null) Apply(0, 0);
                            for (int i = 0; i < choices; i++) Apply(limit ?? int.MaxValue, i);
                        }
                        break;
                }
            }
            if (cyclic) CheckCycles(plan, finished);
            if (bounds != null && plan.Index.HasJoins)
                bounds.RecordChain(plan, finished.Select(v => v.Visit.Id));
            return exits;
        }

        private HashSet<State> Block(Frame frame, GraphRuntimeNode node, State initial)
        {
            if (frame.Blocks.Enter(node) is { } problem) FailStructure(frame.Plan, node, problem);
            try
            {
                if (node.NodeKind != NodeKind.Sequence) return Loop(frame, node, initial);
                var paths = new HashSet<State> { initial };
                int count = FlowCatalog.Find(node.NodeKind)!.Count(node.ValueInputs);
                foreach (var (_, pin) in FlowSemantics.Sequence(frame.Plan, node, count))
                {
                    var next = new HashSet<State>();
                    foreach (var path in paths)
                    {
                        Charge();
                        next.UnionWith(Follow(frame, node, pin, path));
                    }
                    paths = next;
                }
                return paths;
            }
            finally { frame.Blocks.Leave(node); }
        }

        private HashSet<State> Loop(Frame frame, GraphRuntimeNode node, State initial)
        {
            var plan = frame.Plan;
            bool isWhile = node.NodeKind == NodeKind.WhileLoop;
            bool infinite = isWhile && node.WhileLoopMode == WhileLoopMode.Infinite;
            long? limit = LoopCount(plan, node, out int first, out int step);
            var index = step == 0 ? null : new IndexCursor(frame.Indices, node.Id, first, step);
            if (index != null) frame = frame with { Indices = index };
            // For and While enter at least once unless the pre-test stops
            // them. A dynamic array/range can instead have zero elements.
            bool mayBeEmpty = node.NodeKind is NodeKind.ForEachLoop or NodeKind.ForRange;
            var finished = new HashSet<State>();
            // A previous action outside this loop does not make this loop a
            // repeated sender. Restore the caller's flag when leaving it.
            var current = new HashSet<State> { initial with { Sent = false } };
            var iterations = new Dictionary<HashSet<State>, long>(HashSet<State>.CreateSetComparer());
            long pass = 0;
            while (current.Count > 0)
            {
                Charge();
                // A wired finite While budget is sampled once. It may expire
                // on *any* back edge, before the next pre-test or cycle skip.
                // Break/Return already left the frontier, so they never fail
                // just because the final permitted body has finished.
                if (isWhile && !infinite && !limit.HasValue && pass > 0 && frame.History != null)
                    foreach (var path in current) frame.History.Faults.Add(path.Gates);
                if (limit.HasValue && pass >= limit.Value)
                {
                    // Finite While exhausting its cap is a failure, not Completed.
                    if (!isWhile) finished.UnionWith(current);
                    else if (frame.History != null)
                        foreach (var path in current) frame.History.Faults.Add(path.Gates);
                    break;
                }
                if (index?.Begin(pass) == true) iterations.Clear();
                bool? condition = ConstantFlag(plan, node, FlowSemantics.Condition(node.NodeKind), frame.Indices);
                if (condition != false || (!isWhile && limit == null && (pass > 0 || mayBeEmpty)))
                    finished.UnionWith(current);
                if (condition == true)
                {
                    if (infinite) bounds?.Record(plan, node.Id, pass);
                    break;
                }

                // Skip repeated frontiers without losing the parity of a
                // FlipFlop or the remaining exits of a MultiGate.
                if (iterations.TryGetValue(current, out var previous))
                {
                    long stop = Math.Min(limit ?? long.MaxValue, index?.NextChange ?? long.MaxValue);
                    if (stop == long.MaxValue)
                    {
                        if (infinite)
                        {
                            // A single back edge is not a cycle. A deterministic
                            // gate may break on the next visit. Only a repeated
                            // frontier can sustain an unbounded execution.
                            if (current.Any(s => s.Sent || !s.Held.IsZero))
                                throw new UnsafePath(Label(node) + "（循环可能持续输入或保持按下）");
                            finished.Add(initial with { Signal = FlowSignal.Waiting });
                        }
                        break;
                    }
                    long period = pass - previous;
                    long cycles = (stop - pass) / period;
                    if (cycles > 0) { pass += cycles * period; continue; }
                }
                else iterations.Add(current, pass);

                var next = new HashSet<State>();
                foreach (var entering in current)
                {
                    foreach (var end in Follow(frame, node, FlowSemantics.Body, entering with { Sent = false }))
                    {
                        var result = end with { Sent = entering.Sent || end.Sent };
                        if (end.Signal == FlowSignal.Waiting || FlowSemantics.EndsLoop(end.Signal))
                        {
                            finished.Add(result with { Signal = FlowSemantics.LeaveLoop(end.Signal) });
                            continue;
                        }
                        next.Add(result with { Signal = FlowSemantics.LeaveLoop(end.Signal) });
                    }
                }
                current = next;
                pass++;
            }
            if (infinite && current.Count == 0) bounds?.Record(plan, node.Id, pass);
            return initial.Sent ? finished.Select(s => s with { Sent = true }).ToHashSet() : finished;
        }

        internal static long? LoopCount(GraphExecutionPlan plan, GraphRuntimeNode n, out int first, out int step)
        {
            first = 0;
            step = 1;
            if (n.NodeKind == NodeKind.ForLoop)
                return plan.Index.HasInputConnection(n.Id, "loop_count")
                    ? Whole(plan, n, "loop_count", 1) : Math.Max(1, n.LoopCount);
            if (n.NodeKind == NodeKind.WhileLoop)
            {
                if (n.WhileLoopMode == WhileLoopMode.Infinite) return null;
                return plan.Index.HasInputConnection(n.Id, "max_iterations")
                    ? Whole(plan, n, "max_iterations", 1) : n.MaxIterations > 0 ? n.MaxIterations : 10000;
            }
            if (n.NodeKind == NodeKind.ForEachLoop)
            {
                if (plan.Index.HasInputConnection(n.Id, "items")) return null;
                return ArrayValue.Parse(n.ArrayKind ?? PinKind.StringArray,
                    n.ValueInputs?.GetValueOrDefault("items") ?? "[]").Count;
            }

            int? Bound(int i)
            {
                var arg = IterationCatalog.RangeInputs[i];
                return plan.Index.HasInputConnection(n.Id, arg.Name) ? Whole(plan, n, arg.Name, 0) :
                    (int)(n.NumericInputs?.GetValueOrDefault(arg.Name, arg.Initial) ?? arg.Initial);
            }
            if (Bound(0) is int start && Bound(1) is int last && Bound(2) is int stride && stride != 0)
            {
                first = start;
                step = stride;
                return IterationCatalog.Count(first, last, step);
            }
            step = 0;
            return null;
        }

        private void Join(Frame frame, GraphRuntimeNode node, State initial, Action<string?, State> route)
        {
            // Fork every worker from the same snapshot, not the previous
            // worker's result. Only a completed join reaches Completed.
            var merged = new HashSet<State> { initial with { Pressed = 0 } };
            bool handlesFailure = FlowSemantics.Edge(frame.Plan, node.Id, MultiThreadNodeViewModel.FailedPinName) != null;
            bool trackFailure = handlesFailure || frame.History != null;
            var interrupted = trackFailure ? new WorkerHistory(initial.Gates) : null;
            int before = _inputVersion;
            bool started = false;
            bool mayWait = false, mayHold = false;
            foreach (int port in FlowSemantics.Workers(frame.Plan, node))
            {
                started = true;
                var key = (frame.Scope, node.Id, port);
                if (!_workers.TryGetValue(key, out int scope)) _workers.Add(key, scope = _workers.Count + 1);
                var history = trackFailure ? new WorkerHistory(initial.Gates, frame.Depth + 1) : null;
                var outcomes = Follow(frame with { Scope = scope, Stop = null, History = history, Blocks = new FlowFrames() }, node, MultiThreadNodeViewModel.ThreadOutputPinName(port),
                    initial with { Pressed = 0 });
                if (interrupted != null && history != null)
                {
                    // One actual fault or write conflict is needed. Every
                    // other worker may be anywhere along its own prefix.
                    bool conflict = MayConflict(frame.Plan, initial.Entries, interrupted, history);
                    var combinations = new WorkerHistory(initial.Gates);
                    combinations.Actions.UnionWith(interrupted.Actions);
                    combinations.Actions.UnionWith(history.Actions);
                    combinations.Terminals.UnionWith(interrupted.Terminals);
                    combinations.Terminals.UnionWith(history.Terminals);
                    foreach (var left in interrupted.Prefixes)
                    foreach (var right in history.Prefixes)
                    {
                        Charge();
                        var gates = left.Join(initial.Gates, right);
                        combinations.Prefixes.Add(gates);
                        if (conflict || interrupted.Faults.Contains(left) || history.Faults.Contains(right))
                            combinations.Faults.Add(gates);
                    }
                    interrupted = combinations;
                }
                bool waits = outcomes.Any(s => s.Signal == FlowSignal.Waiting);
                bool holds = outcomes.Any(s => s.Signal == FlowSignal.Normal && !s.Held.IsZero);
                if (waits && mayHold || holds && mayWait)
                    throw new UnsafePath(Label(node) + "（并行等待期间按住输入）");
                mayWait |= waits;
                mayHold |= holds;

                var combined = new HashSet<State>();
                foreach (var left in merged)
                foreach (var right in outcomes)
                {
                    Charge();
                    if (right.Signal != FlowSignal.Normal) continue;
                    var pressed = left.Pressed | right.Pressed;
                    combined.Add(new(left.Gates.Join(initial.Gates, right.Gates),
                        (left.Held & right.Held) | pressed, pressed, left.Sent || right.Sent, Written: initial.Written,
                        Entries: left.Entries | right.Entries));
                }
                merged = combined;
            }
            foreach (var path in merged)
                route(MultiThreadNodeViewModel.CompletedPinName, path with { Pressed = path.Pressed | (initial.Pressed & path.Held) });
            if (mayWait) route(null, initial with { Signal = FlowSignal.Waiting });
            if (!started || interrupted == null) return;
            frame.History?.Prefixes.UnionWith(interrupted.Prefixes);
            frame.History?.Actions.UnionWith(interrupted.Actions);
            foreach (var gates in interrupted.Faults)
            {
                // Failure unwinds worker holds but must not assume inherited
                // inputs were released. Gate history, unlike outputs, survives.
                if (handlesFailure)
                    route(MultiThreadNodeViewModel.FailedPinName, initial with
                    {
                        Gates = gates, Sent = initial.Sent || _inputVersion != before
                    });
                else frame.History?.Faults.Add(gates);
            }
        }

        private static bool? WaitCondition(GraphExecutionPlan plan, GraphRuntimeNode node, IndexCursor? indices) =>
            plan.Index.HasInputConnection(node.Id, "condition") ? ConstantFlag(plan, node, "condition", indices) :
                bool.TryParse(node.ValueInputs?.GetValueOrDefault("condition"), out bool yes) && yes;

        private static string Label(GraphRuntimeNode n) => string.IsNullOrWhiteSpace(n.Title) ? n.NodeKind.ToString() : n.Title;

        private static bool Sends(GraphExecutionPlan plan, GraphRuntimeNode n) => n.NodeKind switch
        {
            NodeKind.Keyboard => !string.IsNullOrWhiteSpace(n.Key),
            NodeKind.KeyChord => !string.IsNullOrWhiteSpace(n.Text),
            NodeKind.MouseClick or NodeKind.MouseMove => n.HasManualPosition || plan.Index.HasInputConnection(n.Id, "position"),
            NodeKind.ScrollWheel => true,
            _ => false
        };

        private static BigInteger UpdateHolds(GraphRuntimeNode n, BigInteger held)
        {
            static BigInteger MouseBit(MouseButton button) => BigInteger.One << (256 + (int)button);
            if (n.NodeKind == NodeKind.ScrollWheel)
            {
                var middle = MouseBit(MouseButton.Middle);
                return n.ScrollAction switch
                {
                    ScrollWheelAction.Press => held | middle,
                    ScrollWheelAction.Release => held & ~middle,
                    _ => held
                };
            }
            if (n.OperationMode == PressReleaseMode.Click || n.NodeKind == NodeKind.MouseMove) return held;
            BigInteger bits = BigInteger.Zero;
            if (n.NodeKind == NodeKind.MouseClick) bits = MouseBit(n.MouseButton);
            else if (n.NodeKind == NodeKind.Keyboard) bits = BigInteger.One << KeyboardKeys.PhysicalKey(n.Key);
            else if (KeyboardKeys.ParseChord(n.Text, out var keys) == null)
                foreach (var k in keys) bits |= BigInteger.One << KeyboardKeys.PhysicalKey(k);
            return n.OperationMode == PressReleaseMode.Press ? held | bits : held & ~bits;
        }

        private static bool UnboundedWait(GraphExecutionPlan plan, GraphRuntimeNode node, IndexCursor? indices)
        {
            if (node.NodeKind == NodeKind.ShowMessage) return true;
            if (node.NodeKind == NodeKind.WaitUntil)
            {
                if (Whole(plan, node, WaitInputs.Timeout, 5000) is > 0) return false;
                return WaitCondition(plan, node, indices) != true;
            }
            if (!WaitInputs.IsWait(node.NodeKind)) return false;
            return plan.Index.HasInputConnection(node.Id, WaitInputs.Timeout)
                ? Number(plan, node, WaitInputs.Timeout) is not > 0
                : WaitInputs.TimeoutOrDefault(node.Number) == 0;
        }

    }
}
