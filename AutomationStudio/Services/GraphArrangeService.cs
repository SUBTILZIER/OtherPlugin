using System.Windows;
using AutomationStudioWpf.Graph;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Services;

/// <summary>
/// Plans positions only. Sort on the backing graph (including reroutes), never
/// on the geometry of a displayed path. Back-edges are retained, not rewritten.
/// </summary>
internal static class GraphArrangeService
{
    private const double Cell = NodeBaseViewModel.GridStep;
    private const double Gap = Cell * 3;

    public static Dictionary<NodeBaseViewModel, Point> Plan(GraphEditorService editor)
    {
        var selected = editor.Nodes.Where(n => n.IsSelected).ToArray();
        var nodes = selected.Length >= 2 ? selected : editor.Nodes.ToArray();
        var result = new Dictionary<NodeBaseViewModel, Point>();
        if (nodes.Length < 2) return result;

        var index = nodes.Select((node, i) => (node, i)).ToDictionary(p => p.node, p => p.i);
        var outgoing = nodes.Select(_ => new List<int>()).ToArray();
        var degree = new int[nodes.Length];
        foreach (var wire in editor.Connections)
        {
            if (index.TryGetValue(wire.SourcePin.Owner, out int from) &&
                index.TryGetValue(wire.TargetPin.Owner, out int to) && from != to)
            {
                outgoing[from].Add(to);
                degree[to]++;
            }
        }

        var levels = new int[nodes.Length];
        var processed = new bool[nodes.Length];
        var ready = new Queue<int>();
        var isolated = new List<NodeBaseViewModel>();
        for (int i = 0; i < nodes.Length; i++)
        {
            if (degree[i] != 0) continue;
            if (outgoing[i].Count == 0)
            {
                isolated.Add(nodes[i]);
                processed[i] = true;
            }
            else ready.Enqueue(i);
        }

        // For a cycle, pick the first unplaced node in stable graph order.
        int cursor = 0;
        while (true)
        {
            while (cursor < nodes.Length && processed[cursor]) cursor++;
            if (cursor == nodes.Length) break;
            int next = ready.Count > 0 ? ready.Dequeue() : cursor;
            if (processed[next]) continue;
            processed[next] = true;
            foreach (int target in outgoing[next])
            {
                if (processed[target]) continue;
                levels[target] = Math.Max(levels[target], levels[next] + 1);
                if (--degree[target] == 0) ready.Enqueue(target);
            }
        }

        var columns = nodes.Except(isolated).GroupBy(n => levels[index[n]]).OrderBy(g => g.Key)
            .Select(g => g.OrderBy(n => n.Y).ThenBy(n => index[n]).ToList()).ToList();
        double left = Snap(nodes.Min(n => n.X)), top = Snap(nodes.Min(n => n.Y));
        double x = left;
        double StackHeight(List<NodeBaseViewModel> column) => column.Sum(n => Up(n.Height) + Gap);
        double height = columns.Count == 0 ? 0 : columns.Max(StackHeight);
        foreach (var column in columns)
        {
            double y = top + Snap((height - StackHeight(column)) / 2);
            foreach (var node in column)
            {
                result[node] = new Point(x, y);
                y += Up(node.Height) + Gap;
            }
            x += Up(column.Max(n => n.Width)) + Gap;
        }

        if (isolated.Count > 0)
        {
            int count = Math.Min(6, (int)Math.Ceiling(Math.Sqrt(isolated.Count)));
            double dx = Up(isolated.Max(n => n.Width)) + Gap;
            double dy = Up(isolated.Max(n => n.Height)) + Gap;
            for (int i = 0; i < isolated.Count; i++)
                result[isolated[i]] = new Point(left + (i % count) * dx, top + height + (i / count) * dy);
        }

        if (nodes.Length < editor.Nodes.Count)
        {
            // Keep a selected block together and clear of fixed nodes.
            var box = new Rect(left, top, result.Max(pair => pair.Value.X + pair.Key.Width) - left,
                result.Max(pair => pair.Value.Y + pair.Key.Height) - top);
            foreach (var fixedNode in editor.Nodes.Where(n => !index.ContainsKey(n)).OrderBy(n => n.Y))
            {
                if (box.IntersectsWith(new Rect(fixedNode.X, fixedNode.Y, fixedNode.Width, fixedNode.Height)))
                    box.Y = Up(fixedNode.Y + fixedNode.Height) + Gap;
            }
            if (box.Y != top)
                foreach (var node in nodes)
                    result[node] += new Vector(0, box.Y - top);
        }
        return result;
    }

    private static double Snap(double value) => Math.Round(value / Cell) * Cell;
    private static double Up(double value) => Math.Ceiling(value / Cell) * Cell;
}
