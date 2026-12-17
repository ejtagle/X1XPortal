using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

public sealed class LoginForm : Form
{
    private readonly AppSettings _settings = AppSettings.Load();

    private readonly ComboBox _cboServer = new()
    {
        DropDownStyle = ComboBoxStyle.DropDown,
        Location = new Point(12, 84),
        Size = new Size(350, 23),
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
    };
    private readonly TextBox _txtUser = new()
    {
        Location = new Point(12, 132),
        Size = new Size(350, 23),
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
    };
    private readonly TextBox _txtPass = new()
    {
        Location = new Point(12, 178),
        Size = new Size(350, 23),
        UseSystemPasswordChar = true,
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
    };
    private readonly CheckBox _chkRemember = new()
    {
        Text = "Remember username && password on this computer",
        Location = new Point(12, 210),
        AutoSize = true,
    };
    private readonly CheckBox _chkAnonymous = new()
    {
        Text = "Anonymous access (no account required)",
        Location = new Point(12, 232),
        AutoSize = true,
    };
    private readonly Button _btnSignIn = new()
    {
        Text = "Sign in",
        Location = new Point(282, 258),
        Size = new Size(80, 30),
        Anchor = AnchorStyles.Top | AnchorStyles.Right,
    };
    private readonly Button _btnExit = new()
    {
        Text = "Exit",
        Location = new Point(196, 258),
        Size = new Size(80, 30),
        Anchor = AnchorStyles.Top | AnchorStyles.Right,
    };
    private readonly ProgressBar _progress = new()
    {
        Location = new Point(12, 294),
        Size = new Size(350, 12),
        Style = ProgressBarStyle.Marquee,
        Visible = false,
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
    };
    private readonly Label _lblStatus = new()
    {
        Location = new Point(12, 312),
        Size = new Size(350, 30),
        ForeColor = SystemColors.GrayText,
        Text = "Credentials are the same ones the Xuper app uses.",
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
    };

    public LoginForm()
    {
        Text = "X1X Portal Client — Sign in";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(374, 352);
        AutoScaleMode = AutoScaleMode.Dpi;

        var lblTitle = new Label
        {
            Text = "X1X Portal Client",
            Font = new Font("Segoe UI", 14f, FontStyle.Bold),
            Location = new Point(12, 12),
            AutoSize = true,
        };
        var lblSub = new Label
        {
            Text = "Windows client for the Xuper (X1X) IPTV portal — catalogue, EPG and VLC playback.",
            Location = new Point(12, 42),
            Size = new Size(350, 30),
            ForeColor = SystemColors.GrayText,
        };
        var lblServer = new Label { Text = "Server (portal host)", Location = new Point(12, 66), AutoSize = true };
        var lblUser = new Label { Text = "Username", Location = new Point(12, 114), AutoSize = true };
        var lblPass = new Label { Text = "Password", Location = new Point(12, 160), AutoSize = true };

        Controls.AddRange(new Control[]
        {
            lblTitle, lblSub, lblServer, _cboServer, lblUser, _txtUser, lblPass, _txtPass,
            _chkRemember, _chkAnonymous, _btnSignIn, _btnExit, _progress, _lblStatus,
        });
        AcceptButton = _btnSignIn;

        _cboServer.Items.AddRange(PortalClient.DefaultServers);
        _cboServer.SelectedIndex = 0;
        if (_settings.Remember)
        {
            _cboServer.Text = _settings.PrimaryServer;
            _txtUser.Text = _settings.UserName;
            _txtPass.Text = _settings.Password;
            _chkRemember.Checked = true;
        }
        _chkAnonymous.Checked = _settings.AnonymousMode;
        ApplyAnonymousState();

        _chkAnonymous.CheckedChanged += (_, _) => ApplyAnonymousState();
        _btnSignIn.Click += async (_, _) => await SignInAsync();
        _btnExit.Click += (_, _) => Close();
        FormClosed += (_, _) => _settings.Save();
    }

    private void ApplyAnonymousState()
    {
        var anon = _chkAnonymous.Checked;
        _txtUser.Enabled = !anon;
        _txtPass.Enabled = !anon;
        _chkRemember.Enabled = !anon;
        if (anon)
        {
            _lblStatus.ForeColor = SystemColors.GrayText;
            _lblStatus.Text = "Anonymous mode — no account needed. Falls back to a shared pool if device activation fails.";
        }
        else
        {
            _lblStatus.ForeColor = SystemColors.GrayText;
            _lblStatus.Text = "Credentials are the same ones the Xuper app uses.";
        }
    }

    private async Task SignInAsync()
    {
        var server = _cboServer.Text.Trim().TrimEnd('/');
        if (server.Contains("://", StringComparison.Ordinal))
            server = server[(server.IndexOf("://", StringComparison.Ordinal) + 3)..];
        if (server.Length == 0 || server.Contains('/'))
        {
            Error("Enter the portal host, e.g. fuxok.nguvmqhpk.com");
            return;
        }
        var backup = PortalClient.DefaultServers.FirstOrDefault(s => s != server) ?? "";
        var isAnonymous = _chkAnonymous.Checked;

        if (!isAnonymous &&
            (_txtUser.Text.Trim().Length == 0 || _txtPass.Text.Length == 0))
        {
            Error("Enter your username and password.");
            return;
        }

        var profile = isAnonymous ? PortalProfile.AnonymousProfile : PortalProfile.Authenticated;
        var session = new Session();
        var device = DeviceIdentity.FromSeed(_settings.DeviceSeed);
        _settings.DeviceSeed = device.Seed;
        using var client = new PortalClient(server, backup, session, device,
                                            _settings.AcceptAllCertificates, profile);

        SetBusy(true, isAnonymous ? "Activating anonymous session…" : $"Signing in to {server} …");
        try
        {
            LoginData login;

            if (isAnonymous)
            {
                client.KinoBearer = _settings.KinoBearer;   // ← SeedPool is auto-created by PortalClient
                var ok = await client.AnonymousActivateAsync().ConfigureAwait(false);
                if (!ok)
                {
                    SetBusy(false, "");
                    MessageBox.Show(this,
                        "Anonymous activation failed.\n\nAll fallbacks were exhausted:\n" +
                        "  1. Device activation (v3/snToken + v8/active)\n" +
                        "  2. Shared account login\n" +
                        "  3. Seed pool rescue\n\n" +
                        "This usually means the portal is reachable but rejects the region (portal100024). " +
                        "Try again later, or sign in with your own credentials.",
                        "Anonymous sign-in failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                login = new LoginData
                {
                    UserId        = session.UserId,
                    UserToken     = session.UserToken,
                    PortalCode    = session.PortalCode,
                    HasPay        = "0",
                    RemainingDays = "",
                };
            }
            else
            {
                var result = await client.LoginAsync(_txtUser.Text.Trim(), _txtPass.Text).ConfigureAwait(false);
                if (result.ReturnCode != "0" || result.Data is not { } ld || string.IsNullOrEmpty(ld.UserId))
                {
                    SetBusy(false, "");
                    var why = DescribeCode(result.ReturnCode, result.ErrorMessage);
                    MessageBox.Show(this, why, "Sign-in failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                login = ld;
            }

            _settings.PrimaryServer = server;
            _settings.BackupServer = backup;
            _settings.AnonymousMode = isAnonymous;
            _settings.Remember = _chkRemember.Checked;
            if (_chkRemember.Checked && !isAnonymous)
            {
                _settings.UserName = _txtUser.Text.Trim();
                _settings.Password = _txtPass.Text;
            }
            else if (!isAnonymous)
            {
                _settings.UserName = "";
                _settings.Password = "";
            }
            _settings.Save();

            Hide();
            using var main = new MainForm(client, session, login, _settings);
            var dr = main.ShowDialog(this);
            if (dr != DialogResult.Retry) Close();
            else
            {
                session.Reset();
                Show();
                _txtPass.SelectAll();
                SetBusy(false, "Signed out.");
            }
        }
        catch (HttpRequestException ex)
        {
            SetBusy(false, "");
            MessageBox.Show(this,
                "Could not reach the portal server.\n\n" + ex.Message +
                "\n\nThe app uses DoH (multi-provider) for DNS resolution. If the region is blocked " +
                "you may need a VPN or to try anonymous mode.",
                "Connection error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException)
        {
            SetBusy(false, "");
            MessageBox.Show(this, "The portal server did not respond in time.", "Timeout",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            SetBusy(false, "");
            MessageBox.Show(this, ex.Message, "Sign-in failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string DescribeCode(string code, string? message)
    {
        var text = string.IsNullOrWhiteSpace(message) ? "" : message.Trim();
        return code switch
        {
            "" or "500" => text.Length > 0 ? text : "Sign-in failed — check host, username and password.",
            "aaa100094" => "The account is mid token-exchange (QR login) — sign in with username and password instead.",
            "portal400002" or "ed2" => text.Length > 0 ? text : "The session was kicked or has expired — sign in again.",
            _ => $"[{code}] {text}".Trim(),
        };
    }

    private void SetBusy(bool busy, string? status)
    {
        _btnSignIn.Enabled = !busy;
        _btnExit.Enabled = !busy;
        _cboServer.Enabled = !busy;
        _txtUser.Enabled = !busy && !_chkAnonymous.Checked;
        _txtPass.Enabled = !busy && !_chkAnonymous.Checked;
        _chkRemember.Enabled = !busy && !_chkAnonymous.Checked;
        _chkAnonymous.Enabled = !busy;
        _progress.Visible = busy;
        if (status != null) _lblStatus.Text = status;
    }

    private void Error(string message)
    {
        _lblStatus.ForeColor = Color.Firebrick;
        _lblStatus.Text = message;
        System.Media.SystemSounds.Exclamation.Play();
    }
}