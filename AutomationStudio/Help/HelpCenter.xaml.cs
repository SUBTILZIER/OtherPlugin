using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Grid = System.Windows.Controls.Grid;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;

namespace AutomationStudioWpf.Help;

public partial class HelpCenter : Window
{
    private readonly MainWindow _host;
    private readonly AutomationStudioWpf.Nodes.NodeRegistry _nodes = AutomationStudioWpf.Nodes.NodeRegistry.CreateDefault();
    private readonly Stack<Action> _back = new();
    private readonly Dictionary<int, GraphFileModel> _graphs = [];
    private readonly Dictionary<int, HashSet<string>> _liveNodes = [];
    private readonly List<(Button Item, string Section)> _nav = [];
    private Action? _current;
    private bool _navigating, _searching;
    private const string Ink = "EditorTextBrightBrush", Muted = "EditorMutedTextBrush",
        Accent = "StudioEmphasisBrush", Body = "EditorTextBrush", Edge = "EditorPanelBorderBrush";
    private static readonly string[] GroupIcons = ["Run", "Pick", "Image", "Branch", "Math", "Format", "Variable", "Code"];

    internal HelpCenter(MainWindow host)
    {
        _host = host;
        Owner = host;
        Icon = host.Icon;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);
        StateChanged += (_, _) => WindowBorder.Padding = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        AddNav("帮助首页", "Workflow", Home);
        NavLabel("学习");
        AddNav("新手手册", "List", Manual);
        AddNav("递进课程", "Lessons", CourseIndex);
        AddNav("演示案例", "Folder", Examples);
        AddNav("节点百科", "Component", Nodes);
        NavLabel("参考");
        AddNav("快捷键", "Keys", Shortcuts);
        AddNav("常见问题", "Issues", Questions);
        AddNav("关于节点喵", "Settings", About);
        BuildTitle.Text = "离线帮助    /    " + Version;
        UpdateProgress();
        UpdateTheme(this, EventArgs.Empty);
        AppThemeService.ThemeChanged += UpdateTheme;
        Closed += (_, _) => AppThemeService.ThemeChanged -= UpdateTheme;
    }

    private Rect? _wideBounds;
    private void CompactHome_Click(object sender, RoutedEventArgs e) => Home();
    private void Compact_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        if (_wideBounds is not { } old)
        {
            _wideBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
            Brand.Visibility = Visibility.Collapsed;
            HomeLink.Visibility = Visibility.Visible;
            NavColumn.Width = new GridLength(0);
            MinWidth = 480;
            var area = SystemParameters.WorkArea;
            Width = Math.Min(560, area.Width);
            Height = Math.Min(ActualHeight, area.Height);
            Left = area.Right - Width;
            Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
        else
        {
            _wideBounds = null;
            Brand.Visibility = Visibility.Visible;
            HomeLink.Visibility = Visibility.Collapsed;
            NavColumn.Width = new GridLength(194);
            MinWidth = 740;
            Left = old.Left; Top = old.Top;
            Width = old.Width; Height = old.Height;
        }
        if (_current is { } refresh) { _current = null; refresh(); }
    }

    private static string Version => typeof(App).Assembly.GetName().Version!.ToString(3);
    private void UpdateTheme(object? sender, EventArgs e) =>
        ThemeIcon.Data = (Geometry)FindResource(
            FindResource(StudioPaletteResources.DrawingAppearanceKey) is StudioPaletteResources.Appearance { Mode: AppThemeMode.Light }
                ? "Glyph.Moon" : "Glyph.Sun");
    private void Theme_Click(object sender, RoutedEventArgs e) { _host.SwitchHelpTheme(); UpdateTheme(this, e); }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Clear_Click(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    private void Window_Key(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { Search.Focus(); Search.SelectAll(); }
        else if (e.Key == Key.Escape) { if (Search.Text.Length > 0) Search.Clear(); else Close(); }
        else if (e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) GoBack();
        else return;
        e.Handled = true;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    private void GoBack()
    {
        if (!_back.TryPop(out var previous)) return;
        _current = null;
        previous();
    }

    private void Navigate(string section, string location, Action render, bool search = false)
    {
        if (_current != null && !(_searching && search)) _back.Push(_current);
        if (_back.Count > 40)
        {
            var recent = _back.Take(32).Reverse().ToArray();
            _back.Clear();
            foreach (var item in recent) _back.Push(item);
        }
        _current = () => Navigate(section, location, render, search);
        _searching = search;
        _navigating = true;
        if (!search || Search.Text.Trim() != location) Search.Text = search ? location : "";
        _navigating = false;
        Back.IsEnabled = _back.Count > 0;
        Status.Visibility = Visibility.Collapsed;
        Crumb.Text = section + (string.IsNullOrEmpty(location) ? "" : "    /    " + location);
        foreach (var (item, key) in _nav)
        {
            if (key == section) item.SetResourceReference(BackgroundProperty, "EditorSectionHeaderAccentBrush");
            else item.Background = Brushes.Transparent;
            item.SetResourceReference(ForegroundProperty, key == section ? "EditorSelectedAccentBrush" : Body);
            item.FontWeight = key == section ? FontWeights.Bold : FontWeights.Normal;
        }
        Page.Children.Clear();
        Ensure(render);
        Scroll.ScrollToTop();
    }

    private void Ensure(Action task)
    {
        try { task(); }
        catch (Exception ex) { Notify(ex.Message); }
    }

    private void Notify(string message)
    {
        Status.Text = message;
        Status.Visibility = Visibility.Visible;
    }

    private static TextBlock Text(string value, double size = 13, string color = Body, bool bold = false)
    {
        var t = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
            LineHeight = Math.Ceiling(size * 1.6), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(ForegroundProperty, color);
        return t;
    }

    private Path Glyph(string name, string color = Accent, double size = 17)
    {
        var p = new Path { Style = (Style)FindResource("OutlineGlyph"), Width = size, Height = size,
            Data = (Geometry)FindResource("Glyph." + name) };
        p.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, color);
        return p;
    }

    private static Border Box(UIElement child, string color = "EditorPanelElevatedBrush", double padding = 16)
    {
        var card = new Border { Child = child, Padding = new Thickness(padding), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 12) };
        card.SetResourceReference(BackgroundProperty, color);
        card.SetResourceReference(BorderBrushProperty, Edge);
        return card;
    }

    private Button Btn(object caption, Action action, string style = "HelpLink")
    {
        var b = new Button { Content = caption, Style = (Style)FindResource(style) };
        b.Click += (_, _) => Ensure(action);
        return b;
    }

    private void AddNav(string caption, string glyph, Action action)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Glyph(glyph, Muted, 16);
        icon.Margin = new Thickness(0, 0, 12, 0);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center });
        var btn = Btn(row, action, "PlainAction");
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        btn.Margin = new Thickness(0, 1, 0, 2);
        btn.Padding = new Thickness(14, 10, 8, 10);
        btn.FontSize = 14;
        Navigation.Children.Add(btn);
        _nav.Add((btn, caption));
    }

    private void NavLabel(string value)
    {
        var text = Text(value, 12, Muted);
        text.Margin = new Thickness(13, 19, 0, 6);
        Navigation.Children.Add(text);
    }

    private void Put(UIElement element) => Page.Children.Add(element);

    private void Heading(string name, string description)
    {
        Put(Text(name, 24, Ink, true));
        var note = Text(description, 13, Muted);
        note.Margin = new Thickness(0, 2, 0, 19);
        Put(note);
    }

    private void Section(string label)
    {
        var t = Text(label, 16, Ink, true);
        t.Margin = new Thickness(0, 12, 0, 10);
        Put(t);
    }

    private Button Row(string title, string description, Action click, string tag = "", string icon = "Chevron")
    {
        var dock = new DockPanel();
        var arrow = Glyph(icon, Muted, 14);
        arrow.Margin = new Thickness(12, 0, 1, 0);
        DockPanel.SetDock(arrow, Dock.Right);
        dock.Children.Add(arrow);
        if (tag.Length > 0)
        {
            var badge = Text(tag, 12, Accent);
            badge.Margin = new Thickness(14, 0, 0, 0);
            DockPanel.SetDock(badge, Dock.Right);
            dock.Children.Add(badge);
        }
        var body = new StackPanel();
        body.Children.Add(Text(title, 14, Ink, true));
        if (description.Length > 0) body.Children.Add(Text(description, 12.5, Muted));
        dock.Children.Add(body);
        return Btn(dock, click);
    }

    private WrapPanel Actions(params (string Title, Action Click)[] actions)
    {
        var row = new WrapPanel();
        foreach (var (caption, click) in actions)
        {
            var b = Btn(caption, click, row.Children.Count == 0 ? "PrimaryAction" : "HelpLink");
            b.Padding = new Thickness(15, 7, 15, 7);
            b.Margin = new Thickness(0, 0, 9, 8);
            row.Children.Add(b);
        }
        return row;
    }

    private bool Done(string key) => _host.HelpSettings.CompletedLessons.Contains(key);
    private void UpdateProgress()
    {
        int count = Handbook.Chapters.Count(c => Done(c.Key));
        ProgressText.Text = $"手册进度   {count} / {Handbook.Chapters.Length}";
        ProgressLine.Width = 150.0 * count / Handbook.Chapters.Length;
    }

    private void Complete(string key)
    {
        _host.MarkLearned(key);
        UpdateProgress();
        var refresh = _current;
        _current = null;
        refresh?.Invoke();
    }

    private GraphFileModel GraphOf(Lesson lesson)
    {
        if (!_graphs.TryGetValue(lesson.Number, out var graph))
        {
            graph = DemoLibrary.Preview(lesson);
            _graphs.Add(lesson.Number, graph);
        }
        return graph;
    }

    private void Work(Action action)
    {
        action();
        ReturnToEditor();
    }

    private void ReturnToEditor()
    {
        if (_wideBounds is null) WindowState = WindowState.Minimized;
        _host.Activate();
    }

    private void Open(Lesson lesson, bool copy = false, string? id = null) =>
        Work(() => _host.OpenLesson(lesson, copy, id));

    private static Lesson Example(int index) => Lessons.All.Single(l => l.Number == index);
    internal void Home() => Navigate("帮助首页", "", () =>
    {
        var next = Handbook.Chapters.FirstOrDefault(c => !Done(c.Key)) ?? Handbook.Chapters[0];
        var hero = new DockPanel();
        var art = new WorkflowPreview { Width = 196, Height = 108, Scene = PreviewScene.Branch,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        DockPanel.SetDock(art, Dock.Right);
        if (_wideBounds is null) hero.Children.Add(art);
        var intro = new StackPanel();
        intro.Children.Add(Text("新手手册     /     " + next.Number.ToString("00"), 12, Accent, true));
        intro.Children.Add(Text(next.Title, 24, Ink, true));
        intro.Children.Add(Text(next.Goal, 14, Muted));
        var start = Btn(next.Number == 1 ? "开始学习    →" : "继续学习    →", () => ReadChapter(next), "PrimaryAction");
        start.Margin = new Thickness(0, 15, 0, 0);
        start.HorizontalAlignment = HorizontalAlignment.Left;
        start.Padding = new Thickness(16, 8, 16, 8);
        intro.Children.Add(start);
        hero.Children.Add(intro);
        Put(Box(hero, "StudioHeroBrush", 22));

        var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 0, -4, 0) };
        void Tile(string icon, string color, string title, string desc, Action click)
        {
            var panel = new DockPanel();
            var glyph = Glyph(icon, color, 22);
            glyph.Margin = new Thickness(2, 0, 15, 0);
            panel.Children.Add(glyph);
            var stack = new StackPanel();
            stack.Children.Add(Text(title, 15, Ink, true));
            stack.Children.Add(Text(desc, 12.5, Muted));
            panel.Children.Add(stack);
            var link = Btn(panel, click);
            link.Margin = new Thickness(4);
            link.Padding = new Thickness(15, 15, 15, 15);
            tiles.Children.Add(link);
        }
        Tile("Folder", "NodeEntryBrush", "演示案例", $"{Lessons.All.Length} 个案例 · 查看接线与预期结果", Examples);
        Tile("Component", "NodeLogicBrush", "节点百科", $"{NodePresentationCatalog.All.Count} 种节点 · 输入、输出和用法", Nodes);
        Put(tiles);
        CourseEntry();
    });

    private void Manual() => Navigate("新手手册", "", () =>
    {
        Heading("新手手册", "按顺序练习，或直接跳到遇到问题的章节。");
        Put(Row("边做边学 · 递进课程", "从第一条日志开始，逐步搭出完整脚本。", CourseIndex, $"{Course.Units.Length} 课"));
        foreach (var c in Handbook.Chapters)
            Put(Row($"{c.Number:00}    {c.Title}", c.Goal, () => ReadChapter(c), Done(c.Key) ? "已学完" : ""));
    });

    private void Steps(IEnumerable<string> steps)
    {
        int i = 0;
        foreach (string step in steps)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var number = Text((++i).ToString("00"), 13, Accent, true);
            number.Width = 38;
            number.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(number);
            row.Children.Add(Text(step, 14));
            Put(row);
        }
    }

    internal void ReadChapter(Chapter c) => Navigate("新手手册", $"第 {c.Number} 章", () =>
    {
        Heading(c.Title, c.Goal);
        Steps(c.Steps);
        Put(Box(Text(c.Tip, 13, Accent), "EditorSectionHeaderAccentBrush", 13));
        Section("跟着案例练习");
        var lesson = Example(c.Example);
        LessonLink(lesson);
        Diagram(lesson);
        var actions = Actions((Done(c.Key) ? "标为未完成" : "标记已学完", () => Complete(c.Key)));
        if (c.Number > 1) actions.Children.Add(Btn("上一章", () => ReadChapter(Handbook.Chapters[c.Number - 2])));
        if (c.Number < Handbook.Chapters.Length) actions.Children.Add(Btn("下一章  →", () => ReadChapter(Handbook.Chapters[c.Number])));
        Put(actions);
    });

    private void LessonLink(Lesson l) =>
        Put(Row(l.Caption, l.Goal, () => ReadLesson(l), Done(l.Key) ? "已练习" : l.Difficulty, "ArrowUpRight"));

    private void CourseEntry()
    {
        int count = Course.Units.Count(l => Done(l.Key));
        Section($"递进课程    ·    已练习 {count} / {Course.Units.Length}");
        var next = Course.Units.FirstOrDefault(l => !Done(l.Key));
        if (next != null)
            Put(Row(next.Caption, next.Goal, () => ReadLesson(next), count == 0 ? "从这里开始" : "继续练习", "Run"));
        Put(Row("查看四阶段课程", "基础编程 → 逻辑训练 → 日常脚本 → 综合实战", CourseIndex));
    }

    internal void CourseIndex() => Navigate("递进课程", "", () =>
    {
        int count = Course.Units.Count(l => Done(l.Key));
        Heading("递进课程", $"已练习 {count} / {Course.Units.Length}    ·    先读注释，预测结果，再试跑验证。每课可以单独打开。");
        Put(Box(Text("日常脚本默认使用样本和日志演示。实操副本需要单独创建，不会自动运行。", 13, Accent),
            "EditorSectionHeaderAccentBrush", 12));
        foreach (var group in Course.Units.GroupBy(l => l.Stage))
        {
            Section($"{group.Key}    ·    {group.Count(l => Done(l.Key))} / {group.Count()}");
            foreach (var lesson in group) LessonLink(lesson);
        }
    });

    internal void Examples() => Navigate("演示案例", "", () =>
    {
        Heading("演示案例", $"{Lessons.All.Length} 个案例，内置原版只读。练习可编辑；要留存改动，请另存到我的资产。");
        Put(Row("按课程顺序学习", "从第一课入门，也可以直接选日常脚本。", CourseIndex, $"{Course.Units.Length} 课"));
        Put(Actions(("浏览内置案例库", () => Work(_host.BrowseLessons)), ("显示内置入口", () => Notify(_host.RestoreLessons()))));
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-5, 8, -5, 0) };
        for (int i = 0; i < Lessons.Groups.Length; i++)
        {
            int group = i;
            var list = Lessons.All.Where(l => l.Group == group).ToArray();
            var stack = new StackPanel();
            var top = new DockPanel();
            var glyph = Glyph(GroupIcons[i], i % 2 == 0 ? "NodeImageBrush" : "NodeEntryBrush", 19);
            glyph.Margin = new Thickness(0, 0, 10, 0);
            top.Children.Add(glyph);
            var count = Text($"{list.Length} 个", 12, Muted);
            DockPanel.SetDock(count, Dock.Right);
            top.Children.Add(count);
            top.Children.Add(Text(Lessons.Groups[i], 15, Ink, true));
            stack.Children.Add(top);
            var example = Text(list[0].Title + (list.Length > 1 ? "  /  " + list[1].Title : ""), 12, Muted);
            example.Margin = new Thickness(0, 7, 0, 0);
            stack.Children.Add(example);
            var b = Btn(stack, () => Group(group));
            b.Margin = new Thickness(5);
            b.Padding = new Thickness(16);
            grid.Children.Add(b);
        }
        Put(grid);
    });

    private void Group(int group) => Navigate("演示案例", Lessons.Groups[group], () =>
    {
        Heading(Lessons.Groups[group], "点开案例查看分步说明；蓝图中的节点可以直接定位。");
        foreach (var l in Lessons.All.Where(l => l.Group == group)) LessonLink(l);
    });

    private static string NodeName(NodeFileModel node) =>
        !string.IsNullOrWhiteSpace(node.Title) ? node.Title :
        NodeDescriptorCatalog.TryFromTypeKey(node.NodeTypeKey, out var kind) ? NodePresentationCatalog.Get(kind).DisplayName : node.NodeTypeKey;

    private void Diagram(Lesson lesson)
    {
        var model = GraphOf(lesson);
        var panel = new StackPanel();
        var bar = new DockPanel();
        panel.Children.Add(bar);
        // Keep the original spatial order. Compress empty gaps, not the node labels.
        var canvas = new Canvas { Margin = new Thickness(0, 12, 0, 4) };
        var boxes = new Dictionary<string, Rect>();
        var models = model.Nodes.ToDictionary(n => n.Id, NodeSerializer.FromFileModel);
        var minX = model.Nodes.Min(n => n.X);
        var minY = model.Nodes.Min(n => n.Y);
        foreach (var n in model.Nodes.OrderBy(n => n.X).ThenBy(n => n.Y))
        {
            bool route = models[n.Id] is RerouteNodeViewModel;
            var rect = new Rect(24 + (n.X - minX) * .58, 24 + (n.Y - minY) * .48, route ? 10 : 120, route ? 10 : 38);
            while (boxes.Values.Any(b => Rect.Inflate(b, 16, 14).IntersectsWith(rect))) rect.Y += 60;
            boxes[n.Id] = rect;
        }
        canvas.Width = boxes.Values.Max(b => b.Right) + 24;
        canvas.Height = boxes.Values.Max(b => b.Bottom) + 24;
        var notes = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        // Project actual membership onto compact boxes. Keep labels outside the
        // scaled view so the instructions are readable even on the narrow panel.
        var frames = model.Frames ?? [];
        foreach (var frame in frames.OrderByDescending(f => frames.Count(f.Includes)))
        {
            var bounds = Rect.Empty;
            foreach (var n in models.Values)
                if (n is not null && frame.Includes(n)) bounds.Union(boxes[n.Id]);
            if (!bounds.IsEmpty)
            {
                double padding = 6 + Math.Min(3, frames.Count(frame.Includes)) * 5;
                bounds.Inflate(padding, padding);
                var outline = new Border { Width = bounds.Width, Height = bounds.Height, CornerRadius = new CornerRadius(7),
                    BorderThickness = new Thickness(1.5), Opacity = .85, IsHitTestVisible = false };
                outline.SetResourceReference(BorderBrushProperty, GraphFrames.Brushes[frame.Tone]);
                Canvas.SetLeft(outline, bounds.Left);
                Canvas.SetTop(outline, bounds.Top);
                canvas.Children.Add(outline);
            }
            var label = new Border { BorderThickness = new Thickness(3,0,0,0), Margin = new Thickness(0,6,12,0),
                Padding = new Thickness(7,0,0,0), Child = Text(frame.Text, 12.5, Body) };
            label.SetResourceReference(BorderBrushProperty, GraphFrames.Brushes[frame.Tone]);
            notes.Children.Add(label);
        }
        foreach (var wire in model.Connections)
        {
            if (!boxes.TryGetValue(wire.SourceNodeId, out var s) || !boxes.TryGetValue(wire.TargetNodeId, out var t)) continue;
            var outlet = models[wire.SourceNodeId]?.OutputPins.FirstOrDefault(p => p.Name == wire.SourcePinName);
            var inlet = models[wire.TargetNodeId]?.InputPins.FirstOrDefault(p => p.Name == wire.TargetPinName);
            static double Anchor(Rect box, PinViewModel? pin)
            {
                if (pin == null || pin.Owner is RerouteNodeViewModel) return box.Y + box.Height / 2;
                var pins = pin.IsInput ? pin.Owner.InputPins : pin.Owner.OutputPins;
                return box.Y + 4 + (box.Height - 8) * (pins.IndexOf(pin) + .5) / pins.Count;
            }
            var start = new System.Windows.Point(s.Right, Anchor(s,outlet));
            var end = new System.Windows.Point(t.Left, Anchor(t,inlet));
            var figure = new PathFigure { StartPoint = start };
            figure.Segments.Add(new BezierSegment(new(start.X + 32, start.Y), new(end.X - 32, end.Y), end, true));
            var path = new Path { Data = new PathGeometry([figure]), StrokeThickness = 2, IsHitTestVisible = false };
            if (outlet is null) path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "NodeActionBrush");
            else path.Stroke = outlet.PinBrush;
            canvas.Children.Add(path);
        }
        foreach (var n in model.Nodes)
        {
            var r = boxes[n.Id];
            if (models[n.Id] is RerouteNodeViewModel point)
            {
                var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = point.CircleFill };
                Canvas.SetLeft(dot,r.X);
                Canvas.SetTop(dot,r.Y);
                canvas.Children.Add(dot);
                continue;
            }
            var label = Text(NodeName(n), 13, "EditorTextBrightBrush", true);
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Foreground = Brushes.White;
            var button = Btn(label, () => Open(lesson, id: n.Id));
            button.Template = (ControlTemplate)FindResource("DiagramButton");
            string color = NodeDescriptorCatalog.FromTypeKey(n.NodeTypeKey) switch
            {
                NodeKind.Start => "HeaderEntryBrush",
                NodeKind.Delay or NodeKind.MouseClick or NodeKind.MouseMove => "HeaderActionBrush",
                NodeKind.PrintLog => "HeaderDebugBrush",
                NodeKind.If or NodeKind.ForRange or NodeKind.ForLoop or NodeKind.ForEachLoop => "HeaderFlowBrush",
                NodeKind.FindImage => "HeaderImageBrush",
                NodeKind kind when FlowCatalog.Find(kind) != null => "HeaderFlowBrush",
                NodeKind kind when BlueprintOperator.Find(kind) != null => "HeaderLogicBrush",
                NodeKind kind when NumericCatalog.Find(kind) != null => "HeaderMathBrush",
                NodeKind kind when ValueToolCatalog.Find(kind) is { } value =>
                    value.Group.StartsWith("文本/") ? "HeaderTextBrush" : "HeaderDataBrush",
                _ => "HeaderFunctionBrush"
            };
            button.SetResourceReference(BackgroundProperty, color);
            button.SetResourceReference(BorderBrushProperty, color);
            button.Padding = new Thickness(8, 4, 8, 4);
            button.Width = r.Width;
            button.Height = r.Height;
            button.Margin = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.ToolTip = $"定位：{NodeName(n)}  {n.NodeNumber}";
            Canvas.SetLeft(button, r.X);
            Canvas.SetTop(button, r.Y);
            canvas.Children.Add(button);
        }
        // Keep the last branch visible as well: measuring a Viewbox inside an
        // auto-scrollable horizontal axis gave it infinite width.
        var overview = new Viewbox
        {
            Child = canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            MaxHeight = 225, HorizontalAlignment = HorizontalAlignment.Left
        };
        var diagram = new ScrollViewer { Content = overview, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var toggle = new Button { Content = "放大接线图", Style = (Style)FindResource("PlainAction") };
        toggle.Click += (_, _) =>
        {
            bool full = diagram.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled;
            diagram.HorizontalScrollBarVisibility = diagram.VerticalScrollBarVisibility =
                full ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            diagram.MaxHeight = full ? 380 : double.PositiveInfinity;
            overview.MaxHeight = full ? double.PositiveInfinity : 225;
            overview.Stretch = full ? Stretch.None : Stretch.Uniform;
            toggle.Content = full ? "适应宽度" : "放大接线图";
        };
        DockPanel.SetDock(toggle, Dock.Right);
        bar.Children.Add(toggle);
        bar.Children.Add(Text("主事件图   ·   点击节点定位到画布", 12, Muted));
        panel.Children.Add(diagram);
        panel.Children.Add(notes);
        foreach (var note in model.Nodes.Select(n => n.Annotation?.Text).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct())
            panel.Children.Add(Text("提示 · " + note, 12.5, Muted));
        Put(Box(panel, "EditorCanvasGridBackgroundBrush"));
    }

    internal void ReadLesson(Lesson l) => Navigate(l.Unit > 0 ? "递进课程" : "演示案例",
        (l.Unit > 0 ? l.Stage : Lessons.Groups[l.Group]) + "   /   " + l.Difficulty, () =>
    {
        Heading(l.Caption, l.Goal);
        if (l.Unit > 0)
        {
            Put(Text(l.Topics, 13, Accent, true));
            if (l.HasLiveCopy) Put(Text("默认模拟 · 原版不执行桌面操作。需要真实动作时，请在下方另建实操副本。", 12, Muted));
        }
        Put(Actions((l.HasLiveCopy ? "打开模拟练习" : "打开临时练习", () => Open(l)), ("复制到我的脚本", () => Open(l, true)),
            ("同类案例", () => Group(l.Group))));
        Diagram(l);
        Section("跟着做");
        Steps(l.Steps.Split('|'));
        Put(Box(Text("预期结果\n" + l.Expected, 14, "StudioPositiveBrush", true), "StudioPositiveFillBrush", 14));
        Put(Text("排查提示　" + l.Tip, 13, Muted));
        if (l.Unit > 0)
        {
            Section("自己改一改");
            Put(Box(Text(l.Challenge, 14, Ink), "EditorSectionHeaderAccentBrush", 12));
            if (l.HasLiveCopy)
            {
                Put(Row("创建实操副本…", l.LiveNotice + " 副本从原版创建，不覆盖当前练习。", () =>
                {
                    if (_host.CreateLiveCopy(l, this)) ReturnToEditor();
                }, "需确认"));
            }
            var nav = Actions((Done(l.Key) ? "标为未练习" : "标记已练习", () => Complete(l.Key)), ("课程目录", CourseIndex));
            if (l.Unit > 1) nav.Children.Add(Btn("上一课", () => ReadLesson(Course.Units[l.Unit - 2])));
            if (l.Unit < Course.Units.Length) nav.Children.Add(Btn("下一课  →", () => ReadLesson(Course.Units[l.Unit])));
            Put(nav);
        }
        Section("节点与接线");
        var model = GraphOf(l);
        var editor = new GraphEditorService();
        editor.LoadFromModel(GraphModelCopyMapper.Copy(model));
        static string Port(PinViewModel p) => string.IsNullOrWhiteSpace(p.Label)
            ? (p.IsExecution ? "执行" : p.KindLabel) : p.Label;
        foreach (var n in model.Nodes)
        {
            if (NodeDescriptorCatalog.FromTypeKey(n.NodeTypeKey) is not { } kind || kind == NodeKind.Reroute) continue;
            var sources = editor.Connections.Where(c => c.TargetPin.Owner.Id == n.Id)
                .Select(c =>
                {
                    var p = c.SourcePin.Owner is RerouteNodeViewModel
                        ? NumericSourceBuilder.SourcePin(editor,c.TargetPin.Owner,c.TargetPin.Name) ?? c.SourcePin : c.SourcePin;
                    return $"{p.Owner.Title} / {Port(p)}  →  {Port(c.TargetPin)}";
                }).ToArray();
            var node = editor.Nodes.FirstOrDefault(x => x.Id == n.Id);
            Put(Row(NodeName(n), NodeGuide.Explain(kind) +
                (sources.Length == 0 ? "" : "\n" + string.Join("\n", sources)), () => ReadNode(kind, node), "节点说明"));
        }
        if (l.Unit == 0) Put(Actions((Done(l.Key) ? "标为未练习" : "标记已练习", () => Complete(l.Key)), ("返回案例库", Examples)));
    });

    private void Nodes() => Navigate("节点百科", "", () =>
    {
        Heading("节点百科", "按分类查找，或输入节点名称、用途和英文标识。选中画布节点按 F1 可直接查看。");
        foreach (var g in NodePresentationCatalog.All.GroupBy(n => n.Category.Split('/')[0]))
        {
            Section($"{g.Key}    ·    {g.Count()}");
            var panel = new WrapPanel();
            foreach (var n in g)
            {
                var link = Btn(n.DisplayName, () => ReadNode(n.Kind));
                link.ToolTip = NodeGuide.Explain(n.Kind);
                link.Margin = new Thickness(0, 0, 8, 8);
                link.Padding = new Thickness(12, 7, 12, 7);
                panel.Children.Add(link);
            }
            Put(panel);
        }
    });

    internal void ReadNode(NodeKind kind, NodeBaseViewModel? instance = null)
    {
        var meta = NodePresentationCatalog.Get(kind);
        var spec = NodeDescriptorCatalog.Get(kind);
        var guide = instance == null ? null : NodeGuide.Describe(instance);
        static string FormatPin(PinViewModel p) =>
            $"{(string.IsNullOrWhiteSpace(p.Label) ? p.IsExecution ? "执行" : p.Name : p.Label)}  ·  {p.KindLabel}";
        var inputs = instance?.InputPins.Select(FormatPin).ToArray();
        var outputs = instance?.OutputPins.Select(FormatPin).ToArray();
        Navigate("节点百科", meta.Category, () =>
        {
            Heading(guide?.Title ?? meta.DisplayName, spec.TypeKey + "    ·    " + (guide?.Note ??
                (spec.IsPure ? "纯运算 · 读取时求值" : "图表节点")));
            Put(Box(Text(NodeGuide.Explain(kind), 15, Ink), "StudioHeroBrush"));
            if (spec.CanCreate) Put(Actions(("添加到当前画布", () => Work(() => _host.AddFromHandbook(kind)))));
            Section("输入与输出");
            string Pins(PinDirection direction)
            {
                var actual = direction == PinDirection.Input ? inputs : outputs;
                if (actual is { Length: > 0 })
                    return string.Join("\n", actual);
                var lines = spec.Pins.Where(p => p.Direction == direction).Select(p =>
                    $"{(string.IsNullOrWhiteSpace(p.Label) ? p.Name : p.Label)}  ·  {(p.Kind == PinKind.Execution ? "执行" : VariableBinding.TypeLabel(p.Kind))}");
                var value = string.Join("\n", lines);
                return value.Length != 0 ? value : "无固定引脚";
            }
            var pins = new UniformGrid { Columns = 2 };
            foreach (var d in new[] { PinDirection.Input, PinDirection.Output })
            {
                var side = new StackPanel();
                side.Children.Add(Text(d == PinDirection.Input ? "输入" : "输出", 13, Accent, true));
                side.Children.Add(Text(Pins(d), 14));
                var box = Box(side);
                if (d == PinDirection.Input) box.Margin = new Thickness(0, 0, 10, 12);
                pins.Children.Add(box);
            }
            Put(pins);
            if (kind == NodeKind.FormatText)
                Put(Text("模板里的 {参数名} 会生成同名输入引脚，修改模板后请核对连线。", 13, Muted));
            if (!string.IsNullOrWhiteSpace(NodeGuide.Sample(kind)))
            {
                Section("用法示例");
                Put(Box(Text(NodeGuide.Sample(kind), 14), "EditorPanelBackgroundBrush"));
            }
            var related = Lessons.All.Where(l => GraphOf(l).Nodes.Any(n => n.NodeTypeKey == spec.TypeKey) ||
                l.HasLiveCopy && LiveNodes(l).Contains(spec.TypeKey)).ToArray();
            if (related.Length > 0) Section("关联案例");
            foreach (var l in related) LessonLink(l);
            Put(Row("浏览全部节点", "", Nodes));
        });
    }

    private HashSet<string> LiveNodes(Lesson lesson)
    {
        if (_liveNodes.TryGetValue(lesson.Number, out var kinds)) return kinds;
        var sample = CourseExamples.Build(lesson.Number, live: true, preview: true);
        return _liveNodes[lesson.Number] = sample.EventGraphs.Concat(sample.Functions)
            .SelectMany(g => g.Graph.Nodes).Select(n => n.NodeTypeKey).ToHashSet();
    }

    private void Shortcuts() => Navigate("快捷键", "", () =>
    {
        Heading("快捷键", "显示当前工作台配置，可在设置中修改。自定义快捷键优先于 F1 帮助。");
        Put(Box(Text("F1　帮助中心 / 选中节点说明　　 Ctrl + F　搜索帮助　　 Alt + ←　返回上一页", 13, Accent)));
        foreach (var def in ShortcutBindingService.Definitions)
        {
            string value = _host.HelpSettings.EditorShortcuts.GetValueOrDefault(def.Action.ToString(), def.DefaultGesture);
            var line = new DockPanel();
            var key = Text(string.IsNullOrEmpty(value) ? "未绑定" : value, 14, Accent, true);
            key.Width = 158;
            line.Children.Add(key);
            line.Children.Add(Text(def.DisplayName, 14));
            Put(Box(line, padding: 9));
        }
    });

    private static readonly (string Q, string A)[] Faq =
    [
        ("关闭全局快捷键后，还可以运行吗？", "可以。试跑一次用当前编辑内容，运行正式版本用已保存的图表和循环配置，运行器手动运行已保存版本一次。关闭开关立即停止该脚本的热键响应，保存全部后保留此设置。"),
        ("热键设置后为何没有启动？", "开启全局快捷键响应，点「保存全部并生效」。显示「图表错误」时请编译并查看检查结果，修复后重新保存。若提示冲突，点「定位脚本」查看占用方。帮助中心、色盘和设置窗口在前台时暂停启动，运行中的终止键仍有效。"),
        ("为什么 Q 只对齐节点？", "编辑器在前台时，Q、D、Delete 等编辑快捷键优先操作画布，切到其他程序后才启动对应脚本。功能键以设置里的重叠提示为准。运行中的终止键优先，停止后请从头连按。"),
        ("连按中间按了别的键呢？", "全局热键可设 1～10 次，连按窗口为 100～10000 ms。各键分别计数，超时后重新开始，未绑定的键不打断连按。Ctrl+S 不会触发单键 S。终止键独占，连按次数不同也不能共用。试按不执行动作。"),
        ("脚本运行中还能输入和搜索吗？", "可以。在编辑器的输入框中输入文字，不会触发其他脚本的字母启动键。功能键和终止键仍按原设置生效。重新启动脚本后，终止键的连按次数从头计算。"),
        ("为什么提示需要终止热键？", "持续连发、沿执行线反复输入，或按住键鼠后进入无超时等待，需要独立的终止热键或按时长运行。也可以先抬起对应按键，再等待；或把等待超时设为正数。"),
        ("执行连线回接要怎么处理？", "循环体走完会自动进入下一轮，不要把执行线拉回正在运行的循环入口。无出口的回接会阻止运行；需要固定次数时用 For 循环，需要提前结束时用结束条件或跳出循环。"),
        ("已经连线，为什么还要检查备用图片？", "断开图片输入线后，节点会再次使用备用图。导入 JSON 时，相对路径按 JSON 所在目录解析；导出项目包前请补齐或清除失效备用图。"),
        ("为什么分支后明明接了抬起，仍提示保护？", "所有可能到达等待的路径都要能释放按键。分支未接线时会返回上一层，跳出或继续会跳过本轮剩余步骤，门控也可能不放行。可以把抬起移到必经的完成口，或为脚本设置独立终止键。"),
        ("运行中出现输入保护已停止脚本怎么办？", "未设置终止键或时限时，如果实际执行发生持键无限等待或持续输入，保护会停止本次热键运行并清理按键，不再走失败出口。请在运行记录定位对应节点，检查释放路径和等待时限。"),
        ("怎样连续输入三个 E？", "键盘节点选择 E、点击、触发次数 3、间隔 1000 ms。先把光标放进目标输入框，再使用全局快捷键启动。按下只发送按下动作，不等于完整点击。"),
        ("最大化资产浏览器时，F5 运行谁？", "仅运行当前唯一选中的脚本。多选、空选、目录和函数库不会试跑。F7 可编译选中的函数库。"),
        ("画布上的输入为什么标红？", "输入的类型或范围不对时，保存、编译和试跑会暂停。修正后按 Enter，或按 Esc 放弃这一次输入。"),
        ("怎样看更早的日志？", "界面保留最近 5000 条日志，每页 100 条，可先筛选再翻页。在日志里按 Ctrl+Home 跳到最早页、Ctrl+End 跳到最新页。「复制全部」会包含其他页的匹配日志。"),
        ("为什么只执行开始节点？", "检查白色三角执行线，纯运算只接数据线。检查动作标题是否出现已禁用。"),
        ("找图没有命中？", "先验证内置源图，再换成实时截图。阈值 100% 要求匹配区域内的有效像素完全一致。界面缩放时可打开多尺度，或降低阈值。先判断结果，再使用中心点。"),
        ("坐标集为什么只有一项？", "找图默认最多返回 1 处。需要多个位置时，将匹配数量上限调至 2～20。同一目标的重叠候选去重后才占用名额。"),
        ("运行弹窗怎么退出？", "点「确定」继续。点「停止本次」、按 Esc 或关闭弹窗会停止这次执行及其并行分支，不影响其他脚本。终止热键或运行时限到达时也会收起对应弹窗。"),
        ("从多线程失败口继续时，能使用哪些结果？", "失败分支的输出不会提交；已失效的旧值也不能再用。重试时门控仍记得已走过的出口，想从头开始请先重置。"),
        ("如何让运行记录一直展开？", "先选底部「运行记录」，再点底栏图钉。并排时可分别点左右侧图标，两边能选同一面板；要互换位置请点「交换」。固定后切换脚本或重启都会保留面板。点「已固定」解除固定，点 × 收起。"),
        ("为什么日志里没有每一步？", "步骤在运行记录，日志只显示输出和消息。检查当前筛选条件与选中的运行批次。"),
        ("怎样重新练习？", "在临时练习页点「还原案例」重新加载原版，或在案例讲解里复制一份到我的脚本。副本默认不响应全局快捷键。"),
        ("为什么改了循环次数，试跑还是一次？", "F5 使用当前图表，固定执行一次。点保存全部，再从试跑下拉菜单选「运行正式版本」。"),
        ("循环为什么不再使用上次找到的坐标？", "本轮没执行找图时，上轮的命中结果和坐标都不再有效。把判断和点击放在执行找图的路径上。确需重复使用时，明确写入变量。"),
        ("分支为什么报条件缺值？", "未命中是有效的 False；没执行或没提供条件值则是缺值。检查条件来源是否在本次执行路径上。已接线的条件不读取旧的手动值。"),
        ("为什么删除函数时看到引用检查？", "其他节点还在调用它。点问题行定位并改接或移除调用。取消公开前也会检查跨资产调用。未引用的个人函数和辅助事件图可从回收站恢复；主图使用文件 → 保存历史 → 删除主图前。"),
        ("怎么找回误删的脚本？", "先在资产列表撤销，或从资产 → 回收站恢复对应批次。恢复后保存全部，核对热键再开启全局快捷键响应。"),
        ("固定面板和固定本次有什么区别？", "底栏的图钉固定面板布局；运行记录里的「固定本次」留下当前批次的快照，不影响下一次执行。可从批次列表切回快照。"),
        ("旧步骤去哪了？", "所有批次共享记录上限，默认 2,000 步。设置 → 运行与窗口可改为 500、2,000、5,000 或 10,000 步。保存数据用运行记录 → … → 导出筛选结果。"),
        ("函数参数改动后，怎样找回以前的连线？", "个人资产编译时若要断开失效连线，会先要求确认并自动保存编译前副本。通过「文件 → 保存历史 → 编译前」以草稿打开。"),
        ("为什么资产库里看不到演示案例？", "在资产面板左下角点「演示案例」。入口可在设置 → 外观中取消隐藏；帮助中心也能打开所有内置练习。"),
        ("以前的演示脚本去哪了？", "内置原版请到「演示案例」查看。保存过的个人副本仍在资产列表，启动时不会再按名称和节点结构自动归档。"),
        ("关闭窗口后程序还在吗？", "若选择最小化到托盘，请从托盘图标右键菜单退出。切换版本前先退出旧版。")
    ];

    private void Questions() => Navigate("常见问题", "", () =>
    {
        Heading("常见问题", "从现象开始，检查设置和接线。");
        foreach (var (q, a) in Faq) { Section(q); Put(Box(Text(a, 14))); }
    });

    private void About() => Navigate("关于节点喵", "", () =>
    {
        Heading("节点喵  ·  " + Version, "NodeMeow     /     Windows x64");
        Put(Box(Text("本手册和案例已内置，可离线使用。内容基于此前的《开始使用》《工作台图解》《格式化文本与节点速查》《画布、变量与节点速查》整理，按当前界面和快捷键更新。", 14)));
        Put(Text($"共 {Handbook.Chapters.Length} 章手册、{Lessons.All.Length} 个案例、{NodePresentationCatalog.All.Count} 种节点。学习进度保存在本机。", 14));
        Section("案例管理");
        Put(Actions(("查看演示案例", Examples), ("显示内置入口", () => Notify(_host.RestoreLessons()))));
    });

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        string term = Search.Text.Trim();
        Placeholder.Visibility = term.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = term.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_navigating) return;
        if (term.Length == 0) { if (_searching) GoBack(); return; }
        Navigate("搜索结果", term, () =>
        {
            bool Match(string text) => term.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .All(token => text.Contains(token, StringComparison.OrdinalIgnoreCase));
            int count = 0;
            foreach (var c in Handbook.Chapters.Where(c => Match(c.Title + c.Goal + c.Tip + string.Join(" ", c.Steps))))
            {
                Put(Row(c.Title, c.Goal, () => ReadChapter(c), "手册"));
                count++;
            }
            foreach (var l in Lessons.All.Where(l => l.Matches(term)))
            {
                Put(Row(l.Caption, l.Goal, () => ReadLesson(l), "案例"));
                count++;
            }
            foreach (var n in NodePresentationCatalog.All.Where(n =>
                         _nodes.TryGetDefinition(n.Kind, out var def) && NodePaletteController.MatchesFilter(def,term) ||
                         Match(NodeGuide.Explain(n.Kind) + " " + NodeGuide.Sample(n.Kind))))
            {
                Put(Row(n.DisplayName, NodeGuide.Explain(n.Kind), () => ReadNode(n.Kind), "节点"));
                count++;
            }
            foreach (var (q, a) in Faq.Where(f => Match(f.Q + f.A))) { Put(Box(Text(q + "\n" + a))); count++; }
            if (count == 0) Heading("没有找到匹配内容", "试试“找图”“数组”或“格式化文本”。");
        }, search: true);
    }
}
