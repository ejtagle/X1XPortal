using X1XPortalClient.Abstractions;
using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

/// <summary>
/// Anonymous-first bootstrap: the app starts straight into anonymous portal
/// access (device activation → shared account → seed pool) with no login
/// screen. If the anonymous route fails, the user can sign in with portal
/// account credentials via the full sign-in form, or exit.
/// </summary>
public sealed class BootstrapForm : Form
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly ProgressBar _progress = new()
    {
        Location = new Point(12, 74),
        Size = new Size(350, 12),
        Style = ProgressBarStyle.Marquee,
        Visible = false,
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
    };
    private readonly Label _lblStatus = new()
    {
        Location = new Point(12, 94),
        Size = new Size(350, 44),
        ForeColor = SystemColors.GrayText,
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
    };
    private readonly Button _btnExit = new()
    {
        Text = "Exit",
        Location = new Point(282, 146),
        Size = new Size(80, 30),
        Anchor = AnchorStyles.Top | AnchorStyles.Right,
    };

    public BootstrapForm()
    {
        Text = "X1X Portal Client";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(374, 190);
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
            Text = "Starting with anonymous access — no account required.",
            Location = new Point(12, 42),
            Size = new Size(350, 24),
            ForeColor = SystemColors.GrayText,
        };
        Controls.AddRange(new Control[] { lblTitle, lblSub, _progress, _lblStatus, _btnExit });

        _btnExit.Click += (_, _) => Close();
        Shown += async (_, _) => await ActivateAsync();
    }

    private async Task ActivateAsync()
    {
        SetBusy(true, "Activating anonymous session…");
        try
        {
            var session = new Session();
            var device = DeviceIdentity.FromSeed(_settings.DeviceSeed);
            _settings.DeviceSeed = device.Seed;
            // Portal backend plugin: factory-activated, proxied through the
            // home-country egress when one is configured.
            var client = PortalHost.Create(_settings.PrimaryServer, _settings.BackupServer, session, device,
                                           _settings.AcceptAllCertificates, PortalProfile.AnonymousProfile,
                                           PortalHost.ProxyForCountry(_settings.Proxies, _settings.HomeCountry));
            client.KinoBearer = _settings.KinoBearer;
            var ok = await client.AnonymousActivateAsync();
            if (!ok)
            {
                client.Dispose();
                SetBusy(false, "Anonymous activation failed. Sign in with an account, or exit.");
                return;
            }
            var login = new LoginData
            {
                UserId = session.UserId,
                UserToken = session.UserToken,
                PortalCode = session.PortalCode,
                HasPay = "0",
                RemainingDays = "",
            };
            _settings.PrimaryServer = client.PrimaryServer;
            _settings.Save();
            var main = new MainForm(client, session, login, _settings);
            Hide();
            main.ShowDialog(this);
            Close();
        }
        catch (Exception ex)
        {
            SetBusy(false, "Could not reach the portal: " + ex.Message);
        }
    }

    private void SetBusy(bool busy, string? status)
    {
        _btnExit.Enabled = !busy;
        _progress.Visible = busy;
        if (status != null) _lblStatus.Text = status;
    }
}
