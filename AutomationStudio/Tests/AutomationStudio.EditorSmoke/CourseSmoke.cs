using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckCourses(MainWindow w)
    {
        w.Width = 1450;
        w.Height = 900;
        Idle(w);
        var help = new HelpCenter(w)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0
        };
        help.Show();
        bool Has(string text) => Visuals<TextBlock>(help.Page).Any(t => t.Text.Contains(text));
        Button Link(string caption) => Visuals<Button>(help.Page).Single(b => Equals(b.Content, caption));
        T Part<T>(bool right, string name) where T : class => w.DockPart<T>(right,name);
        int Cards(bool right) => Part<WrapPanel>(right, "ShelfCards").Children.OfType<Border>().Count();
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            help.CourseIndex();
            Idle(help);
            Require(Course.Units.All(l => Has(l.Caption)), "Course directory is incomplete");
            foreach (var lesson in Lessons.All)
            {
                help.ReadLesson(lesson);
                Idle(help);
                Require(help.Status.Visibility != Visibility.Visible && Has(lesson.Expected),
                    $"{lesson.Title}: {help.Status.Text}");
                Require(DemoLibrary.Preview(lesson).Frames!.All(f => Has(f.Text)), "Missing notes: " + lesson.Title);
                if (lesson.Unit > 0)
                    Require(Has(lesson.Challenge) && Has("创建实操副本") == lesson.HasLiveCopy, "Wrong practice mode");
            }
            help.ReadLesson(Course.Units[0]);
            Click(Link("标记已练习"));
            Require(w.HelpSettings.CompletedLessons.Contains(Course.Units[0].Key), "Course progress missing");
            Click(Link("下一课  →"));
            Require(Has(Course.Units[1].Caption), "Cannot advance");
            Click(Link("上一课"));
            Click(Link("标为未练习"));
            Require(!w.HelpSettings.CompletedLessons.Contains(Course.Units[0].Key), "Cannot unmark");
            help.ReadLesson(Course.Units[13]);
            Idle(help);
            Capture(help, "Course" + theme);
            Click(Link("放大接线图"));
            Idle(help);
            Require(Visuals<ScrollViewer>(help.Page).Any(s => s.ScrollableWidth > 0), "Full-size diagram cannot pan");
            Click(Link("适应宽度"));
            Console.WriteLine($"PASS {theme}: 75 lessons with diagrams, notes, challenges, modes and progress");
        }

        w.OpenLesson(Course.Units[0], false);
        Idle(w);
        Require(!w.PreviousLesson.IsEnabled && w.NextLesson.IsEnabled, "Lesson one navigation");
        Click(w.NextLesson);
        Idle(w);
        Require(w.EditorSessions.Single(s => s.IsActive).ContentAsset.PracticeKey == Course.Units[1].Key, "Next practice");
        Click(w.PreviousLesson);
        Idle(w);
        Require(w.EditorSessions.Count == 2, "Practice should reopen, not duplicate");
        w.OpenLesson(Course.Units[^1], false);
        Idle(w);
        Require(!w.NextLesson.IsEnabled && w.PreviousLesson.IsEnabled, "Last lesson navigation");
        w.OpenLesson(Course.Units[1], false);
        Idle(w);
        var current = w.EditorSessions.Single(s => s.IsActive);
        var surface = current.Surface!;
        var delay = current.Nodes.OfType<DelayNodeViewModel>().Single();
        current.SurfaceContext!.SelectNode(delay);
        Idle(w);
        surface.ShowQuickEdit(delay,surface.GraphViewport,"",null);
        surface.QuickValueBox.Text = "-100";
        Idle(w);
        help.ReadLesson(Course.Units[2]);
        Click(Link("复制到我的脚本"));
        Idle(w);
        Require(w.ContentBrowserItems.Count == 0 && current.IsActive && surface.IsQuickEditing &&
            surface.QuickValueBox.Text == "-100" && help.Status.Visibility == Visibility.Visible,
            "Invalid practice edit was discarded when copying from help");
        RouteKey(w,Key.Escape);
        Idle(w);
        Require(!surface.IsQuickEditing, "Escape failed");
        Console.WriteLine("PASS navigation, practice reuse and invalid quick-edit guard");

        Click(Visuals<Button>(w.RightDockRail).Single(b => Equals(b.Tag,Drawer.Assets)));
        Idle(w);
        var left = Part<Button>(false,"DemoShelfButton");
        var right = Part<Button>(true,"DemoShelfButton");
        left.Visibility = right.Visibility = Visibility.Collapsed;
        w.HelpSettings.HideDemoFolder = true;
        w.RestoreLessons();
        Require(left.IsVisible && right.IsVisible && !w.HelpSettings.HideDemoFolder, "Both docks must restore the entry");
        Click(left); Idle(w);
        Click(right); Idle(w);
        Require(Cards(false)==75 && Cards(true)==75, $"Shelf counts: {Cards(false)} / {Cards(true)}");
        Part<ComboBox>(true,"ShelfStage").SelectedItem = "日常脚本";
        Part<ComboBox>(true,"ShelfDifficulty").SelectedItem = "进阶";
        Idle(w);
        Require(Cards(true)==5 && Cards(false)==75, "Independent stage and difficulty filters");
        foreach (string term in new[] { "500 延迟", "794", "连续 重置", "实战 巡检" })
        {
            Part<TextBox>(false,"ShelfQuery").Text = term;
            help.Search.Text = term;
            Idle(help);
            int count = Lessons.All.Count(l => l.Matches(term));
            Require(count > 0 && Cards(false) == count && Cards(true)==5 &&
                Visuals<TextBlock>(help.Page).Count(t => t.Text=="案例") == count,
                $"Shelf/help search mismatch: {term} / {Cards(false)} / {count}");
        }
        Require(w.ContentBrowserItems.Count == 0, "Course browsing changed personal assets");
        Console.WriteLine("PASS both docks restored and independently searchable; results agree with help");
        help.ReadNode(NodeKind.Keyboard);
        Idle(help);
        Require(Has(Course.Units[18].Caption), "Keyboard F1 did not link to opt-in exercise: " + help.Status.Text);
        help.ReadLesson(Course.Units[18]);
        Idle(help);
        bool accept = false;
        int confirmations = 0;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, args) =>
            {
                if (sender is not Window dialog || args.OriginalSource != dialog ||
                    dialog.Title != "创建实操副本" || dialog.Owner != help) return;
                dialog.Opacity = 0;
                dialog.Dispatcher.BeginInvoke(() =>
                {
                    confirmations++;
                    Click(Visuals<Button>(dialog).Single(b => Equals(b.Content, accept ? "创建副本" : "取消")));
                });
            }));
        var create = Visuals<Button>(help.Page).Single(b => Visuals<TextBlock>(b).Any(t => t.Text == "创建实操副本…"));
        Click(create);
        Idle(w);
        Require(confirmations == 1 && !w.ContentBrowserItems.Any(), "Cancelled live copy created an asset");
        accept = true;
        Click(create);
        Idle(w);
        var live = w.ContentBrowserItems.Single();
        Require(confirmations == 2 && !w.IsExecuting && !live.IsPractice && !live.IsScriptEnabled &&
            !live.RunSettings.StartHotkey.IsConfigured && live.Name.EndsWith(" · 实操") &&
            w.EditorSessions.Single(s => s.IsActive).Nodes.OfType<KeyboardNodeViewModel>().Count() == 1 &&
            w.Journal.Snapshot().Length == 0, "Explicit copy must be disarmed, separate and not executed");
        help.Close();
        Console.WriteLine("PASS F1 -> simulated lesson, cancel and confirm live copy without triggering keyboard");
    }
}
