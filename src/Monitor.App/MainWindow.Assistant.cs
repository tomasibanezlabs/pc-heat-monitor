using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using PcHeatMonitor.App.Assistant;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App;

/// <summary>
/// "Ask about your PC" (task 12), as a compact chat window (task 13): a mascot button bottom right opens a ~360 × 520
/// chat that floats over the dashboard, like opening a chat in a messaging app. – minimises it (the draft stays),
/// ✕ and Esc close it (the draft goes); the conversation is kept either way.
/// </summary>
public partial class MainWindow
{
    /// <summary>The chat's size, scaled with DPI by WPF; never more than ~40 % of the window's width.</summary>
    internal const double ChatWidth = 360, ChatHeight = 520, ChatMinWidth = 260;

    private bool _askHooked;

    /// <summary>From the tray menu ("Ask about your PC") and the mascot button.</summary>
    public void OpenAssistant()
    {
        HookAssistant();
        if (_vm.AssistantOpen) _ = _vm.Assistant.OpenAsync();   // already open (kept from earlier): fresh chips
        else _vm.AssistantOpen = true;
        FitAssistant();
        AnimateChat(opening: true, then: null);
        Dispatcher.BeginInvoke(() => { AskScroll.ScrollToEnd(); AskInput.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void HookAssistant()
    {
        if (_askHooked) return;
        _askHooked = true;
        _vm.Assistant.Messages.CollectionChanged += OnAskMessages;
        SizeChanged += (_, _) => FitAssistant();
    }

    /// <summary>Width: 360, but at most ~40 % of the window (never under 260); height: 520, but it always fits.</summary>
    internal static (double Width, double Height) ChatSize(double windowWidth, double windowHeight) =>
        (Math.Max(ChatMinWidth, Math.Min(ChatWidth, windowWidth * 0.4)), Math.Max(240, Math.Min(ChatHeight, windowHeight - 120)));

    private void FitAssistant()
    {
        var (w, h) = ChatSize(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
        AssistantPanel.Width = w;
        AssistantPanel.Height = h;
    }

    /// <summary>Pops up from the button (scale + fade, ~160 ms); skipped when Windows' animations are off.</summary>
    private void AnimateChat(bool opening, Action? then)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            ChatScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
            ChatScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
            AssistantPanel.BeginAnimation(OpacityProperty, null);
            then?.Invoke();
            return;
        }
        var d = TimeSpan.FromMilliseconds(opening ? 170 : 120);
        var ease = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn };
        var scale = new DoubleAnimation(opening ? 0.9 : 1, opening ? 1 : 0.9, d) { EasingFunction = ease };
        var fade = new DoubleAnimation(opening ? 0 : 1, opening ? 1 : 0, d) { EasingFunction = ease };
        if (then is not null) fade.Completed += (_, _) =>
        {
            then();
            // Leave it ready (full size) for the next open.
            ChatScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
            ChatScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
            AssistantPanel.BeginAnimation(OpacityProperty, null);
        };
        ChatScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, scale);
        ChatScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, scale);
        AssistantPanel.BeginAnimation(OpacityProperty, fade);
    }

    private void OnAskMessages(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => AskScroll.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Background);

    private void AskButton_Click(object sender, RoutedEventArgs e) => OpenAssistant();

    private void AskClose_Click(object sender, RoutedEventArgs e) => CloseAssistant(keepDraft: false);

    private void AskMinimize_Click(object sender, RoutedEventArgs e) => CloseAssistant(keepDraft: true);

    /// <summary>✕ / Esc close (the typed draft goes); – minimises (it stays). The conversation stays either way.</summary>
    private void CloseAssistant(bool keepDraft)
    {
        if (!_vm.AssistantOpen) return;
        if (!keepDraft && !_vm.Assistant.IsBusy) _vm.Assistant.Input = "";
        if (_vm.Assistant.Confirming) _vm.Assistant.CancelConfirm();
        AnimateChat(opening: false, then: () =>
        {
            _vm.AssistantOpen = false;
            AskButton.Focus();
        });
    }

    private void AskClear_Click(object sender, RoutedEventArgs e) => _vm.Assistant.Clear();

    private async void AskSend_Click(object sender, RoutedEventArgs e)
    {
        await _vm.Assistant.SendAsync();
        AskInput.Focus();
    }

    private async void AskInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        if (_vm.Assistant.CanSend) await _vm.Assistant.SendAsync();
    }

    private async void AskChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ChipViewModel chip }) await _vm.Assistant.AskChipAsync(chip);
    }

    /// <summary>The chips scroll sideways with the mouse wheel.</summary>
    private void ChipScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableWidth <= 0) return;
        sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta / 3.0);
        e.Handled = true;
    }

    /// <summary>A button under an answer: open Reliability Monitor, or Settings → Assistant. Nothing here changes the PC.</summary>
    private void AskAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ChatMessageViewModel m }) return;
        switch (m.Action)
        {
            case ReplyAction.ReliabilityMonitor:
                CrashLogReader.OpenReliabilityMonitor();
                break;
            case ReplyAction.AssistantSettings:
                var sw = new SettingsWindow { Owner = this };
                sw.Loaded += (_, _) => sw.ScrollToAssistant();
                sw.ShowDialog();
                break;
        }
    }

    private async void AskConfirm_Click(object sender, RoutedEventArgs e) => await _vm.Assistant.ConfirmAsync();

    private void AskCancel_Click(object sender, RoutedEventArgs e) => _vm.Assistant.CancelConfirm();

    /// <summary>Development renders: open the chat, optionally ask a question (offline) or show the preview.</summary>
    public async Task OpenAssistantForRender(string? question, bool preview, bool more = false)
    {
        OpenAssistant();
        await _vm.Assistant.OpenAsync();
        if (!string.IsNullOrWhiteSpace(question))
        {
            foreach (var q in question.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (preview) _vm.Assistant.Input = q;
                else await _vm.Assistant.AskAsync(q, null);
            }
        }
        if (preview) _vm.Assistant.ShowPreview = true;
        if (more && _vm.Assistant.Messages.LastOrDefault(m => m.HasMore) is { } last) last.ShowMore = true;
    }

    /// <summary>Esc in the chat closes it (the Details pop-up, when open, takes Esc first).</summary>
    private bool AssistantHandlesEscape()
    {
        if (!_vm.AssistantOpen || !AssistantPanel.IsKeyboardFocusWithin) return false;
        if (_vm.Assistant.Confirming) _vm.Assistant.CancelConfirm(); else CloseAssistant(keepDraft: false);
        return true;
    }
}
