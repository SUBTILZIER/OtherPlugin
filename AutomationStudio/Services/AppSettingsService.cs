using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutomationStudioWpf.Logging;

namespace AutomationStudioWpf.Services;

public enum AppThemeMode
{
    Dark,
    Light,
}

public enum CanvasPattern { Dots, Grid, Plain }
public enum NodeTint { Subtle, Balanced, Vivid }
public enum Drawer { None, Assets, Issues, Trace, Log, Split }

public enum AppWindowCloseAction
{
    MinimizeToTray,
    ExitApplication,
}

public sealed record DockPreferences(string? FolderId = null, string Search = "", string? Type = null,
    bool List = false, bool DirtyOnly = false, double Tree = 180, int LogFilter = 0,
    string TraceSearch = "", string CheckSearch = "", bool Alerts = false, bool Errors = false,
    bool Checks = false, double Offset = 0, string? SelectedId = null, string[]? Expanded = null);

public sealed class AppSettings
{
    internal const AppThemeMode DefaultTheme = AppThemeMode.Light;

    public string ContentBrowserFilter { get; set; } = string.Empty;
    public string? ContentBrowserTypeFilter { get; set; }
    public AppThemeMode ThemeMode { get; set; } = DefaultTheme;
    public CanvasPattern CanvasPattern { get; set; } = CanvasPattern.Grid;
    public NodeTint NodeTint { get; set; } = NodeTint.Balanced;
    public FramePickerSettings FramePicker { get; set; } = new();

    public string AccentColor { get; set; } = AppThemeService.DefaultAccent(DefaultTheme);

    // Null indicates a pre-1.3 settings file, not an explicit color choice.
    public bool? FollowThemeAccent { get; set; }

    public double AccentOpacity { get; set; } = 0.62;

    public AppWindowCloseAction WindowCloseAction { get; set; } = AppWindowCloseAction.MinimizeToTray;

    public bool HighContrastTooltips { get; set; } = true;

    public double GraphSidebarWidth { get; set; } = 192;
    public double InspectorWidth { get; set; } = 336;
    public double LogPanelHeight { get; set; } = 332;
    public int TraceLimit { get; set; } = 2000;
    public Drawer PinnedDrawer { get; set; } = Drawer.Split;
    public DockPreferences? LeftDock { get; set; }
    public DockPreferences? RightDock { get; set; }
    public bool ActiveRight { get; set; }
    public Drawer LastDock { get; set; } = Drawer.Split;
    public DrawerPair SplitPanels { get; set; } = DrawerPair.Default;
    public double DrawerSplitFraction { get; set; } = .5;
    public double ContentTreeWidth { get; set; } = 180;
    public bool AssetListView { get; set; }
    public bool HideDemoFolder { get; set; }
    public List<string> CompletedLessons { get; set; } = [];
    public Dictionary<string, bool> InspectorSectionStates { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> EditorShortcuts { get; set; } = Interaction.ShortcutBindingService.CreateDefaults();
    public List<string> RecentAssetIds { get; set; } = [];
    public List<string> FavoriteNodes { get; set; } = [];
    public List<string> RecentNodes { get; set; } = [];
    [JsonIgnore]
    internal Interaction.EditorCommandRouter CommandRouter { get; } = new();
    public AppSettings Clone() => new()
    {
        ContentBrowserFilter = ContentBrowserFilter,
        ContentBrowserTypeFilter = ContentBrowserTypeFilter,
        ThemeMode = ThemeMode,
        CanvasPattern = CanvasPattern,
        NodeTint = NodeTint,
        FramePicker = FramePicker?.Clone() ?? new(),
        RecentAssetIds = RecentAssetIds?.Take(6).ToList() ?? [],
        RecentNodes = RecentNodes?.Take(6).ToList() ?? [],
        FavoriteNodes = FavoriteNodes?.Take(100).ToList() ?? [],
        AccentColor = AccentColor,
        FollowThemeAccent = FollowThemeAccent,
        AccentOpacity = AccentOpacity,
        WindowCloseAction = WindowCloseAction,
        HighContrastTooltips = HighContrastTooltips,
        GraphSidebarWidth = GraphSidebarWidth,
        InspectorWidth = InspectorWidth,
        LogPanelHeight = LogPanelHeight,
        PinnedDrawer = PinnedDrawer,
        LeftDock = LeftDock,
        RightDock = RightDock,
        ActiveRight = ActiveRight,
        LastDock = LastDock,
        TraceLimit = TraceLimit,
        DrawerSplitFraction = DrawerSplitFraction,
        SplitPanels = SplitPanels,
        ContentTreeWidth = ContentTreeWidth,
        AssetListView = AssetListView,
        HideDemoFolder = HideDemoFolder,
        CompletedLessons = CompletedLessons?.ToList() ?? [],
        InspectorSectionStates = InspectorSectionStates is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(InspectorSectionStates, StringComparer.OrdinalIgnoreCase),
        EditorShortcuts = EditorShortcuts is null
            ? Interaction.ShortcutBindingService.CreateDefaults()
            : new Dictionary<string, string>(EditorShortcuts, StringComparer.OrdinalIgnoreCase),
    };

    public void Normalize()
    {
        CompletedLessons = (CompletedLessons ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Take(500).ToList();
        RecentAssetIds = (RecentAssetIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(6).ToList();
        static List<string> NodeKeys(List<string>? keys, int count) => (keys ?? [])
            .Where(key => GraphCore.NodeDescriptorCatalog.TryFromTypeKey(key, out var kind) &&
                          GraphCore.NodeDescriptorCatalog.Get(kind).CanCreate)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(count).ToList();
        FavoriteNodes = NodeKeys(FavoriteNodes, 100);
        RecentNodes = NodeKeys(RecentNodes, 6);
        ContentBrowserFilter ??= string.Empty;
        ContentBrowserFilter = string.Join(
            " ",
            ContentBrowserFilter
                .Split([' ', '\t', '/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (!Enum.IsDefined(ThemeMode)) ThemeMode = DefaultTheme;
        if (!Enum.IsDefined(CanvasPattern)) CanvasPattern = CanvasPattern.Dots;
        if (!Enum.IsDefined(NodeTint)) NodeTint = NodeTint.Balanced;
        (FramePicker ??= new()).Normalize();
        if (!AppThemeService.TryParseColor(AccentColor, out var parsed)) FollowThemeAccent = true;
        var hex = AppThemeService.ToHex(parsed);
        FollowThemeAccent ??= hex is "#54C9B8" or "#8DA8FF" or "#385AD6" ||
            hex == AppThemeService.DefaultAccent(AppThemeMode.Dark) ||
            hex == AppThemeService.DefaultAccent(AppThemeMode.Light);
        AccentColor = FollowThemeAccent == true ? AppThemeService.DefaultAccent(ThemeMode) : hex;
        AccentOpacity = double.IsFinite(AccentOpacity) ? Math.Clamp(AccentOpacity, 0.18, 1.0) : .62;
        GraphSidebarWidth = Math.Clamp(GraphSidebarWidth, 168, 420);
        InspectorWidth = Math.Clamp(InspectorWidth, 300, 720);
        LogPanelHeight = Math.Clamp(LogPanelHeight, 150, 2000);
        TraceLimit = Runtime.ExecutionJournal.NormalizeLimit(TraceLimit);
        if (!Enum.IsDefined(PinnedDrawer)) PinnedDrawer = Drawer.Split;
        if (!Enum.IsDefined(LastDock)) LastDock = Drawer.Split;
        SplitPanels = SplitPanels.Normalize();
        if (!double.IsFinite(DrawerSplitFraction) || DrawerSplitFraction is <= 0 or >= 1) DrawerSplitFraction = .5;
        ContentTreeWidth = Math.Clamp(ContentTreeWidth, 120, 420);
        InspectorSectionStates ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        EditorShortcuts ??= Interaction.ShortcutBindingService.CreateDefaults();
        Interaction.ShortcutBindingService.Normalize(EditorShortcuts);
        CommandRouter.Configure(EditorShortcuts);
    }
}

public sealed class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _settingsPath;
    private bool _writesBlockedByLoadFailure;

    public AppSettingsService()
    {
        string folder = ApplicationPaths.UserDataRoot;
        Directory.CreateDirectory(folder);
        _settingsPath = Path.Combine(folder, "app-settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath) && !File.Exists(_settingsPath + ".bak"))
                return new AppSettings();

            var readResult = AtomicJsonFileStore.Read<AppSettings>(_settingsPath, JsonOptions);
            var settings = readResult.Value;
            _writesBlockedByLoadFailure = readResult.RepairError is not null;
            if (readResult.RecoveredFromBackup && readResult.PrimaryFileRepaired)
                Logger.Warn($"设置已从备份恢复，并修复主文件：{_settingsPath}");
            else if (readResult.RepairError is not null)
                Logger.Error($"设置已从备份读取，但主文件修复失败，本次运行禁止覆盖：{readResult.RepairError.Message}");
            // Pre-1.7 profiles have no per-side state. Start them in the new
            // default once. From then on even a deliberate single/closed pane sticks.
            if (settings.LeftDock == null && settings.RightDock == null && settings.PinnedDrawer != Drawer.Split)
            {
                settings.PinnedDrawer = Drawer.Split;
                settings.SplitPanels = DrawerPair.Default;
                settings.DrawerSplitFraction = .5;
            }
            settings.Normalize();
            return settings;
        }
        catch (Exception ex)
        {
            _writesBlockedByLoadFailure = true;
            Logger.Error($"设置读取失败，已阻止覆盖原文件：{ex.Message}");
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        settings.Normalize();
        if (_writesBlockedByLoadFailure)
            throw new InvalidOperationException($"设置主文件无法安全恢复。为避免覆盖原数据，本次运行已禁止保存：{_settingsPath}");
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        AtomicJsonFileStore.Write(_settingsPath, settings, JsonOptions);
    }
}
