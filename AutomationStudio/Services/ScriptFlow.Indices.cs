using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    // A direct comparison of a monotone index to a literal is constant until
    // the next crossing. Record that boundary on the loop which owns the pin.
    // A repeated gate state can skip cycles only *inside* this interval.
    private sealed class IndexCursor(IndexCursor? parent, string loop, int first, int step)
    {
        private IndexCursor? Parent => parent;
        private string Loop => loop;
        private long _pass;
        internal long NextChange { get; private set; } = long.MaxValue;
        internal long Value => first + _pass * step;

        internal bool Begin(long pass)
        {
            _pass = pass;
            if (pass < NextChange) return false;
            NextChange = long.MaxValue;
            return true;
        }

        internal void Watch(double other)
        {
            // Recheck at the element just before a non-integral crossing and
            // again immediately after equality. This covers ==, !=, and both
            // directions, also when a negative step skips the literal.
            double distance = (other - Value) / step;
            if (!(distance >= 0 && distance <= uint.MaxValue)) return;
            long next = _pass + Math.Max(1L, (long)Math.Floor(distance));
            if (next < int.MaxValue) NextChange = Math.Min(NextChange, next);
        }

        internal static IndexCursor? SourceOf(IndexCursor? cursor, GraphExecutionPlan plan,
            GraphRuntimeNode node, string pin)
        {
            if (cursor == null || !plan.Index.HasInputConnection(node.Id, pin)) return null;
            var source = Source(plan, node, pin, out var output);
            if (source?.NodeKind == NodeKind.IntegerToFloat)
                source = Source(plan, source, "input", out output);
            if (source == null || output != "index" || !IterationCatalog.IsLoop(source.NodeKind)) return null;
            for (var active = cursor; active != null; active = active.Parent)
                if (active.Loop == source.Id) return active;
            return null;
        }
    }
}
