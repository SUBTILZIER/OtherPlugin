using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

/// <summary>Single-command edits for common formatting workflows.</summary>
internal static class FormatActions
{
    internal static bool CanLog(GraphEditorService editor, NodeBaseViewModel find) =>
        find.NodeKind is NodeKind.FindImage or NodeKind.WaitImage &&
        !editor.Connections.Any(w => w.SourcePin.Owner == find && w.SourcePin.IsExecution);

    internal static ValueToolNodeViewModel? FromImage(GraphEditorService editor, NodeFactory factory, NodeBaseViewModel find)
    {
        if (!editor.Nodes.Contains(find) || find.NodeKind is not (NodeKind.FindImage or NodeKind.WaitImage)) return null;
        bool log = CanLog(editor, find);
        var format = (ValueToolNodeViewModel)factory.CreateNode(NodeKind.FormatText, find.X + find.Width + 90, find.Y + 145);
        format.ChangePattern(TextPattern.ImageExample);
        format.Y = NumericSourceBuilder.FreeRow(editor, format, format.Y);
        editor.RunBatchedEdit(() =>
        {
            editor.AddNode(format);
            editor.CreateConnection(find.FindPin("result")!, format.FindPin("arg_x")!);
            editor.CreateConnection(find.FindPin("center")!, format.FindPin("arg_y")!);
            if (log)
            {
                var print = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, format.X + format.Width + 90, find.Y);
                print.Y = NumericSourceBuilder.FreeRow(editor, print, print.Y);
                editor.AddNode(print);
                editor.CreateConnection(find.FindPin("exec_out")!, print.FindPin("exec_in")!);
                editor.CreateConnection(format.FindPin("value")!, print.FindPin("message")!);
            }
            editor.UpdatePinConnectionStates();
        });
        return format;
    }

    internal static ValueToolNodeViewModel? ForLog(GraphEditorService editor, NodeFactory factory, PrintLogNodeViewModel log)
    {
        if (!editor.Nodes.Contains(log) || NumericSourceBuilder.Source(editor, log, "message") is not null ||
            log.Message.Length > TextPattern.MaxLength) return null;
        var tool = (ValueToolNodeViewModel)factory.CreateNode(NodeKind.FormatText,
            Math.Max(0, log.X - 406), log.Y + log.Height + 64);
        if (log.Message.Length > 0) tool.ChangePattern(log.Message);
        tool.Y = NumericSourceBuilder.FreeRow(editor, tool, tool.Y);
        editor.RunBatchedEdit(() =>
        {
            editor.AddNode(tool);
            editor.CreateConnection(tool.FindPin("value")!, log.FindPin("message")!);
            editor.UpdatePinConnectionStates();
        });
        return tool;
    }

    // Convert a concat in place without changing the resulting string. Preserve the
    // original per-pin defaults, identity, annotations, reroutes and every consumer.
    internal static ValueToolNodeViewModel? ConvertConcat(GraphEditorService editor, CommonNodeViewModel concat)
    {
        if (concat.NodeKind != NodeKind.StringConcat || !editor.Nodes.Contains(concat) ||
            concat.InputPins.Count > TextPattern.MaxArguments) return null;

        var map = new Dictionary<PinViewModel, string>();
        foreach (var pin in concat.InputPins) map.Add(pin, TextPattern.NextName(map.Values));
        string pattern = string.Concat(map.Values.Select(name => "{" + name + "}"));
        var inputs = map.ToDictionary(p => TextPattern.Pin(p.Value), p => concat.GetVariadicInputDefault(p.Key.Name));
        var format = new ValueToolNodeViewModel(concat.Id, ValueToolCatalog.Find(NodeKind.FormatText)!, pattern, inputs)
        {
            X = concat.X,
            Y = concat.Y,
            Annotation = concat.Annotation,
        };
        if (concat.Title != Interaction.NodePresentationCatalog.Get(NodeKind.StringConcat).DisplayName)
            format.Title = concat.Title;
        var links = editor.Connections.Where(c => c.SourcePin.Owner == concat || c.TargetPin.Owner == concat)
            .Select(c => (
                Source: c.SourcePin.Owner == concat ? format.FindPin("value")! : c.SourcePin,
                Target: c.TargetPin.Owner == concat ? format.FindPin(TextPattern.Pin(map[c.TargetPin]))! : c.TargetPin))
            .ToArray();
        editor.RunBatchedEdit(() =>
        {
            editor.RemoveNode(concat);
            editor.AddNode(format);
            foreach (var link in links) editor.CreateConnection(link.Source, link.Target);
            editor.UpdatePinConnectionStates();
        });
        return format;
    }

    internal static void DropUnused(GraphEditorService editor, ValueToolNodeViewModel tool)
    {
        if (!editor.Nodes.Contains(tool) || !tool.Unused.Any()) return;
        var removed = tool.Unused.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        editor.RunBatchedEdit(() =>
        {
            editor.RemoveConnections(editor.Connections
                .Where(w => w.TargetPin.Owner == tool && removed.Contains(w.TargetPin.Name)));
            tool.ChangePattern(tool.Pattern, dropUnused: true);
            editor.UpdatePinConnectionStates();
            editor.NotifyMetadataChanged();
        });
    }
}
