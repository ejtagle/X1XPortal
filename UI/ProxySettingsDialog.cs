using X1XPortalClient.Abstractions;

namespace X1XPortalClient.UI;

/// <summary>
/// Network settings dialog: the user's home country (direct egress; the app
/// proposes the detected public-IP country) plus the list of SOCKS5 proxies
/// used for regional provider instances (add / edit / remove; each entry has
/// host, port, optional credentials and the country its traffic egresses in).
/// </summary>
public sealed class ProxySettingsDialog : Form
{
    private readonly AppSettings _settings;
    private readonly ISocks5ListProvider? _socks;
    private readonly TextBox _txtCountry = new() { Location = new Point(120, 28), Width = 90 };
    private readonly Label _lblDetected = new() { Location = new Point(220, 30), AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly ListView _lvProxies = new() { Location = new Point(12, 64), Size = new Size(600, 180) };
    private readonly Button _btnAdd = new() { Text = "Add…", Location = new Point(12, 252), Width = 80 };
    private readonly Button _btnEdit = new() { Text = "Edit…", Location = new Point(98, 252), Width = 80 };
    private readonly Button _btnRemove = new() { Text = "Remove", Location = new Point(184, 252), Width = 80 };
    private readonly CheckBox _chkCommunity = new()
    {
        Text = "Play community IPTV streams through their own country's proxy",
        Location = new Point(12, 284),
        AutoSize = true,
    };
    private readonly Label _lblHint = new()
    {
        Location = new Point(12, 310),
        AutoSize = true,
        MaximumSize = new Size(600, 0),
        ForeColor = SystemColors.GrayText,
        Text = "Each proxy country instantiates regional provider instances (e.g. PlutoTV US). Community IPTV plays through the selected country's egress when checked.",
    };
    private readonly CheckBox _chkBridge = new()
    {
        Text = "Always use the HTTP→SOCKS5 bridge for mpv (disable native SOCKS5)",
        Location = new Point(12, 352),
        AutoSize = true,
    };
    private readonly Label _lblMpvProxy = new()
    {
        Location = new Point(12, 378),
        AutoSize = true,
        MaximumSize = new Size(600, 0),
        ForeColor = SystemColors.GrayText,
    };

    public ProxySettingsDialog(AppSettings settings, ISocks5ListProvider? socks = null)
    {
        _settings = settings;
        _socks = socks;
        _chkCommunity.Checked = settings.UseProxyForCommunity;
        _chkBridge.Checked = settings.ForcePlayerProxyBridge;
        Text = "Network / proxies";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(624, 456);

        var lblCountry = new Label { Text = "Home country:", Location = new Point(12, 30), AutoSize = true };
        var btnDetect = new Button { Text = "Detect", Location = new Point(330, 26), Width = 80 };
        btnDetect.Click += async (_, _) =>
        {
            btnDetect.Enabled = false;
            _lblDetected.Text = "Detecting…";
            var cc = await GeoIp.DetectCountryAsync();
            btnDetect.Enabled = true;
            _lblDetected.Text = cc is null ? "Detection failed — enter the code manually." : $"Detected: {CountryNames.Name(cc)} ({cc})";
            if (cc is not null) _txtCountry.Text = cc;
        };

        var colHost = new ColumnHeader { Text = "SOCKS5 host", Width = 180 };
        var colPort = new ColumnHeader { Text = "Port", Width = 70 };
        var colCountry = new ColumnHeader { Text = "Country", Width = 170 };
        var colCreds = new ColumnHeader { Text = "Credentials", Width = 160 };
        _lvProxies.Columns.AddRange(new[] { colHost, colPort, colCountry, colCreds });
        _lvProxies.FullRowSelect = true;
        _lvProxies.HideSelection = false;
        _lvProxies.View = View.Details;
        _lvProxies.DoubleClick += (_, _) => EditSelected();
        RefreshList();

        var btnOk = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(452, 416), Width = 90 };
        var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(548, 416), Width = 70 };

        // plugin fallback: when the user has no proxy for a country, the SOCKS5
        // list provider reports public servers for it — let them be added here.
        var btnFetch = new Button { Text = "Fetch servers…", Location = new Point(270, 252), Width = 110 };
        btnFetch.Click += async (_, _) =>
        {
            var servers = await FetchPluginServersAsync();
            if (servers.Count == 0) return;
            using var picker = new Socks5PickerDialog(servers);
            if (picker.ShowDialog(this) == DialogResult.OK && picker.Selected is { } sel)
            {
                var cc = string.IsNullOrEmpty(sel.Country) ? "US" : sel.Country.ToUpperInvariant();
                if (!string.IsNullOrEmpty(sel.WireGuardConfig))
                {
                    // WireGuard egress: playback-only profile (in-process tunnel),
                    // never a provider-API proxy. One profile per country.
                    _settings.WireGuardProxies.RemoveAll(w => string.Equals(w.Country, cc, StringComparison.OrdinalIgnoreCase));
                    _settings.WireGuardProxies.Add(new WireGuardProxyConfig
                    {
                        Country = cc, Label = sel.Host, ConfigText = sel.WireGuardConfig!, Source = sel.Source,
                    });
                }
                else
                {
                    _settings.Proxies.Add(new ProxyConfig(sel.Host, sel.Port, sel.UserName, sel.Password, cc));
                }
                _settings.Save();
                RefreshList();
            }
        };

        _btnAdd.Click += (_, _) => EditEntry(null);
        _btnEdit.Click += (_, _) => EditSelected();
        _btnRemove.Click += (_, _) =>
        {
            if (_lvProxies.SelectedItems.Count == 0) return;
            if (_lvProxies.SelectedItems[0].Tag is WireGuardProxyConfig wgc)
                _settings.WireGuardProxies.Remove(wgc);
            else if (_lvProxies.SelectedItems[0].Tag is ProxyConfig cfg)
                _settings.Proxies.Remove(cfg);
            _settings.Save();
            RefreshList();
        };

        AcceptButton = btnOk;
        CancelButton = btnCancel;
        Controls.AddRange(new Control[] { lblCountry, _txtCountry, btnDetect, _lblDetected, _lvProxies, _btnAdd, _btnEdit, _btnRemove, btnFetch, _chkCommunity, _lblHint, _chkBridge, _lblMpvProxy, btnOk, btnCancel });
        Shown += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_settings.HomeCountry))
            {
                var cc = await GeoIp.DetectCountryAsync();
                if (cc is not null) { _txtCountry.Text = cc; _lblDetected.Text = $"Detected: {CountryNames.Name(cc)} ({cc})"; }
            }
            UpdateMpvProxyLabel();
        };
    }

    /// <summary>Shows the result of the one-time mpv capability probe (libcurl
    /// network backend → native SOCKS5 possible) and, if necessary, runs it.</summary>
    private void UpdateMpvProxyLabel()
    {
        try
        {
            var mpv = _settings.MpvPath;
            if (string.IsNullOrWhiteSpace(mpv) || !File.Exists(mpv)) mpv = MpvLauncher.FindMpv();
            if (string.IsNullOrWhiteSpace(mpv))
            {
                _lblMpvProxy.Text = "mpv not found — the bridge override applies once mpv is installed/selected.";
                return;
            }
            var native = MpvCapabilities.SupportsNativeSocks5(_settings, mpv);
            _lblMpvProxy.Text = native
                ? "Autodetected: this mpv has the libcurl network backend — SOCKS5 is used directly (no bridge)."
                : "Autodetected: this mpv has no libcurl network backend — the HTTP→SOCKS5 bridge is used for playback.";
        }
        catch (Exception ex)
        {
            _lblMpvProxy.Text = "mpv detection failed: " + ex.Message;
        }
    }

    private void RefreshList()
    {
        _lvProxies.Items.Clear();
        foreach (var p in _settings.Proxies)
        {
            var item = new ListViewItem(p.Host) { Tag = p };
            item.SubItems.Add(p.Port.ToString());
            item.SubItems.Add($"{CountryNames.Name(p.Country)} ({p.Country.ToUpperInvariant()})");
            item.SubItems.Add(string.IsNullOrEmpty(p.UserName) ? "—" : p.UserName);
            _lvProxies.Items.Add(item);
        }
        foreach (var w in _settings.WireGuardProxies)
        {
            var item = new ListViewItem(w.Label) { Tag = w };
            item.SubItems.Add("WireGuard");
            item.SubItems.Add($"{CountryNames.Name(w.Country)} ({w.Country.ToUpperInvariant()})");
            item.SubItems.Add(w.Source);
            _lvProxies.Items.Add(item);
        }
    }

    private void EditSelected()
    {
        if (_lvProxies.SelectedItems.Count == 0) return;
        if (_lvProxies.SelectedItems[0].Tag is WireGuardProxyConfig) return; // fetched profile — remove and re-fetch to change
        EditEntry((ProxyConfig)_lvProxies.SelectedItems[0].Tag!);
    }

    /// <summary>Fetch the plugin-reported servers for the home country (or the
    /// first supported country when none is set). Returns the merged list, or an
    /// empty list when no plugin is loaded. Never throws.</summary>
    private async Task<List<Socks5Server>> FetchPluginServersAsync()
    {
        try
        {
            if (_socks is null)
            {
                MessageBox.Show(this, "No SOCKS5 list provider plugin is loaded. Drop a SOCKS5 provider plugin DLL (e.g. X1XPortal.Socks5Providers.Geonode.dll) into plugins\\socks5 and restart.",
                    "Network / proxies", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return new List<Socks5Server>();
            }
            var cc = _txtCountry.Text.Trim().ToUpperInvariant();
            if (cc.Length != 2 || !cc.All(char.IsLetter))
            {
                var supported = _socks.SupportedCountries;
                cc = supported.Count > 0 ? supported[0] : "us";
            }
            var servers = await _socks.GetServersAsync(cc, CancellationToken.None);
            return servers.ToList();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Fetching servers failed: " + ex.Message,
                "Network / proxies", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return new List<Socks5Server>();
        }
    }

    private void EditEntry(ProxyConfig? existing)
    {
        using var dlg = new Form
        {
            Text = existing is null ? "Add SOCKS5 proxy" : "Edit SOCKS5 proxy",
            Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(360, 240),
        };
        var lblHost = new Label { Text = "Host:", Location = new Point(12, 16), AutoSize = true };
        var txtHost = new TextBox { Location = new Point(90, 13), Width = 250, Text = existing?.Host ?? "" };
        var lblPort = new Label { Text = "Port:", Location = new Point(12, 48), AutoSize = true };
        var txtPort = new TextBox { Location = new Point(90, 45), Width = 80, Text = existing?.Port.ToString() ?? "1080" };
        var lblUser = new Label { Text = "User:", Location = new Point(12, 80), AutoSize = true };
        var txtUser = new TextBox { Location = new Point(90, 77), Width = 250, Text = existing?.UserName ?? "" };
        var lblPass = new Label { Text = "Password:", Location = new Point(12, 112), AutoSize = true };
        var txtPass = new TextBox { Location = new Point(90, 109), Width = 250, Text = existing?.Password ?? "", UseSystemPasswordChar = true };
        var lblCountry = new Label { Text = "Country:", Location = new Point(12, 144), AutoSize = true };
        var txtCountry = new TextBox { Location = new Point(90, 141), Width = 60, Text = existing?.Country.ToUpperInvariant() ?? "" };
        var lblCountryHint = new Label { Location = new Point(160, 143), AutoSize = true, ForeColor = SystemColors.GrayText, Text = "ISO alpha-2, e.g. US / AR / MX" };

        var btnOk = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(190, 196), Width = 80 };
        var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(276, 196), Width = 70 };
        dlg.Controls.AddRange(new Control[] { lblHost, txtHost, lblPort, txtPort, lblUser, txtUser, lblPass, txtPass, lblCountry, txtCountry, lblCountryHint, btnOk, btnCancel });
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnCancel;

        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!int.TryParse(txtPort.Text.Trim(), out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show(this, "Invalid port.", "Network / proxies", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var cc = txtCountry.Text.Trim().ToUpperInvariant();
        if (cc.Length != 2 || !cc.All(char.IsLetter))
        {
            MessageBox.Show(this, "Country must be a 2-letter ISO code (e.g. US).", "Network / proxies", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!string.IsNullOrWhiteSpace(txtHost.Text) && existing is null)
            _settings.Proxies.Add(new ProxyConfig(txtHost.Text.Trim(), port,
                string.IsNullOrWhiteSpace(txtUser.Text) ? null : txtUser.Text.Trim(),
                string.IsNullOrWhiteSpace(txtPass.Text) ? null : txtPass.Text, cc));
        else if (existing is not null)
        {
            existing.Host = txtHost.Text.Trim();
            existing.Port = port;
            existing.UserName = string.IsNullOrWhiteSpace(txtUser.Text) ? null : txtUser.Text.Trim();
            existing.Password = string.IsNullOrWhiteSpace(txtPass.Text) ? null : txtPass.Text;
            existing.Country = cc;
        }
        _settings.Save();
        RefreshList();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (DialogResult == DialogResult.OK)
        {
            _settings.UseProxyForCommunity = _chkCommunity.Checked;
            _settings.ForcePlayerProxyBridge = _chkBridge.Checked;
            var cc = _txtCountry.Text.Trim().ToUpperInvariant();
            if (cc.Length == 2 && cc.All(char.IsLetter))
                _settings.HomeCountry = cc;
            _settings.Save();
        }
    }
}

/// <summary>Picker for plugin-reported SOCKS5 servers: one row per server
/// (host:port, country, source, credentials), double-click or Add to select
/// one. The selected server becomes a <see cref="ProxyConfig"/> the app can
/// add to its proxy list.</summary>
public sealed class Socks5PickerDialog : Form
{
    private readonly List<Socks5Server> _servers;
    private readonly ListView _lv = new() { Location = new Point(12, 42), Size = new Size(600, 260) };

    /// <summary>The server the user picked (null until Add is clicked).</summary>
    public Socks5Server? Selected { get; private set; }

    public Socks5PickerDialog(IReadOnlyList<Socks5Server> servers)
    {
        _servers = servers.ToList();
        Text = "Pick a SOCKS5 server";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(624, 340);

        var colHost = new ColumnHeader { Text = "Host", Width = 200 };
        var colPort = new ColumnHeader { Text = "Port", Width = 70 };
        var colCountry = new ColumnHeader { Text = "Country", Width = 180 };
        var colSource = new ColumnHeader { Text = "Source", Width = 100 };
        var colCreds = new ColumnHeader { Text = "Credentials", Width = 120 };
        _lv.Columns.AddRange(new[] { colHost, colPort, colCountry, colSource, colCreds });
        _lv.FullRowSelect = true;
        _lv.HideSelection = false;
        _lv.View = View.Details;
        _lv.DoubleClick += (_, _) => Pick();
        foreach (var s in _servers)
        {
            var item = new ListViewItem(s.Host) { Tag = s };
            item.SubItems.Add(s.Port.ToString());
            item.SubItems.Add(string.IsNullOrEmpty(s.Country) ? "—" : $"{CountryNames.Name(s.Country)} ({s.Country.ToUpperInvariant()})");
            item.SubItems.Add(s.Source);
            item.SubItems.Add(string.IsNullOrEmpty(s.UserName) ? "—" : s.UserName);
            _lv.Items.Add(item);
        }

        var btnOk = new Button { Text = "Add", DialogResult = DialogResult.OK, Location = new Point(452, 308), Width = 90 };
        var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(548, 308), Width = 70 };
        btnOk.Click += (_, _) => Pick();
        Controls.AddRange(new Control[] { _lv, btnOk, btnCancel });
        AcceptButton = btnOk;
        CancelButton = btnCancel;
    }

    private void Pick()
    {
        if (_lv.SelectedItems.Count == 0) return;
        Selected = (Socks5Server)_lv.SelectedItems[0].Tag!;
    }
}
