using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using RichTextBox = System.Windows.Controls.RichTextBox;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class LogAlignmentTests
{
    [STATestMethod]
    [DataRow(TextFormattingMode.Display, 12d, 1d)]
    [DataRow(TextFormattingMode.Ideal, 12d, 1d)]
    [DataRow(TextFormattingMode.Display, 14d, 1d)]
    [DataRow(TextFormattingMode.Display, 12d, 1.25d)]
    [DataRow(TextFormattingMode.Display, 12d, 1.5d)]
    [DataRow(TextFormattingMode.Display, 12d, 2d)]
    public void BodyStartsInOneColumnAcrossExplicitAndSoftBreaks(TextFormattingMode mode, double size, double scale)
    {
        var font = new FontFamily("Consolas, Microsoft YaHei UI");
        var view = new RichTextBox
        {
            FontFamily = font, FontSize = size, Foreground = Brushes.Black,
            Document = new FlowDocument { PagePadding = new Thickness(0), FontFamily = font, FontSize = size },
            Width = 375, Height = 420
        };
        VisualTreeHelper.SetRootDpi(view, new DpiScale(scale, scale));
        TextOptions.SetTextFormattingMode(view, mode);
        view.Document.Blocks.Clear();
        const string message = "是否找到True\r\n相似度100\n中心点：(2133, 439)";
        foreach (var level in new[] { LogLevel.Info, LogLevel.Warn, LogLevel.Error })
            view.Document.Blocks.Add(LogEntryDocumentRenderer.CreateBlock(new("17:03:31", level, message), view));
        view.Document.Blocks.Add(LogEntryDocumentRenderer.CreateBlock(new("17:03:32", LogLevel.Info,
            string.Concat(Enumerable.Repeat("自动换行", 18))), view));

        view.Measure(new Size(view.Width, view.Height));
        view.Arrange(new Rect(view.DesiredSize));
        view.UpdateLayout();
        var positions = new List<double>();
        foreach (var p in view.Document.Blocks.OfType<Paragraph>())
        {
            var body = p.Inlines.OfType<Run>().Skip(1).ToArray();
            foreach (var line in body)
            {
                var rect = line.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                Assert.IsFalse(rect.IsEmpty);
                positions.Add(rect.Left);
            }
            if (body.Length == 1)
            {
                var next = body[0].ContentStart.GetLineStartPosition(1);
                Assert.IsNotNull(next);
                positions.Add(next.GetCharacterRect(LogicalDirection.Forward).Left);
            }
        }
        Assert.AreEqual(11, positions.Count);
        Assert.IsTrue(positions.Max() - positions.Min() < .51, string.Join(", ", positions));
        StringAssert.Contains(new TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text.ReplaceLineEndings("\n"),
            message.ReplaceLineEndings("\n"));
    }
}
