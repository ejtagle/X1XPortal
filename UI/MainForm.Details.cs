using System.Text;
using X1XPortalClient.Abstractions;
using X1XPortalClient.Crypto;
using X1XPortalClient.Portal;
using X1XPortalClient.Playback;
using X1XPortalClient.Relay;

namespace X1XPortalClient.UI;

/// <summary>Selection, detail rendering and playback logic for MainForm.</summary>
public sealed partial class MainForm
{
    /// <summary>Lets the owner-draw handler read the flag codes from any
    /// closed ComboItem&lt;T&gt; without knowing T.</summary>
    private interface IFlaggedComboItem
    {
        string? FlagCode { get; }
        string? Flag2Code { get; }
    }

    private sealed record ComboItem<T>(string Text, T Value, string? Flag = null, string? Flag2 = null)
        : IFlaggedComboItem
    {
        public override string ToString() => Text;
        public string? FlagCode => Flag;
        public string? Flag2Code => Flag2;
    }

    private sealed record AudioOption(MediaSource Source, int TrackIndex, string Lang, string Label);

    private readonly Dictionary<TreeNode, ColumnState> _columnStates = new();
    private MediaProxy? _mediaProxy;

    private void CancelDetailWork()
    {
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = new CancellationTokenSource();
    }

    private void ClearDetails()
    {
        CancelDetailWork();
        _currentChannel = null;
        _currentAsset = null;
        _currentVod = null;
        _currentProviderHit = null;
        _currentProviderDetails = null;
        _currentProvider = null;
        _providerQualities.Clear();
        _providerAudios.Clear();
        _providerSubs.Clear();
        _lblTitle.Text = "Nothing selected";
        _pic.Image = null;
        _cboEpisode.Items.Clear();
        _cboQuality.Items.Clear();
        _cboAudio.Items.Clear();
        _cboSubtitle.Items.Clear();
        _cboStream.Items.Clear();
        _txtInfo.Text = "Select a channel, movie or series to see its details, then press Play.";
    }

    /* ════════════════════════════ live channels ════════════════════════════ */

    /// <summary>Selection handler for the virtual channel list: the index
    /// comes from the SelectedIndexChanged event (SelectedItems is not
    /// accessible in virtual mode) and indexes the filtered row list.</summary>
    private void OnChannelSelected(int index)
    {
        if (_loading) return;
        if (index < 0 || index >= _liveFiltered.Count) return;
        _ = SelectChannelAsync(_liveFiltered[index]);
    }

    private async Task SelectChannelAsync(Channel c)
    {
        CancelDetailWork();
        var ct = _detailCts!.Token;
        _currentChannel = c;
        _currentAsset = null;
        _currentVod = null;
        // leaving a provider selection: clear its state so Play does not route
        // into the provider path ("select quality first")
        _currentProviderHit = null;
        _currentProviderDetails = null;
        _currentProvider = null;
        _providerQualities.Clear();
        _providerAudios.Clear();
        _providerSubs.Clear();

        _lblTitle.Text = c.Name ?? "";
        _pic.Image = null;
        _cboEpisode.Items.Clear();
        _cboAudio.Items.Clear();
        _cboSubtitle.Items.Clear();
        _cboStream.Items.Clear();
        _cboQuality.Items.Clear();

        // ── community channel: direct URL, no portal metadata ──
        if (c.IsDirect)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Channel — {c.Name}");
            var srcBase = (c.Source ?? "").Split(':')[0];
            sb.AppendLine($"source: {(srcBase == "community" ? "community list (world_ip_tv / iptv-org)" : c.Source)}   country: {c.Category}");
            if (!string.IsNullOrEmpty(c.Quality)) sb.AppendLine($"quality: {c.Quality}");
            if (!string.IsNullOrEmpty(c.SupportVideoType)) sb.AppendLine($"format: {c.SupportVideoType}");
            if (!string.IsNullOrEmpty(c.Tags)) sb.AppendLine($"group: {c.Tags}");
            if (c.DirectHeaders is { Count: > 0 })
                sb.AppendLine($"requires headers: {string.Join(", ", c.DirectHeaders.Keys)}");
            if (c.Source is { } src && src.Contains(':'))
            {
                var cc = src[(src.IndexOf(':') + 1)..].ToUpperInvariant();
                var proxy = _settings.Proxies.FirstOrDefault(p =>
                    string.Equals(p.Country, cc, StringComparison.OrdinalIgnoreCase));
                var gated = src.StartsWith("community:", StringComparison.OrdinalIgnoreCase)
                            && !_settings.UseProxyForCommunity;
                sb.AppendLine(proxy is null
                    ? $"egress: {cc} (no proxy configured — direct access)"
                    : gated
                        ? $"egress: direct (proxy {proxy.Host}:{proxy.Port} for {cc} available — enable in Network settings)"
                        : $"egress: {cc} via SOCKS5 {proxy.Host}:{proxy.Port}");
            }
            sb.AppendLine($"\r\nstream url:\r\n{c.DirectUrl}");
            _txtInfo.Text = sb.ToString();

            _cboQuality.Items.Add(new ComboItem<string>("direct stream", "direct"));
            _cboQuality.SelectedIndex = 0;
            SetStatus($"Selected community channel: {c.Name}");
            var icon = ImageLoader.LoadAsync(
                !string.IsNullOrWhiteSpace(c.ShowIconUrl) ? c.ShowIconUrl : c.PosterUrl, ct);
            try { await icon; } catch { }
            if (ct.IsCancellationRequested || IsDisposed) return;
            if (icon.Status == TaskStatus.RanToCompletion && icon.Result is { } img) _pic.Image = img;
            return;
        }

        if (c.LiveAddressList is { Count: > 0 })
            foreach (var la in c.LiveAddressList)
                _cboQuality.Items.Add(new ComboItem<LiveAddress>(LiveQualityLabel(la), la));
        if (_cboQuality.Items.Count > 0) _cboQuality.SelectedIndex = 0;

        var sb2 = new StringBuilder();
        sb2.AppendLine($"Channel {c.ChannelNumber} — {c.Name}");
        sb2.AppendLine($"code: {c.ChannelCode}   quality: {c.Quality}   video: {c.SupportVideoType}");
        if (!string.IsNullOrEmpty(c.Alias)) sb2.AppendLine($"alias: {c.Alias}");
        if (!string.IsNullOrEmpty(c.Tags)) sb2.AppendLine($"tags: {c.Tags}");
        if (c.Restricted is "1") sb2.AppendLine("restricted: yes");
        if (c.LiveAddressList is { Count: > 0 })
            sb2.AppendLine($"play variants: {c.LiveAddressList.Count} (playCode x license pairs)");
        _txtInfo.Text = sb2.ToString();
        SetStatus($"Selected channel: {c.Name}");

        var iconTask = ImageLoader.LoadAsync(
            !string.IsNullOrWhiteSpace(c.ShowIconUrl) ? c.ShowIconUrl : c.PosterUrl, ct);
        Task<EpgData?> epg;
        try { epg = _client.GetProgramAsync(c.ChannelCode ?? ""); }
        catch { epg = Task.FromResult<EpgData?>(null); }
        try { await Task.WhenAll(iconTask, epg); } catch { }
        if (ct.IsCancellationRequested || IsDisposed) return;

        if (iconTask.Status == TaskStatus.RanToCompletion && iconTask.Result is { } img2) _pic.Image = img2;
        var epgData = epg.Status == TaskStatus.RanToCompletion ? epg.Result : null;
        if (epgData?.ProgramList is { Count: > 0 })
        {
            _txtInfo.AppendText("\r\nEPG (v3/getProgram):");
            foreach (var p in epgData.ProgramList.Take(8))
                _txtInfo.AppendText($"\r\n  {p.StartTime} – {p.EndTime}  {p.ProgramName}");
        }
    }

    private static string LiveQualityLabel(LiveAddress la)
    {
        var q = string.IsNullOrWhiteSpace(la.Quality) ? "auto" : $"Q{la.Quality}";
        var ext = GuessExtension(la.AvFormat);
        return $"{q} · {ext}{(string.IsNullOrEmpty(la.Tag) ? "" : $" · {la.Tag}")}";
    }

    /// <summary>Stream extension for a portal format string ("m3u8"/"ts"/…;
    /// empty → m3u8).</summary>
    private static string GuessExtension(string? format)
    {
        var f = (format ?? "").Trim();
        if (f.Contains("hls", StringComparison.OrdinalIgnoreCase) || f.Contains("m3u8", StringComparison.OrdinalIgnoreCase)) return "m3u8";
        if (f.Length == 0) return "m3u8";
        return f.ToLowerInvariant().StartsWith(".") ? f[1..] : f.ToLowerInvariant();
    }

    /// <summary>Human name of a CDN digital type (diagnostics panel).</summary>
    private static string CdnTypeName(string? digital) => digital switch
    {
        "1" => "icdn",
        "2" => "wangsu",
        "3" => "qiniu",
        "4" => "aws",
        "5" => "pcdn",
        "6" => "peerstar",
        _ => digital ?? "?",
    };

    /// <summary>Short source/format label for a community channel's stream combo.</summary>
    private static string GuessCommunityLabel(Channel c)
    {
        var format = c.SupportVideoType is { Length: > 0 } ? c.SupportVideoType.ToUpperInvariant() : "HLS";
        var quality = string.IsNullOrWhiteSpace(c.Quality) ? "" : $" · {c.Quality}";
        return $"{format}{quality}";
    }

    /* ════════════════════════════ VOD assets ════════════════════════════ */

    /// <summary>Selection handler for the virtual Movies &amp; Series list:
    /// routes the row's tag — a portal AssetItem or a provider suggestion hit —
    /// to the matching detail loader.</summary>
    private void OnAssetSelected(int index)
    {
        if (_loading) return;
        if (index < 0 || index >= _vodRows.Count) return;
        switch (_vodRows[index].Tag)
        {
            case ProviderSearchHit hit:
                _ = SelectProviderAsync(hit);
                break;
            case AssetItem asset:
                _ = SelectAssetAsync(asset);
                break;
        }
    }

    private async Task SelectAssetAsync(AssetItem asset)
    {
        CancelDetailWork();
        var ct = _detailCts!.Token;
        _currentChannel = null;
        _currentAsset = asset;
        _currentVod = null;
        // leaving a provider selection: clear its state so Play does not route
        // into the provider path ("select quality first")
        _currentProviderHit = null;
        _currentProviderDetails = null;
        _currentProvider = null;
        _providerQualities.Clear();
        _providerAudios.Clear();
        _providerSubs.Clear();

        _lblTitle.Text = asset.Name ?? "";
        _pic.Image = null;
        _cboEpisode.Items.Clear();
        _cboQuality.Items.Clear();
        _cboAudio.Items.Clear();
        _cboSubtitle.Items.Clear();
        _cboStream.Items.Clear();

        var sb = new StringBuilder();
        AppendAssetInfo(sb, asset, fromServer: false);
        _txtInfo.Text = sb.ToString();
        SetStatus($"Selected: {asset.Name} — loading playback data …");

        var poster = ImageLoader.LoadAsync(asset.BestPoster(), ct);
        var detail = SafeCall(() => _client.GetItemDataAsync(asset.ContentId ?? "", ct), ct);
        var isSeries = TypeLabel(asset) == "series" || asset.VolumnCount > 1;
        var play = SafeCall(() => isSeries
            ? _client.StartPlayVodAsync(asset.ContentId ?? "", asset.ContentId ?? "")
            : _client.StartPlayVodAsync(asset.ContentId ?? ""), ct);
        try { await Task.WhenAll(poster, detail, play); } catch { }
        if (ct.IsCancellationRequested || IsDisposed) return;

        if (poster.Status == TaskStatus.RanToCompletion && poster.Result is { } img) _pic.Image = img;

        if (detail.Status == TaskStatus.RanToCompletion && detail.Result?.AssetData is { } full)
        {
            var sb2 = new StringBuilder();
            AppendAssetInfo(sb2, full, fromServer: true);
            _txtInfo.Text = sb2.ToString();
        }

        if (play.Status == TaskStatus.RanToCompletion && play.Result is { } vod)
        {
            _currentVod = vod;
            if (vod.EpisodeList is { Count: > 0 })
            {
                foreach (var ep in vod.EpisodeList.OrderBy(e => e.EpisodeNumber))
                    _cboEpisode.Items.Add(new ComboItem<VodEpisode>(
                        vod.EpisodeList.Count > 1 ? $"Episode {ep.EpisodeNumber}" : (vod.Name ?? "Play"), ep));
                _cboEpisode.SelectedIndex = 0;
            }
            else if (!string.IsNullOrWhiteSpace(vod.Name))
            {
                _txtInfo.AppendText($"\r\nname: {vod.Name}  seriesFlag: {vod.SeriesFlag}  free: {vod.VodFreeFlag}");
            }
            SetStatus($"Playback data loaded: {vod.EpisodeList?.Count ?? 0} episode(s).");
        }
        else
        {
            _txtInfo.AppendText("\r\nCould not load playback data (startPlayVOD).");
        }
    }

    private static void AppendAssetInfo(StringBuilder sb, AssetItem a, bool fromServer)
    {
        sb.AppendLine(a.Name ?? "");
        sb.AppendLine($"contentId: {a.ContentId}   type: {TypeLabel(a)}");
        if (a.Score > 0) sb.Append("score: ").Append(a.Score.ToString("0.#")).Append("   ");
        if (!string.IsNullOrWhiteSpace(a.Duration)) sb.Append("duration: ").Append(a.Duration);
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(a.Director)) sb.AppendLine($"director: {a.Director}");
        if (!string.IsNullOrWhiteSpace(a.ActorDisplay)) sb.AppendLine($"cast: {a.ActorDisplay}");
        if (!string.IsNullOrWhiteSpace(a.Tags)) sb.AppendLine($"tags: {a.Tags}");
        if (a.VolumnCount > 0) sb.AppendLine($"episodes: {a.VolumnCount}   updated: +{a.UpdateCount}");
        if (a.MoreAudio > 0 || a.MoreSubtitle > 0)
            sb.AppendLine($"multi-audio: {(a.MoreAudio > 0 ? "yes" : "no")}   multi-subtitle: {(a.MoreSubtitle > 0 ? "yes" : "no")}");
        if (!string.IsNullOrWhiteSpace(a.ShelveTime)) sb.AppendLine($"released: {a.ShelveTime}");
        if (!string.IsNullOrWhiteSpace(a.Description)) sb.AppendLine($"\r\n{a.Description}");
        if (!string.IsNullOrWhiteSpace(a.Viewpoint)) sb.AppendLine($"\r\n{a.Viewpoint}");
        if (!fromServer) sb.AppendLine("\r\n(loading full details …)");
    }

    private static async Task<T?> SafeCall<T>(Func<Task<T?>> call, CancellationToken ct) where T : class
    {
        try { return await call().ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch { return null; }
    }

    /* ════════════════════════════ combo cascade ════════════════════════════ */

    private void OnEpisodeChanged()
    {
        if (_currentVod?.EpisodeList is not { Count: > 0 }) return;
        if (_cboEpisode.SelectedItem is not ComboItem<VodEpisode> ep) return;

        _cboQuality.Items.Clear();
        _cboSubtitle.Items.Clear();
        _cboAudio.Items.Clear();
        _cboStream.Items.Clear();

        foreach (var g in ep.Value.TotalMovieList ?? new List<QualityGroup>())
            _cboQuality.Items.Add(new ComboItem<QualityGroup>(VodQualityLabel(g), g));
        if (_cboQuality.Items.Count > 0) _cboQuality.SelectedIndex = 0;

        if (ep.Value.SubtitleList is { Count: > 0 })
        {
            _cboSubtitle.Items.Add("Off");
            foreach (var st in ep.Value.SubtitleList)
            {
                var label = FormatSubtitleLabel(st);
                var (flag, flag2) = SubtitleFlags(st);
                _cboSubtitle.Items.Add(new ComboItem<SubtitleTrack>(label, st, flag, flag2));
            }
            _cboSubtitle.SelectedIndex = 0;
        }
    }

    private static string FormatSubtitleLabel(SubtitleTrack st)
    {
        var lang = (st.Language ?? "").Trim();
        var trans = (st.TransLanguage ?? "").Trim();

        var baseText = string.IsNullOrEmpty(lang) ? "track" : FriendlyAudioName(lang);

        if (string.IsNullOrEmpty(trans))
            return baseText;
        return $"{baseText} → {FriendlyAudioName(trans)}";
    }

    /// <summary>Flag codes of a subtitle track's language and translated-to
    /// language, for owner-drawing the item. Null entries draw no image.</summary>
    private static (string? Flag, string? Flag2) SubtitleFlags(SubtitleTrack st)
    {
        return (LanguageFlag.GetFlag(st.Language), LanguageFlag.GetFlag(st.TransLanguage));
    }

    /* ════════════════════ flagged combo owner-draw ════════════════════ */

    /// <summary>Owner-draw for the audio/subtitle combos: paints the embedded
    /// flag bitmap(s) from FlagImage in front of the item text. For subtitle
    /// tracks with a translation ("Spanish (spa) → English (eng)") the second
    /// flag is drawn between the two language names.</summary>
    private void OnDrawFlagComboItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || sender is not ComboBox cbo) return;
        e.DrawBackground();

        var text = cbo.GetItemText(cbo.Items[e.Index]) ?? "";
        var codes = cbo.Items[e.Index] as IFlaggedComboItem;
        var g = e.Graphics;

        var fh = Math.Max(8, Math.Min(e.Bounds.Height, cbo.ItemHeight) - 5);   // flags are 4:3
        var fw = Math.Max(10, (int)Math.Round(fh * 4 / 3.0));
        var flagTop = e.Bounds.Top + (e.Bounds.Height - fh) / 2f;

        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter,
        };
        using var brush = new SolidBrush(e.ForeColor);

        var x = e.Bounds.Left + 2;
        var first = codes?.FlagCode;
        if (first is not null && FlagImage.Get(first, fw, fh) is { } f1)
        {
            g.DrawImage(f1, x, flagTop, fw, fh);
            x += fw + 3;
        }

        var second = codes?.Flag2Code;
        var arrow = text.IndexOf(" → ", StringComparison.Ordinal);
        if (second is null || arrow < 0 || FlagImage.Get(second, fw, fh) is not { } f2)
        {
            g.DrawString(text, cbo.Font, brush,
                new RectangleF(x, e.Bounds.Top, e.Bounds.Right - x, e.Bounds.Height), sf);
        }
        else
        {
            var head = text[..arrow];
            var tail = text[(arrow + 3)..];
            var wHead = (int)g.MeasureString(head, cbo.Font, int.MaxValue, sf).Width;
            g.DrawString(head, cbo.Font, brush,
                new RectangleF(x, e.Bounds.Top, e.Bounds.Right - x, e.Bounds.Height), sf);
            x += wHead;
            var wArrow = (int)g.MeasureString(" → ", cbo.Font, int.MaxValue, sf).Width;
            g.DrawString(" → ", cbo.Font, brush,
                new RectangleF(x, e.Bounds.Top, e.Bounds.Right - x, e.Bounds.Height), sf);
            x += wArrow + 2;
            g.DrawImage(f2, x, flagTop, fw, fh);
            x += fw + 3;
            g.DrawString(tail, cbo.Font, brush,
                new RectangleF(x, e.Bounds.Top, e.Bounds.Right - x, e.Bounds.Height), sf);
        }

        if ((e.State & DrawItemState.Focus) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0)
            e.DrawFocusRectangle();
    }

    private static string VodQualityLabel(QualityGroup g)
    {
        var q = g.Quality is "1" or "2" or "3" or "4" ? $"Q{g.Quality}" : (g.Quality ?? "auto");
        var audioCount = g.MovieList?.Count ?? 0;
        return audioCount > 1 ? $"{q} · {audioCount} audio tracks" : q;
    }

    private static string FriendlyAudioName(string lang)
    {
        var l = lang.Trim().ToLowerInvariant();
        if (l is "spa" or "es" or "esp" or "español" or "spanish") return "Spanish (spa)";
        if (l is "eng" or "en" or "ing" or "inglés" or "ingles" or "english") return "English (eng)";
        if (l is "por" or "pt" or "bra" or "portugués" or "portugues" or "portuguese") return "Portuguese (por)";
        if (l is "lat" or "latino" or "es-lat") return "Spanish Latino (spa)";
        return lang;
    }

    private void OnQualityChanged()
    {
        // ── community channel: the direct URL is the only "stream" ──
        if (_currentChannel is { IsDirect: true } dc)
        {
            _cboStream.Items.Clear();
            var headers = dc.DirectHeaders is { Count: > 0 }
                ? $" (headers: {string.Join(", ", dc.DirectHeaders.Keys)})"
                : "";
            _cboStream.Items.Add(new ComboItem<Candidate>(
                $"community stream · {GuessCommunityLabel(dc)}{headers}",
                new Candidate("community", dc.DirectUrl ?? "", dc.DirectUrl ?? "")));
            if (_cboStream.Items.Count > 0) _cboStream.SelectedIndex = 0;
            return;
        }

        if (_currentChannel is { } ch && _cboQuality.SelectedItem is ComboItem<LiveAddress> la)
        {
            // Portal live: the backend signs the CDN URL at play time — no
            // template, no pre-built candidates.
            _cboStream.Items.Clear();
            _cboStream.Items.Add(new ComboItem<Candidate>(
                "Live stream (resolved on Play)",
                new Candidate("portal-live", "", "")));
            if (_cboStream.Items.Count > 0) _cboStream.SelectedIndex = 0;
            return;
        }

        if (_cboQuality.SelectedItem is ComboItem<QualityGroup> group)
        {
            _cboAudio.Items.Clear();
            _cboStream.Items.Clear();
            foreach (var m in group.Value.MovieList ?? new List<MediaSource>())
            {
                var raw = (m.AudioInfo ?? "").Trim();
                if (string.IsNullOrEmpty(raw) || raw.Equals("unkown", StringComparison.OrdinalIgnoreCase))
                {
                    var opt = new AudioOption(m, 0, "", "default audio");
                    _cboAudio.Items.Add(new ComboItem<AudioOption>("default audio", opt));
                    continue;
                }

                var parts = raw.Split(new[] { ',', '/' }, StringSplitOptions.RemoveEmptyEntries)
                               .Select(p => p.Trim())
                               .Where(p => p.Length > 0)
                               .ToList();
                if (parts.Count == 0)
                {
                    var opt = new AudioOption(m, 0, "", "default audio");
                    _cboAudio.Items.Add(new ComboItem<AudioOption>("default audio", opt));
                }
                else
                {
                    for (var idx = 0; idx < parts.Count; idx++)
                    {
                        var lang = parts[idx];
                        var friendly = FriendlyAudioName(lang);
                        var flag = LanguageFlag.GetFlag(lang);
                        var label = parts.Count > 1 ? $"{friendly} ({idx + 1}/{parts.Count})" : friendly;
                        var opt = new AudioOption(m, idx, lang, label);
                        _cboAudio.Items.Add(new ComboItem<AudioOption>(label, opt, flag));
                    }
                }
            }
            if (_cboAudio.Items.Count > 0) _cboAudio.SelectedIndex = 0;
        }
    }

    private void OnAudioChanged()
    {
        if (_cboAudio.SelectedItem is not ComboItem<AudioOption> opt) return;
        var media = opt.Value.Source;
        var license = media.LicenseList is { Count: > 0 } ? media.LicenseList[0] : null;
        if (license is null)
        {
            _cboStream.Items.Clear();
            _txtInfo.AppendText("\r\n(no license in movieList entry — cannot resolve a stream)");
            return;
        }

        // Portal VOD: same resolve-on-play path as live (any profile).
        _cboStream.Items.Clear();
        _cboStream.Items.Add(new ComboItem<Candidate>(
            $"Track: Q{media.Quality} / {opt.Value.Label} (resolved on Play)",
            new Candidate("portal-vod", "", "")));
        if (_cboStream.Items.Count > 0) _cboStream.SelectedIndex = 0;
    }

    /* ════════════════════════════ columns / search ════════════════════════════ */

    private async Task OnColumnSelectedAsync(TreeNode node)
    {
        // the all-sources node shows the merged suggestion feed instead of a
        // portal column
        if (node.Tag as string == "__SUGGESTED__")
        {
            _vodShowSuggestions = true;
            _currentAssets = new List<AssetItem>();
            ApplyAssetFilter();
            SetStatus($"Suggested — all sources: {_vodSuggestions.Count} provider suggestion(s).");
            return;
        }
        _vodShowSuggestions = false;
        switch (node.Tag)
        {
            case HomeSection section:
            {
                var state = new ColumnState
                {
                    Code = section.Code ?? "",
                    Items = section.AssetList ?? new List<AssetItem>(),
                };
                _columnStates[node] = state;
                _currentAssets = state.Items;
                ApplyAssetFilter();
                SetStatus($"Section: {section.Name} — {state.Items.Count} items.");
                if (state.Items.Count == 0) await LoadColumnPageAsync(node, firstLoad: true);
                break;
            }
            case ChildColumn child:
            {
                if (!_columnStates.TryGetValue(node, out var state))
                {
                    state = new ColumnState { Code = child.Code ?? "" };
                    _columnStates[node] = state;
                }
                _currentAssets = state.Items;
                ApplyAssetFilter();
                await LoadColumnPageAsync(node, firstLoad: state.Items.Count == 0);
                break;
            }
        }
    }

    private async Task LoadColumnPageAsync(TreeNode node, bool firstLoad)
    {
        if (!_columnStates.TryGetValue(node, out var state) || string.IsNullOrWhiteSpace(state.Code))
        {
            SetStatus("This column has no code — cannot page its content.");
            return;
        }
        SetStatus($"Loading column {state.Code} page {state.Page + 1} (getNextColumns) …");
        try
        {
            var data = await _client.GetNextColumnsAsync(state.Code, "", state.Page + 1, 60);
            state.Page++;
            var added = 0;
            foreach (var sec in data?.RecommendList ?? new List<HomeSection>())
                foreach (var item in sec.AssetList ?? new List<AssetItem>())
                { state.Items.Add(item); added++; }
            _currentAssets = state.Items;
            ApplyAssetFilter();
            SetStatus(added > 0 ? $"Column {state.Code}: +{added} items (page {state.Page})." : $"Column {state.Code}: no more items.");
        }
        catch (Exception ex) { SetStatus("Column load failed: " + ex.Message); }
    }

    private async Task LoadMoreAsync()
    {
        if (_treeColumns.SelectedNode is { } node)
            await LoadColumnPageAsync(node, firstLoad: false);
    }

    private async Task RunSearchAsync()
    {
        var q = _txtSearch.Text.Trim();
        if (q.Length == 0) return;
        var where = _cboSearchWhere.SelectedItem?.ToString() ?? "Portal";
        if (where == "Portal")
        {
            await SearchPortalAsync(q);
            return;
        }

        // provider scope(s): "Ambas" = portal + every provider plugin; otherwise
        // just the selected provider. Results land in one unified list.
        var providerIds = where == "Ambas"
            ? _providers.Providers.Select(p => p.Id).ToList()
            : new List<string> { where };
        _lvSearch.BeginUpdate();
        _lvSearch.Items.Clear();
        _lvSearch.EndUpdate();

        if (where == "Ambas")
            SetStatus($"Searching “{q}” in portal and all providers …");
        foreach (var pid in providerIds)
        {
            if (ProviderById(pid) is { } provider)
                _ = RunProviderSearchAsync(provider, q, CancellationToken.None);
        }
        if (where == "Ambas")
            await SearchPortalAsync(q);
    }

    private async Task SearchPortalAsync(string q)
    {
        SetStatus($"Searching “{q}” (v3/searchByName) …");
        try
        {
            var data = await _client.SearchByNameAsync(q, 1, 60);
            _lvSearch.BeginUpdate();
            if (_cboSearchWhere.SelectedItem?.ToString() != "Ambas") _lvSearch.Items.Clear();
            var total = 0;
            foreach (var group in data?.SearchItemList ?? new List<SearchItemGroup>())
                foreach (var item in group.ItemList ?? new List<AssetItem>())
                {
                    var lvi = AssetSearchItemToListItem(item);
                    if (!string.IsNullOrWhiteSpace(group.ProgramType) && TypeLabel(item) != group.ProgramType.ToLowerInvariant())
                        lvi.SubItems[2].Text = group.ProgramType;   // Type column (Src=icon, Title, Type, …)
                    _lvSearch.Items.Add(lvi);
                    total++;
                }
            _lvSearch.EndUpdate();
            SetStatus(total > 0 ? $"{total} portal result(s)." : "No portal results.");
        }
        catch (Exception ex) { SetStatus("Search failed: " + ex.Message); }
    }

    /* ════════════════════════════ playback ════════════════════════════ */

    private Candidate? SelectedCandidate()
    {
        return _cboStream.SelectedItem is ComboItem<Candidate> c && !string.IsNullOrEmpty(c.Value.Url) ? c.Value : null;
    }

    private async Task PlayCurrentAsync()
    {
        // ── provider search result: play the provider-resolved rendition ──
        if (_currentProviderHit is { } ph && _currentProviderDetails is not null)
        {
            await PlayProviderAsync();
            return;
        }

        // ── community channel: direct URL, optionally through the local proxy
        //    so per-entry headers (User-Agent / Referer) are honoured ──
        if (_currentChannel is { IsDirect: true } dc && !string.IsNullOrEmpty(dc.DirectUrl))
        {
            try
            {
                var player = PlayerLauncher.EnsurePlayer(this, _settings);
                if (player is null) return;

                // egress: community channels carry their country in the source
                // ("community:cc") — play through that country's SOCKS5 proxy
                // when the user enabled it (geo-restricted streams); regional
                // provider channels ("plutotv:us") always keep their proxy.
                ProxyConfig? egress = null;
                string? egressCountry = null;
                if (dc.Source is { } egSrc && egSrc.Contains(':'))
                {
                    var isCommunity = egSrc.StartsWith("community:", StringComparison.OrdinalIgnoreCase);
                    if (!isCommunity || _settings.UseProxyForCommunity)
                    {
                        var cc = egSrc[(egSrc.IndexOf(':') + 1)..];
                        egressCountry = cc;
                        egress = _settings.Proxies.FirstOrDefault(p =>
                            string.Equals(p.Country, cc, StringComparison.OrdinalIgnoreCase));
                    }
                }

                // playback-only WireGuard egress: started here, disposed when the
                // player exits. Never handed to provider API calls.
                PlaybackProxySession? wgSession = null;
                try
                {
                    if (egressCountry is not null)
                        wgSession = await PlaybackProxies.TryStartAsync(_settings, egressCountry);
                    var relayEgress = wgSession?.LoopbackConfig ?? egress;

                    string playUrl = dc.DirectUrl!;
                    if (dc.DirectHeaders is { Count: > 0 })
                    {
                        _mediaProxy ??= new MediaProxy();
                        try { _mediaProxy.Start(); } catch { }
                        // the local relay fetches upstream; hand it the egress proxy
                        // so custom headers and the SOCKS5 tunnel work together.
                        var token = _mediaProxy.Add(dc.DirectUrl!, new Dictionary<string, string>(dc.DirectHeaders),
                            0, "", isLive: true, is247: true, proxy: relayEgress);
                        playUrl = $"{_mediaProxy.BaseUrl}/media/{token}/stream.m3u8";
                        SetStatus(egress is null
                            ? "Playing community channel via local proxy (custom headers): " + playUrl
                            : $"Playing community channel via local proxy + SOCKS5 {egress.Country.ToUpperInvariant()} egress: " + playUrl);
                    }
                    else
                    {
                        SetStatus(egress is null
                            ? "Playing community channel: " + playUrl
                            : $"Playing community channel via SOCKS5 {egress.Country.ToUpperInvariant()} egress: " + playUrl);
                    }
                    // when the local relay is used, the relay itself egresses; mpv
                    // must not be pointed at the bridge for its loopback URL.
                    var proc = PlayerLauncher.Play(player, playUrl, DownloadSubtitleIfNeeded(), null, _settings, isLive: true,
                        proxyUrl: dc.DirectHeaders is { Count: > 0 } ? null : (wgSession?.HttpProxyUrl ?? ProxySupport.ProxyUrlFor(egress)));
                    if (wgSession is not null && proc is not null)
                    {
                        var s = wgSession;
                        wgSession = null;
                        _ = Task.Run(async () => { try { await proc.WaitForExitAsync(); } catch { } await s.DisposeAsync(); });
                    }
                }
                finally
                {
                    if (wgSession is not null) await wgSession.DisposeAsync();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not start playback:\n\n" + ex.Message, "Playback",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }

        // ── portal content: resolve the signed stream URL at play time ──
        // (same path for anonymous and account sessions — no URL templates)
        if (_currentChannel is { } ch && !string.IsNullOrEmpty(ch.ChannelCode))
        {
            try
            {
                SetStatus("Resolving live channel …");
                var live = await _client.ResolveLiveAsync(ch.ChannelCode!);
                if (live is not null)
                {
					var player = PlayerLauncher.EnsurePlayer(this, _settings);
					if (player is null) return;
					
                    _mediaProxy ??= new MediaProxy();
                    try { _mediaProxy.Start(); } catch { }

                    var backups = live.BackupUrls
                        .Select(u => (u, (Dictionary<string, string>?)null)).ToList();
                    var token = _mediaProxy.Add(
                        live.Url,
                        new Dictionary<string, string>(live.Headers),
                        0, "",
                        backups,
                        isLive: true,
                        is247: IsLikely24x7(ch));

                    var proxyUrl = $"{_mediaProxy.BaseUrl}/media/{token}/stream.m3u8";
                    var subtitlePath = DownloadSubtitleIfNeeded();
                    PlayerLauncher.Play(player, proxyUrl, subtitlePath, null, _settings, isLive: true);
                    SetStatus("Playing live via DoH proxy: " + proxyUrl);
                    return;
                }
                SetStatus("Live resolve returned no stream.");
            }
            catch (Exception ex) { SetStatus("Live resolve error: " + ex.Message); }
        }

        if (_currentAsset is { } asset && !string.IsNullOrEmpty(asset.ContentId))
        {
            await PlayAnonymousVodAsync(asset);
            return;
        }

        if (SelectedCandidate() is { } candidate)
        {
            await PlayUrlCandidateAsync(candidate);
            return;
        }
        SetStatus("Select a channel, movie or series first.");
    }

    private async Task PlayUrlCandidateAsync(Candidate candidate)
    {
        try
        {
            var player = PlayerLauncher.EnsurePlayer(this, _settings);
            if (player is null) return;

            string? audioLang = null;
            if (_cboAudio.SelectedItem is ComboItem<AudioOption> opt && !string.IsNullOrEmpty(opt.Value.Lang))
                audioLang = opt.Value.Lang;

            _mediaProxy ??= new MediaProxy();
            try { _mediaProxy.Start(); } catch { }
            var token = _mediaProxy.Add(candidate.Url, new Dictionary<string, string>(), 0, candidate.Detail,
                null, isLive: _currentChannel is { } ch && !string.IsNullOrEmpty(ch.ChannelCode), is247: false);

            var proxyUrl = $"{_mediaProxy.BaseUrl}/media/{token}/stream.m3u8";
            var subtitlePath = DownloadSubtitleIfNeeded();
            PlayerLauncher.Play(player, proxyUrl, subtitlePath, audioLang, _settings,
                isLive: _currentChannel is { } ch2 && !string.IsNullOrEmpty(ch2.ChannelCode));
            SetStatus($"Playing {candidate.Name}: {candidate.Url}");
        }
        catch (Exception ex)
        {
            SetStatus("Playback error: " + ex.Message);
        }
    }

    private async Task PlayAnonymousVodAsync(AssetItem asset)
    {
        try
        {
            SetStatus("Resolving VOD (anonymous) …");

            var isSeries = TypeLabel(asset) == "series" || asset.VolumnCount > 1;
            var seriesContentId = isSeries ? asset.ContentId ?? "" : "";
            var contentId = asset.ContentId ?? "";

            if (_cboEpisode.SelectedItem is ComboItem<VodEpisode> ep &&
                !string.IsNullOrEmpty(ep.Value.ProgramContentId))
                contentId = ep.Value.ProgramContentId!;

            MediaSource? preferred = null;
            string? selectedAudioLang = null;
            if (_cboAudio.SelectedItem is ComboItem<AudioOption> opt)
            {
                preferred = opt.Value.Source;
                selectedAudioLang = opt.Value.Lang;
            }

            var result = await _client.ResolveVodAnonymousAsync(contentId, seriesContentId, preferred);

			var player = PlayerLauncher.EnsurePlayer(this, _settings);
			if (player is null) return;
			
            _mediaProxy ??= new MediaProxy();
            try { _mediaProxy.Start(); } catch { }

            var headers = new Dictionary<string, string>(result.Headers);
            var backups = result.BackupUrls.ToList();
            var token = _mediaProxy.Add(result.Url, headers, 0, "", backups, isLive: false, is247: false);

            var ext = result.Mime == "video/mp2t" ? "ts" : "mp4";
            var proxyUrl = $"{_mediaProxy.BaseUrl}/media/{token}/stream.{ext}";

            var subtitlePath = DownloadSubtitleIfNeeded();
			PlayerLauncher.Play(player, proxyUrl, subtitlePath, selectedAudioLang, _settings);
            SetStatus("Playing VOD via DoH proxy: " + proxyUrl);
        }
        catch (Exception ex)
        {
            SetStatus("Anonymous VOD error: " + ex.Message);
            MessageBox.Show(this, "VOD resolve failed:\n\n" + ex.Message,
                "Playback", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private string? DownloadSubtitleIfNeeded()
    {
        try
        {
            if (_cboSubtitle.SelectedItem is not ComboItem<SubtitleTrack> track) return null;
            var file = track.Value.File?.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.Url));
            if (file is null) return null;
    
            SetStatus($"Downloading subtitle [{track.Value.Language}] …");
            var (ok, content, err) = SubtitleHttp.DownloadSubtitleSync(file.Url!, _client.Profile.Anonymous);
            if (!ok)
            {
                SetStatus($"Subtitle download failed ({err}) — playing without subtitles");
                return null;
            }
    
            // Try to unwrap the portal's 3DES-hex wire format
            if (content.Length > 32 && content.Length % 2 == 0 && content.All(Uri.IsHexDigit))
            {
                try
                {
                    var plain = PortalCrypto.Decrypt(content, PortalCrypto.SubtitleKey);
                    if (plain.Length > 0 && plain.Contains("-->")) content = plain;
                }
                catch { }
            }
    
			// in DownloadSubtitleIfNeeded, replace the path selection block with:
			var ext = (file.FileType ?? "").Trim().ToLowerInvariant();
			var safeExt = ext switch
			{
				"vtt" => "vtt",
				"ass" => "ass",
				"ssa" => "ssa",
				_ => "srt",
			};
			var path = Path.Combine(Path.GetTempPath(), $"x1x_sub.{safeExt}");
			try
			{
				File.WriteAllText(path, content, Encoding.UTF8);
			}
			catch (Exception ex)
			{
				SetStatus("Subtitle save failed: " + ex.Message);
				return null;
			}
			SetStatus($"Subtitle saved: {path}");
			return path;        
		}
        catch (Exception ex)
        {
            SetStatus("Subtitle download error: " + ex.Message);
            return null;
        }
    }

    private void ShowPlaybackData()
    {
        var sb = new StringBuilder();
        if (_currentProviderHit is { } ph && _currentProviderDetails is { } pd)
        {
            sb.AppendLine($"{ph.ProviderId.ToUpperInvariant()} PROVIDER CONTENT");
            sb.AppendLine($"title: {pd.Title}");
            sb.AppendLine($"item: {ph.ItemId}");
            if (!string.IsNullOrEmpty(pd.Author)) sb.AppendLine($"channel: {pd.Author}");
            sb.AppendLine($"duration(s): {pd.LengthSeconds}   live: {pd.IsLive}");
            if (!string.IsNullOrEmpty(ph.DurationText)) sb.AppendLine($"duration: {ph.DurationText}");
            if (!string.IsNullOrEmpty(ph.ExtraText)) sb.AppendLine($"{ph.ExtraText}");
            if (pd.Qualities.Count > 0)
            {
                sb.AppendLine($"\r\nqualities ({pd.Qualities.Count}):");
                foreach (var q in pd.Qualities)
                    sb.AppendLine($"  {q.Label}");
            }
            if (pd.Subtitles.Count > 0)
            {
                sb.AppendLine($"\r\nsubtitles ({pd.Subtitles.Count}):");
                foreach (var s in pd.Subtitles)
                    sb.AppendLine($"  {s.Label}");
            }
            if (pd.SkipSegments.Count > 0)
            {
                sb.AppendLine($"\r\nskip segments ({pd.SkipSegments.Count}):");
                foreach (var s in pd.SkipSegments)
                    sb.AppendLine($"  [{s.Category}] {s.Start:0.#}s → {s.End:0.#}s");
            }

            using var dlgYt = new Form
            {
                Text = "Playback data", Font = Font,
                StartPosition = FormStartPosition.CenterParent, Size = new Size(760, 560),
            };
            var txtYt = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Both, BackColor = SystemColors.Window,
                Text = sb.ToString(), WordWrap = false,
            };
            dlgYt.Controls.Add(txtYt);
            dlgYt.ShowDialog(this);
            return;
        }
        if (_currentChannel is { IsDirect: true } dc)
        {
            sb.AppendLine("COMMUNITY CHANNEL (world_ip_tv / iptv-org)");
            sb.AppendLine($"name: {dc.Name}");
            sb.AppendLine($"country/category: {dc.Category}");
            if (!string.IsNullOrEmpty(dc.Quality)) sb.AppendLine($"quality: {dc.Quality}");
            if (!string.IsNullOrEmpty(dc.Tags)) sb.AppendLine($"group: {dc.Tags}");
            sb.AppendLine($"source marker: {dc.Source ?? "(none)"}");
            if (dc.Source is { } egSrc && egSrc.Contains(':'))
            {
                var cc = egSrc[(egSrc.IndexOf(':') + 1)..].ToUpperInvariant();
                var proxy = _settings.Proxies.FirstOrDefault(p =>
                    string.Equals(p.Country, cc, StringComparison.OrdinalIgnoreCase));
                sb.AppendLine(proxy is null
                    ? $"egress proxy: none configured for {cc} (direct)"
                    : $"egress proxy: {proxy.Host}:{proxy.Port} ({cc}) — {(_settings.UseProxyForCommunity ? "enabled" : "disabled in Network settings")}");
            }
            sb.AppendLine($"\r\nurl:\r\n  {dc.DirectUrl}");
            if (dc.DirectHeaders is { Count: > 0 })
            {
                sb.AppendLine("\r\nheaders:");
                foreach (var h in dc.DirectHeaders)
                    sb.AppendLine($"  {h.Key}: {h.Value}");
            }
        }
        else if (_currentChannel is { } ch)
        {
            sb.AppendLine("LIVE CHANNEL");
            sb.AppendLine($"channelCode: {ch.ChannelCode}");
            if (ch.LiveAddressList is { Count: > 0 })
            {
                sb.AppendLine($"\r\nliveAddressList ({ch.LiveAddressList.Count}):");
                foreach (var la in ch.LiveAddressList)
                    sb.AppendLine($"  quality={la.Quality} format={la.AvFormat} tag={la.Tag} cdnType={la.CdnType}\r\n    playCode={la.PlayCode}\r\n    license={la.License}");
            }
        }
        if (_currentVod is { } vod)
        {
            sb.AppendLine("VOD PLAYBACK DATA");
            sb.AppendLine($"name={vod.Name} seriesFlag={vod.SeriesFlag} free={vod.VodFreeFlag}");
            foreach (var ep in vod.EpisodeList ?? new List<VodEpisode>())
            {
                sb.AppendLine($"\r\nEpisode {ep.EpisodeNumber} (programContentId {ep.ProgramContentId}):");
                foreach (var q in ep.TotalMovieList ?? new List<QualityGroup>())
                    foreach (var m in q.MovieList ?? new List<MediaSource>())
                        sb.AppendLine($"  Q{q.Quality} audio={m.AudioInfo} video={m.VideoFormat} contentId={m.ContentId}\r\n    licenseList: {(m.LicenseList is null ? "-" : string.Join(" | ", m.LicenseList.Select(l => $"tag={l.Tag} {l.License}")))}");
                foreach (var st in ep.SubtitleList ?? new List<SubtitleTrack>())
                    foreach (var f in st.File ?? new List<SubtitleFile>())
                        sb.AppendLine($"  subtitle [{st.Language}] {f.FileType} {f.Url}");
            }
        }
        sb.AppendLine("\r\nCDN LIST (v14/getSlbInfo)");
        foreach (var cdn in _slb?.CdnList ?? new List<CdnEntry>())
        {
            sb.AppendLine($"  {cdn.Tag} ({CdnTypeName(cdn.CdnType)}) id={cdn.CdnId} weight={cdn.Weight}");
            sb.AppendLine($"    main={cdn.MainAddr}  spare={cdn.SparedAddr}");
            sb.AppendLine($"    token={cdn.Token}  gslb={cdn.GslbParams}");
            foreach (var u in cdn.UrlList ?? new List<CdnUrl>())
                sb.AppendLine($"    url[{u.Tag}] {u.Url}");
        }

        using var dlg = new Form
        {
            Text = "Playback data", Font = Font,
            StartPosition = FormStartPosition.CenterParent, Size = new Size(760, 560),
        };
        var txt = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Both, BackColor = SystemColors.Window,
            Text = sb.ToString(), WordWrap = false,
        };
        dlg.Controls.Add(txt);
        dlg.ShowDialog(this);
    }

    private static bool IsLikely24x7(Channel? ch)
    {
        if (ch?.Tags is null) return false;
        return ch.Tags.Contains("24/7", StringComparison.OrdinalIgnoreCase)
            || ch.Tags.Contains("24x7", StringComparison.OrdinalIgnoreCase);
    }
}
