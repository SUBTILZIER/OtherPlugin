using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Nodes;

namespace AutomationStudioWpf.Interaction;

/// <summary>Snapshot search; never reevaluate a pin or invoke a node to find its value.</summary>
internal static class GraphNodeSearch
{
    internal static List<NodeBaseViewModel> Find(IEnumerable<NodeBaseViewModel> nodes, NodeRegistry registry, string text,
        IReadOnlyCollection<GraphCommentFrame>? frames = null)
    {
        string[] words = text.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        string query = text.Trim();
        // Prefer the whole query after applying state filters. Otherwise a title
        // like "等待 002" ties with "等待 001" if the latter's number is N002.
        return nodes.Select(n => (Node: n, Score: Rank(n, registry, words, frames)))
            .Where(match => match.Score >= 0)
            .OrderBy(match => string.Equals(query, match.Node.NodeNumber, StringComparison.OrdinalIgnoreCase) ? 0
                : string.Equals(query, match.Node.Title, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(match => match.Score)
            .ThenBy(match => match.Node.Y).ThenBy(match => match.Node.X)
            .Select(match => match.Node).ToList();
    }

    private static int Rank(NodeBaseViewModel node, NodeRegistry registry, string[] words, IReadOnlyCollection<GraphCommentFrame>? frames)
    {
        int score = 0;
        foreach (var word in words)
        {
            bool Contains(string? value) => value?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
            if (word is "断点" or "已禁用" or "纯运算" or "有注释")
            {
                if (!(word switch
                {
                    "断点" => node.Breakpoint, "已禁用" => node.Disabled,
                    "纯运算" => NodeTraits.IsPure(node.NodeKind),
                    _ => node.Annotation is not null || frames?.Any(f => f.Includes(node)) == true,
                })) return -1;
                continue;
            }
            if (string.Equals(node.NodeNumber, word, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(node.Title, word, StringComparison.OrdinalIgnoreCase)) continue;
            if (Contains(node.Title) || Contains(node.NodeNumber) || Contains(node.NodeTypeKey)) score += 1;
            else if (Contains(node.Description) || Contains(node.Annotation?.Text) ||
                     frames?.Any(f => f.Includes(node) && Contains(f.Text)) == true ||
                     node is VariableNodeViewModel variable && (Contains(variable.Binding.Name) ||
                         Contains(VariableBinding.TypeLabel(variable.Binding.Type))) ||
                     node is ValueToolNodeViewModel tool && (Contains(tool.Pattern) ||
                         tool.Fields.Any(f => !tool.Connected(f.Name) && Contains(tool.Default(f.Name)))) ||
                     node is NumberNodeViewModel number && number.Spec.Arguments.Any(a =>
                         !number.Connected(a.Name) && Contains(number.DefaultText(a.Name)))) score += 2;
            else if (registry.TryGetDefinition(node.NodeKind, out var spec) && NodePaletteController.MatchesFilter(spec, word))
                score += 3;
            else if (node.InputPins.Concat(node.OutputPins).Any(p => p.IsData && (Contains(p.Label) || Contains(p.RuntimeValue))))
                score += 4;
            else return -1;
        }
        return score;
    }
}
