using System.Text;
using System.Text.RegularExpressions;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>A piece of a line: plain, <see cref="Bold"/> or <see cref="Code"/>.</summary>
public sealed record MdSpan(string Text, bool Bold = false, bool Code = false);

public enum MdBlockKind { Paragraph, Bullet, Numbered }

/// <summary>A paragraph (its lines kept), a bullet, or a numbered item (<see cref="Number"/>).</summary>
public sealed record MdBlock(MdBlockKind Kind, IReadOnlyList<MdSpan> Spans, int Number = 0);

/// <summary>
/// Task 15: the small, safe markdown subset an AI answer may use: **bold**, "- " / "* " / "• " bullets, "1. "
/// numbered items, line breaks and `inline code`. Everything else is shown as text: headings lose their #, links show
/// their words and address as plain text (never clickable), images their description; HTML tags are dropped. Nothing
/// here opens, loads or runs anything.
/// </summary>
public static partial class ChatMarkdown
{
    public static IReadOnlyList<MdBlock> Parse(string? text)
    {
        var blocks = new List<MdBlock>();
        var para = new List<string>();
        void Flush()
        {
            if (para.Count > 0) blocks.Add(new MdBlock(MdBlockKind.Paragraph, Inline(string.Join("\n", para))));
            para.Clear();
        }
        foreach (var rawLine in Normalize(text ?? "").Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (line.Trim().Length == 0) { Flush(); continue; }
            if (Bullet().Match(line) is { Success: true } b) { Flush(); blocks.Add(new MdBlock(MdBlockKind.Bullet, Inline(b.Groups[1].Value))); continue; }
            if (Numbered().Match(line) is { Success: true } n)
            {
                Flush();
                blocks.Add(new MdBlock(MdBlockKind.Numbered, Inline(n.Groups[2].Value), int.TryParse(n.Groups[1].Value, out var k) ? k : 1));
                continue;
            }
            if (Heading().Match(line) is { Success: true } h) { Flush(); blocks.Add(new MdBlock(MdBlockKind.Paragraph, [new MdSpan(Strip(h.Groups[1].Value), Bold: true)])); continue; }
            if (Rule().IsMatch(line)) { Flush(); continue; }
            para.Add(line.Trim());
        }
        Flush();
        return blocks;
    }

    /// <summary>Plain text for copying and for the chat history: no asterisks or backticks; "• " bullets, "1. " items.</summary>
    public static string ToPlain(string? text)
    {
        var sb = new StringBuilder();
        MdBlockKind? before = null;
        foreach (var b in Parse(text))
        {
            // Items of one list on consecutive lines; a blank line between paragraphs and around lists.
            if (sb.Length > 0) sb.Append(b.Kind != MdBlockKind.Paragraph && b.Kind == before ? "\n" : "\n\n");
            before = b.Kind;
            sb.Append(b.Kind switch { MdBlockKind.Bullet => "• ", MdBlockKind.Numbered => $"{b.Number}. ", _ => "" });
            foreach (var s in b.Spans) sb.Append(s.Text);
        }
        return sb.ToString();
    }

    /// <summary>One line or paragraph → spans. Unpaired markers are dropped rather than shown.</summary>
    public static IReadOnlyList<MdSpan> Inline(string text)
    {
        text = Links(text);
        var spans = new List<MdSpan>();
        var i = 0;
        var plain = new StringBuilder();
        void Plain() { if (plain.Length > 0) { spans.Add(new MdSpan(plain.ToString())); plain.Clear(); } }
        while (i < text.Length)
        {
            if (text[i] == '`' && text.IndexOf('`', i + 1) is var endCode and > 0)
            {
                Plain();
                spans.Add(new MdSpan(text[(i + 1)..endCode], Code: true));
                i = endCode + 1;
                continue;
            }
            if (i + 1 < text.Length && (text[i], text[i + 1]) is ('*', '*') or ('_', '_'))
            {
                var marker = text.Substring(i, 2);
                var end = text.IndexOf(marker, i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Plain();
                    spans.Add(new MdSpan(Strip(text[(i + 2)..end]), Bold: true));
                    i = end + 2;
                    continue;
                }
                i += 2;   // unpaired: dropped
                continue;
            }
            plain.Append(text[i]);
            i++;
        }
        Plain();
        // Single *italics* / stray asterisks around words: shown as plain words.
        return [.. spans.Select(s => s.Code ? s : s with { Text = Italic().Replace(s.Text, "$1") })];
    }

    private static string Strip(string text) => Italic().Replace(text.Replace("**", "").Replace("__", ""), "$1");

    /// <summary>Line endings unified; HTML tags dropped (shown as nothing, never rendered).</summary>
    private static string Normalize(string text) => Html().Replace(text.Replace("\r\n", "\n").Replace('\r', '\n'), "");

    /// <summary>![alt](url) → alt; [words](url) → words (url), as plain text.</summary>
    private static string Links(string text) =>
        LinkRe().Replace(ImageRe().Replace(text, "$1"), m => m.Groups[1].Value == m.Groups[2].Value ? m.Groups[1].Value : $"{m.Groups[1].Value} ({m.Groups[2].Value})");

    [GeneratedRegex(@"^\s{0,6}[-*•+]\s+(.+)$")] private static partial Regex Bullet();
    [GeneratedRegex(@"^\s{0,6}(\d{1,3})[.)]\s+(.+)$")] private static partial Regex Numbered();
    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(.+?)\s*#*$")] private static partial Regex Heading();
    [GeneratedRegex(@"^\s{0,3}([-*_]\s*){3,}$")] private static partial Regex Rule();
    [GeneratedRegex(@"</?[A-Za-z][^<>]*>")] private static partial Regex Html();
    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")] private static partial Regex ImageRe();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex LinkRe();
    [GeneratedRegex(@"(?<![\w*])\*(?!\s)([^*\n]+?)(?<!\s)\*(?![\w*])")] private static partial Regex Italic();
}
