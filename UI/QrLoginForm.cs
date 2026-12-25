using QRCoder;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.UI;

/// <summary>
/// Shows the QR code (and optional short code) of an <see cref="IQrLoginProvider"/>
/// session and polls the provider until the user approves the sign-in on their
/// phone.  On success <see cref="Credentials"/> carries the credentials the
/// caller persists and applies through the normal ConfigureAsync path.
/// </summary>
public sealed class QrLoginForm : Form
{
    private readonly IQrLoginProvider _provider;
    private readonly PictureBox _qr = new()
    {
        Location = new Point(80, 12),
        Size = new Size(260, 260),
        SizeMode = PictureBoxSizeMode.Zoom,
        BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly Label _lblInstructions = new()
    {
        Location = new Point(12, 280),
        AutoSize = true,
        MaximumSize = new Size(396, 0),
        ForeColor = SystemColors.GrayText,
    };
    private readonly Label _lblCode = new()
    {
        Location = new Point(12, 322),
        AutoSize = true,
        Font = new Font("Consolas", 20f, FontStyle.Bold),
        Visible = false,
    };
    private readonly Label _lblStatus = new()
    {
        Location = new Point(12, 360),
        AutoSize = true,
        MaximumSize = new Size(396, 0),
    };
    private readonly Button _btnNew = new() { Text = "New code", Location = new Point(12, 394), Width = 100 };
    private readonly Button _btnClose = new() { Text = "Close", Location = new Point(328, 394), Width = 80 };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private string _loginId = "";
    private DateTimeOffset _expiresAt;
    private bool _polling;

    /// <summary>The credentials to persist once the phone approved the login.</summary>
    public ProviderCredentials? Credentials { get; private set; }

    public QrLoginForm(IQrLoginProvider provider, string displayName)
    {
        _provider = provider;
        Text = "Sign in with QR code — " + displayName;
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 432);
        Controls.AddRange(new Control[] { _qr, _lblInstructions, _lblCode, _lblStatus, _btnNew, _btnClose });
        CancelButton = _btnClose;
        _btnNew.Click += async (_, _) => await StartAsync();
        _btnClose.Click += (_, _) => Close();
        _timer.Tick += async (_, _) => await PollAsync();
        FormClosing += (_, _) => _timer.Stop();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await StartAsync();
    }

    private async Task StartAsync()
    {
        _timer.Stop();
        _qr.Image = null;
        _lblCode.Text = "";
        _lblCode.Visible = false;
        _lblStatus.Text = "Requesting a login code…";
        _btnNew.Enabled = false;
        var start = await _provider.StartQrLoginAsync(CancellationToken.None);
        if (IsDisposed) return;
        if (start is null)
        {
            _lblStatus.Text = "Could not start the QR login. Try again.";
            _btnNew.Enabled = true;
            return;
        }
        _loginId = start.LoginId;
        _expiresAt = start.ExpiresAt;
        try { _qr.Image = MakeQrBitmap(start.Payload); }
        catch { _lblStatus.Text = "Could not render the QR code."; }
        _lblInstructions.Text = start.Instructions ?? "Scan this QR code with the provider's mobile app.";
        _lblCode.Text = string.IsNullOrEmpty(start.DisplayCode) ? "" : start.DisplayCode;
        _lblCode.Visible = !string.IsNullOrEmpty(start.DisplayCode);
        _lblStatus.Text = "Waiting for the phone…";
        _btnNew.Enabled = true;
        _timer.Start();
    }

    private static Bitmap MakeQrBitmap(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
        using var ms = new MemoryStream(png);
        return new Bitmap(ms);
    }

    private async Task PollAsync()
    {
        if (_polling || IsDisposed) return;
        if (DateTimeOffset.UtcNow > _expiresAt)
        {
            _timer.Stop();
            _lblStatus.Text = "The code expired — request a new one.";
            return;
        }
        _polling = true;
        try
        {
            var r = await _provider.PollQrLoginAsync(_loginId, CancellationToken.None);
            if (IsDisposed) return;
            switch (r.State)
            {
                case QrLoginState.Confirmed when r.Credentials is not null:
                    _timer.Stop();
                    Credentials = r.Credentials;
                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                case QrLoginState.Expired:
                    _timer.Stop();
                    _lblStatus.Text = "The code expired — request a new one.";
                    return;
                case QrLoginState.Failed:
                    _timer.Stop();
                    _lblStatus.Text = "Login failed: " + (r.Message ?? "unknown error");
                    return;
                default:
                    _lblStatus.Text = "Waiting for the phone…" + (string.IsNullOrEmpty(r.Message) ? "" : "  (" + r.Message + ")");
                    break;
            }
        }
        finally { _polling = false; }
    }
}
