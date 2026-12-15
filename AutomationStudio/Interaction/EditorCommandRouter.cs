using System.Windows.Input;

namespace AutomationStudioWpf.Interaction;

/// <summary>The browser and canvas intentionally share clipboard gestures, never focus.</summary>
public sealed class EditorCommandRouter
{
    private readonly Dictionary<ShortcutGesture, EditorShortcutAction> _canvas = [];
    private readonly Dictionary<ShortcutGesture, EditorShortcutAction> _assets = [];

    public enum FocusTarget { Inspector, GraphList, ContentBrowser, Log }

    public EditorCommandRouter() => Configure(ShortcutBindingService.CreateDefaults());

    public void Configure(IReadOnlyDictionary<string, string> settings)
    {
        _assets.Clear();
        _canvas.Clear();
        foreach (var definition in ShortcutBindingService.Definitions)
        {
            if (!settings.TryGetValue(definition.Action.ToString(), out string? text) ||
                !ShortcutBindingService.TryParse(text, out var key) || key is null)
                continue;

            switch (definition.Action)
            {
                case EditorShortcutAction.CopyContent or EditorShortcutAction.PasteContent or
                    EditorShortcutAction.DeleteContent or EditorShortcutAction.RenameContent or EditorShortcutAction.ShowScriptProperties:
                    _assets.TryAdd(key, definition.Action);
                    break;
                case EditorShortcutAction.ExtractFunction or EditorShortcutAction.DuplicateNodes or EditorShortcutAction.DeleteAndReconnect or
                    EditorShortcutAction.ToggleDisabled or EditorShortcutAction.CommentSelection or
                    EditorShortcutAction.ToggleBreakpoint or EditorShortcutAction.RunFromSelection or
                    EditorShortcutAction.CopyNodes or EditorShortcutAction.PasteNodes or EditorShortcutAction.DeleteNodes or
                    EditorShortcutAction.AddNode or EditorShortcutAction.SelectAllNodes or EditorShortcutAction.AlignHorizontal or
                    EditorShortcutAction.AlignVertical or EditorShortcutAction.AutoArrange or EditorShortcutAction.FitGraph or EditorShortcutAction.ResetZoom or
                    EditorShortcutAction.ResetView or EditorShortcutAction.Undo or EditorShortcutAction.Redo:
                    _canvas.TryAdd(key, definition.Action);
                    break;
                default:
                    _canvas.TryAdd(key, definition.Action);
                    _assets.TryAdd(key, definition.Action);
                    break;
            }
        }

        if (_canvas.GetValueOrDefault(new(Key.Y, ModifierKeys.Control)) == EditorShortcutAction.Redo)
            _canvas.TryAdd(new(Key.Z, ModifierKeys.Control | ModifierKeys.Shift), EditorShortcutAction.Redo);
    }

    public EditorShortcutAction? Resolve(Key key, ModifierKeys modifiers, bool browser)
    {
        var bindings = browser ? _assets : _canvas;
        return bindings.TryGetValue(new ShortcutGesture(key, modifiers), out var action) ? action : null;
    }

    public bool TryGetFocusTarget(Key key, ModifierKeys modifiers, out FocusTarget target)
    {
        FocusTarget? resolved = Resolve(key, modifiers, false) switch
        {
            EditorShortcutAction.FocusInspector => FocusTarget.Inspector,
            EditorShortcutAction.FocusGraphList => FocusTarget.GraphList,
            EditorShortcutAction.FocusContentBrowser => FocusTarget.ContentBrowser,
            EditorShortcutAction.FocusLog => FocusTarget.Log,
            _ => null,
        };
        target = resolved.GetValueOrDefault();
        return resolved.HasValue;
    }
}
