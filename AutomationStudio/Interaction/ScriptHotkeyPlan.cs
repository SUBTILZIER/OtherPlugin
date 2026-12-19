using System.Windows.Input;
using AutomationStudioWpf.Services;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Interaction;

/// <summary>The physical key is shared by all press counts. Keyboard Left and mouse Left are different keys.</summary>
internal readonly record struct HotkeyAddress(ScriptHotkeyInputKind Device, string Key)
{
    private static readonly string[] MouseKeys =
        ["Left", "Middle", "Right", "XButton1", "XButton2", "WheelForward", "WheelBackward"];

    public static HotkeyAddress? Resolve(ScriptHotkeySettings setting)
    {
        if (!setting.IsConfigured) return null;
        string name = setting.Key.Trim();
        if (setting.InputKind == ScriptHotkeyInputKind.Mouse)
        {
            string? mouse = MouseKeys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
            return mouse is null ? null : new(setting.InputKind, mouse);
        }
        // Names are stored as WPF Key.ToString(). Do not let numeric or comma-separated
        // enum input turn an invalid imported hotkey into a different, valid key.
        if (setting.InputKind != ScriptHotkeyInputKind.Keyboard || !char.IsLetter(name[0]) || name.Contains(',') ||
            !Enum.TryParse<Key>(name, true, out var key) || !Enum.IsDefined(key) || KeyInterop.VirtualKeyFromKey(key) == 0)
            return null;
        return new(setting.InputKind, key.ToString());
    }

    public override string ToString()
    {
        var label = new ScriptHotkeySettings { InputKind = Device, Key = Key }.DisplayKey();
        return label == Key ? label : $"{label} ({Key})";
    }
}

internal sealed record HotkeyBinding(ContentAssetViewModel Asset, ScriptHotkeyAction Action,
    HotkeyAddress Address, int Count, int WindowMs)
{
    public string Label => $"{Asset.Name} / {(Action == ScriptHotkeyAction.Start ? "启动" : "终止")}（{Address} × {Count}）";
}

internal sealed record HotkeyIssue(ContentAssetViewModel Asset, ContentAssetViewModel? Other, string Message,
    HotkeyBinding? First = null, HotkeyBinding? Second = null)
{
    public bool Involves(ContentAssetViewModel candidate) => Asset.Id == candidate.Id || Other?.Id == candidate.Id;
    public HotkeyBinding? Opposite(string assetId) =>
        Other == null || Other.Id == Asset.Id ? null :
        assetId == Asset.Id ? Second : assetId == Other.Id ? First : null;
}

/// <summary>
/// Validation and actual registration use the same key-space. A stop key is reserved
/// even when its script is idle, but only receives events while the script is running.
/// Legacy conflicts fail closed, never first-item-wins. This does not mutate the file.
/// </summary>
internal sealed class ScriptHotkeyPlan
{
    // Compare only the edited row with other drafts. Running graph analysis on every
    // keystroke would freeze the inspector on large libraries. Build remains the publish gate.
    internal static IEnumerable<HotkeyBinding> Conflicts(IEnumerable<ContentAssetViewModel> assets,
        string editingId, ScriptHotkeyAction action, HotkeyEdit input)
    {
        var key = input.Read();
        if (HotkeyAddress.Resolve(key) is not { } address) yield break;
        foreach (var other in assets)
        {
            if (other.Id == editingId || other.Kind != ContentAssetKind.Script || other.IsPractice || !other.IsScriptEnabled)
                continue;
            // A partially typed value in the other script's loop count should not hide its keys.
            var draft = other.PendingRunEdit;
            var settings = other.EditingSettings;
            if (Match(ScriptHotkeyAction.Start, draft?.Start, settings.StartHotkey) is { } start) yield return start;
            if (Match(ScriptHotkeyAction.Stop, draft?.Stop, settings.StopHotkey) is { } stop) yield return stop;

            HotkeyBinding? Match(ScriptHotkeyAction role, HotkeyEdit? pending, ScriptHotkeySettings saved)
            {
                if (pending != null) saved = pending.Read();
                if (action == ScriptHotkeyAction.Start && role == ScriptHotkeyAction.Start && key.PressCount != saved.PressCount)
                    return null;
                return HotkeyAddress.Resolve(saved) == address
                    ? new(other, role, address, saved.PressCount, saved.TriggerWindowMs) : null;
            }
        }
    }

    private readonly List<HotkeyIssue> _issues = [];
    private readonly Dictionary<string, string> _blocked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _invalidGraphs = new(StringComparer.Ordinal);
    public IReadOnlyList<HotkeyIssue> Issues => _issues;
    public IReadOnlyList<HotkeyBinding> Bindings { get; private set; } = [];
    public string? BlockedReason(ContentAssetViewModel asset) =>
        _blocked.GetValueOrDefault(asset.Id) ?? _invalidGraphs.GetValueOrDefault(asset.Id);
    internal bool HasGraphError(ContentAssetViewModel asset) =>
        !_blocked.ContainsKey(asset.Id) && _invalidGraphs.ContainsKey(asset.Id);

    public static ScriptHotkeyPlan Build(IEnumerable<ContentAssetViewModel> assets,
        Func<ContentAssetViewModel, ScriptRunSettings>? proposed = null)
    {
        var plan = new ScriptHotkeyPlan();
        var bindings = new List<HotkeyBinding>();
        var rows = assets.ToArray();
        GraphWorkspaceReadModel? model = null;
        foreach (var asset in rows)
        {
            if (asset.Kind != ContentAssetKind.Script || !asset.IsScriptEnabled || asset.IsPractice) continue;
            var settings = proposed?.Invoke(asset) ?? asset.RunSettings;
            Add(ScriptHotkeyAction.Start, settings.StartHotkey);
            Add(ScriptHotkeyAction.Stop, settings.StopHotkey);
            if (plan._blocked.ContainsKey(asset.Id)) continue;
            if (settings.RequiresStopHotkey)
                plan.Block(asset, null, $"「{asset.Name}」持续运行时，请另外设置终止热键。");
            else if (settings.StartHotkey.IsConfigured)
            {
                var check = asset.PublishedCheck ?? (asset.EventGraphs.Count == 0 ? default :
                    ScriptActivation.Check(model ??= GraphWorkspaceReadModel.Create(rows), asset.Id, true));
                // An invalid graph may still be saved while being repaired.
                // Reserve the key for conflict checks, but never arm Start.
                if (check.InvalidGraph != null)
                    plan._invalidGraphs[asset.Id] = $"「{asset.Name}」未启用启动热键，请先修复图表：{check.InvalidGraph}";
                else if (check.ContinuousInput is { } input && ContinuousInputs.NeedsStop(settings))
                    plan.Block(asset, null, ContinuousInputs.Message(asset.Name, input));
            }

            void Add(ScriptHotkeyAction action, ScriptHotkeySettings? hotkey)
            {
                if (hotkey == null) return;
                if (ScriptRunEdit.ValidateKey(hotkey, action == ScriptHotkeyAction.Start, out var key) is { } issue)
                    plan.Block(asset, null, $"「{asset.Name}」的{issue.Message}");
                else if (key.HasValue)
                    bindings.Add(new(asset, action, key.Value, hotkey.PressCount, hotkey.TriggerWindowMs));
            }
        }

        foreach (var group in bindings.GroupBy(b => b.Address))
        {
            var stops = group.Where(b => b.Action == ScriptHotkeyAction.Stop).ToArray();
            var starts = group.Where(b => b.Action == ScriptHotkeyAction.Start);
            if (stops.Length > 0)
            {
                // Never turn a stop into a delayed single or a competing multi-press start.
                foreach (var start in starts)
                    plan.Block(start.Asset, stops[0].Asset,
                        $"{start.Label} 与 {stops[0].Label} 冲突。终止键须独占，连按次数不同也不能共用。", start, stops[0]);
                foreach (var other in stops.Skip(1))
                    plan.BlockBoth(other, stops[0], "两个终止键须使用不同按键。");
            }
            else
            {
                // Distinct start counts remain supported (e.g. single vs double).
                foreach (var sameCount in starts.GroupBy(b => b.Count))
                {
                    var first = sameCount.First();
                    foreach (var other in sameCount.Skip(1))
                        plan.BlockBoth(other, first, "请更换启动键或调整连按次数。");
                }
            }
        }
        plan.Bindings = bindings.Where(b => !plan._blocked.ContainsKey(b.Asset.Id) &&
            (b.Action == ScriptHotkeyAction.Stop || !plan._invalidGraphs.ContainsKey(b.Asset.Id))).ToArray();
        return plan;
    }

    private void Block(ContentAssetViewModel asset, ContentAssetViewModel? other, string message,
        HotkeyBinding? first = null, HotkeyBinding? second = null)
    {
        _issues.Add(new(asset, other, message, first, second));
        _blocked.TryAdd(asset.Id, message);
    }

    private void BlockBoth(HotkeyBinding first, HotkeyBinding second, string hint)
    {
        string message = $"{first.Label} 与 {second.Label} 冲突。{hint}";
        Block(first.Asset, second.Asset, message, first, second);
        _blocked.TryAdd(second.Asset.Id, message);
    }
}
