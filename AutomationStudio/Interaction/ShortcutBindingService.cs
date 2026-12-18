using System.Windows.Input;

namespace AutomationStudioWpf.Interaction;

public enum EditorShortcutAction
{
    SearchContent,
    FocusInspector,
    FocusGraphList,
    FocusContentBrowser,
    FocusLog,
    FitGraph,
    ResetZoom,
    ResetView,
    ToggleGraphSidebar,
    ToggleInspector,
    ToggleLog,
    Undo,
    Redo,
    CopyContent,
    PasteContent,
    DeleteContent,
    RenameContent,
    ShowScriptProperties,
    CopyNodes,
    PasteNodes,
    DeleteNodes,
    SaveAll,
    SaveCurrent,
    Compile,
    TrialRun,
    FocusMode,
    LocateContent,
    SearchGraph,
    AddNode,
    SelectAllNodes,
    AlignHorizontal,
    AlignVertical,
    AutoArrange,
    DuplicateNodes,
    ExtractFunction,
    CommentSelection,
    ToggleDisabled,
    DeleteAndReconnect,
    ToggleBreakpoint,
    StepDebug,
    PauseDebug,
    RunFromSelection,
}

public sealed record EditorShortcutDefinition(EditorShortcutAction Action, string DisplayName, string DefaultGesture);
public sealed record ShortcutGesture(Key Key, ModifierKeys Modifiers);

public static class ShortcutBindingService
{
    public static IReadOnlyList<EditorShortcutDefinition> Definitions { get; } =
    [
        new(EditorShortcutAction.SaveCurrent, "保存当前", "Ctrl+S"),
        new(EditorShortcutAction.SaveAll, "保存全部", "Ctrl+Shift+S"),
        new(EditorShortcutAction.Compile, "编译当前资产", "F7"),
        new(EditorShortcutAction.TrialRun, "试跑一次", "F5"),
        new(EditorShortcutAction.FocusMode, "专注画布", "F11"),
        new(EditorShortcutAction.SearchGraph, "查找图中节点", "Ctrl+Shift+F"),
        new(EditorShortcutAction.SearchContent, "搜索内容", "Ctrl+F"),
        new(EditorShortcutAction.LocateContent, "定位资产", "Ctrl+B"),
        new(EditorShortcutAction.FocusInspector, "聚焦属性", "Ctrl+1"),
        new(EditorShortcutAction.FocusGraphList, "聚焦图表列表", "Ctrl+2"),
        new(EditorShortcutAction.FocusContentBrowser, "聚焦内容浏览器", "Ctrl+3"),
        new(EditorShortcutAction.FocusLog, "聚焦日志", "Ctrl+4"),
        new(EditorShortcutAction.FitGraph, "画布全览", "F"),
        new(EditorShortcutAction.ResetZoom, "画布 100%", "0"),
        new(EditorShortcutAction.ResetView, "重置画布视图", "Ctrl+0"),
        new(EditorShortcutAction.ToggleGraphSidebar, "切换左栏", "Alt+1"),
        new(EditorShortcutAction.ToggleInspector, "切换属性", "Alt+2"),
        new(EditorShortcutAction.ToggleLog, "切换日志", "Alt+3"),
        new(EditorShortcutAction.Undo, "撤销", "Ctrl+Z"),
        new(EditorShortcutAction.Redo, "重做", "Ctrl+Y"),
        new(EditorShortcutAction.CopyContent, "复制内容资产", "Ctrl+C"),
        new(EditorShortcutAction.PasteContent, "粘贴内容资产", "Ctrl+V"),
        new(EditorShortcutAction.DeleteContent, "删除内容资产", "Delete"),
        new(EditorShortcutAction.RenameContent, "重命名内容资产", "F2"),
        new(EditorShortcutAction.ShowScriptProperties, "打开脚本属性", "Alt+Enter"),
        new(EditorShortcutAction.CopyNodes, "复制节点", "Ctrl+C"),
        new(EditorShortcutAction.PasteNodes, "粘贴节点", "Ctrl+V"),
        new(EditorShortcutAction.DeleteNodes, "删除节点或连线", "Delete"),
        new(EditorShortcutAction.AddNode, "添加节点", "Space"),
        new(EditorShortcutAction.ExtractFunction, "折叠为函数", "Ctrl+Shift+G"),
        new(EditorShortcutAction.DuplicateNodes, "原位复制所选", "Ctrl+D"),
        new(EditorShortcutAction.CommentSelection, "框住所选或绘制注释框", "C"),
        new(EditorShortcutAction.ToggleDisabled, "启用或禁用所选", "D"),
        new(EditorShortcutAction.DeleteAndReconnect, "删除并接续执行线", "Shift+Delete"),
        new(EditorShortcutAction.ToggleBreakpoint, "添加或移除断点", "F9"),
        new(EditorShortcutAction.StepDebug, "单步执行", "F10"),
        new(EditorShortcutAction.PauseDebug, "暂停或继续", "F6"),
        new(EditorShortcutAction.RunFromSelection, "从选中节点运行", "Ctrl+F5"),
        new(EditorShortcutAction.SelectAllNodes, "全选节点", "Ctrl+A"),
        new(EditorShortcutAction.AlignHorizontal, "水平对齐", "Q"),
        new(EditorShortcutAction.AutoArrange, "整理所选或全图", "Ctrl+L"),
        new(EditorShortcutAction.AlignVertical, "垂直对齐", "Alt+Shift+S"),
    ];

    public static Dictionary<string, string> CreateDefaults() =>
        Definitions.ToDictionary(d => d.Action.ToString(), d => d.DefaultGesture, StringComparer.OrdinalIgnoreCase);

    public static void Normalize(IDictionary<string, string>? bindings)
    {
        if (bindings is null) return;
        var defaults = CreateDefaults();
        if (!bindings.ContainsKey(nameof(EditorShortcutAction.SaveCurrent)))
        {
            const string all = nameof(EditorShortcutAction.SaveAll);
            if (bindings.TryGetValue(all, out var previous) && string.Equals(previous, "Ctrl+S", StringComparison.OrdinalIgnoreCase))
                bindings[all] = bindings.Values.Any(v => string.Equals(v, "Ctrl+Shift+S", StringComparison.OrdinalIgnoreCase))
                    ? "" : defaults[all];
            if (bindings.Values.Any(v => string.Equals(v, "Ctrl+S", StringComparison.OrdinalIgnoreCase)))
                bindings[nameof(EditorShortcutAction.SaveCurrent)] = "";
        }
        foreach (var definition in Definitions)
        {
            var key = definition.Action.ToString();
            if (!bindings.TryGetValue(key, out var gesture) || (gesture != string.Empty && !TryParse(gesture, out _)))
                bindings[key] = defaults[key];
        }
    }

    public static bool TryParse(string? text, out ShortcutGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split('+', StringSplitOptions.TrimEntries);
        ModifierKeys modifiers = ModifierKeys.None;
        foreach (string part in parts[..^1])
        {
            var modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ModifierKeys.Control,
                "SHIFT" => ModifierKeys.Shift,
                "ALT" => ModifierKeys.Alt,
                "WIN" or "WINDOWS" => ModifierKeys.Windows,
                _ => ModifierKeys.None,
            };
            if (modifier == ModifierKeys.None || (modifiers & modifier) != 0) return false;
            modifiers |= modifier;
        }

        string keyText = parts[^1];
        // Enum.TryParse("1") returns Key.Cancel rather than Key.D1.
        if (keyText.Length == 1 && char.IsAsciiDigit(keyText[0])) keyText = "D" + keyText;
        if (keyText.Length == 0 || !char.IsAsciiLetter(keyText[0]) || keyText.Contains(',') ||
            !Enum.TryParse<Key>(keyText, true, out var key) || !Enum.IsDefined(key) ||
            key is Key.None or Key.System or Key.ImeProcessed or Key.DeadCharProcessed or
                Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return false;
        gesture = new ShortcutGesture(key, modifiers);
        return true;
    }

    public static string Format(ShortcutGesture gesture)
    {
        var prefix = string.Join("+", new[] { gesture.Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl" : null, gesture.Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt" : null, gesture.Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift" : null, gesture.Modifiers.HasFlag(ModifierKeys.Windows) ? "Win" : null }.Where(value => value is not null));
        string key = gesture.Key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)gesture.Key - (int)Key.D0).ToString(),
            Key.Enter => "Enter",
            Key.Escape => "Esc",
            _ => gesture.Key.ToString(),
        };
        return string.IsNullOrEmpty(prefix) ? key : $"{prefix}+{key}";
    }

    public static IReadOnlyDictionary<string, string> FindConflicts(IReadOnlyDictionary<string, string> bindings)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parsed = new Dictionary<string, (string Key, string DisplayName)>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in Definitions)
        {
            if (!bindings.TryGetValue(definition.Action.ToString(), out var text) || string.IsNullOrWhiteSpace(text)) continue;
            if (!TryParse(text, out var gesture) || gesture is null) { result[definition.Action.ToString()] = "快捷键格式无效"; continue; }
            if (IsReserved(gesture, definition.Action))
            {
                result[definition.Action.ToString()] = "系统或文本编辑保留快捷键";
                continue;
            }
            var normalized = Format(gesture);
            if (parsed.TryGetValue(normalized, out var owner))
            {
                if (IsContextualPair(owner.Key, definition.Action))
                    continue;
                result[definition.Action.ToString()] = $"与“{owner.DisplayName}”冲突";
                result[owner.Key] = $"与“{definition.DisplayName}”冲突";
            }
            else parsed[normalized] = (definition.Action.ToString(), definition.DisplayName);
        }
        return result;
    }

    private static bool IsReserved(ShortcutGesture gesture, EditorShortcutAction action)
    {
        if (gesture.Key is Key.Escape or Key.Tab ||
            (gesture.Key == Key.F4 && gesture.Modifiers.HasFlag(ModifierKeys.Alt))) return true;

        if (gesture.Modifiers != ModifierKeys.Control) return false;
        return gesture.Key switch
        {
            Key.C => action is not (EditorShortcutAction.CopyContent or EditorShortcutAction.CopyNodes),
            Key.V => action is not (EditorShortcutAction.PasteContent or EditorShortcutAction.PasteNodes),
            Key.A => action != EditorShortcutAction.SelectAllNodes,
            Key.Z => action != EditorShortcutAction.Undo,
            Key.Y => action != EditorShortcutAction.Redo,
            Key.X => true,
            _ => false,
        };
    }

    private static bool IsContextualPair(string ownerKey, EditorShortcutAction action)
    {
        _ = Enum.TryParse<EditorShortcutAction>(ownerKey, true, out var owner);
        return (owner == EditorShortcutAction.CopyContent && action == EditorShortcutAction.CopyNodes)
            || (owner == EditorShortcutAction.CopyNodes && action == EditorShortcutAction.CopyContent)
            || (owner == EditorShortcutAction.PasteContent && action == EditorShortcutAction.PasteNodes)
            || (owner == EditorShortcutAction.PasteNodes && action == EditorShortcutAction.PasteContent)
            || (owner == EditorShortcutAction.DeleteContent && action == EditorShortcutAction.DeleteNodes)
            || (owner == EditorShortcutAction.DeleteNodes && action == EditorShortcutAction.DeleteContent);
    }

}
