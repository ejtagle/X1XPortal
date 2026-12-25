using System.Text;
using X1XPortalClient.Abstractions;
using X1XPortalClient.Playback;

namespace X1XPortalClient.UI;

/// <summary>
/// Content-provider plugin integration for the Search tab: combined search
/// (portal + plugins), detail-panel population (quality / audio / subtitle
/// combos) and playback of the resolved rendition through the player launcher,
/// with provider-supplied skip markers (ad skipping). Provider implementations
/// are loaded from plugins\vod\ by <see cref="ProviderHost"/>; this panel is
/// provider-agnostic.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>Rebuild the search-scope dropdown from the discovered providers:
    /// "Portal" + one entry per plugin id + "Ambas" when a plugin exists.</summary>
    private void RebuildSearchSourceCombo()
    {
        _cboSearchWhere.Items.Clear();
        _cboSearchWhere.Items.Add("Portal");
        foreach (var p in _providers.Providers)
            _cboSearchWhere.Items.Add(p.Id);
        if (_providers.Providers.Count > 0)
            _cboSearchWhere.Items.Add("Ambas");

        var sel = _settings.SearchSource;
        _cboSearchWhere.SelectedItem = sel == "Ambas" && _providers.Providers.Count > 0
            ? "Ambas"
            : _cboSearchWhere.Items.Contains(sel) ? sel : "Portal";
    }

    private IContentProvider? ProviderById(string id) =>
        _providers.Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
        // fall back to the direct instance when a regional id lost its proxy
        ?? _providers.Providers.FirstOrDefault(p =>
            string.Equals(p.Id, BaseProviderId(id), StringComparison.OrdinalIgnoreCase));

    /// <summary>Hand stored credentials to every component that supports them
    /// (IAuthConfigurable: provider plugins + the portal backend). Failures
    /// are logged to the status bar; the component keeps its previous state.</summary>
    private void ApplyStoredProviderCredentials()
    {
        // Providers that need UI-managed persistence (IStoreAwareProvider) get
        // their store attached before any ConfigureAsync call — the UI owns
        // persistence; providers never touch disk themselves. Content plugins
        // and live-channel plugins are both included (de-duplicated by instance).
        foreach (var p in _providers.Providers.OfType<IStoreAwareProvider>()
                     .Concat(_providers.LiveProviders.OfType<IStoreAwareProvider>()).Distinct())
        {
            var id = (p is IContentProvider cp) ? cp.Id : (p as ILiveChannelListProvider)?.Id ?? "";
            if (id.Length == 0) continue;
            var dict = _settings.ProviderData.TryGetValue(id, out var d) ? d : new Dictionary<string, string>();
            var store = new SettingsStore(_settings, id, dict);
            p.AttachStore(store);
        }
        if (_settings.ProviderCredentials.Count == 0) return;
        foreach (var (id, creds) in _settings.ProviderCredentials)
        {
            var component = ProviderById(id) as IAuthConfigurable
                ?? _providers.LiveProviders.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) as IAuthConfigurable
                ?? Socks5Host.Shared.Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) as IAuthConfigurable
                ?? (_client as IAuthConfigurable);
            if (component is null || !string.Equals(component.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
            _ = Task.Run(async () =>
            {
                try
                {
                    var ok = await component.ConfigureAsync(creds, CancellationToken.None).ConfigureAwait(false);
                    if (IsDisposed || Disposing) return;
                    BeginInvoke(() =>
                    {
                        SetStatus(ok
                            ? $"'{id}' configured with stored credentials."
                            : $"'{id}' rejected the stored credentials — previous access kept.");
                        if (ok && _client.Id == id) RefreshAccountStrip();
                    });
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing)
                        BeginInvoke(() => SetStatus($"'{id}' credential setup failed: {ex.Message}"));
                }
            });
        }
    }

    /// <summary>Update the account strip after a credential change.</summary>
    private void RefreshAccountStrip()
    {
        if (Controls.Count == 0) return;
        foreach (Control c in Controls)
            if (c is ToolStrip ts && ts.Items.Count > 0 && ts.Items[0] is ToolStripLabel lbl && (lbl.Text?.Contains("portal") ?? false))
            {
                lbl.Text = AccountText();
                return;
            }
    }

    /// <summary>The SOCKS5 proxy for a provider id's region ("plutotv:us" → the
    /// user's US proxy), or null for direct access (base id or no proxy).</summary>
    private ProxyConfig? ProxyForProvider(string providerId)
    {
        var idx = providerId.IndexOf(':');
        if (idx <= 0) return null;
        var cc = providerId[(idx + 1)..];
        return _settings.Proxies.FirstOrDefault(p =>
            string.Equals(p.Country, cc, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>🔑 button: let the user enter credentials for every component
    /// that implements IAuthConfigurable — the portal backend (X1X account)
    /// plus the provider plugins. Which components appear and which fields
    /// (user/password vs token) come from their own AuthKinds/AuthHint — never
    /// hardcoded in the UI. Anonymous-only components are not listed.</summary>
    private async Task ProviderLoginAsync()
    {
        var components = new List<IAuthConfigurable>();
        if (_client is IAuthConfigurable portal) components.Add(portal);
        components.AddRange(_providers.Providers.OfType<IAuthConfigurableProvider>());
        // live-channel plugins (e.g. the SOCKS5 list provider) can also carry
        // credentials — list them too, de-duplicated by id.
        foreach (var lp in _providers.LiveProviders)
            if (lp is IAuthConfigurable lc && !components.Any(c => string.Equals(c.Id, lc.Id, StringComparison.OrdinalIgnoreCase)))
                components.Add(lc);
        // SOCKS5 source plugins may also carry credentials / QR login (e.g. Proton VPN).
        foreach (var sp in Socks5Host.Shared.Providers.OfType<IAuthConfigurable>())
            if (!components.Any(c => string.Equals(c.Id, sp.Id, StringComparison.OrdinalIgnoreCase)))
                components.Add(sp);
        using var dlg = new ProviderLoginDialog(components, _settings);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        // re-apply (ConfigureAsync may have replaced the session) and refresh
        // whatever the credentials affect.
        ApplyStoredProviderCredentials();
        _ = LoadCommunityInBackgroundAsync();
        SetStatus("Credentials updated.");
    }

    /// <summary>UI-side persistence service: one provider's slice of the
    /// settings file. Providers never persist anything themselves — this is
    /// the service they receive via IStoreAwareProvider.</summary>
    private sealed class SettingsStore : IProviderStore
    {
        private readonly AppSettings _settings;
        private readonly string _id;
        private readonly Dictionary<string, string> _dict;

        public SettingsStore(AppSettings settings, string id, Dictionary<string, string> dict)
        {
            _settings = settings;
            _id = id;
            _dict = dict;
        }

        public string? Get(string key) => _dict.TryGetValue(key, out var v) ? v : null;
        public void Set(string key, string value) { _dict[key] = value; Persist(); }
        public void Remove(string key) { _dict.Remove(key); Persist(); }

        private void Persist()
        {
            _settings.ProviderData[_id] = _dict;
            _settings.Save();
        }
    }

    /// <summary>Base provider id before the regional ":cc" suffix
    /// ("plutotv:us" → "plutotv").</summary>
    internal static string BaseProviderId(string providerId)
    {
        var idx = providerId.IndexOf(':');
        return idx > 0 ? providerId[..idx] : providerId;
    }

    /// <summary>ImageList key for a provider's search rows (regional instances
    /// share the base provider's icon).</summary>
    private static string ProviderIconKey(string providerId)
    {
        var key = BaseProviderId(providerId);
        return key.Equals("youtube", StringComparison.OrdinalIgnoreCase) ? "yt" : "prov-" + key.ToLowerInvariant();
    }

    /// <summary>Run a provider search and append its hits to the unified list.
    /// Only playable providers can be selected afterwards, so search results
    /// are filtered to those.</summary>
    private async Task RunProviderSearchAsync(IContentProvider provider, string q, CancellationToken ct)
    {
        try
        {
            var results = await provider.SearchAsync(q, ct);
            foreach (var r in results)
                _lvSearch.Items.Add(ProviderHitToListItem(r));
            SetStatus($"{provider.DisplayName}: {results.Count} result(s).");
        }
        catch (Exception ex)
        {
            SetStatus($"{provider.DisplayName} search failed: " + ex.Message);
        }
    }

    /// <summary>ListView row for a provider search hit. Column 0 (Src) carries the
    /// source icon; the title goes to the Title column (index 1).</summary>
    private ListViewItem ProviderHitToListItem(ProviderSearchHit hit)
    {
        var key = ProviderIconKey(hit.ProviderId);
        if (!_searchIcons.Images.ContainsKey(key)) _searchIcons.Images.Add(key, SourceIcons.ForProvider(hit.ProviderId));
        var item = new ListViewItem("") { Tag = hit, ImageKey = key };
        item.SubItems.Add(hit.Title);
        item.SubItems.Add(hit.ProviderId);
        item.SubItems.Add("");
        item.SubItems.Add("");
        item.SubItems.Add(hit.DurationText ?? "");
        item.ToolTipText = hit.Subtitle is { Length: > 0 }
            ? $"{hit.Title} — {hit.Subtitle}" + (string.IsNullOrEmpty(hit.ExtraText) ? "" : $" · {hit.ExtraText}")
            : hit.Title;
        return item;
    }

    /// <summary>Load a provider item into the details panel (quality/audio/subtitles).</summary>
    private async Task SelectProviderAsync(ProviderSearchHit hit)
    {
        if (ProviderById(hit.ProviderId) is not IPlayableContentProvider provider)
        {
            SetStatus($"{hit.ProviderId} is not a playable provider.");
            return;
        }

        CancelDetailWork();
        var ct = _detailCts!.Token;
        _currentChannel = null;
        _currentAsset = null;
        _currentVod = null;
        _currentProviderHit = hit;
        _currentProviderDetails = null;
        _currentProvider = provider;
        _providerQualities.Clear();
        _providerAudios.Clear();
        _providerSubs.Clear();

        _lblTitle.Text = hit.Title;
        _pic.Image = null;
        _cboEpisode.Items.Clear();
        _cboQuality.Items.Clear();
        _cboAudio.Items.Clear();
        _cboSubtitle.Items.Clear();
        _cboStream.Items.Clear();

        var sb = new StringBuilder();
        sb.AppendLine(hit.Title);
        sb.AppendLine($"source: {hit.ProviderId} · item: {hit.ItemId}");
        if (!string.IsNullOrEmpty(hit.Subtitle)) sb.AppendLine($"channel: {hit.Subtitle}");
        if (!string.IsNullOrEmpty(hit.DurationText)) sb.AppendLine($"duration: {hit.DurationText}");
        if (!string.IsNullOrEmpty(hit.ExtraText)) sb.AppendLine($"{hit.ExtraText}");
        sb.AppendLine();
        sb.AppendLine("(resolving streams …)");
        _txtInfo.Text = sb.ToString();
        SetStatus($"Selecting {hit.ProviderId} item: {hit.Title}");

        // thumbnail
        if (!string.IsNullOrEmpty(hit.ThumbnailUrl))
        {
            var img = ImageLoader.LoadAsync(hit.ThumbnailUrl, ct);
            try { await img; } catch { }
            if (ct.IsCancellationRequested || IsDisposed) return;
            if (img.Status == TaskStatus.RanToCompletion && img.Result is { } image) _pic.Image = image;
        }

        var details = await provider.GetContentAsync(hit.ItemId, ct);
        if (ct.IsCancellationRequested || IsDisposed) return;
        if (details is null)
        {
            _txtInfo.Text = "No playable data for this item.";
            SetStatus("No playable data for this item.");
            return;
        }

        _currentProviderDetails = details;

        foreach (var q in details.Qualities)
            _cboQuality.Items.Add(new ComboItem<ProviderQualityOption>(q.Label, q));
        if (_cboQuality.Items.Count > 0) _cboQuality.SelectedIndex = 0;

        foreach (var a in details.Audios)
            _cboAudio.Items.Add(new ComboItem<ProviderAudioOption>(a.Label, a));
        if (_cboAudio.Items.Count > 0) _cboAudio.SelectedIndex = 0;

        if (details.Subtitles.Count > 0)
        {
            _cboSubtitle.Items.Add(new ComboItem<ProviderSubtitleOption>("Off", new ProviderSubtitleOption("Off", "")));
            foreach (var s in details.Subtitles)
                _cboSubtitle.Items.Add(new ComboItem<ProviderSubtitleOption>(s.Label, s));
            _cboSubtitle.SelectedIndex = 0;
        }

        var info2 = new StringBuilder();
        info2.AppendLine(details.Title);
        info2.AppendLine($"source: {hit.ProviderId} · item: {hit.ItemId}");
        if (!string.IsNullOrEmpty(details.Author)) info2.AppendLine($"channel: {details.Author}");
        if (details.LengthSeconds > 0) info2.AppendLine($"duration: {FormatSeconds(details.LengthSeconds)}");
        if (!string.IsNullOrEmpty(details.Description))
        {
            info2.AppendLine();
            info2.AppendLine(details.Description.Length > 600 ? details.Description[..600] + "…" : details.Description);
        }
        _txtInfo.Text = info2.ToString();
        SetStatus($"{hit.ProviderId} item loaded: {details.Qualities.Count} quality option(s), {details.Subtitles.Count} subtitle track(s).");
    }

    private static string FormatSeconds(long seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    /// <summary>Play the selected provider item in VLC/mpv (skip segments via the
    /// shared SkipController). The provider owns everything provider-specific:
    /// rendition selection, SABR loopback sources, subtitle downloads.</summary>
    private async Task PlayProviderAsync()
    {
        var provider = _currentProvider;
        var hit = _currentProviderHit;
        var details = _currentProviderDetails;
        if (provider is null || hit is null || details is null)
        {
            SetStatus("No provider item selected.");
            return;
        }

        if (_cboQuality.SelectedItem is not ComboItem<ProviderQualityOption> qOpt)
        {
            SetStatus("Select a quality first.");
            return;
        }
        var audio = _cboAudio.SelectedItem is ComboItem<ProviderAudioOption> aOpt ? aOpt.Value
            : details.Audios.Count > 0 ? details.Audios[0] : null;
        var subtitle = _cboSubtitle.SelectedItem is ComboItem<ProviderSubtitleOption> sOpt && !string.IsNullOrEmpty(sOpt.Value.Payload)
            ? sOpt.Value
            : null;

        try
        {
            var player = PlayerLauncher.EnsurePlayer(this, _settings);
            if (player is null) return;

            var session = await provider.StartPlaybackAsync(hit.ItemId, qOpt.Value, audio, subtitle, CancellationToken.None);
            if (session is null)
            {
                SetStatus("Provider returned no playback session.");
                return;
            }

            // ad/skip controller plumbing (mpv IPC pipe / VLC rc host)
            string? pipeName = null;
            int? rcPort = null;
            if (PlayerLauncher.IsMpv(_settings))
                pipeName = "x1xyt-" + Guid.NewGuid().ToString("N")[..12];
            else
                rcPort = FindFreeTcpPort();

            // playback-only WireGuard egress for this provider's region (if a
            // WireGuard profile for that country is configured)
            PlaybackProxySession? wgSession = null;
            var providerProxy = ProxyForProvider(hit.ProviderId);
            var colon = hit.ProviderId.IndexOf(':');
            if (colon > 0)
            {
                wgSession = await PlaybackProxies.TryStartAsync(_settings, hit.ProviderId[(colon + 1)..]);
                if (wgSession is not null) providerProxy = wgSession.LoopbackConfig;
            }

            System.Diagnostics.Process? proc;
            try
            {
                proc = PlayerLauncher.Play(player, session.PrimaryUrl, session.SubtitlePath, null, _settings,
                    isLive: session.IsLive, secondUrl: session.SecondaryUrl, ipcPipeName: pipeName, vlcRcPort: rcPort,
                    proxy: providerProxy);
            }
            catch
            {
                if (wgSession is not null) await wgSession.DisposeAsync();
                throw;
            }

            // keep the session alive for the whole playback; dispose when the player exits
            _ = Task.Run(async () =>
            {
                try { if (proc is not null) await proc.WaitForExitAsync().ConfigureAwait(false); }
                catch { }
                if (wgSession is not null) await wgSession.DisposeAsync().ConfigureAwait(false);
                await session.DisposeAsync().ConfigureAwait(false);
            });

            // skip loop (runs against the player process; provider-supplied markers)
            if (proc is not null && details.SkipSegments.Count > 0)
                SkipController.Start(proc, PlayerLauncher.IsMpv(_settings), pipeName, rcPort ?? 0,
                    details.SkipSegments, _settings.SbSkipAll);

            SetStatus($"Playing {hit.ProviderId} item in {(_settings.PlayerKind == "mpv" ? "mpv" : "VLC")}: {session.Label}" +
                      (details.SkipSegments.Count > 0 ? $" · {details.SkipSegments.Count} skip segment(s) loaded" : ""));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not start provider playback:\n\n" + ex.Message, "Playback",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static int FindFreeTcpPort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
