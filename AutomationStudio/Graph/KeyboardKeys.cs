namespace AutomationStudioWpf.Graph;

/// <summary>Supported keyboard node outputs. Global hotkeys use WPF key names, not this catalog.</summary>
internal static class KeyboardKeys
{
    private static readonly (string Name, byte Code)[] Entries =
    [
        ("A", 0x41), ("B", 0x42), ("C", 0x43), ("D", 0x44), ("E", 0x45),
        ("F", 0x46), ("G", 0x47), ("H", 0x48), ("I", 0x49), ("J", 0x4A),
        ("K", 0x4B), ("L", 0x4C), ("M", 0x4D), ("N", 0x4E), ("O", 0x4F),
        ("P", 0x50), ("Q", 0x51), ("R", 0x52), ("S", 0x53), ("T", 0x54),
        ("U", 0x55), ("V", 0x56), ("W", 0x57), ("X", 0x58), ("Y", 0x59),
        ("Z", 0x5A), ("D0", 0x30), ("D1", 0x31), ("D2", 0x32), ("D3", 0x33),
        ("D4", 0x34), ("D5", 0x35), ("D6", 0x36), ("D7", 0x37), ("D8", 0x38),
        ("D9", 0x39), ("F1", 0x70), ("F2", 0x71), ("F3", 0x72), ("F4", 0x73),
        ("F5", 0x74), ("F6", 0x75), ("F7", 0x76), ("F8", 0x77), ("F9", 0x78),
        ("F10", 0x79), ("F11", 0x7A), ("F12", 0x7B), ("Enter", 0x0D), ("Escape", 0x1B),
        ("Space", 0x20), ("Tab", 0x09), ("Backspace", 0x08), ("Shift", 0x10), ("Control", 0x11),
        ("Alt", 0x12), ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28),
        ("Insert", 0x2D), ("DeleteKey", 0x2E), ("Home", 0x24), ("End", 0x23), ("PageUp", 0x21),
        ("PageDown", 0x22), ("NumPad0", 0x60), ("NumPad1", 0x61), ("NumPad2", 0x62), ("NumPad3", 0x63),
        ("NumPad4", 0x64), ("NumPad5", 0x65), ("NumPad6", 0x66), ("NumPad7", 0x67), ("NumPad8", 0x68),
        ("NumPad9", 0x69), ("Add", 0x6B), ("Subtract", 0x6D), ("Multiply", 0x6A), ("Divide", 0x6F),
        ("LWin", 0x5B), ("RWin", 0x5C), ("LShift", 0xA0), ("RShift", 0xA1), ("LControl", 0xA2),
        ("RControl", 0xA3), ("LAlt", 0xA4), ("RAlt", 0xA5), ("Decimal", 0x6E), ("Apps", 0x5D),
    ];

    private static readonly Dictionary<string, (string Name, byte Code)> Lookup = BuildLookup();
    public static IEnumerable<string> Names => Entries.Select(entry => entry.Name);

    private static Dictionary<string, (string Name, byte Code)> BuildLookup()
    {
        var keys = Entries.ToDictionary(k => k.Name, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i <= 9; i++) keys.Add(i.ToString(), keys["D" + i]);
        foreach (var (alias, name) in new (string, string)[]
        {
            ("Ctrl", "Control"), ("Esc", "Escape"), ("Return", "Enter"), ("Back", "Backspace"),
            ("Del", "DeleteKey"), ("Delete", "DeleteKey"), ("Ins", "Insert"), ("Win", "LWin"),
            ("PgUp", "PageUp"), ("PgDn", "PageDown"), ("Prior", "PageUp"), ("Next", "PageDown"),
            ("LeftCtrl", "LControl"), ("RightCtrl", "RControl"), ("LCtrl", "LControl"), ("RCtrl", "RControl"),
            ("LeftAlt", "LAlt"), ("RightAlt", "RAlt"), ("LeftShift", "LShift"), ("RightShift", "RShift")
        })
            keys.Add(alias, keys[name]);
        return keys;
    }

    public static string? Canonical(string? input) =>
        input != null && Lookup.TryGetValue(input.Trim(), out var entry) ? entry.Name : null;

    public static byte VirtualKey(string? input) =>
        input != null && Lookup.TryGetValue(input.Trim(), out var entry) ? entry.Code : (byte)0;

    // Generic modifiers emit the left-hand scan code. A press and its release
    // must share one hold counter even if one node uses the explicit spelling.
    public static byte PhysicalKey(string? input) => VirtualKey(input) switch
    {
        0x10 => 0xA0,
        0x11 => 0xA2,
        0x12 => 0xA4,
        var vk => vk
    };

    internal static bool IsModifier(byte physical) =>
        physical is 0x5B or 0x5C or >= 0xA0 and <= 0xA5;

    public static string? KeyError(string? input) => string.IsNullOrWhiteSpace(input) || Canonical(input) != null
        ? null : $"不支持的按键「{input}」，请从按键列表重新选择。";

    // Validate the entire chord before pressing the first modifier.
    public static string? ParseChord(string? text, out string[] keys)
    {
        keys = [];
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var seen = new HashSet<byte>();
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) return "组合键中有空按键，请用一个 + 分隔相邻按键。";
            if (Canonical(parts[i]) is not { } name) return $"组合键包含不支持的按键「{parts[i]}」。";
            if (!seen.Add(PhysicalKey(name))) return $"组合键中的按键「{parts[i]}」重复。";
            parts[i] = name;
        }
        keys = parts;
        return null;
    }
}
