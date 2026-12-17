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
        ["ResponseTrackOnBrush"] = (Hex("168961"), Hex("087B58")),
        ["ResponseTrackOffBrush"] = (Hex("65696E"), Hex("747A80")),
        ["NodeEntryBrush"] = (Hex("56DDB9"), Hex("00664F")),
        ["NodeImageBrush"] = (Hex("88BDFF"), Hex("1B63C6")),
        ["NodeLogicBrush"] = (Hex("BFABFF"), Hex("7043C1")),
        ["NodeLogBrush"] = (Hex("F6C37D"), Hex("9F5208")),
        ["NodeActionBrush"] = (Hex("72D5E9"), Hex("076F88")),
        ["NodeNoticeBrush"] = (Hex("FF8A99"), Hex("B52843")),
        ["NodeMathBrush"] = (Hex("FFAE83"), Hex("B7471D")),
        ["NodeVariableBrush"] = (Hex("80D5A1"), Hex("15743E")),
        ["AppBackgroundBrush"] = (Hex("1E1E1E"), Hex("E5E5E4")),
        ["PanelBackgroundBrush"] = (Hex("2D2D2D"), Hex("FDFDFC")),
        ["PanelAltBackgroundBrush"] = (Hex("393939"), Hex("EAEAE9")),
        ["BorderBrushDark"] = (Hex("4B4B4B"), Hex("B5B6B7")),
        ["ForegroundPrimaryBrush"] = (Hex("E1E1E1"), Hex("1C1D1F")),
        ["ForegroundSecondaryBrush"] = (Hex("B4B4B4"), Hex("555859")),
        ["AccentBrush"] = (Hex("459EFF"), Hex("383D43")),
        ["AccentHoverBrush"] = (Hex("68B1FF"), Hex("2D49B2")),
        ["AccentPressedBrush"] = (Hex("3285DC"), Hex("304BC2")),
        ["AccentForegroundBrush"] = (Hex("101010"), Hex("FFFFFF")),
        ["EditorSelectionTextBrush"] = (Hex("FFFFFF"), Hex("191B1D")),
        ["InputBackgroundBrush"] = (Hex("181818"), Hex("FFFFFF")),
        ["InputBorderBrush"] = (Hex("4A4A4A"), Hex("B5B6B7")),
        ["DisabledInputBackgroundBrush"] = (Hex("2B2B2B"), Hex("EAEAE9")),
        ["DisabledInputBorderBrush"] = (Hex("3C3C3C"), Hex("D4D5D6")),
        ["DisabledForegroundBrush"] = (Hex("999999"), Hex("5E6064")),
        ["DropdownBackgroundBrush"] = (Hex("232323"), Hex("FDFDFC")),
        ["DropdownHoverBrush"] = (Hex("404040"), Hex("D6D7D8")),
        ["DropdownSelectedBrush"] = (Hex("2F3B5D"), Hex("E4EBFF")),
        ["DropdownBorderBrush"] = (Hex("4B4B4B"), Hex("B5B6B7")),
        ["DropdownTextBrush"] = (Hex("E0E0E0"), Hex("1C1D1F")),
        ["DropdownMutedTextBrush"] = (Hex("B6B6B6"), Hex("555859")),
        ["ToolbarButtonBackgroundBrush"] = (Hex("414141"), Hex("F7F7F6")),
        ["ToolbarButtonBorderBrush"] = (Hex("4E4E4E"), Hex("B5B6B7")),
        ["CompileDirtyBackgroundBrush"] = (Hex("3B3024"), Hex("FFF4DF")),
        ["CompileDirtyBorderBrush"] = (Hex("F0BE72"), Hex("824600")),
        ["StatusMutedBrush"] = (Hex("ACACAC"), Hex("555859")),
        ["LogErrorBrush"] = (Hex("FF8597"), Hex("A61C34")),
        ["ValidationErrorBrush"] = (Hex("FF96A2"), Hex("B1203B")),
        ["EditorRootBackgroundBrush"] = (Hex("1E1E1E"), Hex("D4D4D3")),
        ["EditorWindowBorderBrush"] = (Hex("191919"), Hex("B5B6B7")),
        ["EditorPanelBackgroundBrush"] = (Hex("232323"), Hex("EAEAE9")),
        ["EditorPanelBorderBrush"] = (Hex("1A1A1A"), Hex("B5B6B7")),
        ["EditorPanelStrongBorderBrush"] = (Hex("5A5A5A"), Hex("999C9E")),
        ["EditorCanvasBackgroundBrush"] = (Hex("242424"), Hex("E5E5E4")),
        ["EditorCanvasGridBackgroundBrush"] = (Hex("242424"), Hex("E5E5E4")),
        ["EditorCanvasGridLineBrush"] = (Hex("3D3D3D"), Hex("BFC0C1")),
        ["EditorNodeBackgroundBrush"] = (Hex("F3202020"), Hex("F7FFFFFF")),
        ["EditorExecutionOverlayBrush"] = (Hex("B0161616"), Hex("B0E5E5E4")),
        ["EditorExecutionPinBrush"] = (Hex("D9D9D9"), Hex("485977")),
        ["EditorCompletionPinBrush"] = (Hex("F7C975"), Hex("976005")),
        ["EditorFailurePinBrush"] = (Hex("FF7E91"), Hex("B42137")),
        ["EditorBooleanPinBrush"] = (Hex("FF859B"), Hex("C6294D")),
        ["EditorVectorPinBrush"] = (Hex("69CEED"), Hex("087598")),
        ["EditorStringPinBrush"] = (Hex("E599F7"), Hex("963FA7")),
        ["EditorIntegerPinBrush"] = (Hex("FFAD70"), Hex("B44D13")),
        ["EditorFloatPinBrush"] = (Hex("62DEAB"), Hex("047A58")),
        ["EditorArrayPinBrush"] = (Hex("B5A4FF"), Hex("6953BA")),
        ["EditorDefaultPinBrush"] = (Hex("C2C2C2"), Hex("586C8F")),
        ["EditorConnectionOutlineBrush"] = (Hex("D6121212"), Hex("E6FFFFFF")),
        ["EditorConnectionHitBrush"] = (Hex("65B2FF"), Hex("3356CE")),
        ["EditorPreviewConnectionBrush"] = (Hex("EEEEEE"), Hex("425778")),
        ["EditorSectionHeaderBrush"] = (Hex("393939"), Hex("DFDFDE")),
        ["EditorListSelectedBrush"] = (Hex("40576F"), Hex("E5EBFD")),
        ["EditorListHoverBrush"] = (Hex("414141"), Hex("D6D7D8")),
        ["EditorDirtyBackgroundBrush"] = (Hex("362F27"), Hex("FFF5E7")),
        ["EditorTextBrush"] = (Hex("D2D2D2"), Hex("1C1D1F")),
        ["EditorTextBrightBrush"] = (Hex("F2F2F2"), Hex("141517")),
        ["EditorMutedTextBrush"] = (Hex("B5B5B5"), Hex("555859")),
        ["EditorPanelCardBrush"] = (Hex("343434"), Hex("FFFFFF")),
        ["EditorPanelCardHoverBrush"] = (Hex("424242"), Hex("E1E2E3")),
        ["EditorPanelElevatedBrush"] = (Hex("2D2D2D"), Hex("FDFDFC")),
        ["EditorChromeBrush"] = (Hex("1E1E1E"), Hex("D4D4D3")),
        ["EditorChromeHighlightBrush"] = (Hex("404040"), Hex("E7E8E8")),
        ["EditorToolbarGroupBrush"] = (Hex("2D2D2D"), Hex("F7F7F6")),
        ["EditorToolbarSeparatorBrush"] = (Hex("4C4C4C"), Hex("B5B6B7")),
        ["EditorSectionHeaderAccentBrush"] = (Hex("28334E"), Hex("EAF0FF")),
        ["EditorSelectedAccentBrush"] = (Hex("9DB4FF"), Hex("294BB5")),
        ["EditorSelectedBorderBrush"] = (Hex("7696FC"), Hex("4262DE")),
        ["EditorFieldCardBrush"] = (Hex("252525"), Hex("F5F5F4")),
        ["ControlOutlineBrush"] = (Hex("989898"), Hex("717477")),
        ["EditorTextSelectionBrush"] = (Hex("394C79"), Hex("C4D5FF")),
        ["EditorDisabledChipBrush"] = (Hex("2E2E2E"), Hex("E9E9E8")),
        ["EditorDisabledChipBorderBrush"] = (Hex("494949"), Hex("B5B6B7")),
        ["EditorToolTipBackgroundBrush"] = (Hex("393939"), Hex("FDFDFC")),
        ["EditorToolTipBorderBrush"] = (Hex("95B1FF"), Hex("385AD6")),
        ["EditorToolTipTextBrush"] = (Hex("F6F6F6"), Hex("1C1D1F")),
        ["EditorSelectionGlowBrush"] = (Hex("448DA8FF"), Hex("35385AD6")),
        ["EditorSelectionRingBrush"] = (Hex("111111"), Hex("FFFFFF")),
        ["EditorSelectionBorderBrush"] = (Hex("8DA8FF"), Hex("385AD6")),
        ["EditorSelectionFillBrush"] = (Hex("338DA8FF"), Hex("26385AD6")),
        ["EditorNodeNumberBackgroundBrush"] = (Hex("46101010"), Hex("0D14213B")),
        ["WorkspaceTabBrush"] = (Hex("0070E0"), Hex("2066C2")),
        ["WorkspaceRunBrush"] = (Hex("8BC24A"), Hex("346A11")),
        ["WorkspaceFolderBrush"] = (Hex("B58D51"), Hex("CC9134")),
        ["WorkspaceFolderShadeBrush"] = (Hex("866535"), Hex("AF7224")),
        ["WorkspaceAssetSelectedBrush"] = (Hex("0067CE"), Hex("DAEAFC")),
        ["WorkspaceAssetLabelBrush"] = (Hex("FFFFFF"), Hex("122E50")),
        ["WorkspaceNodeSelectionBrush"] = (Hex("FFB436"), Hex("285EC4")),
        ["VariableReadFillBrush"] = (Hex("1C3026"), Hex("E4F6EB")),
        ["VariableReadStrokeBrush"] = (Hex("43765A"), Hex("77A88C")),
        ["VariableReadTextBrush"] = (Hex("73E6A9"), Hex("126538")),
        ["VariableWriteStrokeBrush"] = (Hex("FFC06F"), Hex("A45405")),
        ["WorkspaceGridMajorBrush"] = (Hex("393939"), Hex("C6C7C8")),
        ["StudioBrandBrush"] = (Hex("0070E0"), Hex("383D43")),
        ["StudioChromeActiveBrush"] = (Hex("2D2D2D"), Hex("303337")),
        ["StudioCanvasBorderBrush"] = (Hex("1A1A1A"), Hex("B5B6B7")),
        ["StudioNodeStrokeBrush"] = (Hex("101010"), Hex("999C9E")),
        ["StudioNodeDividerBrush"] = (Hex("131313"), Hex("D4D5D6")),
        ["StudioNodeTextBrush"] = (Hex("E3E3E3"), Hex("1C1D1F")),
        ["StudioNodeMetaBrush"] = (Hex("BDBDBD"), Hex("555859")),
        ["DisabledNodeHeaderBrush"] = (Hex("353535"), Hex("E1E7F0")),
        ["DisabledNodeSurfaceBrush"] = (Hex("272727"), Hex("F8FAFD")),
        ["DisabledNodeStrokeBrush"] = (Hex("616161"), Hex("ABB8CB")),
        ["DisabledNodeStripeBrush"] = (Hex("444444"), Hex("D8DFEB")),
        ["DisabledNodeTitleBrush"] = (Hex("E6E6E6"), Hex("39465B")),
        ["DisabledNodeSymbolBrush"] = (Hex("FF7A81"), Hex("D63244")),
        ["DisabledNodeBadgeBrush"] = (Hex("522F3B"), Hex("FFE3E6")),
        ["DisabledNodeLabelBrush"] = (Hex("FFAFB4"), Hex("AC1D31")),
        ["StudioFieldHoverBrush"] = (Hex("383838"), Hex("E5E6E7")),
        ["StudioSubtleBrush"] = (Hex("2E2E2E"), Hex("F1F1F0")),
        ["StudioEmphasisBrush"] = (Hex("B3C7FF"), Hex("294BBC")),
        ["StudioPositiveBrush"] = (Hex("61D9AE"), Hex("087553")),
        ["StudioPositiveFillBrush"] = (Hex("173831"), Hex("E4F6EF")),
        ["StudioNegativeFillBrush"] = (Hex("422735"), Hex("FFE9ED")),
        ["StudioScrimBrush"] = (Hex("86101010"), Hex("38B4C3E2")),
        ["StudioCanvasMinorBrush"] = (Hex("2C2C2C"), Hex("DDE3EF")),
        ["StudioCardRaisedBrush"] = (Hex("393939"), Hex("FDFDFC")),
        ["StudioHeroBrush"] = (Hex("2A2A2A"), Hex("E5E5E4")),
        ["StudioMenuBrush"] = (Hex("2B2B2B"), Hex("FDFDFC")),
        ["StudioPopupShadowBrush"] = (Hex("71060606"), Hex("29142754")),
        ["StudioTransparentBrush"] = (Hex("00161616"), Hex("00FFFFFF")),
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
        if (!light && accent == Roles["AccentBrush"].Dark)
            selection = Blend(surface, Roles["EditorListSelectedBrush"].Dark, Math.Clamp(.38 + strength, 0, 1));
        var tint = Blend(surface, action, light ? .045 + .06 * strength : .055 + .115 * strength);
        // Text, icons and focus rings sit on different surfaces from a filled
        // action. A readable button fill is not necessarily a readable label.
        var active = Readable(action, selection, ink, 4.6);
        active = Readable(active, colors["EditorPanelCardHoverBrush"], ink, 4.6);
        var chrome = Blend(colors["EditorChromeHighlightBrush"], action, .04);
        active = Readable(active, chrome, ink, 4.6);
        // Shell accents are independent of pin, spline, execution and reroute brushes.
        colors["WorkspaceActiveTitleBrush"] = white;
        colors["WorkspacePlayFillBrush"] = light ? action : colors["ToolbarButtonBackgroundBrush"];
        colors["WorkspacePlayIconBrush"] = light ? label : colors["WorkspaceRunBrush"];
        colors["WorkspacePlayTextBrush"] = light ? label : colors["EditorTextBrightBrush"];
        if (light)
        {
            colors["WorkspaceTabBrush"] = action;
            colors["WorkspaceAssetSelectedBrush"] = selection;
            colors["WorkspaceAssetLabelBrush"] = colors["EditorTextBrightBrush"];
        }
        colors["EditorTextSelectionBrush"] = Blend(surface, action, light ? .30 : .34);
        colors["AccentBrush"] = action;
        colors["AccentForegroundBrush"] = label;
        var pressTone = label != Colors.White ? Colors.White :
            light && accent == Roles["AccentBrush"].Light ? Hex("121315") : Hex("001044");
        colors["AccentHoverBrush"] = Blend(action, pressTone, .14);
        colors["AccentPressedBrush"] = Blend(action, pressTone, .26);
        colors["EditorSelectedAccentBrush"] = active;
        colors["EditorSectionHeaderAccentBrush"] = tint;
        colors["EditorChromeHighlightBrush"] = chrome;
        colors["EditorListSelectedBrush"] = selection;
        colors["DropdownSelectedBrush"] = selection;
        colors["StudioEmphasisBrush"] = active;
        colors["EditorSelectedBorderBrush"] = Readable(action, surface, ink, 3.5);
        // Keep the graph's original contrast references independent of the lighter shell.
        var graphAccent = light ? action : Readable(accent, Hex("242424"), ink, 3.1);
        colors["EditorSelectionGlowBrush"] = WpfColor.FromArgb((byte)(38 + strength * 52), graphAccent.R, graphAccent.G, graphAccent.B);
        colors["EditorSelectionBorderBrush"] = graphAccent;
        if (light || accent != Roles["AccentBrush"].Dark)
            colors["WorkspaceNodeSelectionBrush"] = Readable(graphAccent, light ? colors["EditorCanvasBackgroundBrush"] : Hex("1B1B1B"), ink, 3.5);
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
        resources.Add("StudioGridMajor", appearance.Pattern == CanvasPattern.Grid
            ? Geometry.Parse("M0,0 H100 V1 H1 V100 H0 Z") : Geometry.Empty);
        resources.Add("StudioPatternMode", appearance.Pattern);
        resources.Add("EditorSelectionGlowColor", colors["EditorSelectionBorderBrush"]);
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
