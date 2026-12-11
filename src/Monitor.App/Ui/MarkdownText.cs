using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Ui;

/// <summary>
/// Task 15: an AI answer's safe markdown subset (<see cref="ChatMarkdown"/>: bold, bullet and numbered lists, line
/// breaks, inline code) shown in a read-only <see cref="RichTextBox"/>, so it stays selectable. There are no links,
/// images or HTML in what's built: only runs of text. The box is sized to its text (a rich text box doesn't do that by
/// itself), up to its MaxWidth, so short answers keep a small bubble.
/// </summary>
public static class MarkdownText
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.RegisterAttached(
        "Markdown", typeof(string), typeof(MarkdownText), new PropertyMetadata("", (d, e) => { if (d is RichTextBox r) Show(r, e.NewValue as string ?? ""); }));

    public static string GetMarkdown(DependencyObject d) => (string)d.GetValue(MarkdownProperty);
    public static void SetMarkdown(DependencyObject d, string value) => d.SetValue(MarkdownProperty, value);

    private const double ListIndent = 16;
    private const double BlockGap = 5;

    public static void Show(RichTextBox box, string markdown)
    {
        var blocks = ChatMarkdown.Parse(markdown);
        box.Document = Build(blocks);
        box.Width = NaturalWidth(blocks, box);
    }

    /// <summary>The document: paragraphs (line breaks kept), lists with "•" or numbers, bold runs, code in a mono font.</summary>
    public static FlowDocument Build(IReadOnlyList<MdBlock> blocks)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0) };
        List? list = null;
        foreach (var b in blocks)
        {
            if (b.Kind == MdBlockKind.Paragraph)
            {
                list = null;
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, BlockGap) };
                p.Inlines.AddRange(Inlines(b.Spans));
                doc.Blocks.Add(p);
                continue;
            }
            var marker = b.Kind == MdBlockKind.Bullet ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal;
            if (list is null || list.MarkerStyle != marker)
            {
                list = new List { MarkerStyle = marker, Margin = new Thickness(0, 0, 0, BlockGap), Padding = new Thickness(ListIndent, 0, 0, 0) };
                if (b.Kind == MdBlockKind.Numbered) list.StartIndex = Math.Max(1, b.Number);
                doc.Blocks.Add(list);
            }
            var item = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
            item.Inlines.AddRange(Inlines(b.Spans));
            list.ListItems.Add(new ListItem(item));
        }
        if (doc.Blocks.LastBlock is { } last) last.Margin = new Thickness(0);
        return doc;
    }

    private static IEnumerable<Inline> Inlines(IReadOnlyList<MdSpan> spans)
    {
        foreach (var s in spans)
        {
            var lines = s.Text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0) yield return new LineBreak();
                if (lines[i].Length == 0) continue;
                Inline run = new Run(lines[i]);
                if (s.Code) run = new Run(lines[i]) { FontFamily = new FontFamily("Cascadia Mono, Consolas"), Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)) };
                else if (s.Bold) run = new Bold(run);
                yield return run;
            }
        }
    }

    /// <summary>The width the text wants (each block measured as a wrapping text block), within the box's MaxWidth.</summary>
    private static double NaturalWidth(IReadOnlyList<MdBlock> blocks, RichTextBox box)
    {
        var max = double.IsInfinity(box.MaxWidth) ? 244 : box.MaxWidth;
        double widest = 0;
        foreach (var b in blocks)
        {
            var indent = b.Kind == MdBlockKind.Paragraph ? 0 : ListIndent + 2;
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = box.FontFamily, FontSize = box.FontSize };
            tb.Inlines.AddRange(Inlines(b.Spans));
            tb.Measure(new Size(Math.Max(10, max - indent - 6), double.PositiveInfinity));
            widest = Math.Max(widest, tb.DesiredSize.Width + indent);
        }
        // A little room for the caret and the editor's own padding, so the measured line never wraps.
        return Math.Min(max, Math.Ceiling(widest) + 8);
    }
}
