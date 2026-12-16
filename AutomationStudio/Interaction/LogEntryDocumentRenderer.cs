using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AutomationStudioWpf.Logging;
using WpfRichTextBox = System.Windows.Controls.RichTextBox;

namespace AutomationStudioWpf.Interaction;

internal static class LogEntryDocumentRenderer
{
    public static Block CreateBlock(LogEntry entry, WpfRichTextBox owner)
    {
        var paragraph = new Paragraph { Foreground = LoggingModule.GetLevelBrush(entry.Level) };

        // Reserve the same column for [INFO], [WARN] and [ERROR] in the log's
        // monospace font. The original message and file log are not padded.
        string level = $"[{LoggingModule.LevelLabel(entry.Level)}]";
        string prefix = $"[{entry.Timestamp}] {level,-7} ";
        ApplyIndent(paragraph, prefix, owner);
        paragraph.Inlines.Add(new Run(prefix));

        string[] lines = (entry.Message ?? string.Empty).ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) paragraph.Inlines.Add(new LineBreak());
            paragraph.Inlines.Add(new Run(lines[i]));
        }

        return paragraph;
    }

    public static void TrackDpi(Window window, WpfRichTextBox owner)
    {
        // Existing paragraphs keep their numeric indents across monitor changes.
        // Reflow in place to preserve the selection and scroll position.
        double previous = VisualTreeHelper.GetDpi(owner).PixelsPerDip;
        void Update()
        {
            double current = VisualTreeHelper.GetDpi(owner).PixelsPerDip;
            if (current == previous) return;
            previous = current;
            using (owner.DeclareChangeBlock())
            {
                foreach (var paragraph in owner.Document.Blocks.OfType<Paragraph>())
                    if (paragraph.Inlines.FirstInline is Run prefix)
                        ApplyIndent(paragraph, prefix.Text, owner);
            }
        }
        owner.Loaded += (_, _) => Update();
        window.DpiChanged += (_, _) => owner.Dispatcher.InvokeAsync(Update);
    }

    private static void ApplyIndent(Paragraph paragraph, string prefix, WpfRichTextBox owner)
    {
        // Display rounds each glyph advance; Ideal keeps fractional advances.
        // Measure in the actual host mode, including the space before the body.
        var formatted = new FormattedText(
            prefix, CultureInfo.CurrentUICulture, owner.FlowDirection,
            new Typeface(owner.FontFamily, owner.FontStyle, owner.FontWeight, owner.FontStretch),
            owner.FontSize, owner.Foreground, null, TextOptions.GetTextFormattingMode(owner),
            VisualTreeHelper.GetDpi(owner).PixelsPerDip);
        double indent = formatted.WidthIncludingTrailingWhitespace;
        paragraph.Margin = new Thickness(indent, 0, 0, 0);
        paragraph.TextIndent = -indent;
    }
}
