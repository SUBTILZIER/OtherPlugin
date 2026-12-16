using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WpfApplication = System.Windows.Application;
using WpfColor = System.Windows.Media.Color;

namespace AutomationStudioWpf.Services;

public static class AppThemeService
{
    public static event EventHandler? ThemeChanged;

    // Paired roles feed both App.xaml startup resources and live theme switches.
    private static readonly Dictionary<string, (WpfColor Dark, WpfColor Light)> Roles = new(StringComparer.Ordinal)
    {
        ["NodeEntryBrush"] = (Hex("56DDB9"), Hex("00664F")),
        ["NodeImageBrush"] = (Hex("88BDFF"), Hex("1B63C6")),
        ["NodeLogicBrush"] = (Hex("BFABFF"), Hex("7043C1")),
        ["NodeLogBrush"] = (Hex("F6C37D"), Hex("9F5208")),
        ["NodeActionBrush"] = (Hex("72D5E9"), Hex("076F88")),
        ["NodeNoticeBrush"] = (Hex("FF8A99"), Hex("B52843")),
        ["NodeMathBrush"] = (Hex("FFAE83"), Hex("B7471D")),
        ["NodeVariableBrush"] = (Hex("80D5A1"), Hex("15743E")),
        ["AppBackgroundBrush"] = (Hex("10121A"), Hex("EFF2F7")),
        ["PanelBackgroundBrush"] = (Hex("1B1E29"), Hex("FFFFFF")),
        ["PanelAltBackgroundBrush"] = (Hex("282D3C"), Hex("F0F3F8")),
        ["BorderBrushDark"] = (Hex("3A4155"), Hex("D5DCE7")),
        ["ForegroundPrimaryBrush"] = (Hex("E2E7F2"), Hex("202B42")),
        ["ForegroundSecondaryBrush"] = (Hex("A5AEC3"), Hex("59677F")),
        ["AccentBrush"] = (Hex("8DA8FF"), Hex("385AD6")),
        ["AccentHoverBrush"] = (Hex("A1B7FF"), Hex("2D49B2")),
        ["AccentPressedBrush"] = (Hex("7A97FA"), Hex("304BC2")),
        ["AccentForegroundBrush"] = (Hex("101A30"), Hex("FFFFFF")),
        ["EditorSelectionTextBrush"] = (Hex("F6F8FF"), Hex("142956")),
        ["InputBackgroundBrush"] = (Hex("141824"), Hex("FAFBFE")),
        ["InputBorderBrush"] = (Hex("3B4359"), Hex("CDD5E4")),
        ["DisabledInputBackgroundBrush"] = (Hex("202430"), Hex("F1F4F9")),
        ["DisabledInputBorderBrush"] = (Hex("2D3445"), Hex("DFE5ED")),
        ["DisabledForegroundBrush"] = (Hex("9CAAC2"), Hex("586882")),
        ["DropdownBackgroundBrush"] = (Hex("171B28"), Hex("FFFFFF")),
        ["DropdownHoverBrush"] = (Hex("30374B"), Hex("EEF2FD")),
        ["DropdownSelectedBrush"] = (Hex("2F3B5D"), Hex("E4EBFF")),
        ["DropdownBorderBrush"] = (Hex("3B4359"), Hex("CDD5E4")),
        ["DropdownTextBrush"] = (Hex("E3E9F5"), Hex("202B41")),
        ["DropdownMutedTextBrush"] = (Hex("AAB6CC"), Hex("59677F")),
        ["ToolbarButtonBackgroundBrush"] = (Hex("242A3A"), Hex("F5F7FC")),
        ["ToolbarButtonBorderBrush"] = (Hex("393F53"), Hex("D6DDEB")),
        ["CompileDirtyBackgroundBrush"] = (Hex("3B3024"), Hex("FFF4DF")),
        ["CompileDirtyBorderBrush"] = (Hex("F0BE72"), Hex("824600")),
        ["StatusMutedBrush"] = (Hex("99A7BE"), Hex("53627C")),
        ["LogErrorBrush"] = (Hex("FF8597"), Hex("A61C34")),
        ["ValidationErrorBrush"] = (Hex("FF96A2"), Hex("B1203B")),
        ["EditorRootBackgroundBrush"] = (Hex("141721"), Hex("EFF2F8")),
        ["EditorWindowBorderBrush"] = (Hex("343B4E"), Hex("C3CCDC")),
        ["EditorPanelBackgroundBrush"] = (Hex("191D29"), Hex("F8F9FC")),
        ["EditorPanelBorderBrush"] = (Hex("2E3547"), Hex("DAE0EC")),
        ["EditorPanelStrongBorderBrush"] = (Hex("46516B"), Hex("B7C2D5")),
        ["EditorCanvasBackgroundBrush"] = (Hex("10131D"), Hex("EFF2F8")),
        ["EditorCanvasGridBackgroundBrush"] = (Hex("10131D"), Hex("EFF2F8")),
        ["EditorCanvasGridLineBrush"] = (Hex("30384B"), Hex("CBD3E4")),
        ["EditorNodeBackgroundBrush"] = (Hex("F3232939"), Hex("F7FFFFFF")),
        ["EditorExecutionOverlayBrush"] = (Hex("B0141A29"), Hex("B0ECF0F9")),
        ["EditorExecutionPinBrush"] = (Hex("C3CDE3"), Hex("485977")),
        ["EditorCompletionPinBrush"] = (Hex("F7C975"), Hex("976005")),
        ["EditorFailurePinBrush"] = (Hex("FF7E91"), Hex("B42137")),
        ["EditorBooleanPinBrush"] = (Hex("FF859B"), Hex("C6294D")),
        ["EditorVectorPinBrush"] = (Hex("69CEED"), Hex("087598")),
        ["EditorStringPinBrush"] = (Hex("E599F7"), Hex("963FA7")),
        ["EditorIntegerPinBrush"] = (Hex("FFAD70"), Hex("B44D13")),
        ["EditorFloatPinBrush"] = (Hex("62DEAB"), Hex("047A58")),
        ["EditorArrayPinBrush"] = (Hex("B5A4FF"), Hex("6953BA")),
        ["EditorDefaultPinBrush"] = (Hex("ACB8D1"), Hex("586C8F")),
        ["EditorConnectionOutlineBrush"] = (Hex("D610131D"), Hex("E6FFFFFF")),
        ["EditorConnectionHitBrush"] = (Hex("849DFF"), Hex("3356CE")),
        ["EditorPreviewConnectionBrush"] = (Hex("EDF1FF"), Hex("425778")),
        ["EditorSectionHeaderBrush"] = (Hex("202636"), Hex("F3F6FB")),
        ["EditorListSelectedBrush"] = (Hex("2D3959"), Hex("E5EBFD")),
        ["EditorListHoverBrush"] = (Hex("262D40"), Hex("EDF1F9")),
        ["EditorDirtyBackgroundBrush"] = (Hex("362F27"), Hex("FFF5E7")),
        ["EditorTextBrush"] = (Hex("D8DFEF"), Hex("22314B")),
        ["EditorTextBrightBrush"] = (Hex("F4F6FF"), Hex("14213B")),
        ["EditorMutedTextBrush"] = (Hex("B6C1D6"), Hex("4C5A72")),
        ["EditorPanelCardBrush"] = (Hex("222837"), Hex("FFFFFF")),
        ["EditorPanelCardHoverBrush"] = (Hex("2E374B"), Hex("EDF2FC")),
        ["EditorPanelElevatedBrush"] = (Hex("1B202E"), Hex("FFFFFF")),
        ["EditorChromeBrush"] = (Hex("151925"), Hex("E8EDF6")),
        ["EditorChromeHighlightBrush"] = (Hex("30394F"), Hex("DFE8FA")),
        ["EditorToolbarGroupBrush"] = (Hex("1D2230"), Hex("FFFFFF")),
        ["EditorToolbarSeparatorBrush"] = (Hex("353D50"), Hex("D7DDEA")),
        ["EditorSectionHeaderAccentBrush"] = (Hex("28334E"), Hex("EAF0FF")),
        ["EditorSelectedAccentBrush"] = (Hex("9DB4FF"), Hex("294BB5")),
        ["EditorSelectedBorderBrush"] = (Hex("7696FC"), Hex("4262DE")),
        ["EditorFieldCardBrush"] = (Hex("171C29"), Hex("F5F7FB")),
        ["ControlOutlineBrush"] = (Hex("8493AD"), Hex("71809A")),
        ["EditorTextSelectionBrush"] = (Hex("394C79"), Hex("C4D5FF")),
        ["EditorDisabledChipBrush"] = (Hex("212738"), Hex("EDF1F7")),
        ["EditorDisabledChipBorderBrush"] = (Hex("383F51"), Hex("D8E0EE")),
        ["EditorToolTipBackgroundBrush"] = (Hex("242A38"), Hex("FFFFFF")),
        ["EditorToolTipBorderBrush"] = (Hex("95B1FF"), Hex("385AD6")),
        ["EditorToolTipTextBrush"] = (Hex("F3F7FF"), Hex("1A2946")),
        ["EditorSelectionGlowBrush"] = (Hex("448DA8FF"), Hex("35385AD6")),
        ["EditorSelectionRingBrush"] = (Hex("10131D"), Hex("FFFFFF")),
        ["EditorSelectionBorderBrush"] = (Hex("8DA8FF"), Hex("385AD6")),
        ["EditorSelectionFillBrush"] = (Hex("338DA8FF"), Hex("26385AD6")),
        ["EditorNodeNumberBackgroundBrush"] = (Hex("46101523"), Hex("0D14213B")),
        ["StudioBrandBrush"] = (Hex("5C79F0"), Hex("385AD6")),
        ["StudioChromeActiveBrush"] = (Hex("242B3C"), Hex("FFFFFF")),
        ["StudioCanvasBorderBrush"] = (Hex("363C4E"), Hex("D2DBEB")),
        ["StudioNodeStrokeBrush"] = (Hex("434E67"), Hex("BAC6DA")),
        ["StudioNodeDividerBrush"] = (Hex("363F55"), Hex("DCE4F0")),
        ["StudioNodeTextBrush"] = (Hex("E3E9F7"), Hex("203251")),
        ["StudioNodeMetaBrush"] = (Hex("B2BDD5"), Hex("546781")),
        ["DisabledNodeHeaderBrush"] = (Hex("343D51"), Hex("E1E7F0")),
        ["DisabledNodeSurfaceBrush"] = (Hex("272F40"), Hex("F8FAFD")),
        ["DisabledNodeStrokeBrush"] = (Hex("526078"), Hex("ABB8CB")),
        ["DisabledNodeStripeBrush"] = (Hex("454E61"), Hex("D8DFEB")),
        ["DisabledNodeTitleBrush"] = (Hex("E3E7F2"), Hex("39465B")),
        ["DisabledNodeSymbolBrush"] = (Hex("FF7A81"), Hex("D63244")),
        ["DisabledNodeBadgeBrush"] = (Hex("522F3B"), Hex("FFE3E6")),
        ["DisabledNodeLabelBrush"] = (Hex("FFAFB4"), Hex("AC1D31")),
        ["StudioFieldHoverBrush"] = (Hex("202638"), Hex("F1F5FC")),
        ["StudioSubtleBrush"] = (Hex("202637"), Hex("F4F6FC")),
        ["StudioEmphasisBrush"] = (Hex("B3C7FF"), Hex("294BBC")),
        ["StudioPositiveBrush"] = (Hex("61D9AE"), Hex("087553")),
        ["StudioPositiveFillBrush"] = (Hex("173831"), Hex("E4F6EF")),
        ["StudioNegativeFillBrush"] = (Hex("422735"), Hex("FFE9ED")),
        ["StudioScrimBrush"] = (Hex("86101728"), Hex("38B4C3E2")),
        ["StudioCanvasMinorBrush"] = (Hex("212738"), Hex("DDE3EF")),
        ["StudioCardRaisedBrush"] = (Hex("212738"), Hex("FFFFFF")),
        ["StudioHeroBrush"] = (Hex("1A2137"), Hex("E8EEFD")),
        ["StudioMenuBrush"] = (Hex("1E2330"), Hex("FFFFFF")),
        ["StudioPopupShadowBrush"] = (Hex("71060B16"), Hex("29142754")),
        ["StudioTransparentBrush"] = (Hex("00161B26"), Hex("00FFFFFF")),
    };

    // Both themes share solid headers; they are independent of the icon/pin colors and the user's accent.
    private static readonly Dictionary<string, WpfColor> NodeHeaders = new(StringComparer.Ordinal)
    {
        ["HeaderEntryBrush"] = Hex("087463"),
        ["HeaderFlowBrush"] = Hex("2458B5"),
        ["HeaderFunctionBrush"] = Hex("7041B6"),
        ["HeaderDebugBrush"] = Hex("A34D0B"),
        ["HeaderImageBrush"] = Hex("185798"),
        ["HeaderActionBrush"] = Hex("07697B"),
        ["HeaderMathBrush"] = Hex("AD431D"),
        ["HeaderDataBrush"] = Hex("15743E"),
        ["HeaderTextBrush"] = Hex("8C368C"),
        ["HeaderLogicBrush"] = Hex("5B49AC"),
    };

    internal static string DefaultAccent(AppThemeMode mode) => ToHex(
        mode == AppThemeMode.Light ? Roles["AccentBrush"].Light : Roles["AccentBrush"].Dark);

    internal static Dictionary<string, WpfColor> PaletteFor(AppThemeMode mode, string? custom, double strength,
        NodeTint tintMode = NodeTint.Balanced)
    {
        bool light = mode == AppThemeMode.Light;
        var colors = Roles.ToDictionary(p => p.Key, p => light ? p.Value.Light : p.Value.Dark, StringComparer.Ordinal);
        var white = Hex("FFFFFF");
        foreach (var (role, standard) in NodeHeaders)
        {
            var color = tintMode switch
            {
                NodeTint.Subtle => Blend(standard, Hex("63718A"), .48),
                NodeTint.Vivid => Blend(standard, Hex("101830"), .15),
                _ => standard,
            };
            colors[role] = Readable(color, white, Hex("101830"), 4.6);
        }
        var accent = TryParseColor(custom, out var candidate)
            ? WpfColor.FromRgb(candidate.R, candidate.G, candidate.B) : colors["AccentBrush"];
        strength = double.IsFinite(strength) ? Math.Clamp(strength, 0.18, 1) : .62;
        var surface = colors["EditorPanelElevatedBrush"];
        var ink = light ? Hex("0D1C39") : Hex("F8FAFF");
        var action = Readable(accent, surface, ink, 3.1);
        var darkInk = Hex("0D1427");
        var label = Ratio(action, darkInk) >= Ratio(action, Colors.White) ? darkInk : Colors.White;
        if (Ratio(label, action) < 4.5) label = Colors.Black;
        // Reserve the strong accent for the primary action and the selected
        // node. Neutral chrome, idle fields, and semantic pin hues stay stable.
        var selection = Blend(surface, action, light ? .07 + .10 * strength : .10 + .16 * strength);
        var tint = Blend(surface, action, light ? .045 + .06 * strength : .055 + .115 * strength);
        // Text, icons and focus rings sit on different surfaces from a filled
        // action. A readable button fill is not necessarily a readable label.
        var active = Readable(action, selection, ink, 4.6);
        active = Readable(active, colors["EditorPanelCardHoverBrush"], ink, 4.6);
        var chrome = Blend(colors["EditorChromeHighlightBrush"], action, .04);
        active = Readable(active, chrome, ink, 4.6);
        colors["EditorTextSelectionBrush"] = Blend(surface, action, light ? .30 : .34);
        colors["AccentBrush"] = action;
        colors["AccentForegroundBrush"] = label;
        colors["AccentHoverBrush"] = Blend(action, label != Colors.White ? Colors.White : Hex("001044"), .14);
        colors["AccentPressedBrush"] = Blend(action, label != Colors.White ? Colors.White : Hex("001044"), .26);
        colors["EditorSelectedAccentBrush"] = active;
        colors["EditorSectionHeaderAccentBrush"] = tint;
        colors["EditorChromeHighlightBrush"] = chrome;
        colors["EditorListSelectedBrush"] = selection;
        colors["DropdownSelectedBrush"] = selection;
        colors["StudioEmphasisBrush"] = active;
        colors["EditorSelectedBorderBrush"] = Readable(action, surface, ink, 3.5);
        colors["EditorSelectionGlowBrush"] = WpfColor.FromArgb((byte)(38 + strength * 52), action.R, action.G, action.B);
        colors["EditorSelectionBorderBrush"] = action;
        colors["EditorSelectionFillBrush"] = WpfColor.FromArgb((byte)(18 + strength * 38), action.R, action.G, action.B);
        colors["EditorToolTipBorderBrush"] = Readable(action, colors["EditorToolTipBackgroundBrush"], ink, 4.55);
        return colors;
    }

    private static Geometry PatternGeometry(CanvasPattern pattern)
    {
        Geometry shape = pattern switch
        {
            CanvasPattern.Grid => Geometry.Parse("M0,0 H20 V1 H1 V20 H0 Z"),
            CanvasPattern.Plain => Geometry.Empty,
            _ => new EllipseGeometry(new System.Windows.Point(1, 1), 1, 1),
        };
        if (shape.CanFreeze && !shape.IsFrozen) shape.Freeze();
        return shape;
    }

    internal static void Fill(ResourceDictionary resources, StudioPaletteResources.Appearance appearance)
    {
        var colors = PaletteFor(appearance.Mode, appearance.Accent, appearance.Strength, appearance.Tint);
        if (appearance.Pattern == CanvasPattern.Grid)
            colors["EditorCanvasGridLineBrush"] = Blend(colors["EditorCanvasGridBackgroundBrush"],
                colors["EditorCanvasGridLineBrush"], .43);
        foreach (var (key, color) in colors)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources.Add(key, brush);
        }
        var stripes = new DrawingBrush(new GeometryDrawing(null, new System.Windows.Media.Pen(
            (SolidColorBrush)resources["DisabledNodeStripeBrush"], 1.7), Geometry.Parse("M-1,1 L1,-1 M0,10 L10,0 M9,11 L11,9")))
        {
            Viewport = new Rect(0, 0, 10, 10), Viewbox = new Rect(0, 0, 10, 10),
            ViewportUnits = BrushMappingMode.Absolute, ViewboxUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile,
        };
        stripes.Freeze();
        resources.Add("DisabledNodeHatch", stripes);
        resources.Add("StudioGridPattern", PatternGeometry(appearance.Pattern));
        resources.Add("StudioPatternMode", appearance.Pattern);
        resources.Add("EditorSelectionGlowColor", colors["AccentBrush"]);
    }

    public static void Apply(AppSettings settings)
    {
        settings.Normalize();
        if (WpfApplication.Current?.Resources.MergedDictionaries is not { } dictionaries) return;
        var key = new StudioPaletteResources.Appearance(settings.ThemeMode, settings.AccentColor,
            settings.AccentOpacity, settings.CanvasPattern, settings.NodeTint);
        var previous = dictionaries.OfType<StudioPaletteResources>().FirstOrDefault();
        if (previous?.Key == key) return;
        var next = new StudioPaletteResources(key);
        if (previous is null) dictionaries.Add(next);
        else dictionaries[dictionaries.IndexOf(previous)] = next;
        NotifyThemeChanged();
    }

    private static WpfColor Hex(string value) => TryParseColor(value, out var color)
        ? color : throw new InvalidOperationException($"无效的主题颜色：{value}");

    internal static double Ratio(WpfColor a, WpfColor b)
    {
        static double Channel(byte c) => c <= 10 ? c / 3294.6 : Math.Pow((c / 255d + .055) / 1.055, 2.4);
        static double Y(WpfColor c) => .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
        double x = Y(a), y = Y(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    // Keep the chosen hue whenever possible, including near-white/black user colors.
    internal static WpfColor Readable(WpfColor color, WpfColor background, WpfColor ink, double minimum)
    {
        if (Ratio(color, background) >= minimum) return color;
        double lo = 0, hi = 1;
        for (int i = 0; i < 10; ++i)
        {
            double mid = (lo + hi) * .5;
            if (Ratio(Blend(color, ink, mid), background) < minimum) lo = mid;
            else hi = mid;
        }
        return Blend(color, ink, hi);
    }

    private static WpfColor Blend(WpfColor a, WpfColor b, double t)
    {
        byte Mix(byte l, byte r) => (byte)Math.Round(l + (r - l) * t);
        return WpfColor.FromRgb(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
    }

    public static bool TryParseColor(string? value, out WpfColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var text = value.Trim();
        if (!text.StartsWith("#", StringComparison.Ordinal))
            text = "#" + text;

        if (text.Length != 7 && text.Length != 9)
            return false;

        try
        {
            if (text.Length == 9)
            {
                var a = byte.Parse(text.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var r = byte.Parse(text.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var g = byte.Parse(text.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var b = byte.Parse(text.Substring(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = WpfColor.FromArgb(a, r, g, b);
                return true;
            }

            var rgbR = byte.Parse(text.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var rgbG = byte.Parse(text.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var rgbB = byte.Parse(text.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            color = WpfColor.FromRgb(rgbR, rgbG, rgbB);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string ToHex(WpfColor color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static void NotifyThemeChanged()
    {
        foreach (EventHandler handler in ThemeChanged?.GetInvocationList().OfType<EventHandler>()
                     ?? Enumerable.Empty<EventHandler>())
        {
            try
            {
                handler(null, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"主题订阅者刷新失败：{ex.Message}");
            }
        }
    }
}
