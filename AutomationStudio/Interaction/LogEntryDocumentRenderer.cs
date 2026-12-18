using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AutomationStudioWpf.Logging;
using WpfRichTextBox = System.Windows.Controls.RichTextBox;

namespace AutomationStudioWpf.Interaction;

internal static class LogEntryDocumentRenderer
{
    // Keep copy-all and display prefixes identical, including the space before the message.
    internal static string Prefix(LogEntry entry)
    {
        string level = $"[{LoggingModule.LevelLabel(entry.Level)}]";
        return $"[{entry.Timestamp}] {level,-7} ";
    }

    public static Block CreateBlock(LogEntry entry, WpfRichTextBox owner, Dictionary<string, double>? widths = null)
    {
        var paragraph = new Paragraph { Foreground = LoggingModule.GetLevelBrush(entry.Level) };
        string prefix = Prefix(entry);
        ApplyIndent(paragraph, prefix, owner, widths);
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

    private static void ApplyIndent(Paragraph paragraph, string prefix, WpfRichTextBox owner, Dictionary<string, double>? widths = null)
    {
        // Display rounds each glyph advance; Ideal keeps fractional advances.
        // Measure in the actual host mode, including the space before the body.
        if (widths == null || !widths.TryGetValue(prefix, out double indent))
        {
            var formatted = new FormattedText(
                prefix, CultureInfo.CurrentUICulture, owner.FlowDirection,
                new Typeface(owner.FontFamily, owner.FontStyle, owner.FontWeight, owner.FontStretch),
                owner.FontSize, owner.Foreground, null, TextOptions.GetTextFormattingMode(owner),
                VisualTreeHelper.GetDpi(owner).PixelsPerDip);
            indent = formatted.WidthIncludingTrailingWhitespace;
            if (widths != null) widths[prefix] = indent;
        }
        paragraph.Margin = new Thickness(indent, 0, 0, 0);
        paragraph.TextIndent = -indent;
    }
}
