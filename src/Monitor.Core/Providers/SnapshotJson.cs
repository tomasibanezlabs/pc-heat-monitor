using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcHeatMonitor.Core.Providers;

/// <summary>The one JSON format for snapshots: replay files, recordings and (later) the pipe protocol.</summary>
public static class SnapshotJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false,
    };
}
