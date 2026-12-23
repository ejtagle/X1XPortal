using X1XPortalClient.Abstractions;
using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

/// <summary>
/// Guide tab: the electronic program guide, drawn as a timeline grid
/// (see <see cref="EpgGrid"/>). Left: fixed channel column with the channel
/// logo and name. Right: horizontally scrollable timeline with one row per
/// channel and programme blocks coloured per show, a "now" line and the
/// current programme emphasised. Clicking a block selects the channel in the
/// details panel (so the Play button works); double-click plays it.
/// </summary>
public sealed partial class MainForm
{
    private EpgGrid _guideGrid = null!;
    private TextBox _txtGuideFilter = null!;
    private Label _lblGuideCount = null!;
    private Channel? _guideSelectedChannel;

    private const int GuideRefreshMinutes = 30;

    private void InitializeGuideTab()
    {
        _epg = new EpgService(_client, _providers);
        // restore the persisted guides (UI disk cache) so the Guide tab renders
        // instantly at startup; the background refresh replaces them when fresh
        foreach (var plugin in _providers.EpgProviders)
        {
            var cached = ListCache.Load<List<ProviderEpgChannel>>("epg." + plugin.Id);
            if (cached is { Count: > 0 }) _epg.RestoreSchedules(plugin.Id, cached);
        }
        var portalCached = ListCache.Load<List<ProviderEpgChannel>>("epg.portal");
        if (portalCached is { Count: > 0 }) _epg.RestoreSchedules("", portalCached);
        var guidePage = new TabPage("Guide");

        var guideTop = new Panel { Dock = DockStyle.Top, Height = 36 };
        var lblGuideFilter = new Label { Text = "Filter:", Location = new Point(10, 9), AutoSize = true };
        _txtGuideFilter = new TextBox { Location = new Point(56, 6), Width = 240 };
        var btnZoomOut = new Button { Text = "–", Location = new Point(306, 5), Size = new Size(30, 26) };
        var btnZoomIn = new Button { Text = "+", Location = new Point(338, 5), Size = new Size(30, 26) };
        var btnNow = new Button { Text = "Now", Location = new Point(372, 5), Size = new Size(48, 26) };
        _lblGuideCount = new Label { Location = new Point(428, 9), AutoSize = true, ForeColor = SystemColors.GrayText };
        guideTop.Controls.AddRange(new Control[] { lblGuideFilter, _txtGuideFilter, btnZoomOut, btnZoomIn, btnNow, _lblGuideCount });
        btnZoomOut.Click += (_, _) => { _guideGrid.ZoomBy(-1); _guideGrid.Focus(); };
        btnZoomIn.Click += (_, _) => { _guideGrid.ZoomBy(1); _guideGrid.Focus(); };
        btnNow.Click += (_, _) => { _guideGrid.ScrollToNow(); _guideGrid.Focus(); };

        _guideGrid = new EpgGrid
        {
            Dock = DockStyle.Fill,
            LogoLoader = url => ImageLoader.LoadAsync(url, CancellationToken.None),
            SourceLabel = GuideSourceLabel,
        };
        _guideGrid.ProgrammeClicked += OnGuideProgrammeClicked;
        _guideGrid.ProgrammeActivated += (_, _) => _btnPlay.PerformClick();

        guidePage.Controls.Add(_guideGrid);
        guidePage.Controls.Add(guideTop);

        _txtGuideFilter.TextChanged += (_, _) => ApplyGuideFilter();

        // background refresh: provider plugin guides, every 30 min
        _epgRefreshTimer = new System.Windows.Forms.Timer { Interval = GuideRefreshMinutes * 60 * 1000 };
        _epgRefreshTimer.Tick += async (_, _) => await RefreshGuideAsync(silent: true);

        _tabs.TabPages.Add(guidePage);
    }

    /// <summary>Recompute the channels that have a schedule (portal EPG +
    /// provider guides) and redraw the grid. Called after the live lists
    /// (re)merge and after each guide refresh.</summary>
    private void RebuildGuideTree()
    {
        if (_guideGrid is null) return;
        _guideChannels.Clear();
        foreach (var c in _channels)
        {
            if (!string.IsNullOrEmpty(c.ChannelCode) && _epg.HasSchedule(c.ChannelCode))
                _guideChannels.Add(c);
        }
        ApplyGuideFilter();
    }

    private static string GuideSourceLabel(Channel c)
    {
        // community channels carry a source marker; portal channels don't.
        // Regional instances (source "plutotv:us") show the country too.
        if (c.IsDirect)
        {
            var src = c.Source ?? "";
            var idx = src.IndexOf(':');
            var baseId = idx > 0 ? src[..idx] : src;
            var suffix = idx > 0 ? " " + src[(idx + 1)..].ToUpperInvariant() : "";
            return baseId switch
            {
                "canelatv" => "Canela TV" + suffix,
                "plutotv" => "Pluto TV" + suffix,
                "plex" => "Plex" + suffix,
                "community" => "Community" + suffix,
                _ => "Providers" + suffix,
            };
        }
        return "Portal";
    }

    /// <summary>Rebuild the grid rows from the filtered channel set. Channels
    /// are grouped by source, then ordered by channel number and name.</summary>
    private void ApplyGuideFilter()
    {
        if (_guideGrid is null) return;
        var q = _txtGuideFilter.Text.Trim();
        IEnumerable<Channel> src = _guideChannels;
        if (q.Length > 0)
            src = src.Where(c => Contains(c.Name, q) || Contains(c.ChannelCode, q) || Contains(c.Tags, q));

        var rows = new List<EpgGridRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in src)
        {
            var code = c.ChannelCode ?? "";
            var schedule = _epg.FindSchedule(code);
            if (schedule is null) continue;
            // one row per channel code: the same station offered through
            // several regional instances keeps a single guide entry
            if (!seen.Add(code)) continue;
            rows.Add(new EpgGridRow(c, schedule));
        }
        rows = rows
            .OrderBy(r => GuideSourceLabel(r.Channel), StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Channel.ChannelNumber > 0 ? r.Channel.ChannelNumber : int.MaxValue)
            .ThenBy(r => r.Channel.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _guideGrid.Rows = rows;
        _lblGuideCount.Text = $"{rows.Count} / {_guideChannels.Count} with guide";
        _guideGrid.Invalidate();
    }

    /// <summary>Clicking a programme selects its channel in the details panel,
    /// so the existing Play button routes to the right stream.</summary>
    private void OnGuideProgrammeClicked(Channel c, ProviderProgram p)
    {
        _guideSelectedChannel = c;
        _ = SelectChannelAsync(c);
    }

    /// <summary>Background guide refresh: all provider plugin feeds fetched in
    /// parallel (never throws — a broken feed leaves the others in place), each
    /// persisted to the UI disk cache (epg.{id}.json), then the portal's own
    /// guide for portal channels (v3/getProgram, bounded, persisted as the
    /// union with the cached portal set). Restored cache entries make the guide
    /// render instantly at startup; this refresh replaces them when fresh.</summary>
    private async Task RefreshGuideAsync(bool silent)
    {
        try
        {
            if (!silent) SetStatus("Loading EPG guides (portal + provider plugins) …");
            var pluginGuides = await _epg.RefreshPluginsAsync(CancellationToken.None);
            foreach (var (pluginId, guide) in pluginGuides)
                ListCache.Save("epg." + pluginId, guide);
            if (IsDisposed || Disposing) return;
            RebuildGuideTree();
            var total = pluginGuides.Sum(g => g.Guide.Count);
            var notes = total > 0 ? $"{total} plugin schedule(s)" : "no plugin guides";

            // portal channels: probe the portal guide in the background
            var portalCodes = _channels
                .Where(c => !c.IsDirect && !string.IsNullOrEmpty(c.ChannelCode))
                .Select(c => c.ChannelCode!)
                .ToList();
            var portalFound = await _epg.ProbePortalAsync(portalCodes, CancellationToken.None);
            // persist the union (cached ∪ newly fetched) so the file always
            // holds the full known portal set — the probe skips cached codes
            var cachedPortal = ListCache.Load<List<ProviderEpgChannel>>("epg.portal") ?? new List<ProviderEpgChannel>();
            var union = cachedPortal.Concat(portalFound)
                .GroupBy(c => c.ChannelCode, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Last())
                .ToList();
            ListCache.Save("epg.portal", union);
            if (IsDisposed || Disposing) return;
            RebuildGuideTree();

            if (!silent) SetStatus($"EPG guides refreshed ({notes} + portal {portalFound.Count}/{portalCodes.Count}); {_guideChannels.Count} channel(s) with schedule.");
        }
        catch (Exception ex)
        {
            if (!silent) SetStatus("EPG refresh failed: " + ex.Message);
        }
    }
}
