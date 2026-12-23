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
    private readonly TextBox _txtCountry = new() { Location = new Point(120, 28), Width = 90 };
    private readonly Label _lblDetected = new() { Location = new Point(220, 30), AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly ListView _lvProxies = new() { Location = new Point(12, 64), Size = new Size(600, 180) };
    private readonly Button _btnAdd = new() { Text = "Add…", Location = new Point(12, 252), Width = 80 };
    private readonly Button _btnEdit = new() { Text = "Edit…", Location = new Point(98, 252), Width = 80 };
    private readonly Button _btnRemove = new() { Text = "Remove", Location = new Point(184, 252), Width = 80 };
    private readonly Label _lblHint = new()
    {
        Location = new Point(280, 256),
        Size = new Size(330, 40),
        ForeColor = SystemColors.GrayText,
        Text = "Providers support the regions listed below. Each proxy country instantiates that provider again through its SOCKS5 egress (e.g. PlutoTV US).",
    };

    public ProxySettingsDialog(AppSettings settings)
    {
        _settings = settings;
        Text = "Network / proxies";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(624, 300);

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

        var btnOk = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(452, 260), Width = 90 };
        var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(548, 260), Width = 70 };
        _btnAdd.Click += (_, _) => EditEntry(null);
        _btnEdit.Click += (_, _) => EditSelected();
        _btnRemove.Click += (_, _) =>
        {
            if (_lvProxies.SelectedItems.Count == 0) return;
            var cfg = (ProxyConfig)_lvProxies.SelectedItems[0].Tag!;
            _settings.Proxies.Remove(cfg);
            _settings.Save();
            RefreshList();
        };

        Controls.AddRange(new Control[] { lblCountry, _txtCountry, btnDetect, _lblDetected, _lvProxies, _btnAdd, _btnEdit, _btnRemove, _lblHint, btnOk, btnCancel });
        AcceptButton = btnOk;
        CancelButton = btnCancel;
        Shown += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_settings.HomeCountry))
            {
                var cc = await GeoIp.DetectCountryAsync();
                if (cc is not null) { _txtCountry.Text = cc; _lblDetected.Text = $"Detected: {CountryNames.Name(cc)} ({cc})"; }
            }
        };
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
    }

    private void EditSelected()
    {
        if (_lvProxies.SelectedItems.Count == 0) return;
        EditEntry((ProxyConfig)_lvProxies.SelectedItems[0].Tag!);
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
            var cc = _txtCountry.Text.Trim().ToUpperInvariant();
            if (cc.Length == 2 && cc.All(char.IsLetter))
                _settings.HomeCountry = cc;
            _settings.Save();
        }
    }
}