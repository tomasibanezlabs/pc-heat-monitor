using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PcHeatMonitor.App.Assistant;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App;

/// <summary>
/// "Connect a smarter assistant" (task 14), opened from the chat ("Get smarter answers") and Settings → Assistant.
/// Step 1 pick one of four; step 2 get a key (Ollama: install and download a model); step 3 paste it and connect with
/// one tiny check. The key goes straight from the password box to the encrypted store; it's never shown or logged.
/// </summary>
public partial class ConnectWindow : Window
{
    public enum Page { Choose, Key, Ollama, Paste, Connected }

    private sealed record Step(int Number, string Text);

    private static App CurrentApp => (App)Application.Current;
    private static AppSettings Settings => CurrentApp.Settings;
    private static AssistantSettings A => Settings.Assistant;

    /// <summary>Tests and renders can replace the providers (no real call from a render).</summary>
    internal static Func<AiProvider, string?, string, IAssistantProvider>? ProviderOverride { get; set; }

    private readonly ConnectFlow _flow;
    private AiProvider _kind;
    private Page _page;
    private bool _loading;
    private CancellationTokenSource? _work;
    private bool _renderOnly;

    public ConnectWindow()
    {
        InitializeComponent();
        ScreenFit.Apply(this);
        DarkTitleBar.Apply(this);
        _flow = new ConnectFlow(A, Settings.Save, factory: ProviderOverride);
        var haiku = AiProviders.Claude.Model(AiProviders.ClaudeHaiku);
        ClaudeLine.Text = Loc.T("Connect.Card.Claude.Line", (AiProviders.TypicalCents(haiku) ?? 0).ToString("0.##", Loc.Instance.Culture));
        _kind = _flow.IsConnected ? A.Provider : AiProvider.Groq;
        Show(_flow.IsConnected ? Page.Connected : Page.Choose);
        Closed += (_, _) => _work?.Cancel();
    }

    /// <summary>Development renders: a given step for a given provider, with a made-up status (nothing is called).</summary>
    internal void ShowForRender(Page page, AiProvider kind, string? status, bool advanced)
    {
        _renderOnly = true;
        _kind = kind;
        Show(page);
        if (page == Page.Ollama) SetOllamaStatus(status != "off", status == "off" ? null : status == "missing" ? [] : [AiProviders.SmallOllamaModel]);
        if (page == Page.Paste) KeyBox.Password = kind == AiProvider.Ollama ? "" : "render-placeholder-not-a-key-0000";
        if (page == Page.Paste && status is not null) ShowResult(status switch
        {
            "ok" => new ConnectResult(true),
            "invalid" => new ConnectResult(false, ProviderError.InvalidKey),
            "offline" => new ConnectResult(false, ProviderError.NoInternet),
            _ => new ConnectResult(false, ProviderError.Other),
        });
        AdvancedToggle.IsChecked = advanced;
    }

    private AiProviderInfo Info => AiProviders.Get(_kind);

    private void Show(Page page)
    {
        _page = page;
        PageChoose.Visibility = Vis(page == Page.Choose);
        PageKey.Visibility = Vis(page == Page.Key);
        PageOllama.Visibility = Vis(page == Page.Ollama);
        PagePaste.Visibility = Vis(page == Page.Paste);
        PageConnected.Visibility = Vis(page == Page.Connected);
        AdvancedArea.Visibility = Vis(page is Page.Paste or Page.Connected);
        StepLabel.Text = page switch
        {
            Page.Choose => Loc.T("Connect.Step", 1),
            Page.Key or Page.Ollama => Loc.T("Connect.Step", 2),
            Page.Paste => Loc.T("Connect.Step", 3),
            _ => "",
        };
        BackButton.Visibility = Vis(page is Page.Key or Page.Ollama or Page.Paste);
        NextButton.Visibility = Vis(page is Page.Key or Page.Ollama);
        DisconnectedNote.Visibility = Visibility.Collapsed;

        switch (page)
        {
            case Page.Key: LoadKeyPage(); break;
            case Page.Ollama: _ = CheckOllamaAsync(); break;
            case Page.Paste: LoadPastePage(); break;
            case Page.Connected: LoadConnectedPage(); break;
        }
        if (page is Page.Paste or Page.Connected) LoadAdvanced();
    }

    private static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    // ---------------- step 1

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<AiProvider>(tag, out var kind)) return;
        _kind = kind;
        Show(kind == AiProvider.Ollama ? Page.Ollama : Page.Key);
    }

    // ---------------- step 2 (cloud)

    private void LoadKeyPage()
    {
        var name = Info.Kind == AiProvider.Claude ? "Anthropic" : Info.Kind == AiProvider.Gemini ? "Google" : Info.Name;
        KeyTitle.Text = Loc.T(Info.Paid ? "Connect.Key.Title.Paid" : "Connect.Key.Title", name);
        KeyOpen.Content = Loc.T(Info.Paid ? "Connect.Key.Open.Paid" : "Connect.Key.Open");
        KeySteps.ItemsSource = new[] { 1, 2, 3 }.Select(i => new Step(i, Loc.T($"Connect.{_kind}.{i}"))).ToList();
        KeyPrivacy.Text = Info.FreeTierImprovesProducts ? Loc.T("Connect.Gemini.Improve") : "";
        KeyPrivacy.Visibility = Vis(Info.FreeTierImprovesProducts);
    }

    private void KeyOpen_Click(object sender, RoutedEventArgs e) => OpenUrl(Info.KeyUrl);

    /// <summary>Only the hard-coded pages of <see cref="AiProviders"/> are ever opened (in the default browser).</summary>
    private static void OpenUrl(string url)
    {
        if (!AiProviders.All.Any(p => p.KeyUrl == url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Warn($"Couldn't open {url}: {ex.Message}"); }
    }

    // ---------------- step 2 (Ollama)

    private async Task CheckOllamaAsync()
    {
        var model = A.ModelFor(AiProvider.Ollama);
        OllamaStep2.Text = Loc.T("Connect.Ollama.2", "2 GB");
        OllamaCommand.Text = $"ollama pull {model}"; // i18n-ignore: a command to type, the same in every language
        OllamaStatus.Text = Loc.T("Connect.Ollama.Checking");
        OllamaModelStatus.Text = "";
        OllamaDot.Fill = (System.Windows.Media.Brush)FindResource("Muted");
        if (_renderOnly) return;
        _work?.Cancel();
        _work = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var installed = await new OllamaProvider(model).InstalledAsync(_work.Token);
            SetOllamaStatus(true, installed);
        }
        catch (ProviderException) { SetOllamaStatus(false, null); }
        catch (OperationCanceledException) { SetOllamaStatus(false, null); }
    }

    private void SetOllamaStatus(bool running, IReadOnlyList<string>? installed)
    {
        var model = A.ModelFor(AiProvider.Ollama);
        OllamaStatus.Text = Loc.T(running ? "Connect.Ollama.Running" : "Connect.Ollama.NotRunning");
        OllamaDot.Fill = (System.Windows.Media.Brush)FindResource(running ? "Fine" : "Warm");
        var has = installed is not null && OllamaProvider.HasModel(installed, model);
        OllamaModelStatus.Text = running ? Loc.T(has ? "Connect.Ollama.Model.Ready" : "Connect.Ollama.Model.Missing", model) : "";
        OllamaModelStatus.Visibility = Vis(running);
        OllamaInstall.Visibility = Vis(!running);
        OllamaStep1.Text = Loc.T(running ? "Connect.Ollama.1.Done" : "Connect.Ollama.1");
        _ollamaModels = installed ?? [];
    }

    private IReadOnlyList<string> _ollamaModels = [];

    private void OllamaRecheck_Click(object sender, RoutedEventArgs e) => _ = CheckOllamaAsync();
    private void OllamaInstall_Click(object sender, RoutedEventArgs e) => OpenUrl(AiProviders.Ollama.KeyUrl);

    private async void OllamaCopy_Click(object sender, RoutedEventArgs e)
    {
        if (!ClipboardText.TrySet(OllamaCommand.Text)) return;
        OllamaCopy.Content = Loc.T("Connect.Copied");
        await Task.Delay(1500);
        OllamaCopy.Content = Loc.T("Connect.Copy");
    }

    // ---------------- step 3

    private void LoadPastePage()
    {
        var local = Info.Local;
        PasteTitle.Text = local ? Loc.T("Connect.Ollama.Connect.Title") : Loc.T("Connect.Paste.Title");
        PasteBox.Visibility = Vis(!local);
        OllamaConnectNote.Visibility = Vis(local);
        PasteLabel.Text = Loc.T("Connect.Paste.Label", Info.Name);
        AutomationPropertiesName(KeyBox, PasteLabel.Text);
        ConnectButton.Content = Loc.T(local ? "Connect.Ollama.Connect" : "Connect.Connect");
        ConnectStatus.Text = "";
        if (!local) KeyBox.Focus();
    }

    private static void AutomationPropertiesName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    private void KeyBox_PasswordChanged(object sender, RoutedEventArgs e) => ConnectStatus.Text = "";

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        if (ClipboardText.TryGet() is { } text) KeyBox.Password = text.Trim();
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (!Info.Local && KeyBox.Password.Trim().Length == 0)
        {
            ShowError(Loc.T("Connect.Error.Empty"));
            return;
        }
        ConnectButton.IsEnabled = false;
        ConnectStatus.Foreground = (System.Windows.Media.Brush)FindResource("Muted");
        ConnectStatus.Text = Loc.T("Connect.Checking");
        _work?.Cancel();
        _work = new CancellationTokenSource();
        try
        {
            var result = await _flow.ConnectAsync(_kind, Info.Local ? null : KeyBox.Password, _work.Token);
            ShowResult(result);
            if (result.Connected)
            {
                KeyBox.Clear();
                await Task.Delay(900);
                if (IsLoaded) Show(Page.Connected);
            }
        }
        catch (OperationCanceledException) { }
        finally { ConnectButton.IsEnabled = true; }
    }

    private void ShowResult(ConnectResult r)
    {
        if (r.Connected)
        {
            ConnectStatus.Foreground = (System.Windows.Media.Brush)FindResource("Fine");
            ConnectStatus.Text = Loc.T(r.Error == ProviderError.LimitReached ? "Connect.Ok.Limit" : "Connect.Ok");
            return;
        }
        ShowError(r.Error switch
        {
            ProviderError.InvalidKey => Loc.T("Connect.Error.InvalidKey"),
            ProviderError.NoInternet => Loc.T("Connect.Error.NoInternet"),
            ProviderError.NotRunning => Loc.T("Connect.Error.NotRunning"),
            ProviderError.ModelMissing => Loc.T("Connect.Error.ModelMissing"),
            ProviderError.Timeout => Loc.T("Connect.Error.Timeout", Info.Name),
            ProviderError.Busy => Loc.T("Connect.Error.Busy", Info.Name),
            _ => Loc.T("Connect.Error.Other", Info.Name),
        });
    }

    private void ShowError(string text)
    {
        ConnectStatus.Foreground = (System.Windows.Media.Brush)FindResource("Hot");
        ConnectStatus.Text = text;
    }

    // ---------------- connected

    private void LoadConnectedPage()
    {
        var info = AiProviders.Get(A.Provider);
        _kind = info.Kind;
        ConnectedTitle.Text = Loc.T("Connect.Connected.Title", info.Name);
        var model = info.Model(A.ModelFor(info.Kind)).Label;
        if (info.Kind == AiProvider.Ollama) model = A.ModelFor(info.Kind);
        ConnectedDetail.Text = info.NeedsKey && KeyStore.For(info.Kind).Load() is { } key
            ? $"{model} · {Loc.T("Connect.Connected.Key", KeyStore.Mask(key))}"
            : $"{model} · {Loc.T("Connect.Connected.Local")}";
        ConnectedNote.Text = Loc.T("Connect.Connected.Note", info.Name) + (info.FreeTierImprovesProducts ? " " + Loc.T("Connect.Gemini.Improve") : "");
        DisconnectButton.IsEnabled = true;
    }

    private void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        _flow.Disconnect();
        Show(Page.Choose);
        DisconnectedNote.Visibility = Visibility.Visible;
    }

    private void Change_Click(object sender, RoutedEventArgs e) => Show(Page.Choose);

    // ---------------- advanced

    private void LoadAdvanced()
    {
        _loading = true;
        ModelBox.Items.Clear();
        var current = A.ModelFor(_kind);
        var models = Info.Models.Select(m => (m.Id, m.Label)).ToList();
        if (_kind == AiProvider.Ollama)
            foreach (var n in _ollamaModels.Where(n => models.All(m => !string.Equals(m.Id, n, StringComparison.OrdinalIgnoreCase))))
                models.Add((n, n));
        if (models.All(m => m.Id != current)) models.Add((current, current));
        foreach (var (id, label) in models) ModelBox.Items.Add(new ComboBoxItem { Tag = id, Content = label });
        ModelBox.SelectedIndex = Math.Max(0, models.FindIndex(m => m.Id == current));
        ProgramsBox.IsChecked = A.IncludeProgramNames;
        WebBox.IsChecked = A.WebSearch;
        WebArea.Visibility = Vis(Info.WebSearch);
        _loading = false;
        UpdateModelNote();
    }

    private void UpdateModelNote()
    {
        var m = Info.Model(A.ModelFor(_kind));
        ModelNote.Text = _kind == AiProvider.Ollama
            ? Loc.T("Connect.Ollama.Model.Note")
            : AiProviders.TypicalCents(m) is { } cents
                ? Loc.T("Settings.Assistant.Cost", m.InputPerMTok!.Value.ToString("0.##", Loc.Instance.Culture), m.OutputPerMTok!.Value.ToString("0.##", Loc.Instance.Culture),
                    cents.ToString("0.##", Loc.Instance.Culture), AiProviders.CheckedOn)
                : Loc.T("Connect.Free.Note", Info.Name);
    }

    private void Advanced_Changed(object sender, RoutedEventArgs e)
    {
        var open = AdvancedToggle.IsChecked == true;
        AdvancedPanel.Visibility = Vis(open);
        AdvancedLabel.Text = Loc.T(open ? "Connect.Advanced.Open" : "Connect.Advanced");
    }

    private void ModelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ModelBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        A.SetModel(_kind, id);
        SaveOptions();
        UpdateModelNote();
        if (_page == Page.Connected) LoadConnectedPage();
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        A.IncludeProgramNames = ProgramsBox.IsChecked == true;
        A.WebSearch = WebBox.IsChecked == true;
        SaveOptions();
    }

    private void SaveOptions()
    {
        Settings.Save();
        Log.Info($"Assistant options: {Info.Name} model {A.ModelFor(_kind)}, program names {(A.IncludeProgramNames ? "on" : "off")}, web search {(A.WebSearch ? "on" : "off")}");
        AssistantEvents.Raise();
    }

    // ---------------- navigation

    private void Next_Click(object sender, RoutedEventArgs e) => Show(Page.Paste);

    private void Back_Click(object sender, RoutedEventArgs e) => Show(_page switch
    {
        Page.Paste => Info.Local ? Page.Ollama : Page.Key,
        _ => Page.Choose,
    });

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
