using X1XPortalClient.Abstractions;

namespace X1XPortalClient.UI;

/// <summary>
/// Provider-credentials dialog. The list and the fields are derived entirely
/// from the components themselves (IAuthConfigurable.AuthKinds + AuthHint) —
/// nothing about any component is hardcoded, so unknown/newer plugins (and the
/// portal backend) render their own credential form. Values are pre-filled
/// from AppSettings and saved there on OK; the app applies them right after
/// this dialog closes (MainForm.ProviderLoginAsync).
/// </summary>
public sealed class ProviderLoginDialog : Form
{
    private readonly AppSettings _settings;
    private readonly List<(IAuthConfigurable Component, TextBox? User, TextBox? Pass, TextBox? Token)> _rows = new();

    public ProviderLoginDialog(IReadOnlyList<IAuthConfigurable> components, AppSettings settings)
    {
        _settings = settings;
        Text = "Provider credentials";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;

        var y = 10;
        var rows = components;
        if (rows.Count == 0)
        {
            Controls.Add(new Label
            {
                Text = "No component supports credentials.\n(All loaded providers are anonymous.)",
                Location = new Point(12, y),
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
            });
            y += 60;
        }
        foreach (var p in rows)
        {
            var creds = _settings.ProviderCredentials.TryGetValue(p.Id, out var c) ? c : new ProviderCredentials();

            // logo: shown next to the name when the component exposes one
            // (ISocks5ListProvider.LogoUrl); other components render name-only.
            var nameX = 12;
            if (p is ISocks5ListProvider sp && !string.IsNullOrEmpty(sp.LogoUrl))
            {
                var logo = new PictureBox { Location = new Point(12, y + 2), Size = new Size(24, 24), SizeMode = PictureBoxSizeMode.Zoom };
                Controls.Add(logo);
                nameX = 42;
                var url = sp.LogoUrl;
                _ = Task.Run(async () =>
                {
                    var img = await ImageLoader.LoadAsync(url).ConfigureAwait(false);
                    if (img is null || logo.IsDisposed) return;
                    void Apply() => logo.Image = img;
                    if (logo.InvokeRequired) logo.Invoke(Apply); else Apply();
                });
            }

            Controls.Add(new Label { Text = p.DisplayName, Location = new Point(nameX, y + 2), AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
            var hintHeight = 0;
            if (!string.IsNullOrEmpty(p.AuthHint))
            {
                hintHeight = TextRenderer.MeasureText(p.AuthHint, Font, new Size(436, 0), TextFormatFlags.WordBreak).Height;
                Controls.Add(new Label { Text = p.AuthHint, Location = new Point(12, y + 22), AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(436, 0) });
            }

            var fy = y + 26 + hintHeight;
            TextBox? user = null, pass = null;
            TextBox? token = null;
            if (p.AuthKinds.HasFlag(ProviderAuthKind.UserPassword))
            {
                Controls.Add(new Label { Text = "user:", Location = new Point(12, fy + 3), AutoSize = true });
                user = new TextBox { Location = new Point(60, fy), Width = 384, Text = creds.UserName, PlaceholderText = "user / email" };
                Controls.Add(user);
                fy += 28;
                Controls.Add(new Label { Text = "pass:", Location = new Point(12, fy + 3), AutoSize = true });
                pass = new TextBox { Location = new Point(60, fy), Width = 384, Text = creds.Password, PlaceholderText = "password", UseSystemPasswordChar = true };
                Controls.Add(pass);
                fy += 28;
            }
            if (p.AuthKinds.HasFlag(ProviderAuthKind.Token))
            {
                Controls.Add(new Label { Text = "token:", Location = new Point(12, fy + 3), AutoSize = true });
                token = new TextBox { Location = new Point(60, fy), Width = 384, Text = creds.Token ?? "", PlaceholderText = "session token (optional)" };
                Controls.Add(token);
                fy += 28;
            }
            if (p is IQrLoginProvider qr)
            {
                // QR / device-link sign-in: the provider starts a session, the
                // dialog shows the QR and polls until the phone approves it.
                var qrButton = new Button { Text = "Sign in with QR code…", Location = new Point(60, fy), Width = 180 };
                qrButton.Click += async (_, _) =>
                {
                    using var qrForm = new QrLoginForm(qr, p.DisplayName);
                    if (qrForm.ShowDialog(this) != DialogResult.OK || qrForm.Credentials is null) return;
                    _settings.ProviderCredentials[p.Id] = qrForm.Credentials;
                    _settings.Save();
                    DialogResult = DialogResult.OK;
                    Close();
                };
                Controls.Add(qrButton);
                fy += 32;
            }
            _rows.Add((p, user, pass, token));
            y = fy + 12;   // next row starts below this provider's last field
        }
        // size the form now that every row's height is known
        ClientSize = new Size(460, y + 44);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(280, y + 4), Width = 80 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(368, y + 4), Width = 80 };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;

        ok.Click += (_, _) =>
        {
            foreach (var (p, user, pass, token) in _rows)
            {
                var hasUser = user?.Text.Length > 0;
                var hasPass = pass?.Text.Length > 0;
                var hasToken = token?.Text.Length > 0;
                if (!hasUser && !hasPass && !hasToken)
                {
                    _settings.ProviderCredentials.Remove(p.Id);
                    continue;
                }
                _settings.ProviderCredentials[p.Id] = new ProviderCredentials
                {
                    UserName = user?.Text ?? "",
                    Password = pass?.Text ?? "",
                    Token = hasToken ? token!.Text : null,
                };
            }
            _settings.Save();
        };
    }
}
