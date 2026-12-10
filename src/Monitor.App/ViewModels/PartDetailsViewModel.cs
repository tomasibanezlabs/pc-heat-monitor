using System.Text.RegularExpressions;
using System.Windows.Media;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>One line in the Details pop-up: a name on the left, the value right-aligned. <see cref="Fraction"/> (0–1)
/// draws a small bar (per-core load). Updated in place every second, so the list doesn't redraw.</summary>
public sealed class DetailRow(string key, string name) : ObservableObject
{
    private string _name = name, _value = "—";
    private double? _fraction;
    public string Key { get; } = key;
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Value { get => _value; set => Set(ref _value, value); }
    public double? Fraction { get => _fraction; set { if (Set(ref _fraction, value)) Raise(nameof(HasBar)); } }
    public bool HasBar => Fraction is not null;
}

/// <summary>A plain heading ("Load", "Clocks"…) with its rows and, for many cores, a compact grid of small cells.</summary>
public sealed class DetailGroup(string title, IReadOnlyList<DetailRow> rows, IReadOnlyList<DetailRow> cells)
{
    public string Title { get; } = title;
    public IReadOnlyList<DetailRow> Rows { get; } = rows;
    public IReadOnlyList<DetailRow> Cells { get; } = cells;
    public bool HasRows => Rows.Count > 0;
    public bool HasCells => Cells.Count > 0;
}

/// <summary>A group as built from the sensors, before it becomes rows (pure data, unit-tested).</summary>
public sealed record GroupSpec(string TitleKey, bool Advanced, IReadOnlyList<RowSpec> Rows, IReadOnlyList<RowSpec> Cells);
public sealed record RowSpec(string Key, string Name, string Value, double? Fraction = null);

/// <summary>
/// The Details pop-up for one part (task 12): icon, friendly name, model, the last hour's chart, then the sensors in
/// plain groups. Long per-core lists become a compact grid; Windows' raw engine names, "(Effective)" clock duplicates and
/// voltages sit in a collapsed "Advanced" section. Same pop-up in Simple and Detailed.
/// </summary>
public sealed class PartDetailsViewModel : ObservableObject
{
    private string _title = "", _subtitle = "", _statusWord = "", _chartTitle = "";
    private Brush _statusBrush = Brushes.Gray;
    private Geometry _icon = PartIcons.For(ComponentKind.Other);
    private IReadOnlyList<DetailGroup> _groups = [], _advanced = [];
    private bool _showAdvanced, _isInternet;
    private string _shapeKey = "";
    private readonly Dictionary<string, DetailRow> _rows = new();
    private IReadOnlyList<HistoryPoint> _history = [];
    private double? _historyLimit;
    private DateTimeOffset _historyEnd;
    private ChartMetric _metric;
    private IReadOnlyList<double> _down = [], _up = [];
    private double _chartRange = 1;

    /// <summary>The part's id, or <see cref="NetworkAlertRules.ComponentId"/> for the Internet card.</summary>
    public string Id { get; private set; } = "";
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; private set { if (Set(ref _subtitle, value)) Raise(nameof(HasSubtitle)); } }
    public bool HasSubtitle => Subtitle.Length > 0;
    public string StatusWord { get => _statusWord; private set => Set(ref _statusWord, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public Geometry Icon { get => _icon; private set => Set(ref _icon, value); }
    public IReadOnlyList<DetailGroup> Groups { get => _groups; private set => Set(ref _groups, value); }
    public IReadOnlyList<DetailGroup> AdvancedGroups { get => _advanced; private set { if (Set(ref _advanced, value)) Raise(nameof(HasAdvanced)); } }
    public bool HasAdvanced => AdvancedGroups.Count > 0;
    public bool ShowAdvanced { get => _showAdvanced; set => Set(ref _showAdvanced, value); }
    public bool IsInternet { get => _isInternet; private set { if (Set(ref _isInternet, value)) Raise(nameof(IsPart)); } }
    public bool IsPart => !IsInternet;
    public string ChartTitle { get => _chartTitle; private set => Set(ref _chartTitle, value); }
    public IReadOnlyList<HistoryPoint> History { get => _history; set => Set(ref _history, value); }
    public double? HistoryLimit { get => _historyLimit; set => Set(ref _historyLimit, value); }
    public DateTimeOffset HistoryEnd { get => _historyEnd; set => Set(ref _historyEnd, value); }
    public ChartMetric Metric { get => _metric; set => Set(ref _metric, value); }
    public HistoryRange Range => HistoryRange.Hour;
    public IReadOnlyList<double> Down { get => _down; private set => Set(ref _down, value); }
    public IReadOnlyList<double> Up { get => _up; private set => Set(ref _up, value); }
    public double ChartRange { get => _chartRange; private set => Set(ref _chartRange, value); }
    public string CloseName => Loc.T("Details.Close");

    /// <summary>Starts showing a part: clears what the previous one left.</summary>
    public void Open(string id)
    {
        Id = id;
        _shapeKey = "";
        _rows.Clear();
        ShowAdvanced = false;
        History = [];
        Down = Up = [];
        IsInternet = id == NetworkAlertRules.ComponentId;
    }

    public void UpdatePart(ComponentCardViewModel card, ComponentSnapshot? c, ComponentStatus? s)
    {
        Title = card.CardTitle;
        Subtitle = card.Model;
        StatusWord = card.SimpleStatusWord;
        StatusBrush = card.StatusBrush;
        Icon = PartIcons.For(card.Kind);
        Metric = DashboardViewModel.MetricFor(card);
        HistoryLimit = card.Limit;
        ChartTitle = Loc.T(Metric == ChartMetric.Percent ? "Details.Chart.Use" : "Details.Chart.Temp");
        Apply(c is null ? [] : Build(c));
    }

    public void UpdateInternet(InternetCardViewModel card, NetworkState st, IReadOnlyList<double> down, IReadOnlyList<double> up, string host,
        bool lastHour)
    {
        Title = card.CardTitle;
        Subtitle = card.Model;
        StatusWord = card.SimpleStatusWord;
        StatusBrush = card.StatusBrush;
        Icon = PartIcons.Internet;
        ChartTitle = Loc.T(lastHour ? "Details.Chart.NetHour" : "Details.Chart.Net5");
        Down = down;
        Up = up;
        ChartRange = Math.Max(1, Math.Max(down.DefaultIfEmpty(0).Max(), up.DefaultIfEmpty(0).Max()));
        Apply(BuildInternet(st, host));
    }

    /// <summary>Same groups and rows as before: update the values in place. Otherwise rebuild.</summary>
    internal void Apply(IReadOnlyList<GroupSpec> specs)
    {
        var shape = string.Join("|", specs.Select(g => g.TitleKey + ":" + string.Join(",", g.Rows.Select(r => r.Key)) + "/" + string.Join(",", g.Cells.Select(r => r.Key))));
        if (shape == _shapeKey)
        {
            foreach (var r in specs.SelectMany(g => g.Rows.Concat(g.Cells)))
                if (_rows.TryGetValue(r.Key, out var row)) { row.Name = r.Name; row.Value = r.Value; row.Fraction = r.Fraction; }
            return;
        }
        _shapeKey = shape;
        _rows.Clear();
        DetailRow Row(RowSpec r)
        {
            var row = new DetailRow(r.Key, r.Name) { Value = r.Value, Fraction = r.Fraction };
            _rows[r.Key] = row;
            return row;
        }
        DetailGroup Group(GroupSpec g) => new(Loc.T(g.TitleKey), [.. g.Rows.Select(Row)], [.. g.Cells.Select(Row)]);
        Groups = [.. specs.Where(g => !g.Advanced).Select(Group)];
        AdvancedGroups = [.. specs.Where(g => g.Advanced).Select(Group)];
    }

    // ---------------- sensors → groups (pure) ----------------

    private enum Section { Temperature, Load, Clocks, Memory, Power, Fans, Voltages, Limits }

    private static readonly Regex CoreNumber = new(@"(?:Core|CCD|Thread)\s*#?\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Groups a part's sensors: Temperature, Load, Clocks, Memory, Power, Fans, Limits; Advanced holds voltages,
    /// "(Effective)" clocks and Windows' graphics engine names ("D3D 3D", "D3D Copy"…). Four or more per-core values of
    /// one kind become a compact grid ("#1 … #12", natural order). Names sort naturally (Core #2 before Core #10).
    /// </summary>
    public static IReadOnlyList<GroupSpec> Build(ComponentSnapshot c)
    {
        var normal = new SortedDictionary<Section, (List<RowSpec> Rows, List<RowSpec> Cells)>();
        var advanced = new SortedDictionary<Section, (List<RowSpec> Rows, List<RowSpec> Cells)>();
        var sensors = c.Sensors.Where(x => x.Kind is not SensorKind.Other)
            .OrderBy(x => x.Name, NaturalComparer.Instance).ToList();

        foreach (var x in sensors)
        {
            var isAdvanced = x.Kind == SensorKind.Voltage
                             || x.Name.Contains("(Effective)", StringComparison.OrdinalIgnoreCase)
                             || (c.Kind == ComponentKind.Gpu && x.Name.StartsWith("D3D ", StringComparison.OrdinalIgnoreCase));
            var section = SectionOf(x.Kind);
            var target = isAdvanced ? advanced : normal;
            if (!target.TryGetValue(section, out var bucket)) target[section] = bucket = ([], []);
            bucket.Rows.Add(new RowSpec(x.Id, x.Name, Format.Sensor(x.Kind, x.Value), x.Kind == SensorKind.Load && x.Value is { } v ? Math.Clamp(v / 100, 0, 1) : null));
        }

        // Per-core values (CPU): four or more of one kind → a compact grid of "#n" cells, with an average row for clocks.
        if (c.Kind == ComponentKind.Cpu)
            foreach (var (section, bucket) in normal.Concat(advanced))
            {
                var perCore = bucket.Rows.Where(r => CoreNumber.IsMatch(r.Name) && !r.Name.Contains("Total", StringComparison.OrdinalIgnoreCase)).ToList();
                if (perCore.Count < 4) continue;
                foreach (var r in perCore)
                {
                    bucket.Rows.Remove(r);
                    var n = CoreNumber.Match(r.Name).Groups[1].Value;
                    bucket.Cells.Add(r with { Name = "#" + n });
                }
                if (section == Section.Clocks)
                {
                    var values = sensors.Where(s => perCore.Any(p => p.Key == s.Id) && s.Value is not null).Select(s => s.Value!.Value).ToList();
                    if (values.Count > 0)
                        bucket.Rows.Insert(0, new RowSpec(c.Id + "#avgclock", Loc.T("Details.AverageClock"), Format.Sensor(SensorKind.Clock, values.Average())));
                }
            }

        // Limits: each temperature limit and where it comes from (the chip itself or a typical value).
        var limits = sensors.Where(x => x.Kind == SensorKind.Temperature && x.Limit is not null).Select(x =>
        {
            var l = x.Limit!;
            var value = Format.Temp(l.Warning) + (l.Critical is { } cr ? $"  ·  {Loc.T("Details.Critical")} {Format.Temp(cr)}" : "");
            return new RowSpec(x.Id + "#limit", Loc.T(l.Source == LimitSource.Default ? "Details.LimitTypical" : "Details.LimitChip", x.Name), value);
        }).ToList();
        if (limits.Count > 0) normal[Section.Limits] = (limits, []);

        var title = (Section s) => s switch
        {
            Section.Load when c.Kind == ComponentKind.Memory => "Details.Group.Usage",
            Section.Memory when c.Kind == ComponentKind.Memory => "Details.Group.Usage",
            Section.Load when c.Kind == ComponentKind.Storage => "Details.Group.Activity",
            Section.Memory when c.Kind == ComponentKind.Storage => "Details.Group.Data",
            _ => $"Details.Group.{s}",
        };
        // Memory: "Usage" from Load and Data merges into one group.
        var specs = new List<GroupSpec>();
        foreach (var (adv, dict) in new[] { (false, normal), (true, advanced) })
            foreach (var (section, bucket) in dict)
            {
                if (bucket.Rows.Count == 0 && bucket.Cells.Count == 0) continue;
                var key = title(section);
                var existing = specs.FindIndex(g => g.TitleKey == key && g.Advanced == adv);
                if (existing >= 0)
                    specs[existing] = specs[existing] with { Rows = [.. specs[existing].Rows, .. bucket.Rows], Cells = [.. specs[existing].Cells, .. bucket.Cells] };
                else specs.Add(new GroupSpec(key, adv, bucket.Rows, bucket.Cells));
            }
        return specs;
    }

    private static Section SectionOf(SensorKind k) => k switch
    {
        SensorKind.Temperature => Section.Temperature,
        SensorKind.Load => Section.Load,
        SensorKind.Clock => Section.Clocks,
        SensorKind.Data or SensorKind.SmallData or SensorKind.Throughput => Section.Memory,
        SensorKind.Power => Section.Power,
        SensorKind.Fan or SensorKind.Control => Section.Fans,
        _ => Section.Voltages,
    };

    /// <summary>The Internet card's pop-up: connection, speed, quality and drops, from the monitor's state.</summary>
    public static IReadOnlyList<GroupSpec> BuildInternet(NetworkState st, string host)
    {
        var c = Loc.Instance.Culture;
        var conn = new List<RowSpec>
        {
            new("net#type", Loc.T("Details.Net.Type"), st.Kind switch
            {
                LinkKind.Wifi => Loc.T("Net.Wifi"),
                LinkKind.Ethernet => Loc.T("Net.Ethernet"),
                LinkKind.Other => Loc.T("Net.OtherLink"),
                _ => "—",
            }),
            new("net#windows", Loc.T("Details.Net.Windows"), Loc.T($"Details.Net.Connectivity.{st.Connectivity}")),
        };
        if (st.Kind == LinkKind.Wifi)
            conn.Add(new("net#signal", Loc.T("Details.Net.Signal"), st.SignalPercent is { } sig ? $"{sig.ToString("0", c)}{Format.Nb}%" : "—",
                st.SignalPercent is { } f ? f / 100 : null));
        if (st.LinkMbps is { } link)
            conn.Add(new("net#link", Loc.T("Details.Net.Link"), link >= 1000
                ? $"{(link / 1000).ToString("0.#", c)}{Format.Nb}Gbps" : $"{link.ToString("0", c)}{Format.Nb}Mbps"));

        var speed = new List<RowSpec>
        {
            new("net#down", Loc.T("Details.Net.Down"), $"{InternetCardViewModel.Mbps(st.DownMbps)}  ({InternetCardViewModel.MBps(st.DownMbps)})"),
            new("net#up", Loc.T("Details.Net.Up"), $"{InternetCardViewModel.Mbps(st.UpMbps)}  ({InternetCardViewModel.MBps(st.UpMbps)})"),
        };

        var quality = new List<RowSpec>
        {
            new("net#rtt", Loc.T("Details.Net.RouterLatency"), st.RouterSilent ? Loc.T("Details.Net.Silent") : InternetCardViewModel.Ms(st.Router.LatencyMs)),
            new("net#jitter", Loc.T("Details.Net.Jitter"), InternetCardViewModel.Ms(st.Router.JitterMs)),
            new("net#loss", Loc.T("Details.Net.Loss"), st.Router.Sent == 0 ? "—" : $"{st.Router.LossPercent.ToString("0", c)}{Format.Nb}%"),
            new("net#inet", Loc.T("Details.Net.Internet", host), !st.InternetCheckOn ? Loc.T("Details.Net.CheckOff")
                : st.Internet.LatencyMs is null ? "—"
                : $"{InternetCardViewModel.Ms(st.Internet.LatencyMs)}  ·  {Loc.T("Details.Net.LostShort", $"{st.Internet.LossPercent.ToString("0", c)}{Format.Nb}%")}"),
        };

        var drops = new List<RowSpec>
        {
            new("net#today", Loc.T("Details.Net.DropsToday"), st.DropsToday.ToString(c)),
            new("net#hour", Loc.T("Details.Net.DropsHour"), st.DropsLastHour.ToString(c)),
        };
        return
        [
            new("Details.Group.Connection", false, conn, []),
            new("Details.Group.Speed", false, speed, []),
            new("Details.Group.Quality", false, quality, []),
            new("Details.Group.Drops", false, drops, []),
        ];
    }
}

/// <summary>"Core #2" before "Core #10": runs of digits compare as numbers.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();
    private static readonly Regex Parts = new(@"\d+|\D+", RegexOptions.CultureInvariant);

    public int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        var pa = Parts.Matches(a);
        var pb = Parts.Matches(b);
        for (var i = 0; i < Math.Min(pa.Count, pb.Count); i++)
        {
            var x = pa[i].Value;
            var y = pb[i].Value;
            int r;
            if (char.IsDigit(x[0]) && char.IsDigit(y[0]))
            {
                var tx = x.TrimStart('0');
                var ty = y.TrimStart('0');
                r = tx.Length != ty.Length ? tx.Length.CompareTo(ty.Length) : string.CompareOrdinal(tx, ty);
            }
            else r = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            if (r != 0) return r;
        }
        return pa.Count.CompareTo(pb.Count);
    }
}

/// <summary>Small line icons for the pop-up header (drawn, so they look the same on Windows 10 and 11).</summary>
public static class PartIcons
{
    private static Geometry G(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    // 24×24 outlines.
    public static readonly Geometry Cpu = G("M7,7 H17 V17 H7 Z M10,10 H14 V14 H10 Z M9,3 V7 M12,3 V7 M15,3 V7 M9,17 V21 M12,17 V21 M15,17 V21 M3,9 H7 M3,12 H7 M3,15 H7 M17,9 H21 M17,12 H21 M17,15 H21");
    public static readonly Geometry Gpu = G("M2,7 H22 V17 H2 Z M5,17 V20 M9,17 V20 M13,17 V20 M15,12 A2.5,2.5 0 1 0 20,12 A2.5,2.5 0 1 0 15,12 Z M5,10 H11 M5,13 H11");
    public static readonly Geometry Storage = G("M3,6 H21 V18 H3 Z M3,13 H21 M17,15.5 H18");
    public static readonly Geometry Memory = G("M2,8 H22 V16 H2 Z M5,11 H7 V13 H5 Z M9,11 H11 V13 H9 Z M13,11 H15 V13 H13 Z M17,11 H19 V13 H17 Z M5,16 V19 M9,16 V19 M13,16 V19 M17,16 V19");
    public static readonly Geometry Board = G("M3,3 H21 V21 H3 Z M7,7 H12 V12 H7 Z M15,6 H18 M15,9 H18 M6,16 H18 M6,18.5 H12");
    public static readonly Geometry Other = G("M4,4 H20 V20 H4 Z M8,12 H16");
    public static readonly Geometry Internet = G("M2,9 A14,14 0 0 1 22,9 M5,12.5 A9.5,9.5 0 0 1 19,12.5 M8.5,16 A5,5 0 0 1 15.5,16 M12,19.5 V19.6");

    public static Geometry For(ComponentKind k) => k switch
    {
        ComponentKind.Cpu => Cpu,
        ComponentKind.Gpu => Gpu,
        ComponentKind.Storage => Storage,
        ComponentKind.Memory => Memory,
        ComponentKind.Motherboard => Board,
        _ => Other,
    };
}
