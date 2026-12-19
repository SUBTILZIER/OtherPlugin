using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

internal static class NumericSourceBuilder
{
    // No runtime calls while painting an inspector. In particular never draw
    // another sample, poll the filesystem or infer values from an inactive leg.
    internal static (bool Random, string? RequiresRun) PreviewSources(GraphEditorService editor, NodeBaseViewModel root)
    {
        bool random = false;
        var visited = new HashSet<NodeBaseViewModel>();
        var edges = editor.Connections.Where(c => c.SourcePin.IsData).ToLookup(c => c.TargetPin.Owner);
        var queue = new Queue<NodeBaseViewModel>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out var node) && visited.Count < 128)
        {
            if (!visited.Add(node)) continue;
            if (node is not RerouteNodeViewModel && !NodeTraits.IsPure(node.NodeKind)) return (random, node.Title);
            random |= NodeTraits.IsRandomSource(node.NodeKind);
            foreach (var wire in edges[node])
            {
                if (node is ValueToolNodeViewModel { Parsed: { Error:null } pattern } &&
                    !pattern.Names.Any(n=>TextPattern.Pin(n)==wire.TargetPin.Name)) continue;
                // A conditional data input may be skipped. Only its selector
                // is definitely required; the preview will check the chosen leg.
                if (node.NodeKind is NodeKind.SelectInteger or NodeKind.SelectFloat or NodeKind.SelectText
                    or NodeKind.SelectBoolean or NodeKind.SelectPoint or NodeKind.SelectColor or NodeKind.SelectRect
                    or NodeKind.SelectDate or NodeKind.SelectImage or NodeKind.SelectWindowValue or NodeKind.SelectArray &&
                    wire.TargetPin.Name != "condition") continue;
                queue.Enqueue(wire.SourcePin.Owner);
            }
        }
        return (random,null);
    }

    internal static (string Pin, int Lower, int Upper)? Suggest(NodeBaseViewModel? target) => target switch
    {
        DelayNodeViewModel delay => ("delay_ms", delay.DelayMs / 2,
            (int)Math.Min(int.MaxValue, delay.DelayMs == 0 ? 500 : delay.DelayMs + Math.Max(1L, delay.DelayMs / 2L))),
        ForLoopNodeViewModel loop => ("loop_count", 1, Math.Max(2, loop.LoopCount)),
        _ => null,
    };

    internal static void ConfigureForInput(NumberNodeViewModel source, PinViewModel input)
    {
        if (!input.IsInput || !input.IsData) return;
        int Center() => input.Owner switch
        {
            FindImageNodeViewModel find => WaitInputs.ThresholdOrDefault(find.SimilarityThresholdPercent),
            CommonNodeViewModel wait => WaitInputs.ThresholdOrDefault(wait.Number3),
            _ => 80,
        };
        static (int, int) Around(int value, int minimum) =>
            (Math.Max(minimum, value / 2), (int)Math.Min(int.MaxValue, Math.Max(minimum + 1L, value + Math.Max(1L, value / 2L))));
        (int Low, int High)? bounds = (input.Owner, input.Name) switch
        {
            (FindImageNodeViewModel or CommonNodeViewModel, WaitInputs.Threshold) =>
                (Math.Max(1, Center() - 5), Math.Min(100, Center() + 5)),
            (CommonNodeViewModel wait, WaitInputs.Timeout) => Around(wait.TimeoutMs > 0 ? wait.TimeoutMs : 5000, 1),
            (CommonNodeViewModel wait, WaitInputs.Interval) => Around(wait.IntervalMs, WaitInputs.MinimumInterval(wait.NodeKind)),
            (WhileLoopNodeViewModel loop, "max_iterations") => (1, Math.Max(2, loop.MaxIterations)),
            (NumberNodeViewModel { NodeKind: NodeKind.RandomChance }, "chance") => (0, 100),
            (NumberNodeViewModel, "step") => (1, 10),
            _ when Suggest(input.Owner) is { } suggested && input.Name == suggested.Pin =>
                (suggested.Lower, suggested.Upper),
            _ => null,
        };
        if (bounds is not { } range) return;
        if (source.IsLiteral)
        {
            double value = (input.Owner, input.Name) switch
            {
                (DelayNodeViewModel d, _) => d.DelayMs,
                (ForLoopNodeViewModel f, _) => f.LoopCount,
                (WhileLoopNodeViewModel w, _) => w.MaxIterations,
                (CommonNodeViewModel w, WaitInputs.Interval) => w.IntervalMs,
                (CommonNodeViewModel w, WaitInputs.Timeout) => w.TimeoutMs,
                (_, WaitInputs.Threshold) => Center(),
                _ => double.NaN,
            };
            if (double.IsFinite(value)) source.TrySetDefault("literal", value);
            return;
        }
        if (source.NodeKind is not (NodeKind.RandomInteger or NodeKind.RandomFloat or NodeKind.RandomSteppedInteger)) return;
        source.TrySetDefault("min", range.Low);
        source.TrySetDefault("max", range.High);
        if (source.NodeKind == NodeKind.RandomSteppedInteger)
            source.TrySetDefault("step", Math.Max(1, (range.High - range.Low) / 10));
    }

    internal static NodeBaseViewModel? Source(GraphEditorService editor, NodeBaseViewModel target, string pin) =>
        SourcePin(editor, target, pin)?.Owner;

    internal static PinViewModel? SourcePin(GraphEditorService editor, NodeBaseViewModel target, string pin)
    {
        var source = editor.Connections.FirstOrDefault(c => c.TargetPin.Owner == target && c.TargetPin.Name == pin)?.SourcePin;
        if (source?.Owner is not RerouteNodeViewModel) return source;
        var visited = new HashSet<NodeBaseViewModel>();
        while (source.Owner is RerouteNodeViewModel && visited.Add(source.Owner))
        {
            var incoming = editor.Connections.FirstOrDefault(c => c.TargetPin.Owner == source.Owner);
            if (incoming is null) break;
            source = incoming.SourcePin;
        }
        return source;
    }

    internal static NumberNodeViewModel? Attach(GraphEditorService editor, NodeFactory factory, NodeBaseViewModel target,
        NodeKind kind = NodeKind.RandomInteger)
    {
        if (kind is not (NodeKind.RandomFloat or NodeKind.RandomInteger or NodeKind.RandomSteppedInteger) ||
            !editor.Nodes.Contains(target) || Suggest(target) is not { } spec ||
            target.FindPin(spec.Pin) is not { IsInput: true } input || Source(editor, target, spec.Pin) is not null ||
            kind == NodeKind.RandomFloat && input.Kind != PinKind.Float)
            return null;
        double x = Math.Max(0, target.X - 330), y = target.Y + target.Height + 48;
        var number = (NumberNodeViewModel)factory.CreateNode(kind, x, y);
        ConfigureForInput(number, input);
        number.Y = FreeRow(editor, number, y);
        var output = number.FindPin("value")!;
        if (!editor.CanConnect(output, input, out _)) return null;
        editor.RunBatchedEdit(() =>
        {
            editor.AddNode(number);
            editor.CreateConnection(output, input);
            editor.UpdatePinConnectionStates();
        });
        return number;
    }

    internal static bool OffersRounding(PinViewModel source, PinViewModel input,
        IReadOnlySet<NodeBaseViewModel>? blocked, bool startedAtSource) =>
        source is { IsOutput: true, Kind: PinKind.Float } && input is { IsInput: true, Kind: PinKind.Integer } &&
        source.Owner != input.Owner && blocked?.Contains(startedAtSource ? input.Owner : source.Owner) != true;

    internal static bool CanInsertRounding(GraphEditorService graph, PinViewModel source, PinViewModel input) =>
        graph.Nodes.Contains(source.Owner) && graph.Nodes.Contains(input.Owner) &&
        source.Owner.OutputPins.Contains(source) && input.Owner.InputPins.Contains(input) &&
        OffersRounding(source, input, graph.IncompatibleDataNodes(source), true);

    internal static NumberNodeViewModel? InsertRounding(GraphEditorService graph, NodeFactory factory,
        PinViewModel source, PinViewModel input, NodeKind kind)
    {
        if (kind is not (NodeKind.MathFloor or NodeKind.MathCeiling or NodeKind.MathRound or NodeKind.MathTruncate) ||
            !CanInsertRounding(graph, source, input)) return null;

        return (NumberNodeViewModel?)InsertConversion(graph, factory, source, input, kind);
    }

    // This is an editor gesture, not a graph-load normalization. Existing
    // direct wires remain valid and formatting placeholders keep the raw type.
    internal static NodeBaseViewModel? ConnectWithPromotion(GraphEditorService graph, NodeFactory factory,
        PinViewModel source, PinViewModel input)
    {
        if (!graph.CanConnect(source, input, out string reason)) throw new InvalidOperationException(reason);
        NodeKind? conversion = input.Owner is RerouteNodeViewModel || input.Owner.NodeKind == NodeKind.FormatText
            || ArrayPinInference.CanInfer(source, input) ? null : (source.Kind, input.Kind) switch
        {
            (PinKind.Integer, PinKind.Float) => NodeKind.IntegerToFloat,
            (PinKind.Integer, PinKind.String) => NodeKind.IntegerToText,
            (PinKind.Float, PinKind.String) => NodeKind.FloatToText,
            _ => null
        };
        if (conversion is { } kind)
            return InsertConversion(graph, factory, source, input, kind)
                ?? throw new InvalidOperationException("转换目标已改变，请重新连接。");
        graph.CreateConnection(source, input);
        return null;
    }

    internal static NodeBaseViewModel? InsertConversion(GraphEditorService graph, NodeFactory factory,
        PinViewModel source, PinViewModel input, NodeKind kind)
    {
        if (!graph.Nodes.Contains(source.Owner) || !graph.Nodes.Contains(input.Owner) ||
            !source.Owner.OutputPins.Contains(source) || !input.Owner.InputPins.Contains(input) ||
            source.Owner == input.Owner || graph.IncompatibleDataNodes(source)?.Contains(input.Owner) == true)
            return null;
        var node = factory.CreateNode(kind, 0, 0);
        var incoming = node.InputPins.First();
        var outgoing = node.FindPin("value")!;
        if (!graph.CanConnect(source, incoming, out _) || !graph.CanConnect(outgoing, input, out _)) return null;

        var from = ConnectionSplinePlanner.GetAbsolutePinAnchor(source);
        var to = ConnectionSplinePlanner.GetAbsolutePinAnchor(input);
        node.X = Math.Max(0, (from.X + to.X - node.Width) / 2);
        double desired = Math.Max(0, (from.Y + to.Y) / 2 - node.GetPinAnchor(incoming).Y);
        node.Y = FreeRow(graph, node, desired);
        graph.RunBatchedEdit(() =>
        {
            graph.AddNode(node);
            graph.CreateConnection(source, incoming);
            graph.CreateConnection(outgoing, input);
            graph.UpdatePinConnectionStates();
        });
        return node;
    }

    internal static double FreeRow(GraphEditorService graph, NodeBaseViewModel node, double y)
    {
        var obstacles = graph.Nodes.Where(n => n.X + n.Width > node.X - 28 && n.X < node.X + node.Width + 28).ToList();
        bool Free(double candidate) => candidate >= 0 && obstacles.All(n =>
            n.Y + n.Height + 32 <= candidate || n.Y >= candidate + node.Height + 32);
        if (Free(y)) return y;
        // Consider only the edges of intersecting cards. The nearest free row
        // also handles backwards wires and arbitrarily tall neighbouring nodes.
        foreach (double edge in obstacles.SelectMany(n => new[] { n.Y + n.Height + 32, n.Y - node.Height - 32 })
                     .OrderBy(edge => Math.Abs(y - edge)))
            if (Free(edge)) return edge;
        return obstacles.Max(n => n.Y + n.Height) + 40;
    }
}
