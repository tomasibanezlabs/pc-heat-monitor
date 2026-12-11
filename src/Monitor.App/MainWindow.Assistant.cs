using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using PcHeatMonitor.App.ViewModels;

namespace PcHeatMonitor.App;

/// <summary>Task 12: the "Ask about your PC" side panel.</summary>
public partial class MainWindow
{
    private bool _askHooked;

    /// <summary>From the tray menu ("Ask about your PC") and the round button.</summary>
    public void OpenAssistant()
    {
        HookAssistant();
        if (_vm.AssistantOpen) _ = _vm.Assistant.OpenAsync();   // already open (kept from earlier): fresh chips
        else _vm.AssistantOpen = true;
        Dispatcher.BeginInvoke(() => { AskScroll.ScrollToEnd(); AskInput.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void HookAssistant()
    {
        if (_askHooked) return;
        _askHooked = true;
        _vm.Assistant.Messages.CollectionChanged += OnAskMessages;
        SizeChanged += (_, _) => FitAssistant();
        FitAssistant();
    }

    /// <summary>The panel is 380 px, but never more than ~45 % of the window, so the page keeps room.</summary>
    private void FitAssistant() => AssistantPanel.Width = Math.Clamp(ActualWidth * 0.45, 280, 380);

    private void OnAskMessages(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => AskScroll.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Background);

    private void AskButton_Click(object sender, RoutedEventArgs e) => OpenAssistant();

    private void AskClose_Click(object sender, RoutedEventArgs e) => CloseAssistant();

    private void CloseAssistant()
    {
        _vm.AssistantOpen = false;
        AskButton.Focus();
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

    private async void AskConfirm_Click(object sender, RoutedEventArgs e) => await _vm.Assistant.ConfirmAsync();

    private void AskCancel_Click(object sender, RoutedEventArgs e) => _vm.Assistant.CancelConfirm();

    /// <summary>Development renders: open the panel, optionally ask a question (offline) or show the preview.</summary>
    public async Task OpenAssistantForRender(string? question, bool preview)
    {
        OpenAssistant();
        await _vm.Assistant.OpenAsync();
        if (!string.IsNullOrWhiteSpace(question))
        {
            if (preview) _vm.Assistant.Input = question;
            else await _vm.Assistant.AskAsync(question, null);
        }
        if (preview) _vm.Assistant.ShowPreview = true;
    }

    /// <summary>Esc in the panel closes it (the Details pop-up, when open, takes Esc first).</summary>
    private bool AssistantHandlesEscape()
    {
        if (!_vm.AssistantOpen || !AssistantPanel.IsKeyboardFocusWithin) return false;
        if (_vm.Assistant.Confirming) _vm.Assistant.CancelConfirm(); else CloseAssistant();
        return true;
    }
}
