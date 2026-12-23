using X1XPortalClient.Abstractions;
using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

/// <summary>
/// Merges electronic-program-guide data from every source into one per-channel
/// schedule dictionary:
///   • provider plugins implementing <see cref="IEpgProvider"/> (Pluto TV,
///     Plex, Canela TV — channel codes match the live channels), and
///   • the portal's own guide (v3/getProgram) for portal channels, fetched on
///     demand (cached per channel code).
/// Guide entries are joined onto live channels by <see cref="Channel.ChannelCode"/>.
/// </summary>
public sealed class EpgService
{
    private readonly IPortalBackend _portal;
    private readonly IReadOnlyList<IEpgProvider> _plugins;

    /// <summary>Channel-code → schedule (any source). Updated by RefreshPluginsAsync
    /// and fetched lazily for portal channels.</summary>
    private readonly Dictionary<string, ProviderEpgChannel> _schedules =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _portalGate = new(1, 1);

    public EpgService(IPortalBackend portal, ProviderHost providers)
    {
        _portal = portal;
        _plugins = providers.EpgProviders;
    }

    /// <summary>Provider plugins' guides (never throws — a broken feed just
    /// leaves the other sources in place). All plugin feeds are fetched in
    /// parallel, so a slow XMLTV feed never delays the others. Plex guide
    /// entries are stored under their channel GUID so they join onto the
    /// featured-lineup channel codes (whose lineup prefix differs from the
    /// feed's). Returns each plugin's guide separately so the caller can
    /// persist them to the UI disk cache.</summary>
    public async Task<List<(string PluginId, IReadOnlyList<ProviderEpgChannel> Guide)>> RefreshPluginsAsync(CancellationToken ct)
    {
        var tasks = _plugins.Select(async plugin =>
        {
            try
            {
                var guide = await plugin.GetGuideAsync(ct).ConfigureAwait(false);
                return (PluginId: plugin.Id, Guide: (IReadOnlyList<ProviderEpgChannel>)guide);
            }
            catch
            {
                return (PluginId: plugin.Id, Guide: Array.Empty<ProviderEpgChannel>());
            }
        });
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        lock (_schedules)
        {
            foreach (var (pluginId, guide) in results)
                foreach (var ch in guide)
                    _schedules[ScheduleKey(pluginId, ch.ChannelCode)] = ch;
        }
        return results.ToList();
    }

    /// <summary>Pre-loads schedules restored from the UI disk cache. Plugin
    /// guides are keyed by their plugin id; the portal-probed set uses "".
    /// Restored entries are only overwritten by a fresh fetch.</summary>
    public void RestoreSchedules(string pluginId, IEnumerable<ProviderEpgChannel> channels)
    {
        lock (_schedules)
        {
            foreach (var ch in channels)
                _schedules[ScheduleKey(pluginId, ch.ChannelCode)] = ch;
        }
    }

    /// <summary>Join key for a channel code. Plex channel codes embed a lineup
    /// prefix that differs between the EPG feed and the featured endpoint, so
    /// Plex schedules are keyed by the stable channel GUID (the part after the
    /// last '-').</summary>
    private static string ScheduleKey(string pluginId, string channelCode) =>
        pluginId == "plex" ? PlexJoinKey(channelCode) : channelCode;

    /// <summary>The stable GUID part of a Plex channel code.</summary>
    private static string PlexJoinKey(string channelCode)
    {
        var idx = channelCode.LastIndexOf('-');
        return idx >= 0 && idx < channelCode.Length - 1 ? channelCode.Substring(idx + 1) : channelCode;
    }

    /// <summary>Schedule for a channel: a plugin's guide entry when present,
    /// otherwise the portal's v3/getProgram (cached; null when the portal has
    /// no guide for the channel or the fetch fails).</summary>
    public async Task<ProviderEpgChannel?> GetScheduleAsync(string channelCode, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(channelCode)) return null;
        var key = ScheduleKeyForChannel(channelCode);
        ProviderEpgChannel? cached;
        lock (_schedules) { if (_schedules.TryGetValue(key, out cached)) return cached; }

        await _portalGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_schedules) { if (_schedules.TryGetValue(key, out cached)) return cached; }
            EpgData? data;
            try { data = await _portal.GetProgramAsync(channelCode, ct: ct).ConfigureAwait(false); }
            catch { data = null; }
            if (data?.ProgramList is { Count: > 0 } list)
            {
                var progs = new List<ProviderProgram>(list.Count);
                foreach (var p in list)
                {
                    if (TryParsePortalTime(p.StartTime, out var st) && TryParsePortalTime(p.EndTime, out var en) && en > st)
                        progs.Add(new ProviderProgram(p.ProgramName ?? "", st, en, p.Desc));
                }
                if (progs.Count > 0)
                {
                    var ch = new ProviderEpgChannel(channelCode, data.Name ?? channelCode, progs);
                    lock (_schedules) _schedules[key] = ch;
                    return ch;
                }
            }
        }
        finally { _portalGate.Release(); }
        return null;
    }

    /// <summary>True when the channel code has a schedule from any source.</summary>
    public bool HasSchedule(string channelCode)
    {
        if (string.IsNullOrEmpty(channelCode)) return false;
        lock (_schedules) return _schedules.ContainsKey(ScheduleKeyForChannel(channelCode));
    }

    /// <summary>Synchronous lookup of an already-cached schedule (plugin guides
    /// and restored cache). Returns null when the channel's schedule has not
    /// been fetched yet — the guide grid uses this to build its rows without
    /// blocking on the portal.</summary>
    public ProviderEpgChannel? FindSchedule(string channelCode)
    {
        if (string.IsNullOrEmpty(channelCode)) return null;
        lock (_schedules)
            return _schedules.TryGetValue(ScheduleKeyForChannel(channelCode), out var s) ? s : null;
    }

    /// <summary>Join key for a live channel code (same rule as
    /// <see cref="ScheduleKey"/>).</summary>
    private static string ScheduleKeyForChannel(string channelCode)
    {
        // Plex live channels are "plex:{lineupId}-{guid}"
        if (channelCode.StartsWith("plex:", StringComparison.OrdinalIgnoreCase))
            return PlexJoinKey(channelCode.Substring(5));
        return channelCode;
    }

    /// <summary>Probe the portal's own guide (v3/getProgram) for a bounded set
    /// of channels, populating the schedule cache. Runs in the background after
    /// the plugin guides; the portal fetch is serialized (one request at a time)
    /// so a big portal catalogue does not flood the API. Returns the schedules
    /// newly fetched from the portal (codes already cached are skipped) so the
    /// caller can persist them.</summary>
    public async Task<IReadOnlyList<ProviderEpgChannel>> ProbePortalAsync(IReadOnlyList<string> channelCodes, CancellationToken ct)
    {
        var found = new List<ProviderEpgChannel>();
        foreach (var code in channelCodes.Take(250))
        {
            if (HasSchedule(code)) continue;
            try
            {
                var sched = await GetScheduleAsync(code, ct).ConfigureAwait(false);
                if (sched is not null) found.Add(sched);
            }
            catch { /* channel has no guide — fine */ }
        }
        return found;
    }


    /// <summary>Portal EPG timestamps are local-time strings ("yyyy-MM-dd HH:mm:ss"
    /// or ISO-8601); parse them in the local zone.</summary>
    private static bool TryParsePortalTime(string? s, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.CurrentCulture,
            System.Globalization.DateTimeStyles.None, out value);
    }
}
