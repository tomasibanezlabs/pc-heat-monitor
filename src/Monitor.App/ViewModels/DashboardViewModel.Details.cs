using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>
/// Task 12: the Details pop-up. Cards never expand any more; a card (or its Details button) opens this pop-up for that
/// part, in Simple and in Detailed. Opening it also selects the part, so Detailed's history below follows. Values update
/// every second while it's open; the chart is the part's last hour (the Internet card: its last hour of minutes, or the
/// last 5 minutes right after start).
/// </summary>
public sealed partial class DashboardViewModel
{
    private bool _detailsOpen;
    private DateTimeOffset _lastDetailsHistory;

    public PartDetailsViewModel Details { get; } = new();
    public bool DetailsOpen { get => _detailsOpen; private set => Set(ref _detailsOpen, value); }

    public void OpenDetails(object item)
    {
        switch (item)
        {
            case ComponentCardViewModel card:
                Selected = card;
                Details.Open(card.Id);
                break;
            case InternetCardViewModel:
                Details.Open(NetworkAlertRules.ComponentId);
                break;
            default:
                return;
        }
        _lastDetailsHistory = DateTimeOffset.MinValue;
        RefreshDetails();
        DetailsOpen = true;
    }

    public void CloseDetails() => DetailsOpen = false;

    /// <summary>Called on every poll and every network update while the pop-up is open.</summary>
    private void RefreshDetails()
    {
        if (Details.Id.Length == 0) return;
        if (Details.IsInternet)
        {
            if (_network is null) return;
            var s = CurrentSettings?.Network ?? NetworkSettings.Recommended;
            var hour = _network.LastHour;
            var lastHour = hour.Count >= 2;
            Details.UpdateInternet(Internet, _network.State,
                lastHour ? [.. hour.Select(m => m.DownMbps)] : _network.RecentDown,
                lastHour ? [.. hour.Select(m => m.UpMbps)] : _network.RecentUp,
                NetworkSettings.SafeHost(s.InternetHost), lastHour);
            return;
        }
        var card = Cards.FirstOrDefault(c => c.Id == Details.Id);
        if (card is null) { CloseDetails(); return; }
        var p = _connection.Latest;
        Details.UpdatePart(card, p?.Snapshot.Components.FirstOrDefault(c => c.Id == card.Id), p?.Statuses.FirstOrDefault(s => s.ComponentId == card.Id));
        var now = p?.Snapshot.Timestamp ?? DateTimeOffset.UtcNow;
        if (DetailsOpen || _lastDetailsHistory == DateTimeOffset.MinValue)
            if (now - _lastDetailsHistory >= TimeSpan.FromSeconds(5)) _ = LoadDetailsHistoryAsync(card, now);
    }

    private async Task LoadDetailsHistoryAsync(ComponentCardViewModel card, DateTimeOffset now)
    {
        _lastDetailsHistory = now;
        try
        {
            var r = await _connection.GetHistoryAsync(card.Id, HistoryRange.Hour);
            if (Details.Id != card.Id) return;
            Details.History = r.History ?? [];
            Details.HistoryEnd = _connection.Latest?.Snapshot.Timestamp ?? DateTimeOffset.UtcNow;
        }
        catch (ServiceUnavailableException) { }
    }
}
