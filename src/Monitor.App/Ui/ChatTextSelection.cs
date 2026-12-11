using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PcHeatMonitor.App.ViewModels;

namespace PcHeatMonitor.App.Ui;

/// <summary>
/// Selecting and copying chat text (task 14). Each piece of a bubble is its own read-only text box, so this keeps one
/// selection at a time across the chat, makes Ctrl+A select the whole bubble (every piece, highlighted together) and
/// makes Copy take the whole message then. Separate from the window so tests can drive it with real text boxes.
/// Task 15: AI answers are a read-only <see cref="RichTextBox"/> (bold, lists); both kinds are handled alike.
/// </summary>
public sealed class ChatTextSelection(Action<string> copy)
{
    private readonly List<TextBoxBase> _selected = [];
    private ChatMessageViewModel? _all;

    /// <summary>The bubble whose text is all selected, if any.</summary>
    public ChatMessageViewModel? AllSelected => _all;

    /// <summary>The bubble (a border carrying the message as Tag) that holds this element.</summary>
    public static FrameworkElement? BubbleOf(DependencyObject? d)
    {
        for (; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Border { Tag: ChatMessageViewModel } b) return b;
        return null;
    }

    public static ChatMessageViewModel? MessageOf(DependencyObject? d) => BubbleOf(d)?.Tag as ChatMessageViewModel;

    /// <summary>The visible read-only text boxes inside an element, in reading order.</summary>
    public static IEnumerable<TextBoxBase> TextBoxesIn(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            // Collapsed or hidden pieces (an empty error line, "More" while closed) are skipped. Visibility is read
            // from the element itself, not from whether a window is on screen.
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            if (child is TextBoxBase { IsReadOnly: true } t) yield return t;
            else foreach (var t2 in TextBoxesIn(child)) yield return t2;
        }
    }

    /// <summary>Drops every highlight except the one in <paramref name="except"/> (where the user just clicked).</summary>
    public void Clear(TextBoxBase? except = null)
    {
        foreach (var t in _selected.Where(t => t != except)) Unselect(t);
        _selected.Clear();
        if (except is not null) _selected.Add(except);
        _all = null;
    }

    /// <summary>Every visible piece of one bubble selected, highlighted together (Ctrl+A, "Select all").</summary>
    public void SelectBubble(FrameworkElement bubble)
    {
        Clear();
        var boxes = TextBoxesIn(bubble).ToList();
        // A box draws its (inactive) highlight only once it has had focus: visit each, end on the first.
        foreach (var t in boxes) { t.Focus(); t.SelectAll(); _selected.Add(t); }
        boxes.FirstOrDefault()?.Focus();
        _all = bubble.Tag as ChatMessageViewModel;
    }

    /// <summary>Ctrl+A and Ctrl+C inside a bubble. True when handled (the text box's own handling is skipped).</summary>
    public bool HandleKey(TextBoxBase box, Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.Control) return false;
        if (key == Key.A && BubbleOf(box) is { } bubble) { SelectBubble(bubble); return true; }
        if (key is Key.C or Key.Insert) { CopySelection(box); return true; }
        return false;
    }

    /// <summary>Copy: the whole message when its bubble is all selected, else the selected words, else nothing.</summary>
    public void CopySelection(TextBoxBase? box)
    {
        if (_all is { } m && box is not null && MessageOf(box) == m) copy(m.CopyText);
        else if (box is not null && HasSelection(box)) copy(ChatMessageViewModel.Clean(SelectedText(box)));
    }

    /// <summary>"Copy" from the right-click menu: the selection, or the whole message when nothing is selected.</summary>
    public void CopyFromMenu(DependencyObject? target)
    {
        if (target is TextBoxBase t && HasSelection(t)) CopySelection(t);
        else if (MessageOf(target) is { } m) copy(m.CopyText);
    }

    public void CopyMessage(DependencyObject? target)
    {
        if (MessageOf(target) is { } m) copy(m.CopyText);
    }

    public static bool HasSelection(TextBoxBase box) => box switch
    {
        TextBox t => t.SelectionLength > 0,
        RichTextBox r => !r.Selection.IsEmpty,
        _ => false,
    };

    /// <summary>The selected words; from an AI answer, list markers aren't part of the text, so just the words.</summary>
    public static string SelectedText(TextBoxBase box) => box switch
    {
        TextBox t => t.SelectedText,
        RichTextBox r => r.Selection.Text.Replace("\r\n", "\n").Trim(),
        _ => "",
    };

    public static void Unselect(TextBoxBase box)
    {
        if (box is TextBox t) t.Select(0, 0);
        else if (box is RichTextBox r) r.Selection.Select(r.Document.ContentStart, r.Document.ContentStart);
    }
}
