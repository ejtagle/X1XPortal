using X1XPortalClient.Abstractions;
using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

public sealed partial class MainForm : Form
{
    private readonly IPortalBackend _client;
    private readonly Session _session;
    private readonly LoginData _login;
    private readonly AppSettings _settings;

    private readonly System.Windows.Forms.Timer _heartbeatTimer = new();

    // ── catalogues ──
    private List<Channel> _channels = new();
    private List<Channel> _portalChannels = new();   // channels from the portal only
    private List<Channel> _communityChannels = new(); // world_ip_tv + iptv-org
    // The currently filtered live-channel rows — the virtual list's data source
    // (rows are realised on demand, never materialised).
    private List<Channel> _liveFiltered = new();
    private bool _loadingCommunity;
    private List<HomeSection> _homeSections = new();
    private SlbInfoData? _slb;
    private string _dataVersion = "";
    private string _expireTimeStr = "";

    // ── live tab ──
    private TextBox _txtLiveFilter = null!;
    private TreeView _tvLiveCategories = null!;
    private ListView _lvChannels = null!;
    private ImageList _liveIcons = null!;
    private ImageList _flagIcons = null!;   // category-tree country flags
    private readonly Dictionary<string, string> _channelIconKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _channelIconPending = new(StringComparer.OrdinalIgnoreCase);
    private string? _liveSelectedCategory;   // null = "All"

    // ── vod tab ──
    private TreeView _treeColumns = null!;
    private Button _btnMore = null!;
    private TextBox _txtVodFilter = null!;
    private ListView _lvAssets = null!;
    private List<AssetItem> _currentAssets = new();
    /// <summary>One renderable row of the Movies &amp; Series list: a portal
    /// asset or a provider suggestion. Built on demand (virtual list).</summary>
    private sealed record VodRow(string IconKey, string Title, string Type, string Score, string Episodes, string Updated, object Tag, string Tooltip);
    private List<VodRow> _vodRows = new();
    private ImageList _vodIcons = null!;
    /// <summary>Provider suggestion feeds (background-fetched, cached, merged
    /// into the "Suggested — all sources" node).</summary>
    private List<ProviderSearchHit> _vodSuggestions = new();
    private bool _vodShowSuggestions;

    // ── search tab ──
    private TextBox _txtSearch = null!;
    private Button _btnSearch = null!;
    private Button _btnProviderLogin = null!;
    private ComboBox _cboSearchWhere = null!;
    private ListView _lvSearch = null!;
    private ImageList _searchIcons = null!;

    // ── guide tab (EPG) ──
    private EpgService _epg = null!;
    private readonly List<Channel> _guideChannels = new();
    private System.Windows.Forms.Timer _epgRefreshTimer = null!;

    // ── content providers (search tab) ──
    private ProviderHost _providers = ProviderHost.Shared;
    private ProviderContentDetails? _currentProviderDetails;
    private ProviderSearchHit? _currentProviderHit;
    private IPlayableContentProvider? _currentProvider;
    private readonly List<ComboItem<ProviderQualityOption>> _providerQualities = new();
    private readonly List<ComboItem<ProviderAudioOption>> _providerAudios = new();
    private readonly List<ComboItem<ProviderSubtitleOption>> _providerSubs = new();

    // ── details panel ──
    private PictureBox _pic = null!;
    private Label _lblTitle = null!;
    private ComboBox _cboEpisode = null!, _cboQuality = null!, _cboAudio = null!, _cboSubtitle = null!, _cboStream = null!;
    private Button _btnPlay = null!, _btnRawData = null!;
    private TextBox _txtInfo = null!;
    private Panel _details = null!;
    private TableLayoutPanel _detailsGrid = null!;

    private ToolStripStatusLabel _lblStatus = null!, _lblHeartbeat = null!, _lblCdm = null!;

    // ── selection state ──
    private CancellationTokenSource? _detailCts;
    private Channel? _currentChannel;
    private AssetItem? _currentAsset;
    private StartPlayVodData? _currentVod;

    /// <summary>One entry of the stream combo. Portal items always carry the
    /// "resolved on Play" placeholder (the backend signs the CDN URL at play
    /// time); community channels carry their direct URL for display.</summary>
    internal sealed record Candidate(string Name, string Url, string Detail)
    {
        public override string ToString() => Name;
    }

    private sealed class ColumnState
    {
        public string Code = "";
        public int Page;
        public List<AssetItem> Items = new();
    }

    public MainForm(IPortalBackend client, Session session, LoginData login, AppSettings settings)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _session = session;
        _login = login;
        _settings = settings;
        InitializeLayout();
        ClearDetails();

        Load += async (_, _) =>
        {
            ApplyStoredProviderCredentials();   // must precede the first search/live loads
            RefreshCdmStatus();                 // probe the Widevine CDM for the status bar
            await LoadAllAsync();
        };
        FormClosed += (_, _) =>
        {
            _detailCts?.Cancel();
            _liveFilterTimer?.Stop();
            _liveFilterTimer?.Dispose();
            _epgRefreshTimer.Stop();
            _epgRefreshTimer.Dispose();
            _heartbeatTimer.Stop();
            _heartbeatTimer.Dispose();
        };
    }

    /* ════════════════════════════ layout ════════════════════════════ */

    private void InitializeLayout()
    {
        Text = $"X1X Portal Client — {_login.UserId} @ {_client.PrimaryServer}";
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(1120, 720);
        MinimumSize = new Size(940, 620);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        // ── menu ──
        var menu = new MenuStrip();
        var mFile = new ToolStripMenuItem("&File");
        var miExit = new ToolStripMenuItem("E&xit", null, (_, _) => Close());
        mFile.DropDownItems.Add(miExit);

        var mData = new ToolStripMenuItem("&Data");
        var miRefresh = new ToolStripMenuItem("&Refresh everything", null, async (_, _) => await LoadAllAsync(force: true)) { ShortcutKeys = Keys.F5 };
        var miCdn = new ToolStripMenuItem("Reload &CDN list", null, async (_, _) => await LoadCdnAsync());
		var miClearCache = new ToolStripMenuItem("&Clear cache", null, (_, _) =>
		{
			AssetCache.Clear();
			SetStatus($"Cache cleared. Size now: {AssetCache.TotalBytes() / 1024.0:N0} KB.");
		});
        mData.DropDownItems.AddRange(new ToolStripItem[] { miRefresh, miCdn, miClearCache });

        var mTools = new ToolStripMenuItem("&Tools");
		var miPlayer = new ToolStripMenuItem("&Player…", null, (_, _) => EditPlayer());
        var miProviders = new ToolStripMenuItem("&Providers / credentials…", null, async (_, _) => await ProviderLoginAsync());
        var miNetwork = new ToolStripMenuItem("&Network / proxies…", null, (_, _) => EditNetwork());
        var miWidevine = new ToolStripMenuItem("&Widevine CDM…", null, (_, _) => ShowWidevineInfo());
        mTools.DropDownItems.AddRange(new ToolStripItem[] { miProviders, miNetwork, new ToolStripSeparator(), miPlayer, miWidevine });

        menu.Items.AddRange(new ToolStripItem[] { mFile, mData, mTools });
        MainMenuStrip = menu;

        // ── account strip ──
        var strip = new ToolStrip();
        var account = new ToolStripLabel(AccountText()) { Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
        strip.Items.Add(account);
        strip.Items.Add(new ToolStripSeparator());
        var netInfo = new ToolStripLabel(
            "The app uses the normal Windows network stack — VPN / system proxy applies automatically.")
        { ForeColor = SystemColors.GrayText };
        strip.Items.Add(netInfo);

        // ── tabs ──
        _tabs = new TabControl { Dock = DockStyle.Fill };
        InitializeGuideTab();

        // Live TV tab — TreeView (left) + ListView (right)
        var livePage = new TabPage("Live TV");
        var liveSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            SplitterDistance = 280,
            FixedPanel = FixedPanel.Panel1,
        };

        _tvLiveCategories = new TreeView { Dock = DockStyle.Fill, HideSelection = false };
        _tvLiveCategories.AfterSelect += (_, e) => OnLiveCategorySelected(e.Node);
        // the flag ImageList is sized and attached lazily — EnsureFlagImageList

        var liveRightPanel = new Panel { Dock = DockStyle.Fill };
        var liveTop = new Panel { Dock = DockStyle.Top, Height = 34 };
        _txtLiveFilter = new TextBox { Location = new Point(60, 5), Width = 320 };
        var lblLiveFilter = new Label { Text = "Filter:", Location = new Point(10, 8), AutoSize = true };
        _lblLiveCount = new Label { Location = new Point(390, 8), AutoSize = true, ForeColor = SystemColors.GrayText };
        liveTop.Controls.AddRange(new Control[] { lblLiveFilter, _txtLiveFilter, _lblLiveCount });

        // 16×16 ImageList — keeps ListView row height unchanged
        _liveIcons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };

        _lvChannels = MakeListView(("No.", 45), ("Channel", 320), ("Quality", 70), ("Format", 70), ("Tags", 180));
        _lvChannels.SmallImageList = _liveIcons;
        _lvChannels.Dock = DockStyle.Fill;
        // Virtual mode: with 20k+ merged community channels the list must not
        // materialise ListViewItem objects — rows are built on demand for the
        // visible window only (see OnRetrieveChannelRow).
        _lvChannels.VirtualMode = true;
        _lvChannels.RetrieveVirtualItem += (_, e) => e.Item = OnRetrieveChannelRow(e.ItemIndex);

        liveRightPanel.Controls.Add(_lvChannels);
        liveRightPanel.Controls.Add(liveTop);
        liveSplit.Panel1.Controls.Add(_tvLiveCategories);
        liveSplit.Panel2.Controls.Add(liveRightPanel);
        livePage.Controls.Add(liveSplit);
        // Debounce the filter: with the community lists merged in, "All" can
        // hold 20k+ rows and rebuilding the ListView per keystroke stutters.
        _liveFilterTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _liveFilterTimer.Tick += (_, _) =>
        {
            _liveFilterTimer.Stop();
            ApplyLiveFilter();
        };
        _txtLiveFilter.TextChanged += (_, _) => { _liveFilterTimer.Stop(); _liveFilterTimer.Start(); };

        // VOD tab
        var vodPage = new TabPage("Movies & Series");
        var vodSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            SplitterDistance = 300,
            FixedPanel = FixedPanel.Panel1,
        };
        var treePanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        treePanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        treePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        _treeColumns = new TreeView { Dock = DockStyle.Fill, HideSelection = false };
        _btnMore = new Button { Dock = DockStyle.Fill, Text = "Load more in this column →" };
        treePanel.Controls.Add(_treeColumns, 0, 0);
        treePanel.Controls.Add(_btnMore, 0, 1);
        var assetsPanel = new Panel { Dock = DockStyle.Fill };
        var vodTop = new Panel { Dock = DockStyle.Top, Height = 34 };
        _txtVodFilter = new TextBox { Location = new Point(60, 5), Width = 320 };
        var lblVodFilter = new Label { Text = "Filter:", Location = new Point(10, 8), AutoSize = true };
        _lblVodCount = new Label { Location = new Point(390, 8), AutoSize = true, ForeColor = SystemColors.GrayText };
        vodTop.Controls.AddRange(new Control[] { lblVodFilter, _txtVodFilter, _lblVodCount });
        _lvAssets = MakeListView(("Title", 320), ("Type", 90), ("Score", 55), ("Episodes", 70), ("Updated", 80));
        _lvAssets.Dock = DockStyle.Fill;
        // source icons on the title cell (film = portal, plugin glyph = provider)
        _vodIcons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
        _vodIcons.Images.Add("film", SourceIcons.FilmIcon);
        _lvAssets.SmallImageList = _vodIcons;
        // virtual mode: the merged portal + provider catalogue can grow large;
        // rows are realised on demand from _vodRows (see OnRetrieveVodRow)
        _lvAssets.VirtualMode = true;
        _lvAssets.RetrieveVirtualItem += (_, e) => e.Item = OnRetrieveVodRow(e.ItemIndex);
        assetsPanel.Controls.Add(_lvAssets);
        assetsPanel.Controls.Add(vodTop);
        vodSplit.Panel1.Controls.Add(treePanel);
        vodSplit.Panel2.Controls.Add(assetsPanel);
        vodPage.Controls.Add(vodSplit);
        _txtVodFilter.TextChanged += (_, _) => ApplyAssetFilter();

        // Search tab
        var searchPage = new TabPage("Search");
        var searchTop = new Panel { Dock = DockStyle.Top, Height = 34 };
        _txtSearch = new TextBox { Location = new Point(10, 5), Width = 340 };
        _btnSearch = new Button { Text = "Search", Location = new Point(356, 4), Width = 80 };
        // where to search: portal catalogue, a content provider plugin, or both
        // (unified result list). The dropdown is built from the discovered plugins.
        _cboSearchWhere = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(444, 4),
            Width = 130,
        };
        RebuildSearchSourceCombo();
        _cboSearchWhere.SelectedIndexChanged += (_, _) =>
        {
            _settings.SearchSource = _cboSearchWhere.SelectedItem?.ToString() ?? "Portal";
            _settings.Save();
        };
        _lblSearchHint = new Label
        {
            Location = new Point(616, 8),
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Text = "providers: plugins\\vod\\",
        };
        // credentials: every IAuthConfigurable component (the portal backend +
        // the provider plugins that accept accounts) shows up in the dialog.
        _btnProviderLogin = new Button { Text = "🔑", Location = new Point(580, 4), Width = 32, Height = 26 };
        _btnProviderLogin.Click += async (_, _) => await ProviderLoginAsync();
        searchTop.Controls.AddRange(new Control[] { _txtSearch, _btnSearch, _cboSearchWhere, _lblSearchHint, _btnProviderLogin });
        _searchIcons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
        _searchIcons.Images.Add("yt", SourceIcons.YoutubeIcon);
        _searchIcons.Images.Add("film", SourceIcons.FilmIcon);
        _lvSearch = MakeListView(("Src", 34), ("Title", 320), ("Type", 90), ("Score", 55), ("Episodes", 70), ("Updated", 80));
        _lvSearch.SmallImageList = _searchIcons;
        _lvSearch.Dock = DockStyle.Fill;
        searchPage.Controls.Add(_lvSearch);
        searchPage.Controls.Add(searchTop);

        _tabs.TabPages.AddRange(new TabPage[] { livePage, vodPage, searchPage });

        // ── details panel ──
        _details = new Panel { Dock = DockStyle.Fill, Height = 252, Padding = new Padding(0) };
        _pic = new PictureBox
        {
            Location = new Point(10, 10),
            Size = new Size(150, 212),
            SizeMode = PictureBoxSizeMode.Zoom,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.ControlLightLight,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left,
        };
        _lblTitle = new Label
        {
            Text = "Nothing selected",
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0),
        };

        var lblEpisode = MakeDetailLabel("Episode:");
        var lblQuality = MakeDetailLabel("Quality:");
        var lblAudio = MakeDetailLabel("Audio:");
        var lblSubtitles = MakeDetailLabel("Subtitles:");
        var lblStream = MakeDetailLabel("Stream:");

        _cboEpisode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 12, 2) };
        _cboQuality = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 12, 2) };
        // owner-drawn so the embedded flag bitmaps sit in front of the text
        _cboAudio = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2), DrawMode = DrawMode.OwnerDrawFixed };
        _cboSubtitle = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 12, 2), DrawMode = DrawMode.OwnerDrawFixed };
        _cboAudio.DrawItem += OnDrawFlagComboItem;
        _cboSubtitle.DrawItem += OnDrawFlagComboItem;
        _cboStream = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };

        _btnPlay = new Button
        {
            Text = "▶  Play in VLC",
            Size = new Size(120, 28),
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Margin = new Padding(0, 4, 8, 4),
        };
        _btnRawData = new Button { Text = "Playback data…", Size = new Size(110, 28), Margin = new Padding(0, 4, 0, 4) };

        _txtInfo = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 6, 0, 0),
        };

        _detailsGrid = new TableLayoutPanel
        {
            Location = new Point(172, 8),
            Size = new Size(Math.Max(300, _details.ClientSize.Width - 182),
                            Math.Max(120, _details.ClientSize.Height - 16)),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            ColumnCount = 6,
            RowCount = 5,
            Padding = new Padding(0),
        };
        _detailsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _detailsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
        _detailsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _detailsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        _detailsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _detailsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));

        _detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
        _detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        _detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        _detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
        _detailsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _detailsGrid.Controls.Add(_lblTitle, 0, 0);
        _detailsGrid.SetColumnSpan(_lblTitle, 6);
        _detailsGrid.Controls.Add(lblEpisode, 0, 1);
        _detailsGrid.Controls.Add(_cboEpisode, 1, 1);
        _detailsGrid.Controls.Add(lblQuality, 2, 1);
        _detailsGrid.Controls.Add(_cboQuality, 3, 1);
        _detailsGrid.Controls.Add(lblAudio, 4, 1);
        _detailsGrid.Controls.Add(_cboAudio, 5, 1);
        _detailsGrid.Controls.Add(lblSubtitles, 0, 2);
        _detailsGrid.Controls.Add(_cboSubtitle, 1, 2);
        _detailsGrid.Controls.Add(lblStream, 2, 2);
        _detailsGrid.Controls.Add(_cboStream, 3, 2);
        _detailsGrid.SetColumnSpan(_cboStream, 3);

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        btnPanel.Controls.Add(_btnPlay);
        btnPanel.Controls.Add(_btnRawData);
        _detailsGrid.Controls.Add(btnPanel, 0, 3);
        _detailsGrid.SetColumnSpan(btnPanel, 6);

        _detailsGrid.Controls.Add(_txtInfo, 0, 4);
        _detailsGrid.SetColumnSpan(_txtInfo, 6);

        _details.Controls.Add(_pic);
        _details.Controls.Add(_detailsGrid);

        // ── status strip ──
        var status = new StatusStrip();
        _lblStatus = new ToolStripStatusLabel("Ready.") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _lblCdm = new ToolStripStatusLabel("Widevine: —") { ForeColor = SystemColors.GrayText };
        _lblHeartbeat = new ToolStripStatusLabel("heartbeat: —");
        status.Items.AddRange(new ToolStripItem[] { _lblStatus, _lblCdm, _lblHeartbeat });

        // ── root ──
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 252));
        root.Controls.Add(_tabs, 0, 0);
        root.Controls.Add(_details, 0, 1);

        Controls.Add(root);
        Controls.Add(status);
        Controls.Add(strip);
        Controls.Add(menu);

        // ── events ──
        // virtual mode: SelectedItems is not accessible — read the selected
        // index from the control (single-selection; -1 when nothing selected)
        _lvChannels.SelectedIndexChanged += (_, _) => OnChannelSelected(_lvChannels.SelectedIndices.Count > 0 ? _lvChannels.SelectedIndices[0] : -1);
        // virtual mode: selection routes through the row index (SelectedItems
        // throws in virtual mode)
        _lvAssets.SelectedIndexChanged += (_, _) => OnAssetSelected(_lvAssets.SelectedIndices.Count > 0 ? _lvAssets.SelectedIndices[0] : -1);
        _lvSearch.SelectedIndexChanged += (_, _) => OnSearchSelected();
        _lvChannels.DoubleClick += (_, _) => _btnPlay.PerformClick();
        _lvAssets.DoubleClick += (_, _) => _btnPlay.PerformClick();
        _lvSearch.DoubleClick += (_, _) => _btnPlay.PerformClick();
        _treeColumns.AfterSelect += async (_, e) => { if (e.Node is { } n) await OnColumnSelectedAsync(n); };
        _treeColumns.BeforeExpand += async (_, e) => { if (e.Node is { } n) await ExpandColumnNodeAsync(n); };
        _btnMore.Click += async (_, _) => await LoadMoreAsync();
        _btnSearch.Click += async (_, _) => await RunSearchAsync();
        _txtSearch.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await RunSearchAsync(); }
        };
        _btnPlay.Click += async (_, _) => await PlayCurrentAsync();
        _btnRawData.Click += (_, _) => ShowPlaybackData();
        _cboEpisode.SelectedIndexChanged += (_, _) => OnEpisodeChanged();
        _cboQuality.SelectedIndexChanged += (_, _) => OnQualityChanged();
        _cboAudio.SelectedIndexChanged += (_, _) => OnAudioChanged();

        _heartbeatTimer.Interval = Math.Max(30, _session.HeartbeatSeconds) * 1000;
        _heartbeatTimer.Tick += async (_, _) => await HeartbeatTickAsync();
        _heartbeatTimer.Start();
        _ = HeartbeatTickAsync();
    }

    private TabControl _tabs = null!;
    private Label _lblLiveCount = null!, _lblVodCount = null!, _lblSearchHint = null!;
    private System.Windows.Forms.Timer _liveFilterTimer = null!;

    private static Label MakeDetailLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(0, 6, 6, 0),
    };

    private static ListView MakeListView(params (string Name, int Width)[] columns)
    {
        var lv = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            ShowItemToolTips = true,
        };
        foreach (var (name, width) in columns) lv.Columns.Add(name, width);
        return lv;
    }

    private string AccountText()
    {
        if (_client.Profile.Anonymous)
            return "anonymous access  ·  portal session";
        var expires = !string.IsNullOrWhiteSpace(_login.RemainingDays) ? $"{_login.RemainingDays} days left" : "expiry n/a";
        var pay = _login.HasPay is "1" ? "paid" : _login.HasPay is "0" ? "free" : "";
        return $"{_login.UserId}  ·  portal {_login.PortalCode}  ·  {expires}{(pay.Length > 0 ? "  ·  " + pay : "")}";
    }

    private void SetStatus(string text) => _lblStatus.Text = text;

    /// <summary>Probes the Widevine CDM and updates the status-bar label. Runs
    /// once at load and from Tools ▸ Widevine CDM….</summary>
    private void RefreshCdmStatus()
    {
        try
        {
            if (!WidevineCdmHost.IsAvailable())
            {
                _lblCdm.Text = "Widevine: no CDM";
                _lblCdm.ForeColor = SystemColors.GrayText;
                return;
                }
            using var cdm = WidevineCdmHost.TryCreate(out var error);
            if (cdm is IWidevineCdmInfo cdmInfo)
            {
                _lblCdm.Text = $"Widevine: {cdmInfo.DisplayName}";
                _lblCdm.ForeColor = SystemColors.HotTrack;
            }
            else if (cdm is not null)
            {
                _lblCdm.Text = "Widevine: CDM plugin";
                _lblCdm.ForeColor = SystemColors.HotTrack;
            }
            else
            {
                _lblCdm.Text = $"Widevine: {(error ?? "unavailable")}";
                _lblCdm.ForeColor = SystemColors.GrayText;
            }
        }
        catch (Exception ex)
        {
            _lblCdm.Text = $"Widevine: {ex.Message}";
            _lblCdm.ForeColor = SystemColors.GrayText;
        }
    }

    /// <summary>Tools ▸ Widevine CDM… — shows which CDM the app will use and
    /// where it was found, so the user can confirm DRM playback is available.</summary>
    private void ShowWidevineInfo()
    {
        var native = WidevineCdmHost.FindChromeCdm();
        var (exe, dll, exeSig, dllSig) = WidevineCdmHost.BrowserHostFiles();
        var cdmPlugins = WidevineCdmHost.CdmPluginPaths();

        var lines = new List<string>
        {
            "Widevine CDM status",
            "",
            "CDM plugins (plugins\\cdm):",
        };
        if (cdmPlugins.Count == 0) lines.Add("  (none)");
        else foreach (var p in cdmPlugins) lines.Add("  " + Path.GetFileName(p));
        lines.AddRange(new[]
        {
            "",
            "Browser native CDM (widevinecdm.dll):",
            $"  path:   {native ?? "not found"}",
            $"  exe:    {exe ?? "—"}",
            $"  exe.sig:{exeSig ?? "—"}",
            $"  dll:    {dll ?? "—"}",
            $"  dll.sig:{dllSig ?? "—"}",
            "",
            WidevineCdmHost.IsAvailable()
                ? "DRM playback is available — DASH streams decrypt through this CDM."
                : "No CDM plugin found. Put a CDM plugin DLL into plugins\\cdm\\.",
        });

        MessageBox.Show(this, string.Join(Environment.NewLine, lines), "Widevine CDM",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        RefreshCdmStatus();
    }

    /* ════════════════════════════ data loading ════════════════════════════ */

    private bool _loading;

    private async Task LoadAllAsync(bool force = false)
    {
        if (_loading) return;
		if (force) AssetCache.Clear();
        _loading = true;
        CancelDetailWork();
        _currentChannel = null;
        _currentAsset = null;
        _currentVod = null;
        try
        {
            SetStatus("Loading channel list (v6/getLiveData) …");
            var live = await _client.GetLiveDataAsync(_dataVersion, _expireTimeStr);
            if (live?.ChannelList is { Count: > 0 } channels)
            {
                _portalChannels = channels;
                _dataVersion = live.DataVersion ?? _dataVersion;
                _expireTimeStr = live.ExpireTimeStr ?? _expireTimeStr;
            }

            SetStatus("Loading home catalogue (getHome) …");
            var home = await _client.GetHomeAsync();
            _homeSections = home?.RecommendList ?? new List<HomeSection>();
            BuildTree();

            // Portal channels show immediately; the community lists load in
            // the background (persisted to the UI disk cache and restored at
            // startup) and refresh the tree when they arrive.
            RestoreCommunityFromCache();
            MergeChannelLists();
            BuildLiveCategoryTree();
            RebuildGuideTree();
            _ = LoadCommunityInBackgroundAsync();
            // provider suggestion feeds: restore the cache first (instant
            // content), then refresh in the background
            RestoreSuggestionsFromCache();
            _ = LoadSuggestionsInBackgroundAsync();
            _ = RefreshGuideAsync(silent: true);
            _epgRefreshTimer.Start();

            await LoadCdnAsync();

            SetStatus($"Ready — {_channels.Count} channels ({_portalChannels.Count} portal + {_communityChannels.Count} community so far), {_homeSections.Count} home sections, {_slb?.CdnList?.Count ?? 0} CDN entries.  Cache: {AssetCache.TotalBytes() / 1024.0:N0} KB");
        }
        catch (Exception ex)
        {
            SetStatus("Loading failed.");
            MessageBox.Show(this, "Could not load the catalogue:\n\n" + ex.Message,
                "Loading error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Fetches the channel catalogues of every live-channel-list
    /// provider plugin (community IPTV lists). All lists are fetched in
    /// parallel, persisted to the UI disk cache (live.{id}.json) and
    /// re-merged into the channel list; the category tree is rebuilt when they
    /// arrive. Never throws — a provider outage just leaves the portal channels
    /// as-is.</summary>
    private async Task LoadCommunityInBackgroundAsync()
    {
        if (_loadingCommunity) return;
        _loadingCommunity = true;
        try
        {
            var liveProviders = _providers.LiveProviders;
            if (liveProviders.Count == 0) return;

            // hand the non-regional list providers their proxy (community lists:
            // the home-country proxy routes playlist downloads through SOCKS5).
            // Regional provider instances already got their own proxy from the
            // host — don't overwrite those.
            var homeProxy = _settings.HomeCountry.Length == 2
                ? _settings.Proxies.FirstOrDefault(x =>
                    string.Equals(x.Country, _settings.HomeCountry, StringComparison.OrdinalIgnoreCase))
                : null;
            // The SOCKS5 list plugin downloads through the home-country proxy
            // when the user configured one (IProxyConfigurableProvider).
            if (_providers.ProxyConfigurable.Count > 0)
                foreach (var p in _providers.ProxyConfigurable)
                    p.SetProxy(homeProxy);
            // SOCKS5 list-provider plugins (plugins\socks5) also accept the home proxy.
            Socks5Host.Shared.SetProxy(homeProxy);
            foreach (var p in liveProviders)
                if (p is IProxyConfigurableProvider pc && p is not IRegionalProvider)
                    pc.SetProxy(homeProxy);

            SetStatus($"Loading community channel lists ({liveProviders.Count} provider(s)) …");
            // fetch every provider's list in parallel — a slow list never delays
            // the others
            var results = await Task.WhenAll(liveProviders.Select(async provider =>
            {
                try
                {
                    var channels = await provider.GetChannelsAsync(CancellationToken.None);
                    return (Provider: provider, Channels: (IReadOnlyList<ProviderLiveChannel>?)channels, Error: (Exception?)null);
                }
                catch (Exception ex)
                {
                    return (Provider: provider, Channels: (IReadOnlyList<ProviderLiveChannel>?)null, Error: ex);
                }
            }));

            if (IsDisposed || Disposing) return;
            var merged = new List<Channel>();
            var notes = new List<string>();
            foreach (var (provider, channels, error) in results)
            {
                if (channels is { Count: > 0 })
                {
                    ListCache.Save("live." + provider.Id, channels);   // UI disk cache
                    merged.AddRange(channels.Select(ToChannel));
                    notes.Add($"{provider.Id}: {channels.Count:N0}");
                }
                else if (error is not null)
                {
                    notes.Add($"{provider.Id}: failed ({error.Message})");
                }
                else
                {
                    notes.Add($"{provider.Id}: empty");
                }
            }

            if (IsDisposed || Disposing) return;
            if (merged.Count > 0)
            {
                _communityChannels = merged;
                MergeChannelLists();
                BuildLiveCategoryTree();
                RebuildGuideTree();
                SetStatus($"Community lists loaded: {string.Join(" · ", notes)} = {merged.Count:N0} channels");
            }
            else
            {
                SetStatus("Community channel lists unavailable — portal channels only.");
            }
        }
        catch (Exception ex)
        {
            SetStatus("Community channel lists failed: " + ex.Message);
        }
        finally
        {
            _loadingCommunity = false;
        }
    }

    /// <summary>Restores the community channel lists persisted by the previous
    /// run (live.{id}.json in the UI cache) so the tree is populated instantly
    /// at startup; the background refresh replaces them when fresh data
    /// arrives. Returns silently when there is no cache.</summary>
    private void RestoreCommunityFromCache()
    {
        var restored = new List<Channel>();
        foreach (var provider in _providers.LiveProviders)
        {
            var cached = ListCache.Load<List<ProviderLiveChannel>>("live." + provider.Id);
            if (cached is { Count: > 0 })
                restored.AddRange(cached.Select(ToChannel));
        }
        if (restored.Count > 0)
            _communityChannels = restored;
    }

    /// <summary>Fetches the default "suggested" feed of every provider that
    /// exposes one (IRecommendedContentProvider) in parallel, persists the
    /// merged feed to the UI disk cache (suggestions.json) and refreshes the
    /// all-sources node when it is selected. Never throws — a provider outage
    /// just leaves the cached/empty feed as-is.</summary>
    private async Task LoadSuggestionsInBackgroundAsync()
    {
        var feedProviders = _providers.Providers.OfType<IRecommendedContentProvider>().ToList();
        if (feedProviders.Count == 0) return;
        try
        {
            var results = await Task.WhenAll(feedProviders.Select(async p =>
            {
                try { return await p.GetRecommendedAsync(CancellationToken.None); }
                catch { return Array.Empty<ProviderSearchHit>(); }
            }));
            if (IsDisposed || Disposing) return;
            // merge + dedupe: same provider+item from several regions keeps the
            // direct instance (id without ":cc"); regional-only items survive
            var seen = new HashSet<(string ProviderId, string ItemId)>();
            var merged = new List<ProviderSearchHit>();
            foreach (var r in results)
                foreach (var h in r)
                    if (seen.Add((h.ProviderId, h.ItemId)))
                        merged.Add(h);
            _vodSuggestions = merged;
            ListCache.Save("suggestions", merged);
            if (_vodShowSuggestions) ApplyAssetFilter();
            SetStatus($"Suggestion feeds loaded: {merged.Count} item(s) from {feedProviders.Count} provider(s).");
        }
        catch (Exception ex)
        {
            SetStatus("Suggestion feeds failed: " + ex.Message);
        }
    }

    /// <summary>Restores the suggestion feed persisted by the previous run so
    /// the all-sources node has content instantly at startup; the background
    /// fetch refreshes it when fresh data arrives.</summary>
    private void RestoreSuggestionsFromCache()
    {
        var cached = ListCache.Load<List<ProviderSearchHit>>("suggestions");
        if (cached is { Count: > 0 }) _vodSuggestions = cached;
    }

    /// <summary>Converts a provider-supplied live channel into the portal's
    /// Channel shape so it browses, filters and plays exactly like a portal
    /// channel (direct-URL path; local proxy when custom headers exist).</summary>
    private static Channel ToChannel(ProviderLiveChannel c) => new()
    {
        ChannelCode = c.ChannelCode,
        Name = c.Name,
        Category = c.Category,
        Quality = c.Quality,
        Tags = c.Tags,
        ShowIconUrl = c.IconUrl,
        DirectUrl = c.DirectUrl,
        DirectHeaders = c.Headers is { Count: > 0 } ? new Dictionary<string, string>(c.Headers) : null,
        Source = c.Source,
        SupportVideoType = c.Format,
    };

    /// <summary>Union of portal + community channels, de-duplicated. Portal
    /// entries win: a station offered by both keeps the portal's playable
    /// variant, and community duplicates (same name + same category) drop.
    /// Regional instances of the same provider are ordered direct-first, so a
    /// channel found both direct and through a proxy keeps the direct entry
    /// (the ":cc"-suffixed source loses the name+category tie).</summary>
    private void MergeChannelLists()
    {
        var merged = new List<Channel>(_portalChannels.Count + _communityChannels.Count);
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in _portalChannels)
        {
            if (string.IsNullOrEmpty(c.ChannelCode)) continue;
            if (!seenUrls.Add(c.ChannelCode + "|" + (c.DirectUrl ?? ""))) continue;
            merged.Add(c);
            if (!string.IsNullOrWhiteSpace(c.Name))
                seenKeys.Add(c.Name.Trim().ToUpperInvariant() + "|" + (c.Category ?? "").Trim().ToUpperInvariant());
        }

        // direct (no-proxy) instances before regional ones: a station offered
        // both ways keeps the direct entry
        var ordered = _communityChannels
            .OrderBy(c => c.Source is { } s && s.Contains(':') ? 1 : 0)
            .ToList();

        foreach (var c in ordered)
        {
            if (string.IsNullOrEmpty(c.ChannelCode)) continue;
            if (!seenUrls.Add(c.ChannelCode + "|" + (c.DirectUrl ?? ""))) continue;
            var key = (c.Name ?? "").Trim().ToUpperInvariant() + "|" + (c.Category ?? "").Trim().ToUpperInvariant();
            if (!seenKeys.Add(key)) continue;   // name+country already present (portal or community)
            merged.Add(c);
        }

        _channels = merged;
    }

    private async Task LoadCdnAsync()
    {
        SetStatus("Loading CDN list (v14/getSlbInfo) …");
        try
        {
            _slb = await _client.GetSlbInfoAsync();
            SetStatus($"CDN list loaded: {_slb?.CdnList?.Count ?? 0} entries.");
        }
        catch (Exception ex)
        {
            SetStatus("CDN list failed: " + ex.Message);
        }
    }

    /* ════════════════════ VOD tree (getHome sections + lazy children) ════════════════════ */

    private void BuildTree()
    {
        _treeColumns.BeginUpdate();
        _treeColumns.Nodes.Clear();
        // all-sources suggestions first: provider feeds merged in the
        // background (cached), portal home sections below as before
        _treeColumns.Nodes.Add(new TreeNode("Suggested — all sources") { Tag = "__SUGGESTED__" });
        foreach (var section in _homeSections)
        {
            var node = new TreeNode(section.Name ?? section.Code ?? "section") { Tag = section };
            node.Nodes.Add(new TreeNode("…"));   // lazy-expansion placeholder
            _treeColumns.Nodes.Add(node);
        }
        _treeColumns.EndUpdate();
        if (_treeColumns.Nodes.Count > 0) _treeColumns.SelectedNode = _treeColumns.Nodes[0];
    }

    private async Task ExpandColumnNodeAsync(TreeNode node)
    {
        // only HomeSection nodes are lazily expandable (children = v3/getColumnContents)
        if (node.Tag is not HomeSection section || node.Nodes.Count != 1 || node.Nodes[0].Text != "…") return;
        try
        {
            var data = section.ColumnId is { } id
                ? await _client.GetColumnContentsAsync(id)
                : null;
            var children = data?.ChildColumnList;
            node.Nodes.Clear();
            if (children is not { Count: > 0 }) return;
            foreach (var child in children)
            {
                var childNode = new TreeNode(child.Name ?? child.Code ?? "column") { Tag = child };
                node.Nodes.Add(childNode);
            }
        }
        catch (Exception ex)
        {
            node.Nodes.Clear();
            SetStatus("Could not expand column: " + ex.Message);
        }
    }

    /* ════════════════════ live category tree ════════════════════ */

    private void BuildLiveCategoryTree()
    {
        _tvLiveCategories.BeginUpdate();
        _tvLiveCategories.Nodes.Clear();

        var byCategory = _channels
            .GroupBy(c => c.Category ?? "(uncategorized)")
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var allNode = new TreeNode($"All ({_channels.Count})") { Tag = "__ALL__" };
        _tvLiveCategories.Nodes.Add(allNode);

        foreach (var grp in byCategory)
        {
            var name = grp.Key;
            var node = new TreeNode($"{name} ({grp.Count()})") { Tag = name };
            var code = CountryFlag.GetFlag(name);
            if (code is not null)
            {
                var key = FlagIconKey(code);
                if (key is not null)
                {
                    node.ImageKey = key;
                    node.SelectedImageKey = key;
                }
            }
            allNode.Nodes.Add(node);
        }

        allNode.Expand();
        _tvLiveCategories.SelectedNode = allNode;
        _tvLiveCategories.EndUpdate();
    }

    private void OnLiveCategorySelected(TreeNode? node)
    {
        if (node?.Tag is not string tag) return;
        _liveSelectedCategory = tag == "__ALL__" ? null : tag;
        ApplyLiveFilter();
    }

    /// <summary>ImageList key of the flag for an ISO country code, adding it
    /// to the category-tree ImageList on first use; null when the code has
    /// no embedded flag (rows then show no icon).</summary>
    private string? FlagIconKey(string code)
    {
        EnsureFlagImageList();
        var key = code.ToUpperInvariant();
        if (_flagIcons.Images.ContainsKey(key)) return key;
        if (FlagImage.Get(key, _flagIcons.ImageSize.Width, _flagIcons.ImageSize.Height) is not { } bmp)
            return null;
        _flagIcons.Images.Add(key, bmp);
        return key;
    }

    /// <summary>Creates the category-tree flag ImageList on first use. A
    /// TreeView may grow its rows to fit the image height, so the image is
    /// capped at the tree's current (text-only) ItemHeight − 3 — rows keep
    /// exactly the height they had before flags, whatever the DPI. Index 0
    /// is a fully transparent bitmap: nodes without a flag (and the native
    /// control's default image index 0) show no icon.</summary>
    private void EnsureFlagImageList()
    {
        if (_flagIcons is not null) return;

        // ItemHeight is text-only while no ImageList is attached (the getter
        // returns FontHeight+3 even before the handle exists)
        var h = Math.Clamp(_tvLiveCategories.ItemHeight - 3, 8, 64);
        var w = Math.Max(h, (int)Math.Round(h * 4 / 3.0));   // flags are wider than tall

        _flagIcons = new ImageList { ImageSize = new Size(w, h), ColorDepth = ColorDepth.Depth32Bit };
        _flagIcons.Images.Add("__blank", new Bitmap(w, h));   // all-zero ARGB → invisible
        _tvLiveCategories.ImageList = _flagIcons;
    }

    /* ════════════════════ channel icons (16×16, row height unchanged) ════════════════════ */

    private string EnsureChannelIcon(string? iconUrl)
    {
        if (string.IsNullOrWhiteSpace(iconUrl)) return "";
        if (_channelIconKeys.TryGetValue(iconUrl, out var key)) return key;

        // Bound in-flight icon downloads. With the community lists merged in,
        // "All" can hold 20k+ rows; fetching every logo would flood the logo
        // hosts. Rows beyond the cap simply show no icon — drilling into a
        // category re-runs the filter and retries their icons.
        if (_channelIconPending.Count >= 400) return "";

        // Reserve a key immediately so the same URL isn't scheduled twice
        key = "i" + _channelIconKeys.Count.ToString();
        _channelIconKeys[iconUrl] = key;

        if (_channelIconPending.Add(iconUrl))
            _ = LoadChannelIconAsync(iconUrl, key);
        return key;
    }

    private async Task LoadChannelIconAsync(string url, string key)
    {
        try
        {
            var bmp = await ImageLoader.LoadAsync(url).ConfigureAwait(false);
            if (bmp is null) { _channelIconPending.Remove(url); return; }
            using var small = new Bitmap(bmp, new Size(16, 16));
            var thumb = new Bitmap(small);   // detach from the original

            if (!IsDisposed)
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    _liveIcons.Images.Add(key, thumb);   // ImageList owns the bitmap now
                    _channelIconPending.Remove(url);
                    if (IsHandleCreated) _lvChannels.Invalidate();
                }));
        }
        catch { _channelIconPending.Remove(url); }
    }

    /* ════════════════════════════ filters ════════════════════════════ */

    private void ApplyLiveFilter()
    {
        var q = _txtLiveFilter.Text.Trim();
        IEnumerable<Channel> src = _channels;

        if (_liveSelectedCategory is { } cat)
            src = src.Where(c => string.Equals(c.Category, cat, StringComparison.OrdinalIgnoreCase));

        if (q.Length > 0)
            src = src.Where(c => Contains(c.Name, q) || Contains(c.Alias, q)
                              || Contains(c.KeyWords, q) || Contains(c.ChannelCode, q));

        var ordered = src
            .OrderBy(c => c.ChannelNumber > 0 ? c.ChannelNumber : int.MaxValue)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Virtual list: only the visible window is ever realised. The filter
        // itself is a lazy re-scan of the in-memory channel list — O(n) over
        // plain records, no control churn.
        _liveFiltered = ordered;
        _lvChannels.VirtualListSize = ordered.Count;
        _lvChannels.Invalidate();
        _lblLiveCount.Text = $"{ordered.Count} / {_channels.Count}";
        PrefetchChannelIcons(ordered);
    }

    /// <summary>Builds one virtual row on demand (visible window only). The
    /// icon download is scheduled here too — on demand, background, cached by
    /// ImageLoader (memory LRU + 30-day disk cache).</summary>
    private ListViewItem OnRetrieveChannelRow(int index)
    {
        var c = _liveFiltered[index];
        var iconUrl = !string.IsNullOrWhiteSpace(c.ShowIconUrl) ? c.ShowIconUrl : c.PosterUrl;
        var iconKey = EnsureChannelIcon(iconUrl);

        var item = new ListViewItem((index + 1).ToString()) { Tag = c };
        if (!string.IsNullOrEmpty(iconKey))
            item.ImageKey = iconKey;
        // regional channels carry a ":cc" source — show them as "PlutoTV US";
        // community entries ("community:cc") show their plain name (the country
        // is already part of the category / details panel).
        var displayName = c.Name ?? "";
        if (c.Source is { } src && src.Contains(':') &&
            !src.StartsWith("community:", StringComparison.OrdinalIgnoreCase))
            displayName += " " + src[(src.IndexOf(':') + 1)..].ToUpperInvariant();
        item.SubItems.Add(displayName);
        item.SubItems.Add(c.Quality ?? "");
        item.SubItems.Add(c.SupportVideoType ?? "");
        item.SubItems.Add(c.Tags ?? "");
        item.ToolTipText = c.ChannelNumber > 0 ? $"#{c.ChannelNumber}  {c.Name}" : c.Name;
        return item;
    }

    /// <summary>Warms the image cache for the first rows of a freshly filtered
    /// list in the background (bounded concurrency), so scrolling down hits the
    /// memory/disk cache instead of the network. Everything outside this warm
    /// window still loads on demand when its row becomes visible.</summary>
    private void PrefetchChannelIcons(List<Channel> ordered)
    {
        var urls = ordered
            .Take(150)
            .Select(c => !string.IsNullOrWhiteSpace(c.ShowIconUrl) ? c.ShowIconUrl : c.PosterUrl)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (urls.Count == 0) return;
        _ = Task.Run(async () =>
        {
            using var gate = new SemaphoreSlim(6);
            await Task.WhenAll(urls.Select(async u =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try { await ImageLoader.LoadAsync(u).ConfigureAwait(false); }
                catch { /* a missing logo never blocks the list */ }
                finally { gate.Release(); }
            })).ConfigureAwait(false);
        });
    }

    private void ApplyAssetFilter()
    {
        var q = _txtVodFilter.Text.Trim();
        var rows = new List<VodRow>();

        // provider suggestions first (when the all-sources node is selected)
        if (_vodShowSuggestions)
            foreach (var hit in _vodSuggestions)
            {
                if (q.Length > 0 && hit.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var iconKey = ProviderIconKey(hit.ProviderId);
                if (!_vodIcons.Images.ContainsKey(iconKey))
                    _vodIcons.Images.Add(iconKey, SourceIcons.ForProvider(BaseProviderId(hit.ProviderId)));
                rows.Add(new VodRow(iconKey, hit.Title, hit.ProviderId, "", "", "", hit,
                    hit.Subtitle is { Length: > 0 } ? $"{hit.Title} — {hit.Subtitle}" : hit.Title));
            }

        IEnumerable<AssetItem> src = _currentAssets;
        if (q.Length > 0) src = src.Where(a => Contains(a.Name, q) || Contains(a.Alias, q) || Contains(a.Tags, q));
        foreach (var a in src)
            rows.Add(new VodRow("film", a.Name ?? "", TypeLabel(a),
                a.Score > 0 ? a.Score.ToString("0.#") : "",
                a.VolumnCount > 0 ? a.VolumnCount.ToString() : "",
                a.UpdateCount > 0 ? "+" + a.UpdateCount : "", a, a.Name ?? ""));

        _vodRows = rows;
        _lvAssets.VirtualListSize = rows.Count;
        _lvAssets.Invalidate();
        _lblVodCount.Text = $"{rows.Count}";
    }

    /// <summary>Realise one virtual row on demand. The icon key is added to
    /// the image list lazily (portal film glyph / provider plugin glyph).</summary>
    private ListViewItem OnRetrieveVodRow(int index)
    {
        var r = _vodRows[index];
        var item = new ListViewItem(r.Title) { Tag = r.Tag, ImageKey = r.IconKey };
        item.SubItems.Add(r.Type);
        item.SubItems.Add(r.Score);
        item.SubItems.Add(r.Episodes);
        item.SubItems.Add(r.Updated);
        item.ToolTipText = r.Tooltip;
        return item;
    }

    /// <summary>Source icon for a search hit — the same glyph shown on the
    /// Movies &amp; Series title cells (film for portal items, per-provider
    /// glyph for plugin items). The icon rides in column 0 (Src); the title is
    /// column 1.</summary>
    private static ListViewItem AssetSearchItemToListItem(AssetItem a)
    {
        var item = new ListViewItem("") { Tag = a, ImageKey = "film" };
        item.SubItems.Add(a.Name ?? "");
        item.SubItems.Add(TypeLabel(a));
        item.SubItems.Add(a.Score > 0 ? a.Score.ToString("0.#") : "");
        item.SubItems.Add(a.VolumnCount > 0 ? a.VolumnCount.ToString() : "");
        item.SubItems.Add(a.UpdateCount > 0 ? "+" + a.UpdateCount : "");
        item.ToolTipText = a.Name;
        return item;
    }

    internal static string TypeLabel(AssetItem a)
    {
        var t = (a.ProgramType ?? a.ContentType ?? "").ToLowerInvariant();
        if (t.Contains("series") || t.Contains("episode") || t.Contains("teleplay")) return "series";
        if (t.Contains("movie") || t.Contains("film")) return "movie";
        return t.Length > 0 ? t : "item";
    }

    private static bool Contains(string? text, string q) =>
        text?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Unified search selection: portal items carry an AssetItem tag,
    /// YouTube items carry a YouTubeSearchResult tag.</summary>
    private void OnSearchSelected()
    {
        if (_lvSearch.SelectedItems.Count == 0) return;
        switch (_lvSearch.SelectedItems[0].Tag)
        {
            case ProviderSearchHit hit:
                _ = SelectProviderAsync(hit);
                break;
            case AssetItem a:
                _ = SelectAssetAsync(a);
                break;
        }
    }

    /* ════════════════════════════ heartbeat ════════════════════════════ */

    private async Task HeartbeatTickAsync()
    {
        if (_client.Profile.Anonymous)
        {
            _lblHeartbeat.Text = "anonymous session";
            return;
        }
        if (!Disposing && !IsDisposed && _session.HasSession)
        {
            var ok = await _client.HeartbeatAsync();
            if (IsDisposed) return;
            _lblHeartbeat.Text = ok
                ? $"token refreshed {DateTime.Now:HH:mm}"
                : "token expired — session may be dropped";
        }
    }

    /* ════════════════════════════ settings dialog ════════════════════════════ */

    /// <summary>Network / proxies dialog: home country + SOCKS5 proxy list.
    /// Saving rebuilds the provider host (regional instances per proxy country)
    /// and refreshes everything that depends on it.</summary>
    private void EditNetwork()
    {
        var socksProviders = Socks5Host.Shared.Providers;
        using var dlg = new ProxySettingsDialog(_settings,
            socksProviders.Count == 0 ? null : new Socks5ListAggregate(socksProviders));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        RebuildProviders();
        _ = LoadCommunityInBackgroundAsync();
        _ = LoadSuggestionsInBackgroundAsync();
        RebuildSearchSourceCombo();
        RebuildGuideTree();
        SetStatus($"Network settings saved ({_settings.Proxies.Count} proxy/proxies, home {_settings.HomeCountry}).");
    }

    /// <summary>Re-discover plugins with the current proxy list (regional
    /// instances carry a ":cc" id suffix) and re-apply stored credentials.</summary>
    private void RebuildProviders()
    {
        _ = ProviderHost.Shared;   // keep the shared host warm for the first load
        _providers = ProviderHost.Discover(PluginPaths.Vod, _settings.Proxies);
        ApplyStoredProviderCredentials();
    }

	private void EditPlayer()
	{
		using var dlg = new Form
		{
			Text = "Player selection",
			Font = Font,
			FormBorderStyle = FormBorderStyle.FixedDialog,
			MaximizeBox = false,
			MinimizeBox = false,
			StartPosition = FormStartPosition.CenterParent,
			ClientSize = new Size(560, 232),
			// Owner = MainForm (not the dialog itself). This is what avoids the Browse deadlock.
		};
	
		var lbl = new Label
		{
			Text = "Choose the media player used for playback:",
			Location = new Point(12, 12),
			AutoSize = true,
		};
	
		var rbMpv = new RadioButton
		{
			Text = "mpv (recommended for TS streams with subtitles)",
			Location = new Point(12, 40),
			AutoSize = true,
			Checked = PlayerLauncher.IsMpv(_settings),
		};
		var rbVlc = new RadioButton
		{
			Text = "VLC (may crash on .ts streams with external subtitles)",
			Location = new Point(12, 66),
			AutoSize = true,
			Checked = !PlayerLauncher.IsMpv(_settings),
		};
	
		var lblMpv = new Label { Text = "mpv path:", Location = new Point(12, 104), AutoSize = true };
		var txtMpv = new TextBox { Location = new Point(12, 124), Width = 440, Text = _settings.MpvPath ?? "" };
		var btnMpv = new Button { Text = "Browse…", Location = new Point(462, 122), Width = 76 };
	
		var lblVlc = new Label { Text = "VLC path:", Location = new Point(12, 154), AutoSize = true };
		var txtVlc = new TextBox { Location = new Point(12, 174), Width = 440, Text = _settings.VlcPath ?? "" };
		var btnVlc = new Button { Text = "Browse…", Location = new Point(462, 172), Width = 76 };
	
		// Owner = this (MainForm) — NOT dlg. Avoids the modal-in-modal deadlock on Windows 10/11.
		btnMpv.Click += (_, _) =>
		{
			using var ofd = new OpenFileDialog
			{
				Filter = "mpv|mpv.exe|All executables|*.exe",
				CheckFileExists = true,
				Title = "Locate mpv.exe",
				InitialDirectory = Path.GetDirectoryName(txtMpv.Text) is { Length: > 0 } d && Directory.Exists(d)
					? d
					: Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
			};
			if (ofd.ShowDialog(this) == DialogResult.OK) txtMpv.Text = ofd.FileName;
		};
		btnVlc.Click += (_, _) =>
		{
			using var ofd = new OpenFileDialog
			{
				Filter = "VLC|vlc.exe|All executables|*.exe",
				CheckFileExists = true,
				Title = "Locate vlc.exe",
				InitialDirectory = Path.GetDirectoryName(txtVlc.Text) is { Length: > 0 } d && Directory.Exists(d)
					? d
					: Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
			};
			if (ofd.ShowDialog(this) == DialogResult.OK) txtVlc.Text = ofd.FileName;
		};
	
		var btnOk = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(360, 194), Width = 90 };
		var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(456, 194), Width = 82 };
	
		dlg.Controls.AddRange(new Control[]
		{
			lbl, rbMpv, rbVlc, lblMpv, txtMpv, btnMpv, lblVlc, txtVlc, btnVlc, btnOk, btnCancel,
		});
		dlg.AcceptButton = btnOk;
		dlg.CancelButton = btnCancel;
	
		if (dlg.ShowDialog(this) == DialogResult.OK)
		{
			_settings.PlayerKind = rbMpv.Checked ? "mpv" : "vlc";
			_settings.MpvPath = string.IsNullOrWhiteSpace(txtMpv.Text) ? null : txtMpv.Text.Trim();
			_settings.VlcPath = string.IsNullOrWhiteSpace(txtVlc.Text) ? null : txtVlc.Text.Trim();
			_settings.Save();
			SetStatus($"Player set to {_settings.PlayerKind}.");
		}
	}
}
