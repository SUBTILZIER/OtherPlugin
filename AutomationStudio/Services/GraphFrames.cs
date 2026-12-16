using System.Windows;
using AutomationStudioWpf.Graph;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Services;

[Flags]
internal enum FrameHandle { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Title = 16, Draw = 32 }

internal static class GraphFrames
{
    internal static readonly string[] Brushes =
        ["NodeLogicBrush", "EditorVectorPinBrush", "NodeEntryBrush", "NodeLogBrush", "NodeNoticeBrush", "EditorSelectedAccentBrush"];
    internal static readonly string[] Colors = ["紫罗兰", "湖蓝", "青绿", "琥珀", "玫红", "主题色"];

    // Old projects store one annotation on every member. Keep those bytes
    // unchanged until that particular frame is edited for the first time.
    internal static IEnumerable<GraphCommentFrame> All(IEnumerable<NodeBaseViewModel> nodes,
        IEnumerable<GraphCommentFrame>? frames)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (frames is not null)
            foreach (var frame in frames)
                if (frame is { Valid: true } && ids.Add(frame.Id)) yield return frame;
        foreach (var group in nodes.Where(n => !string.IsNullOrEmpty(n.Annotation?.Id)).GroupBy(n => n.Annotation!.Id))
        {
            if (!ids.Add(group.Key)) continue;
            var rect = Enclose(group, []);
            yield return new(group.Key, group.First().Annotation!.Text, rect.X, rect.Y, rect.Width, rect.Height);
        }
    }
    internal static IEnumerable<GraphCommentFrame> All(GraphEditorService graph) => All(graph.Nodes, graph.Frames);

    internal static Rect Enclose(IEnumerable<NodeBaseViewModel> nodes, IEnumerable<GraphCommentFrame> frames)
    {
        Rect bounds = Rect.Empty;
        foreach (var n in nodes)
            bounds.Union(new Rect(n.X, n.Y - (n.Disabled || n.Breakpoint ? 32 : 0),
                n.Width, n.Height + (n.Disabled || n.Breakpoint ? 32 : 0)));
        foreach (var f in frames) bounds.Union(f.Bounds);
        if (bounds.IsEmpty) return Rect.Empty;
        return new(bounds.X - 22, bounds.Y - 68, Math.Max(GraphCommentFrame.MinWidth, bounds.Width + 44),
            Math.Max(GraphCommentFrame.MinHeight, bounds.Height + 90));
    }

    internal static GraphCommentFrame New(Rect area, int tone = 0, string title = "注释") =>
        new(Guid.NewGuid().ToString("N"), title, area.X, area.Y,
            Math.Max(GraphCommentFrame.MinWidth, area.Width), Math.Max(GraphCommentFrame.MinHeight, area.Height), tone);

    internal static string UniqueTitle(GraphEditorService graph, string stem)
    {
        var used = All(graph).Select(f => f.Text).ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(stem)) return stem;
        int n = 2;
        while (used.Contains($"{stem} {n}")) n++;
        return $"{stem} {n}";
    }

    internal static GraphCommentFrame Wrap(GraphEditorService graph, IReadOnlyCollection<NodeBaseViewModel> selected,
        Rect? marquee, Point cursor)
    {
        var frames = All(graph).ToArray();
        var membership = selected.ToHashSet();
        bool IncludesGroup(GraphCommentFrame group)
        {
            if (group.Id == graph.SelectedFrameId || marquee?.Contains(group.Bounds) == true) return true;
            var inside = graph.Nodes.Where(group.Includes).ToArray();
            return inside.Length != 0 && inside.All(membership.Contains);
        }
        var nested = frames.Where(IncludesGroup).ToArray();
        var area = Enclose(selected, nested);
        if (marquee is { Width: >= 20, Height: >= 20 } bounds) area.Union(bounds);
        if (area.IsEmpty) area = new Rect(cursor.X - 180, cursor.Y - 100, 360, 200);
        int tone = nested.Length == 0 ? 0 : (nested.Max(c => c.Tone) + 1) % Brushes.Length;
        return New(area, tone, UniqueTitle(graph, nested.Length > 0 ? "分组" : "注释"));
    }

    internal static GraphCommentFrame? Find(GraphEditorService graph, string? id) =>
        id is null ? null : All(graph).FirstOrDefault(f => f.Id == id);

    internal static void Put(GraphEditorService graph, GraphCommentFrame frame)
    {
        if (!frame.Valid) throw new ArgumentException("注释框尺寸无效。");
        for (int i = 0; i < graph.Frames.Count; i++)
            if (graph.Frames[i].Id == frame.Id)
            {
                if (graph.Frames[i] != frame) graph.Frames[i] = frame;
                return;
            }
        graph.Frames.Add(frame);
        foreach (var node in graph.Nodes.Where(n => n.Annotation?.Id == frame.Id)) node.Annotation = null;
    }

    internal static void Remove(GraphEditorService graph, string id)
    {
        foreach (var frame in graph.Frames.Where(f => f.Id == id).ToArray()) graph.Frames.Remove(frame);
        foreach (var node in graph.Nodes.Where(n => n.Annotation?.Id == id)) node.Annotation = null;
        if (graph.SelectedFrameId == id) graph.SelectedFrameId = null;
    }

    internal static (GraphCommentFrame? Frame, FrameHandle Part) Hit(GraphEditorService graph, Point p, double zoom) =>
        Hit(All(graph).OrderBy(f => f.Width * f.Height).ToArray(), p, zoom);

    internal static (GraphCommentFrame? Frame, FrameHandle Part) Hit(IReadOnlyList<GraphCommentFrame> frontToBack, Point p, double zoom)
    {
        double tolerance = Math.Clamp(6 / zoom, 3, 16);
        foreach (var frame in frontToBack)
        {
            var area = frame.Bounds;
            if (!Rect.Inflate(area, tolerance, tolerance).Contains(p)) continue;
            double corner = Math.Clamp(13 / zoom, 12, 19);
            if (Math.Abs(area.Right - p.X) <= corner && Math.Abs(area.Bottom - p.Y) <= corner)
                return (frame, FrameHandle.Bottom | FrameHandle.Right);
            FrameHandle part = FrameHandle.None;
            if (Math.Abs(area.Left - p.X) <= tolerance) part |= FrameHandle.Left;
            if (Math.Abs(area.Right - p.X) <= tolerance) part |= FrameHandle.Right;
            if (Math.Abs(area.Top - p.Y) <= tolerance) part |= FrameHandle.Top;
            if (Math.Abs(area.Bottom - p.Y) <= tolerance) part |= FrameHandle.Bottom;
            if (part != FrameHandle.None) return (frame, part);
            if (p.Y < area.Y + GraphCommentFrame.Header) return (frame, FrameHandle.Title);
        }
        return (null, FrameHandle.None);
    }

    internal static Rect Resize(Rect original, FrameHandle part, Vector delta)
    {
        double left = original.Left, right = original.Right, top = original.Top, bottom = original.Bottom;
        if (part.HasFlag(FrameHandle.Left)) left = Math.Min(left + delta.X, right - GraphCommentFrame.MinWidth);
        if (part.HasFlag(FrameHandle.Right)) right = Math.Max(right + delta.X, left + GraphCommentFrame.MinWidth);
        if (part.HasFlag(FrameHandle.Top)) top = Math.Min(top + delta.Y, bottom - GraphCommentFrame.MinHeight);
        if (part.HasFlag(FrameHandle.Bottom)) bottom = Math.Max(bottom + delta.Y, top + GraphCommentFrame.MinHeight);
        return new Rect(left, top, right - left, bottom - top);
    }
}

/// <summary>Plan a gesture from a single immutable starting snapshot. Contained
/// nodes are collected once even if several inner frames cover the same node.</summary>
internal sealed class FrameTransform
{
    private readonly GraphEditorService _graph;
    private readonly GraphCommentFrame _origin;
    private readonly FrameHandle _part;
    private readonly GraphCommentFrame[] _frames;
    private readonly (NodeBaseViewModel Node, double X, double Y)[] _nodes;
    private readonly GraphCommentFrame[] _before;
    private readonly (NodeBaseViewModel Node, GraphAnnotation? Legacy)[] _legacy;
    internal string Id => _origin.Id;

    internal FrameTransform(GraphEditorService graph, GraphCommentFrame frame, FrameHandle part, bool frameOnly)
    {
        _graph = graph;
        _origin = frame;
        _part = part;
        bool carry = part == FrameHandle.Title && !frameOnly && frame.MoveContents;
        _before = graph.Frames.ToArray();
        _frames = carry ? GraphFrames.All(graph).Where(frame.Includes).ToArray() : [];
        _nodes = carry ? graph.Nodes.Where(frame.Includes).Select(n => (n, n.X, n.Y)).ToArray() : [];
        _legacy = graph.Nodes.Where(n => n.Annotation is not null).Select(n => (n, n.Annotation)).ToArray();
    }

    internal void Apply(Vector delta)
    {
        if (_part == FrameHandle.Title)
        {
            foreach (var (node, x, y) in _nodes) { node.X = x + delta.X; node.Y = y + delta.Y; }
            foreach (var inner in _frames) GraphFrames.Put(_graph, inner.Offset(delta));
            GraphFrames.Put(_graph, _origin.Offset(delta));
        }
        else GraphFrames.Put(_graph, _origin.WithBounds(GraphFrames.Resize(_origin.Bounds, _part, delta)));
    }

    internal void Cancel()
    {
        foreach (var (node, x, y) in _nodes) { node.X = x; node.Y = y; }
        _graph.Frames.Clear();
        foreach (var f in _before) _graph.Frames.Add(f);
        foreach (var (node, legacy) in _legacy) node.Annotation = legacy;
    }
}
