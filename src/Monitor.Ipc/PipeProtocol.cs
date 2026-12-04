using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Ipc;

/// <summary>
/// Protocol v1 (documented in docs/DEVELOPING.md). Frames: 4-byte little-endian length + UTF-8 JSON.
/// Requests are read-only queries; the service never executes anything, never accepts paths, never writes.
/// </summary>
public static partial class PipeProtocol
{
    public const string PipeName = "PcHeatMonitor.Sensors.v1";
    /// <summary>Development only (a console service started with --dev-pipe, and render runs): a fixed second name so
    /// synthetic screenshots can be taken while the installed service keeps running. Never used by the Windows service.</summary>
    public const string DevPipeName = PipeName + ".dev";
    public const int Version = 1;
    public const int MaxRequestBytes = 4 * 1024;
    public const int MaxResponseBytes = 16 * 1024 * 1024;
    public const int MaxComponentIdLength = 200;
    public const int MaxEventDays = 30;

    /// <summary>Strict options for requests: unknown fields are rejected, enums only by name.</summary>
    public static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        MaxDepth = 4,
    };

    public static readonly JsonSerializerOptions ResponseJson = SnapshotJson.Options;

    [GeneratedRegex(@"^[A-Za-z0-9/_\-.]+$")]
    private static partial Regex ComponentIdPattern();

    /// <summary>Null when valid, otherwise a short reason (sent back to the client).</summary>
    public static string? Validate(PipeRequest r)
    {
        if (r.V != Version) return $"unsupported protocol version {r.V}";
        if (r.Id < 0) return "invalid id";
        if (!Enum.IsDefined(r.Type)) return "unknown request type";
        switch (r.Type)
        {
            case RequestType.GetHistory:
                if (r.Component is not { Length: > 0 and <= MaxComponentIdLength } c || !ComponentIdPattern().IsMatch(c)) return "invalid component";
                if (r.Range is not { } range || !Enum.IsDefined(range)) return "invalid range";
                if (r.Days is not null) return "unexpected field: days";
                break;
            case RequestType.GetEvents:
                if (r.Days is { } d && (d < 1 || d > MaxEventDays)) return "invalid days";
                if (r.Component is not null || r.Range is not null) return "unexpected field";
                break;
            default:
                if (r.Component is not null || r.Range is not null || r.Days is not null) return "unexpected field";
                break;
        }
        return null;
    }

    public static async Task WriteFrameAsync(Stream s, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await s.WriteAsync(header, ct).ConfigureAwait(false);
        await s.WriteAsync(payload, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one frame. Returns null on a clean end of stream. Throws <see cref="ProtocolException"/> on bad framing.</summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream s, int maxBytes, CancellationToken ct)
    {
        var header = new byte[4];
        if (!await ReadExactlyOrEndAsync(s, header, ct).ConfigureAwait(false)) return null;
        var len = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (len <= 0 || len > maxBytes) throw new ProtocolException($"frame length {len} outside 1..{maxBytes}");
        var body = new byte[len];
        if (!await ReadExactlyOrEndAsync(s, body, ct).ConfigureAwait(false)) throw new ProtocolException("truncated frame");
        return body;
    }

    private static async Task<bool> ReadExactlyOrEndAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) return read == 0 ? false : throw new ProtocolException("truncated frame");
            read += n;
        }
        return true;
    }
}

public sealed class ProtocolException(string message) : Exception(message);

public enum RequestType { GetSnapshot, GetHistory, GetEvents, GetHardwareInfo }

public sealed record PipeRequest(int V, int Id, RequestType Type, string? Component = null, HistoryRange? Range = null, int? Days = null);

public sealed record PipeResponse(
    int V,
    int Id,
    bool Ok,
    string? Error = null,
    SnapshotPayload? Snapshot = null,
    IReadOnlyList<HistoryPoint>? History = null,
    IReadOnlyList<HeatEpisode>? Events = null,
    HardwareInfo? Hardware = null)
{
    public static PipeResponse Fail(int id, string error) => new(PipeProtocol.Version, id, false, error);
}

/// <summary>What the tray and dashboard poll every second.</summary>
public sealed record SnapshotPayload(
    Snapshot Snapshot,
    IReadOnlyList<ComponentStatus> Statuses,
    IReadOnlyList<HeatEpisode> OpenEpisodes,
    ServiceInfo Service,
    /// <summary>Programs using the most CPU/GPU over the last ~10 s (names only).</summary>
    IReadOnlyList<Core.Tips.ProgramUsage>? TopPrograms = null);

public sealed record ServiceInfo(string Version, string Provider, DateTimeOffset StartedAt, bool Elevated, IReadOnlyList<string> Warnings, int RetentionDays = 30);

public sealed record HardwareInfo(IReadOnlyList<HardwareItem> Components);

public sealed record HardwareItem(string Id, string Name, ComponentKind Kind, int SensorCount, int TemperatureSensors);
