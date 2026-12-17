using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class StudioThemeTests
{
    [TestMethod]
    public void NeutralGraphiteLiftsDarkSurfacesOnly()
    {
        var dark = AppThemeService.PaletteFor(AppThemeMode.Dark, null, .62);
        var light = AppThemeService.PaletteFor(AppThemeMode.Light, null, .62);
        foreach (var (key, night, day) in new[]
        {
            ("EditorChromeBrush", "FF1E1E1E", "FFD4D4D3"),
            ("EditorCanvasBackgroundBrush", "FF242424", "FFE5E5E4"),
            ("EditorCanvasGridBackgroundBrush", "FF242424", "FFE5E5E4"),
            ("EditorPanelElevatedBrush", "FF2D2D2D", "FFFDFDFC"),
            ("InputBackgroundBrush", "FF181818", "FFFFFFFF"),
            ("EditorNodeBackgroundBrush", "F3202020", "F7FFFFFF"),
            ("StudioNodeStrokeBrush", "FF101010", "FF999C9E"),
            ("DisabledNodeSurfaceBrush", "FF272727", "FFF8FAFD"),
            ("EditorConnectionOutlineBrush", "D6121212", "E6FFFFFF")
        })
        {
            Assert.AreEqual("#" + night, dark[key].ToString(), key);
            Assert.AreEqual("#" + day, light[key].ToString(), key);
        }
    }

    [STATestMethod]
    public void FirstPaintAndFreshSettingsBothUseLightGraphite()
    {
        var startup = new StudioPaletteResources();
        Assert.AreEqual(AppThemeMode.Light, startup.Key.Mode);
        Assert.AreEqual("#383D43", startup.Key.Accent);
        Assert.AreEqual("#FF383D43", ((System.Windows.Media.SolidColorBrush)startup["AccentBrush"]).Color.ToString());
        var fresh = new AppSettings();
        Assert.AreEqual(AppThemeMode.Light, fresh.ThemeMode);
        Assert.AreEqual("#383D43", fresh.AccentColor);
        fresh.Normalize();
        Assert.IsTrue(fresh.FollowThemeAccent);
        var partial = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!;
        partial.Normalize();
        Assert.AreEqual(fresh.ThemeMode, partial.ThemeMode);
        Assert.AreEqual(fresh.AccentColor, partial.AccentColor);
        fresh.ThemeMode = AppThemeMode.Dark;
        fresh.Normalize();
        Assert.AreEqual(AppThemeService.DefaultAccent(AppThemeMode.Dark), fresh.AccentColor);
        fresh.ThemeMode = AppThemeMode.Light;
        fresh.Normalize();
        Assert.AreEqual("#383D43", fresh.AccentColor);
    }

    [TestMethod]
    public void SavedDarkOrExplicitAccentRemainUserChoices()
    {
        var saved = new AppSettings { ThemeMode = AppThemeMode.Dark, AccentColor = "#226392", FollowThemeAccent = false };
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(saved))!;
        restored.Normalize();
        Assert.AreEqual(AppThemeMode.Dark, restored.ThemeMode);
        Assert.AreEqual("#226392", restored.AccentColor);
        restored.AccentColor = "#383D43";
        restored.Normalize();
        Assert.IsFalse(restored.FollowThemeAccent);
        Assert.AreEqual("#383D43", restored.AccentColor);
    }

    [TestMethod]
    public void AutomaticAccentTracksAppearanceButExplicitSelectionSurvives()
    {
        var settings = new AppSettings { ThemeMode = AppThemeMode.Dark, AccentColor = "#54C9B8" };
        settings.Normalize();
        Assert.IsTrue(settings.FollowThemeAccent);
        var dark = settings.AccentColor;
        settings.ThemeMode = AppThemeMode.Light;
        settings.Normalize();
        Assert.AreNotEqual(dark, settings.AccentColor);
        Assert.AreEqual(AppThemeService.DefaultAccent(AppThemeMode.Light), settings.AccentColor);

        var chosen = new AppSettings { ThemeMode = AppThemeMode.Dark, AccentColor = "#f58776" };
        chosen.Normalize();
        Assert.IsFalse(chosen.FollowThemeAccent);
        var changed = chosen.Clone();
        changed.ThemeMode = AppThemeMode.Light;
        changed.Normalize();
        Assert.AreEqual("#F58776", changed.AccentColor);
        var mint = new AppSettings { AccentColor = "#54C9B8", FollowThemeAccent = false };
        mint.Normalize();
        Assert.AreEqual("#54C9B8", mint.AccentColor);
    }

    [TestMethod]
    public void AllPalettesRetainLegibleTextAndConsistentSemanticColors()
    {
        var accents = new string?[] { null, "#000000", "#FFFFFF", "#777777", "#FFFF00", "#0000FF",
            "#54C9B8", "#F37D78", "#385AD6", "invalid" };
        foreach (var mode in Enum.GetValues<AppThemeMode>())
        {
            var standard = AppThemeService.PaletteFor(mode, null, .62);
            foreach (var custom in accents)
            foreach (var intensity in new[] { .18, .62, 1.0, double.NaN })
            {
                var palette = AppThemeService.PaletteFor(mode, custom, intensity);
                void Check(string text, string surface, double minimum = 4.5)
                {
                    double ratio = AppThemeService.Ratio(palette[text], palette[surface]);
                    Assert.IsGreaterThanOrEqualTo(minimum, ratio, $"{mode} {custom} {text}/{surface} contrast: {ratio}");
                }
                foreach (string key in new[] { "AccentBrush", "AccentHoverBrush", "AccentPressedBrush" })
                    Check("AccentForegroundBrush", key);
                Check("WorkspaceAssetLabelBrush", "WorkspaceAssetSelectedBrush");
                Check("WorkspaceRunBrush", "ToolbarButtonBackgroundBrush");
                Check("WorkspacePlayIconBrush", "WorkspacePlayFillBrush");
                Check("WorkspacePlayTextBrush", "WorkspacePlayFillBrush");
                Check("WorkspaceActiveTitleBrush", "StudioChromeActiveBrush");
                Check("WorkspaceNodeSelectionBrush", "EditorCanvasBackgroundBrush", 3);
                Check("EditorTextBrush", "EditorPanelBackgroundBrush");
                Check("EditorMutedTextBrush", "EditorPanelElevatedBrush");
                Check("StudioNodeTextBrush", "EditorNodeBackgroundBrush");
                Check("EditorSelectedAccentBrush", "EditorListSelectedBrush");
                Check("EditorSelectedAccentBrush", "EditorPanelBackgroundBrush");
                Check("EditorToolTipTextBrush", "EditorToolTipBackgroundBrush");
                Check("EditorToolTipBorderBrush", "EditorToolTipBackgroundBrush");
                var fill = palette["EditorToolTipBackgroundBrush"];
                Assert.AreEqual(mode == AppThemeMode.Light, fill.R > 200 && fill.G > 200 && fill.B > 200);
                Check("CompileDirtyBorderBrush", "EditorPanelElevatedBrush");
                foreach (var role in new[] { "EditorIntegerPinBrush", "EditorFloatPinBrush", "EditorVectorPinBrush",
                    "EditorStringPinBrush", "EditorExecutionPinBrush", "EditorBooleanPinBrush" })
                {
                    Assert.AreEqual(standard[role], palette[role], role);
                    Check(role, "EditorNodeBackgroundBrush", 3.0);
                }
                Assert.AreNotEqual(palette["EditorIntegerPinBrush"], palette["EditorFloatPinBrush"]);
                Assert.AreEqual(standard["EditorCanvasGridBackgroundBrush"], palette["EditorCanvasGridBackgroundBrush"]);
            }
        }
    }

    [TestMethod]
    public void SolidHeadersKeepTheirCategoryAndWhiteTextContrast()
    {
        var palette = AppThemeService.PaletteFor(AppThemeMode.Light, null, .62);
        Assert.AreEqual("#FF087463", palette["HeaderEntryBrush"].ToString());
        Assert.AreEqual("#FF2458B5", palette["HeaderFlowBrush"].ToString());
        Assert.AreEqual("#FF7041B6", palette["HeaderFunctionBrush"].ToString());
        Assert.AreEqual("#FFA34D0B", palette["HeaderDebugBrush"].ToString());
        foreach (var tint in Enum.GetValues<NodeTint>())
        {
            var colors = AppThemeService.PaletteFor(AppThemeMode.Light, "#ffffff", .92, tint);
            var dark = AppThemeService.PaletteFor(AppThemeMode.Dark, "#00ff44", .24, tint);
            Assert.AreNotEqual(colors["EditorNodeBackgroundBrush"], dark["EditorNodeBackgroundBrush"]);
            foreach (var (key, color) in colors.Where(p => p.Key.StartsWith("Header", StringComparison.Ordinal)))
            {
                Assert.AreEqual(color, dark[key], key);
                Assert.AreEqual((byte)255, color.A, key);
                Assert.IsGreaterThanOrEqualTo(4.5, AppThemeService.Ratio(System.Windows.Media.Colors.White, color), key);
            }
        }
    }

    [STATestMethod]
    public void DisabledNodeHasThemeAwareContrastAndSharedHatching()
    {
        foreach (var mode in Enum.GetValues<AppThemeMode>())
        {
            var colors = AppThemeService.PaletteFor(mode, null, .62);
            var surface = colors["DisabledNodeSurfaceBrush"];
            Assert.IsGreaterThanOrEqualTo(4.5, AppThemeService.Ratio(colors["DisabledNodeLabelBrush"], colors["DisabledNodeBadgeBrush"]));
            Assert.IsGreaterThanOrEqualTo(4.5, AppThemeService.Ratio(colors["DisabledNodeTitleBrush"], surface));
            Assert.IsGreaterThanOrEqualTo(3.0, AppThemeService.Ratio(colors["DisabledNodeSymbolBrush"], surface));

            var resources = new StudioPaletteResources(new(mode, AppThemeService.DefaultAccent(mode), .62, CanvasPattern.Dots, NodeTint.Balanced));
            var hatch = (System.Windows.Media.DrawingBrush)resources["DisabledNodeHatch"];
            Assert.IsTrue(hatch.IsFrozen);
            Assert.AreEqual(System.Windows.Media.TileMode.Tile, hatch.TileMode);
        }
    }

    [TestMethod]
    public void InvalidSettingsReturnToAnOpaqueReadableColor()
    {
        var settings = new AppSettings { ThemeMode = (AppThemeMode)99, AccentColor = "bad", AccentOpacity = double.NaN };
        settings.Normalize();
        Assert.AreEqual(AppThemeMode.Light, settings.ThemeMode);
        Assert.AreEqual("#383D43", settings.AccentColor);
        Assert.IsTrue(settings.FollowThemeAccent);
        Assert.IsTrue(double.IsFinite(settings.AccentOpacity));
        var custom = new AppSettings { AccentColor = "#00123456" };
        custom.Normalize();
        Assert.AreEqual("#123456", custom.AccentColor);
    }

    [TestMethod]
    public void DropHandlerAcceptsOnlyEditorFiles()
    {
        Assert.IsTrue(GraphImportDropController.IsSupported("asset.JSON"));
        Assert.IsTrue(GraphImportDropController.IsSupported("练习.ASPACK"));
        Assert.IsFalse(GraphImportDropController.IsSupported("x.aspack.exe"));
        Assert.IsFalse(GraphImportDropController.IsSupported("report.txt"));
    }

    [STATestMethod]
    public void LockedWorkspaceListKeepsItsThemeAndScrollableItems()
    {
        var resources = new System.Windows.ResourceDictionary
        {
            Source = new Uri("/NodeMeow;component/Themes/WorkbenchControls.xaml", UriKind.Relative)
        };
        var list = new System.Windows.Controls.ListBox
        {
            Template = (System.Windows.Controls.ControlTemplate)resources["WorkspaceListTemplate"],
            IsEnabled = false,
            ItemsSource = Enumerable.Range(0, 80).ToArray()
        };
        System.Windows.Controls.ScrollViewer.SetCanContentScroll(list, true);
        list.Resources.MergedDictionaries.Add(new StudioPaletteResources());
        list.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "EditorPanelBackgroundBrush");
        var bounds = new System.Windows.Rect(0, 0, 300, 180);
        foreach (var mode in new[] { AppThemeMode.Dark, AppThemeMode.Light, AppThemeMode.Dark })
        {
            var palette = new StudioPaletteResources(new(mode, AppThemeService.DefaultAccent(mode), .62,
                CanvasPattern.Dots, NodeTint.Balanced));
            list.Resources.MergedDictionaries[0] = palette;
            list.Measure(bounds.Size);
            list.Arrange(bounds);
            list.UpdateLayout();
            var frame = (System.Windows.Controls.Border)System.Windows.Media.VisualTreeHelper.GetChild(list, 0);
            Assert.AreSame(palette["EditorPanelBackgroundBrush"], frame.Background);
            var viewer = (System.Windows.Controls.ScrollViewer)frame.Child;
            Assert.IsTrue(viewer.CanContentScroll);
            Assert.IsTrue(viewer.ScrollableHeight > 0);
            Assert.IsFalse(list.IsEnabled);
        }
    }

    [STATestMethod]
    public void ReusedButtonsFollowLiveSelectionAndDisabledState()
    {
        var templates = new System.Windows.ResourceDictionary
        {
            Source = new Uri("/NodeMeow;component/Themes/WorkbenchControls.xaml", UriKind.Relative)
        };
        var button = new System.Windows.Controls.Button
        {
            Template = (System.Windows.Controls.ControlTemplate)templates["WorkspaceButtonTemplate"],
            Background = System.Windows.Media.Brushes.Transparent,
            Content = "范围内随机整数"
        };
        button.Resources.MergedDictionaries.Add(new StudioPaletteResources());
        System.Windows.Controls.Primitives.Selector.SetIsSelected(button, true);
        var bounds = new System.Windows.Rect(0, 0, 220, 36);
        foreach (var mode in new[] { AppThemeMode.Dark, AppThemeMode.Light, AppThemeMode.Dark })
        {
            var palette = new StudioPaletteResources(new(mode, "#4FA3FF", .62, CanvasPattern.Dots, NodeTint.Balanced));
            button.Resources.MergedDictionaries[0] = palette;
            button.Measure(bounds.Size);
            button.Arrange(bounds);
            button.UpdateLayout();
            var border = (System.Windows.Controls.Border)button.Template.FindName("ButtonBorder", button);
            Assert.AreSame(palette["EditorListSelectedBrush"], border.Background);
            Assert.AreSame(palette["EditorSelectedBorderBrush"], border.BorderBrush);
            button.IsEnabled = false;
            Assert.AreSame(palette["EditorDisabledChipBrush"], border.Background);
            Assert.AreSame(palette["DisabledForegroundBrush"], button.Foreground);
            button.IsEnabled = true;
            Assert.AreSame(palette["EditorListSelectedBrush"], border.Background);
        }
        System.Windows.Controls.Primitives.Selector.SetIsSelected(button, false);
        Assert.AreSame(button.Background,
            ((System.Windows.Controls.Border)button.Template.FindName("ButtonBorder", button)).Background);
    }

    [TestMethod]
    public void CustomAccentsDoNotReduceHoverOrSelectionContrast()
    {
        foreach (var mode in Enum.GetValues<AppThemeMode>())
        foreach (var accent in new[] { "#4FA3FF", "#000000", "#FFFFFF", "#F1FE00", "#9B73FE", "#637FF1", "#428496" })
        foreach (var opacity in new[] { .18, .62, 1 })
        {
            var p = AppThemeService.PaletteFor(mode, accent, opacity);
            void Readable(string text, string surface)
            {
                double value = AppThemeService.Ratio(p[text], p[surface]);
                Assert.IsTrue(value >= 4.5, $"{mode} {accent} {opacity} {text}/{surface}: {value:F2}");
            }
            Readable("EditorSelectedAccentBrush", "EditorPanelCardHoverBrush");
            Readable("EditorSelectedAccentBrush", "EditorChromeHighlightBrush");
            Readable("EditorSelectedAccentBrush", "EditorListSelectedBrush");
            Readable("EditorSelectionTextBrush", "EditorTextSelectionBrush");
            Readable("DisabledForegroundBrush", "EditorDisabledChipBrush");
            Readable("DisabledForegroundBrush", "DisabledInputBackgroundBrush");
            Readable("LogErrorBrush", "StudioNegativeFillBrush");
            foreach (string text in new[] { "NodeEntryBrush", "NodeNoticeBrush", "NodeLogBrush", "EditorMutedTextBrush" })
                Readable(text, "EditorPanelElevatedBrush");
        }
    }
}
