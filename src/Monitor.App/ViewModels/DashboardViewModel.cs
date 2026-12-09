using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>One sensor row in a card's "All sensors" list.</summary>
public sealed record SensorRow(string Name, string Value);


/// <summary>One component card. Updated in place every second (no flicker, keeps expanded state).</summary>
public sealed class ComponentCardViewModel(string id) : ObservableObject
{
    public string Id { get; } = id;

    private string _title = "", _kind = "", _temp = "—", _statusWord = "", _headroom = "", _metrics = "", _note = "";
    private bool _typicalLimit, _isSelected;
    private Brush _statusBrush = Brushes.Gray;
    private HeatStatus _status;
    private IReadOnlyList<SensorRow> _sensors = [];

    public string Title { get => _title; private set => Set(ref _title, value); }
    public string KindLabel { get => _kind; private set => Set(ref _kind, value); }
    public string Temperature { get => _temp; private set => Set(ref _temp, value); }
    public string StatusWord { get => _statusWord; private set => Set(ref _statusWord, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public HeatStatus Status { get => _status; private set => Set(ref _status, value); }
    public string Headroom { get => _headroom; private set => Set(ref _headroom, value); }
    public bool TypicalLimit { get => _typicalLimit; private set => Set(ref _typicalLimit, value); }
    public string Metrics { get => _metrics; private set => Set(ref _metrics, value); }
    public string Note { get => _note; private set => Set(ref _note, value); }
    public IReadOnlyList<SensorRow> Sensors { get => _sensors; private set => Set(ref _sensors, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    // Simple view (task 08): friendly name, model as a subtitle, a headroom bar and one plain line.
    private string _friendlyTitle = "", _simpleStatusWord = "";
    private bool _showTile = true;
    public string FriendlyTitle { get => _friendlyTitle; private set => Set(ref _friendlyTitle, value); }
    /// <summary>Pill text in Simple: never a grey "No reading" next to a part that's fine by design.</summary>
    public string SimpleStatusWord { get => _simpleStatusWord; private set => Set(ref _simpleStatusWord, value); }
    /// <summary>Simple view tile: integrated graphics have no temperature of their own, so no tile (task 09).</summary>
    public bool ShowTile { get => _showTile; private set => Set(ref _showTile, value); }
    /// <summary>Headroom bar: how close to its limit (0–1).</summary>
    public ComponentKind Kind { get; private set; }

    /// <summary>What a screen reader says for the card: kind, name, temperature and status word.</summary>
    public string AccessibleName => $"{KindLabel} {Title}: {Temperature}{(StatusWord.Length > 0 ? ", " + StatusWord : "")}";

    public double SortTemperature { get; private set; }
    /// <summary>True when the part reports a temperature now; otherwise its history shows use in %.</summary>
    public bool HasTemperature { get; private set; }
    public double? Limit { get; private set; }

    public void Update(ComponentStatus s, ComponentSnapshot? c)
    {
        // RAM has no useful model name ("Total Memory"): show the localised word instead.
        Title = s.Kind == ComponentKind.Memory ? Format.KindWord(s.Kind) : s.Name;
        KindLabel = Format.KindWord(s.Kind);
        Temperature = Format.Temp(s.Temperature);
        Status = s.Status;
        // A temperature without a limit (e.g. the motherboard) has no status: no "No reading" badge next to it.
        StatusWord = s.Status == HeatStatus.Unknown && s.Temperature is not null ? "" : Format.StatusWord(s.Status);
        Raise(nameof(AccessibleName));
        StatusBrush = Format.StatusBrush(s.Status);
        Limit = s.Limit?.Warning;
        // Headroom of the sensor that decides the status; named when it isn't the one shown (e.g. GPU hotspot).
        // Compare the rounded value that's displayed, so we never say "0 °C above its limit".
        var limiting = s.LimitingLimit ?? s.Limit;
        Headroom = s.Headroom is { } hr && limiting is { } lim ? Math.Round(hr) switch
        {
            0 => Loc.T("Card.AtLimit", Format.Temp(lim.Warning)),
            > 0 => Loc.T("Card.Headroom", Format.Delta(hr), Format.Temp(lim.Warning)),
            _ => Loc.T("Card.AboveLimit", Format.Delta(hr), Format.Temp(lim.Warning)),
        } : "";
        if (s.LimitedByOtherSensor && Headroom.Length > 0)
            Headroom = $"{s.LimitingSensor} {Format.Temp(s.LimitingTemperature)}: {Headroom}";
        // Never break a line between "°" and "C" in the narrow cards (task 10): a word joiner keeps them together.
        Headroom = Headroom.Replace("°", "°⁠");
        TypicalLimit = limiting?.Source == LimitSource.Default;
        Metrics = Format.Metrics(s);
        Note = Format.ReasonNote(s.Reason) ?? "";
        // Integrated graphics (small memory carve-out, no temperature sensor): say why there's no reading.
        if (s.Kind == ComponentKind.Gpu && s.Temperature is null && DashboardViewModel.IsIntegratedGpu(c))
            Note = Loc.T("Reason.IntegratedGpu");
        SortTemperature = s.Temperature ?? -1;
        HasTemperature = s.Temperature is not null;

        // RAM has no temperature sensor: show how full it is instead of an empty "—" and "No reading".
        if (s.Kind == ComponentKind.Memory && s.Temperature is null && s.Load is { } load)
        {
            Temperature = $"{load.ToString("0", Loc.Instance.Culture)}{Format.Nb}%";
            StatusWord = "";
            Note = "";
            var used = c?.Get(SensorRole.MemoryUsed);
            var free = c?.Get(SensorRole.MemoryAvailable);
            Metrics = used is { } u && free is { } f
                ? Loc.T("Card.MemoryUsed", Format.Sensor(SensorKind.Data, u), Format.Sensor(SensorKind.Data, u + f))
                : "";
        }

        UpdateSimple(s, c);

        if (c is not null)
        {
            var rows = c.Sensors
                .Where(x => x.Kind is not SensorKind.Other)
                .OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => new SensorRow(x.Name, Format.Sensor(x.Kind, x.Value))).ToList();
            if (!rows.SequenceEqual(Sensors)) Sensors = rows;
        }
    }

    // Task 10: one card for both views. Friendly name as the title, the model as a small grey subtitle (wrapped, never
    // cut), the big number, the pill and one plain line; Detailed adds limit, load/clock/power and fan as small lines.
    private string _cardTitle = "", _model = "", _plainLine = "", _fanLine = "";
    private bool _isIntegrated;
    public string CardTitle { get => _cardTitle; private set => Set(ref _cardTitle, value); }
    public string Model { get => _model; private set => Set(ref _model, value); }
    public string PlainLine { get => _plainLine; private set => Set(ref _plainLine, value); }
    public string FanLine { get => _fanLine; private set => Set(ref _fanLine, value); }
    /// <summary>Integrated graphics: no number of its own, just "Built into the processor: see Processor".</summary>
    public bool IsIntegrated { get => _isIntegrated; private set => Set(ref _isIntegrated, value); }

    private void UpdateSimple(ComponentStatus s, ComponentSnapshot? c)
    {
        Kind = s.Kind;
        var integratedGpu = s.Kind == ComponentKind.Gpu && s.Temperature is null && DashboardViewModel.IsIntegratedGpu(c);
        FriendlyTitle = Friendly.Title(s.Kind, s.ComponentId, s.Name);
        CardTitle = Friendly.Short(s.Kind);
        Model = s.Kind == ComponentKind.Memory ? "" : s.Name;
        IsIntegrated = integratedGpu;
        Metrics = Format.Metrics(s with { Fan = null });
        FanLine = s.Fan is { } fan ? Loc.T("Metric.Fan", $"{fan.ToString("N0", Loc.Instance.Culture)}{Format.Nb}RPM") : "";
        PlainLine = integratedGpu ? Loc.T("Simple.IntegratedGpu")
            : s.Status == HeatStatus.Unknown && s.Temperature is not null ? Loc.T("Plain.NoLimit")
            : Friendly.Line(s.Status);
        if (integratedGpu) Note = "";
        SimpleStatusWord = Format.StatusWord(s.Status);
        ShowTile = !integratedGpu;
        if (s.Kind == ComponentKind.Memory && s.Temperature is null && s.Load is { } load)
        {
            // RAM: how full it is; the word says how that feels.
            var busy = load >= 85;
            SimpleStatusWord = Format.StatusWord(busy ? HeatStatus.Warm : HeatStatus.Fine);
            StatusBrush = Format.StatusBrush(busy ? HeatStatus.Warm : HeatStatus.Fine);
            // "9.6 GB of 32 GB in use"
            PlainLine = c?.Get(SensorRole.MemoryUsed) is { } u && c.Get(SensorRole.MemoryAvailable) is { } f
                ? Loc.T("Card.MemoryUsed", Format.Sensor(SensorKind.Data, u), Format.Sensor(SensorKind.Data, u + f))
                : Loc.T(busy ? "Plain.MemoryBusy" : "Plain.MemoryFine");
            Metrics = "";
        }
        // A temperature without a limit (motherboard): "Info", not "No reading".
        else if (s.Status == HeatStatus.Unknown && s.Temperature is not null) SimpleStatusWord = Loc.T("Status.Info");
    }
}

public sealed record EpisodeRow(string Text, Brush Brush);

/// <summary>One alert in the dashboard's history: what, when, the evidence, and the 👍/👎 state.</summary>
public sealed record AlertRowViewModel(Guid Id, string Time, string Title, string Evidence, string Tags, Brush Brush,
    bool Useful, bool NotUseful);

public enum Banner { None, Connecting, NotRunning, NotInstalled, AccessDenied }

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly MonitorConnection _connection;
    private string _summary = "", _historyTitle = "", _warnings = "";
    private Brush _summaryBrush = Brushes.Gray;
    private Banner _banner = Banner.Connecting;
    private HistoryRange _range = HistoryRange.Hour;
    private IReadOnlyList<HistoryPoint> _history = [];
    private double? _historyLimit;
    private DateTimeOffset _historyEnd = DateTimeOffset.MinValue;
    private ComponentCardViewModel? _selected;
    private IReadOnlyList<EpisodeRow> _episodes = [];
    private bool _repairing;
    private string _repairMessage = "";
    private DateTimeOffset _lastHistoryFetch, _lastEpisodeFetch;

    private readonly Alerts.AlertHistory _alerts;
    private IReadOnlyList<AlertRowViewModel> _alertRows = [];

    public DashboardViewModel(MonitorConnection connection, Alerts.AlertHistory alerts, Tips.TipsCoordinator tips,
        Network.NetworkCoordinator? network = null)
    {
        _connection = connection;
        _alerts = alerts;
        _tips = tips;
        AttachNetwork(network);
        connection.Updated += Refresh;
        alerts.Changed += RefreshAlerts;
        tips.Changed += RefreshTips;
        tips.History.Changed += RefreshTips;
        tips.TopAppsChanged += RefreshTopApps;
        Loc.Instance.PropertyChanged += OnLanguageChanged;
        Refresh();
        RefreshAlerts();
        RefreshTips();
        RefreshTopApps();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        Refresh(); RefreshAlerts(); RefreshTips(); RefreshTopApps(); RefreshNetwork(); _ = LoadEpisodesAsync(); _ = LoadStressAsync();
    }

    /// <summary>The dashboard's notifications-off line: only when alerts are on, Windows blocks them, and it wasn't dismissed.</summary>
    internal static bool ShowNotificationsOff(bool alertsEnabled, bool blocked, bool dismissed) => alertsEnabled && blocked && !dismissed;

    /// <summary>Unsubscribes from the long-lived sources so a closed dashboard can be garbage-collected.</summary>
    public void Detach()
    {
        _connection.Updated -= Refresh;
        _alerts.Changed -= RefreshAlerts;
        _tips.Changed -= RefreshTips;
        _tips.History.Changed -= RefreshTips;
        _tips.TopAppsChanged -= RefreshTopApps;
        DetachNetwork();
        Loc.Instance.PropertyChanged -= OnLanguageChanged;
    }

    private bool _notificationsOff;
    private static AppSettings? CurrentSettings => (System.Windows.Application.Current as App)?.Settings;
    private readonly Func<bool> _alertsEnabled = () => CurrentSettings?.Alerts.Enabled ?? true;
    private readonly Func<bool> _bannerHidden = () => CurrentSettings?.HideNotificationsOffBanner ?? false;

    /// <summary>"Don't show again": hides the one-line notice for good (Settings → Alerts keeps showing it).</summary>
    public void HideNotificationsBanner()
    {
        if (CurrentSettings is { } s) { s.HideNotificationsOffBanner = true; s.Save(); }
        NotificationsOff = false;
    }

    /// <summary>Alerts are on but Windows won't show notifications: the dashboard says so (alerts still land in the list).</summary>
    public bool NotificationsOff { get => _notificationsOff; private set => Set(ref _notificationsOff, value); }

    public IReadOnlyList<AlertRowViewModel> AlertRows { get => _alertRows; private set { if (Set(ref _alertRows, value)) Raise(nameof(NoAlerts)); } }
    public bool NoAlerts => AlertRows.Count == 0;

    public void RefreshAlerts() => AlertRows = _alerts.Recent(20).Select(r =>
    {
        var tags = new List<string>();
        if (r.Alert.HeldSummary) tags.Add(Loc.T("Alerts.Held"));
        if (r.Snoozed) tags.Add(Loc.T("Alerts.Snoozed"));
        var status = r.Alert.Severity switch
        {
            Core.Alerts.AlertSeverity.Critical => HeatStatus.Critical,
            Core.Alerts.AlertSeverity.Warning => HeatStatus.Hot,
            _ => HeatStatus.Unknown,
        };
        return new AlertRowViewModel(r.Alert.Id, Format.DayTime(r.Alert.Time), Alerts.AlertText.Title(r.Alert),
            string.Join("\n", Alerts.AlertText.Evidence(r.Alert)), string.Join(" · ", tags), Format.StatusBrush(status),
            r.Feedback == Alerts.AlertFeedback.Useful, r.Feedback == Alerts.AlertFeedback.NotUseful);
    }).ToList();

    public void SetFeedback(AlertRowViewModel row, Alerts.AlertFeedback feedback) => _alerts.SetFeedback(row.Id, feedback);

    public ObservableCollection<ComponentCardViewModel> Cards { get; } = [];

    // Simple (default) / Detailed view, remembered in settings (task 08).
    private bool _isSimple = !(CurrentSettings?.DetailedView ?? false);
    public bool IsSimple
    {
        get => _isSimple;
        set
        {
            if (!Set(ref _isSimple, value)) return;
            RaiseView();
            if (CurrentSettings is { } s) { s.DetailedView = !value; s.Save(); }
            UpdateHistoryTitle();
        }
    }
    public bool IsDetailed { get => !IsSimple; set => IsSimple = !value; }

    /// <summary>Shows Detailed; <paramref name="remember"/> false keeps the saved default (e.g. opened from an alert).</summary>
    public void ShowDetailed(bool remember)
    {
        if (remember) { IsDetailed = true; return; }
        if (!Set(ref _isSimple, false, nameof(IsSimple))) return;
        RaiseView();
        UpdateHistoryTitle();
    }

    private void RaiseView()
    {
        Raise(nameof(IsDetailed));
        Raise(nameof(ShowSimpleTips));
        Raise(nameof(ShowDetailedTips));
        VisibleCards = CountVisibleCards();
    }

    private int _visibleCards;
    /// <summary>How many part cards show in the current view (Simple folds integrated graphics into Processor).</summary>
    public int VisibleCards { get => _visibleCards; private set => Set(ref _visibleCards, value); }
    private int CountVisibleCards() => (IsSimple ? Cards.Count(c => c.ShowTile) : Cards.Count) + (ShowInternet ? 1 : 0);

    internal static int KindOrder(ComponentKind k) => k switch
    {
        ComponentKind.Cpu => 0, ComponentKind.Gpu => 1, ComponentKind.Storage => 2, ComponentKind.Memory => 3,
        ComponentKind.Motherboard => 4, _ => 5,
    };

    private string _subSummary = "";
    /// <summary>One plain sentence under the headline: the hottest part and what to do.</summary>
    public string SubSummary { get => _subSummary; private set => Set(ref _subSummary, value); }

    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public Brush SummaryBrush { get => _summaryBrush; private set => Set(ref _summaryBrush, value); }
    public Banner Banner { get => _banner; private set { if (Set(ref _banner, value)) Raise(nameof(ShowCards)); } }
    public bool ShowCards => Banner == Banner.None;
    public string Warnings { get => _warnings; private set => Set(ref _warnings, value); }
    public string HistoryTitle { get => _historyTitle; private set => Set(ref _historyTitle, value); }
    public IReadOnlyList<HistoryPoint> History { get => _history; private set => Set(ref _history, value); }
    public double? HistoryLimit { get => _historyLimit; private set => Set(ref _historyLimit, value); }
    public DateTimeOffset HistoryEnd { get => _historyEnd; private set => Set(ref _historyEnd, value); }
    private Ui.ChartMetric _historyMetric;
    public Ui.ChartMetric HistoryMetric { get => _historyMetric; private set => Set(ref _historyMetric, value); }
    public IReadOnlyList<EpisodeRow> Episodes { get => _episodes; private set { if (Set(ref _episodes, value)) Raise(nameof(NoEpisodes)); } }
    public bool NoEpisodes => Episodes.Count == 0;
    public bool Repairing { get => _repairing; private set => Set(ref _repairing, value); }
    public string RepairMessage { get => _repairMessage; private set => Set(ref _repairMessage, value); }

    public HistoryRange Range
    {
        get => _range;
        set { if (Set(ref _range, value)) { UpdateHistoryTitle(); _ = LoadHistoryAsync(); } }
    }

    public ComponentCardViewModel? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            if (_selected is not null) _selected.IsSelected = false;
            _selected = value;
            if (value is not null) value.IsSelected = true;
            Raise();
            _ = LoadHistoryAsync();
        }
    }

    public void Refresh()
    {
        Banner = _connection.State switch
        {
            ConnectionState.Connected => Banner.None,
            ConnectionState.Connecting => Banner.Connecting,
            ConnectionState.NotInstalled => Banner.NotInstalled,
            ConnectionState.AccessDenied => Banner.AccessDenied,
            _ => Banner.NotRunning,
        };
        var payload = _connection.Latest;
        if (payload is null) { Summary = ""; return; }

        // Cards: update in place, add new ones, drop vanished ones, then sort (problems first, hottest first).
        var byId = payload.Snapshot.Components.ToDictionary(c => c.Id);
        var shown = payload.Statuses.Where(s => ShowAsCard(byId.GetValueOrDefault(s.ComponentId))).ToList();
        foreach (var s in shown)
        {
            var card = Cards.FirstOrDefault(c => c.Id == s.ComponentId);
            if (card is null) Cards.Add(card = new ComponentCardViewModel(s.ComponentId));
            card.Update(s, byId.GetValueOrDefault(s.ComponentId));
        }
        foreach (var gone in Cards.Where(c => shown.All(s => s.ComponentId != c.Id)).ToList()) Cards.Remove(gone);
        // A fixed order by kind (task 10): cards never jump around; the status line already names the hottest part.
        var order = Cards.OrderBy(c => KindOrder(c.Kind)).ThenBy(c => c.Title, StringComparer.Ordinal).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            var at = Cards.IndexOf(order[i]);
            if (at != i) Cards.Move(at, i);
        }

        var worst = payload.Statuses.Where(s => s.Status != HeatStatus.Unknown).OrderByDescending(s => s.Status).ThenByDescending(s => s.Temperature).FirstOrDefault();
        // Never say "all good" about parts we can't read (e.g. the CPU before its driver is installed).
        Missing = MissingTemperatures(shown, id => byId.GetValueOrDefault(id));
        if (worst is null) { Summary = Loc.T(payload.Statuses.Count > 0 ? "Summary.NoSensors" : "Summary.NoReadings"); SummaryBrush = Format.StatusBrush(HeatStatus.Unknown); }
        else if (worst.Status <= HeatStatus.Warm && Missing.Count > 0)
        {
            Summary = Loc.T("Summary.Partial", MissingList(Missing));
            SummaryBrush = Format.StatusBrush(HeatStatus.Unknown);
        }
        else { Summary = SummaryFor(worst); SummaryBrush = Format.StatusBrush(worst.Status); }
        SubSummary = worst is null ? "" : Friendly.SubSummary(worst);
        VisibleCards = CountVisibleCards();
        // The missing-CPU-driver warning has its own calm card with an [Install driver] button (task 07).
        const string driverWarning = "CpuTemperatureUnavailable";
        UpdateDriverState(payload.Service.Warnings.Contains(driverWarning));
        Warnings = string.Join("\n", payload.Service.Warnings.Where(w => w != driverWarning).Select(w => Loc.T($"Warning.{w}")));
        NotificationsOff = ShowNotificationsOff(_alertsEnabled(), Alerts.ToastNotifier.NotificationsBlocked, _bannerHidden());

        Selected ??= Cards.FirstOrDefault(c => c.Limit is not null) ?? Cards.FirstOrDefault();
        UpdateHistoryTitle();

        var now = payload.Snapshot.Timestamp;
        // History refresh cadence: every 5 s for the hour view, every minute otherwise.
        if (now - _lastHistoryFetch > (Range == HistoryRange.Hour ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(1))) _ = LoadHistoryAsync();
        if (now - _lastEpisodeFetch > TimeSpan.FromSeconds(30)) _ = LoadEpisodesAsync();
        if (now - _lastStressFetch > TimeSpan.FromMinutes(1)) _ = LoadStressAsync();
    }

    /// <summary>
    /// Which components get a card. Hidden: parts with no readings at all (e.g. the motherboard before the
    /// driver is available) and the page file, which LibreHardwareMonitor reports as a second "Memory" item
    /// (its load is still used by the paging rule).
    /// </summary>
    internal static bool ShowAsCard(ComponentSnapshot? c) =>
        c is not null
        && c.Sensors.Any(s => s.Value is not null)
        && (c.Kind != ComponentKind.Memory || c.Get(SensorRole.MemoryLoad) is not null);

    private IReadOnlyList<ComponentKind> _missing = [];
    /// <summary>Kinds of key parts (CPU, dedicated GPU, drives) shown on the dashboard but with no temperature now.</summary>
    public IReadOnlyList<ComponentKind> Missing
    {
        get => _missing;
        private set { if (!value.SequenceEqual(_missing)) { _missing = value; Raise(); Raise(nameof(TipsEmptyText)); } }
    }

    /// <summary>"No tips" only claims "nothing looks off" when every key part can be read.</summary>
    public string TipsEmptyText => Missing.Count == 0 ? Loc.T("Tips.Empty") : Loc.T("Tips.EmptyPartial", MissingList(Missing));

    internal static string MissingList(IEnumerable<ComponentKind> kinds) => string.Join(", ", kinds.Select(Format.KindWord));

    /// <summary>Headline for the worst readable part: "running cool" only when Fine; Warm names the warm part.</summary>
    internal static string SummaryFor(ComponentStatus worst) => worst.Status switch
    {
        <= HeatStatus.Fine => Loc.T("Summary.AllFine"),
        HeatStatus.Warm => Loc.T("Summary.Warm", Format.KindWord(worst.Kind), Format.StatusWord(worst.Status).ToLower(Loc.Instance.Culture), Format.Temp(worst.Temperature)),
        _ => Loc.T("Summary.Problem", Format.KindWord(worst.Kind), Format.StatusWord(worst.Status).ToLower(Loc.Instance.Culture), Format.Temp(worst.Temperature)),
    };

    /// <summary>
    /// Key parts with a card but no temperature reading. Integrated graphics are left out: they have no sensor of
    /// their own by design (their heat shows in the CPU temperature) and their card already says so.
    /// </summary>
    internal static IReadOnlyList<ComponentKind> MissingTemperatures(IEnumerable<ComponentStatus> shown, Func<string, ComponentSnapshot?> snapshotOf) =>
        shown.Where(s => s.Temperature is null && s.Kind is ComponentKind.Cpu or ComponentKind.Gpu or ComponentKind.Storage)
             .Where(s => s.Kind != ComponentKind.Gpu || !IsIntegratedGpu(snapshotOf(s.ComponentId)))
             .Select(s => s.Kind).Distinct().OrderBy(k => k).ToList();

    /// <summary>Integrated graphics: a small memory carve-out (dedicated cards have 2 GB or more).</summary>
    internal static bool IsIntegratedGpu(ComponentSnapshot? c) => c?.Get(SensorRole.GpuVramTotal) is { } vram && vram < 2048;

    /// <summary>Detailed: "History: AMD Ryzen…". Simple: "Processor temperature, last hour".</summary>
    private void UpdateHistoryTitle()
    {
        if (Selected is null) return;
        HistoryMetric = MetricFor(Selected);
        var percent = HistoryMetric == Ui.ChartMetric.Percent;
        HistoryTitle = IsSimple
            ? Loc.T(percent ? "History.SimpleUse" : "History.Simple", Friendly.Short(Selected.Kind), Loc.T($"History.Last.{Range}"))
            : Loc.T(percent ? "History.ForUse" : "History.For", Selected.Title);
    }

    /// <summary>Temperature when the part has one; otherwise use in % (memory, or a CPU without its driver).</summary>
    internal static Ui.ChartMetric MetricFor(ComponentCardViewModel card) =>
        card.HasTemperature ? Ui.ChartMetric.Temperature : Ui.ChartMetric.Percent;

    private async Task LoadHistoryAsync()
    {
        var card = Selected;
        if (card is null || _connection.Latest is null) return;
        _lastHistoryFetch = _connection.Latest.Snapshot.Timestamp;
        try
        {
            var r = await _connection.GetHistoryAsync(card.Id, Range);
            if (card != Selected) return;
            HistoryMetric = MetricFor(card);
            History = r.History ?? [];
            HistoryLimit = card.Limit;
            HistoryEnd = _connection.Latest?.Snapshot.Timestamp ?? DateTimeOffset.UtcNow;
        }
        catch (ServiceUnavailableException) { }
    }

    private async Task LoadEpisodesAsync()
    {
        if (_connection.Latest is null) return;
        _lastEpisodeFetch = _connection.Latest.Snapshot.Timestamp;
        try
        {
            var r = await _connection.GetEventsAsync(7);
            Episodes = (r.Events ?? []).Take(20).Select(e =>
            {
                var text = Loc.T("Episodes.Item", Format.KindWord(e.Kind), Format.DayTime(e.Start),
                    e.Open ? Loc.T("Episodes.Ongoing") : Format.Time(e.End), Format.Temp(e.PeakTemperature));
                if (e.ThrottledSeconds > 0) text += "  ·  " + Loc.T("Episodes.Throttled", Format.Duration(TimeSpan.FromSeconds(e.ThrottledSeconds)));
                // "Who heated it up": the top program (with everything it launched).
                if (e.TopPrograms is { Count: > 0 } top)
                {
                    var p = top[0];
                    var share = e.Kind == ComponentKind.Gpu ? p.GpuPercent ?? p.CpuPercent : p.CpuPercent;
                    text += "  ·  " + Loc.T("Episodes.Top", p.Program, $"{share.ToString("0", Loc.Instance.Culture)}{Format.Nb}%");
                }
                return new EpisodeRow(text, Format.StatusBrush(e.PeakStatus));
            }).ToList();
        }
        catch (ServiceUnavailableException) { }
    }

    public async Task RepairAsync()
    {
        Repairing = true;
        RepairMessage = "";
        var ok = await ServiceControl.TryStartAsync();
        if (!ok) RepairMessage = Loc.T("Repair.Failed");
        await _connection.PollAsync();
        Repairing = false;
    }
}
