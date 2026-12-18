using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

public sealed partial class MainForm : Form
{
    private readonly PortalClient _client;
    private readonly Session _session;
    private readonly LoginData _login;
    private readonly AppSettings _settings;

    private readonly System.Windows.Forms.Timer _heartbeatTimer = new();

    // ── catalogues ──
    private List<Channel> _channels = new();
    private List<Channel> _portalChannels = new();   // channels from the portal only
    private List<Channel> _communityChannels = new(); // world_ip_tv + iptv-org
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

    // ── search tab ──
    private TextBox _txtSearch = null!;
    private Button _btnSearch = null!;
    private ListView _lvSearch = null!;

    // ── details panel ──
    private PictureBox _pic = null!;
    private Label _lblTitle = null!;
    private ComboBox _cboEpisode = null!, _cboQuality = null!, _cboAudio = null!, _cboSubtitle = null!, _cboStream = null!;
    private Button _btnPlay = null!, _btnRawData = null!;
    private TextBox _txtInfo = null!;
    private Panel _details = null!;
    private TableLayoutPanel _detailsGrid = null!;

    private ToolStripStatusLabel _lblStatus = null!, _lblHeartbeat = null!;

    // ── selection state ──
    private CancellationTokenSource? _detailCts;
    private Channel? _currentChannel;
    private AssetItem? _currentAsset;
    private StartPlayVodData? _currentVod;
    private List<Candidate> _currentCandidates = new();

    private sealed class ColumnState
    {
        public string Code = "";
        public int Page;
        public List<AssetItem> Items = new();
    }

    public MainForm(PortalClient client, Session session, LoginData login, AppSettings settings)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _session = session;
        _login = login;
        _settings = settings;
        InitializeLayout();
        ClearDetails();

        Load += async (_, _) => await LoadAllAsync();
        FormClosed += (_, _) =>
        {
            _detailCts?.Cancel();
            _liveFilterTimer?.Stop();
            _liveFilterTimer?.Dispose();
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
        var miSignOut = new ToolStripMenuItem("Sign &out", null, (_, _) => { DialogResult = DialogResult.Retry; Close(); });
        var miExit = new ToolStripMenuItem("E&xit", null, (_, _) => Close());
        mFile.DropDownItems.AddRange(new ToolStripItem[] { miSignOut, new ToolStripSeparator(), miExit });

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
        var miTemplates = new ToolStripMenuItem("Stream URL &templates…", null, (_, _) => EditTemplates());
		var miPlayer = new ToolStripMenuItem("&Player…", null, (_, _) => EditPlayer());
        mTools.DropDownItems.Add(miTemplates);
		mTools.DropDownItems.Add(miPlayer);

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
        _lblSearchHint = new Label
        {
            Location = new Point(450, 8),
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Text = "Searches the VOD catalogue (v3/searchByName).",
        };
        searchTop.Controls.AddRange(new Control[] { _txtSearch, _btnSearch, _lblSearchHint });
        _lvSearch = MakeListView(("Title", 320), ("Type", 90), ("Score", 55), ("Episodes", 70), ("Updated", 80));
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
        _lblHeartbeat = new ToolStripStatusLabel("heartbeat: —");
        status.Items.AddRange(new ToolStripItem[] { _lblStatus, _lblHeartbeat });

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
        _lvChannels.SelectedIndexChanged += (_, _) => OnChannelSelected();
        _lvAssets.SelectedIndexChanged += (_, _) => OnAssetSelected(_currentAssets);
        _lvSearch.SelectedIndexChanged += (_, _) => OnAssetSelected(SearchResultsOf());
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
        var expires = !string.IsNullOrWhiteSpace(_login.RemainingDays) ? $"{_login.RemainingDays} days left" : "expiry n/a";
        var pay = _login.HasPay is "1" ? "paid" : _login.HasPay is "0" ? "free" : "";
        return $"{_login.UserId}  ·  portal {_login.PortalCode}  ·  {expires}{(pay.Length > 0 ? "  ·  " + pay : "")}";
    }

    private void SetStatus(string text) => _lblStatus.Text = text;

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
        _currentCandidates.Clear();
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
            // the background (cached after the first run) and refresh the
            // tree when they arrive.
            MergeChannelLists();
            BuildLiveCategoryTree();
            _ = LoadCommunityInBackgroundAsync();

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

    /// <summary>Fetches (or reuses the cached) community channel catalogue,
    /// then re-merges the channel list and rebuilds the category tree.
    /// Never throws — a GitHub outage just leaves the portal channels as-is.</summary>
    private async Task LoadCommunityInBackgroundAsync()
    {
        if (_loadingCommunity) return;
        _loadingCommunity = true;
        try
        {
            SetStatus("Loading community IPTV lists (world_ip_tv + iptv-org) …");
            var info = await CommunityIptv.LoadAsync();
            if (IsDisposed || Disposing) return;
            if (info.Channels is { Count: > 0 })
            {
                _communityChannels = info.Channels;
                var cacheNote = "";
                if (info.Errors is { Count: > 0 })
                    cacheNote = $"  ({info.Errors.Count} source warning(s))";
                MergeChannelLists();
                BuildLiveCategoryTree();
                SetStatus($"Community lists loaded: {info.FromWorldIpTv:N0} from world_ip_tv + {info.FromIptvOrg:N0} from iptv-org = {info.Channels.Count:N0} channels{cacheNote}");
            }
            else
            {
                SetStatus("Community IPTV lists unavailable (offline and no cache) — portal channels only.");
            }
        }
        catch (Exception ex)
        {
            SetStatus("Community IPTV lists failed: " + ex.Message);
        }
        finally
        {
            _loadingCommunity = false;
        }
    }

    /// <summary>Union of portal + community channels, de-duplicated. Portal
    /// entries win: a station offered by both keeps the portal's playable
    /// variant, and community duplicates (same name + same category) drop.</summary>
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

        foreach (var c in _communityChannels)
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

        _lvChannels.BeginUpdate();
        _lvChannels.Items.Clear();
        var row = 1;
        foreach (var c in ordered)
        {
            var iconUrl = !string.IsNullOrWhiteSpace(c.ShowIconUrl) ? c.ShowIconUrl : c.PosterUrl;
            var iconKey = EnsureChannelIcon(iconUrl);

            var item = new ListViewItem(row.ToString()) { Tag = c };
            if (!string.IsNullOrEmpty(iconKey))
                item.ImageKey = iconKey;
            item.SubItems.Add(c.Name ?? "");
            item.SubItems.Add(c.Quality ?? "");
            item.SubItems.Add(c.SupportVideoType ?? "");
            item.SubItems.Add(c.Tags ?? "");
            item.ToolTipText = c.ChannelNumber > 0 ? $"#{c.ChannelNumber}  {c.Name}" : c.Name;
            _lvChannels.Items.Add(item);
            row++;
        }
        _lvChannels.EndUpdate();
        _lblLiveCount.Text = $"{ordered.Count} / {_channels.Count}";
    }

    private void ApplyAssetFilter()
    {
        var q = _txtVodFilter.Text.Trim();
        IEnumerable<AssetItem> src = _currentAssets;
        if (q.Length > 0) src = src.Where(a => Contains(a.Name, q) || Contains(a.Alias, q) || Contains(a.Tags, q));
        var list = src.ToList();
        _lvAssets.BeginUpdate();
        _lvAssets.Items.Clear();
        foreach (var a in list) _lvAssets.Items.Add(AssetItemToListItem(a));
        _lvAssets.EndUpdate();
        _lblVodCount.Text = $"{list.Count} / {_currentAssets.Count}";
    }

    private static ListViewItem AssetItemToListItem(AssetItem a)
    {
        var item = new ListViewItem(a.Name ?? "") { Tag = a };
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

    private List<AssetItem> SearchResultsOf()
    {
        var list = new List<AssetItem>();
        foreach (ListViewItem item in _lvSearch.Items)
            if (item.Tag is AssetItem a) list.Add(a);
        return list;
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

    private void EditTemplates()
    {
        using var dlg = new Form
        {
            Text = "Stream URL templates",
            Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(620, 260),
        };
        var lblHelp = new Label
        {
            Text = "Placeholders: {main_addr} {spared_addr} {playCode} {license} {token} {gslb_params} {cdn_id} {tag} {ext}",
            Location = new Point(12, 12),
            AutoSize = true,
        };
        var lblLive = new Label { Text = "Live channels:", Location = new Point(12, 40), AutoSize = true };
        var txtLive = new TextBox { Location = new Point(12, 60), Width = 590, Text = _settings.LiveUrlTemplate };
        var lblVod = new Label { Text = "Movies / series:", Location = new Point(12, 92), AutoSize = true };
        var txtVod = new TextBox { Location = new Point(12, 112), Width = 590, Text = _settings.VodUrlTemplate };
        var lblNote = new Label
        {
            Text = "The original app assembles the final URL inside its native P2P-CDN SDK; these templates define how this client builds candidate URLs for VLC. Tune them once against your provider (see README / API reference).",
            Location = new Point(12, 144),
            Size = new Size(590, 44),
            ForeColor = SystemColors.GrayText,
        };
        var btnOk = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(430, 200), Width = 90 };
        var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(526, 200), Width = 76 };
        dlg.Controls.AddRange(new Control[] { lblHelp, lblLive, txtLive, lblVod, txtVod, lblNote, btnOk, btnCancel });
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnCancel;

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _settings.LiveUrlTemplate = txtLive.Text.Trim();
            _settings.VodUrlTemplate = txtVod.Text.Trim();
            _settings.Save();
            SetStatus("URL templates saved.");
        }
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