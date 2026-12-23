using System.Drawing.Drawing2D;
using X1XPortalClient.Abstractions;
using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

/// <summary>One guide row: a live channel plus its schedule.</summary>
public sealed record EpgGridRow(Channel Channel, ProviderEpgChannel Schedule);

/// <summary>
/// Custom-drawn electronic-program-guide grid in the style of a web EPG: a
/// fixed channel column on the left (logo + name) and a horizontally
/// scrollable timeline on the right, one row per channel, programme blocks
/// positioned and sized by their real start/end times. Each show gets its own
/// colour (deterministic hash of the title), the current programme is
/// emphasised and a red line marks "now". Only the visible rows/blocks are
/// drawn, so thousands of channels scroll smoothly.
/// </summary>
public sealed class EpgGrid : Control
{
    public const int ChannelColWidth = 210;
    public const int RowHeight = 58;
    public const int HeaderHeight = 30;

    private const int ZoomStep = 2;
    private const int TimelineHours = 24;

    private readonly List<HitBlock> _hits = new();
    private readonly Dictionary<string, Image?> _logos = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _logoLoading = new(StringComparer.OrdinalIgnoreCase);

    private int _pxPerMinute = 4;
    private int _scrollX;
    private int _scrollY;
    private HitBlock? _hoverBlock;
    private Point _dragStart;
    private int _dragScrollX, _dragScrollY;
    private bool _dragging;

    /// <summary>Rows to draw (already filtered by the caller).</summary>
    public IReadOnlyList<EpgGridRow> Rows { get; set; } = Array.Empty<EpgGridRow>();

    /// <summary>Left edge of the timeline window.</summary>
    public DateTimeOffset WindowStart { get; set; } = DateTimeOffset.UtcNow.AddHours(-1);

    /// <summary>Timeline pixels per minute (zoom). Higher = more detail.</summary>
    public int PxPerMinute
    {
        get => _pxPerMinute;
        set
        {
            var next = Math.Max(ZoomStep, Math.Min(40, value));
            if (next == _pxPerMinute) return;
            _pxPerMinute = next;
            ClampScroll();
            Invalidate();
        }
    }

    public void ZoomBy(int steps) => PxPerMinute = _pxPerMinute + steps * ZoomStep;

    /// <summary>Channel the grid highlights; set by the caller.</summary>
    public Channel? SelectedChannel { get; set; }

    /// <summary>Raised when a programme block is clicked (selects the channel
    /// in the details panel).</summary>
    public event Action<Channel, ProviderProgram>? ProgrammeClicked;

    /// <summary>Raised when a programme block is double-clicked (plays it).</summary>
    public event Action<Channel, ProviderProgram>? ProgrammeActivated;

    /// <summary>Loads a channel logo (usually <see cref="ImageLoader.LoadAsync"/>).</summary>
    public Func<string?, Task<Image?>>? LogoLoader { get; set; }

    /// <summary>Small provenance label drawn under the channel name.</summary>
    public Func<Channel, string?>? SourceLabel { get; set; }

    /// <summary>Draws the grid into <paramref name="g"/> — used by the control
    /// itself and by offscreen rendering (tests, export).</summary>
    public void RenderTo(Graphics g)
    {
        var savedClip = g.Clip;
        g.SetClip(new Rectangle(0, 0, ClientW, ClientH));
        OnPaint(new PaintEventArgs(g, new Rectangle(0, 0, ClientW, ClientH)));
        g.Clip = savedClip;
    }

    public EpgGrid()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable, true);
        BackColor = SystemColors.Window;
        TabStop = true;
    }

    // ---------------------------------------------------------------- geometry

    private int ClientW => ClientSize.Width;
    private int ClientH => ClientSize.Height;

    private double TimelineMinutes => TimelineHours * 60d;

    private int FirstVisibleRow => Math.Max(0, _scrollY / RowHeight);

    private int LastVisibleRow => Rows.Count == 0 ? -1
        : Math.Min(Rows.Count - 1, (_scrollY + ClientH - HeaderHeight) / RowHeight);

    private void ClampScroll()
    {
        var maxX = Math.Max(0, (int)(TimelineMinutes * _pxPerMinute) - ClientW + ChannelColWidth);
        _scrollX = Math.Max(0, Math.Min(maxX, _scrollX));
        var maxY = Math.Max(0, Rows.Count * RowHeight - Math.Max(1, ClientH - HeaderHeight));
        _scrollY = Math.Max(0, Math.Min(maxY, _scrollY));
    }

    /// <summary>Scroll so the current time sits in the left third.</summary>
    public void ScrollToNow()
    {
        var now = DateTimeOffset.UtcNow;
        WindowStart = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset).AddHours(-1);
        var px = (now - WindowStart).TotalMinutes * _pxPerMinute;
        _scrollX = (int)Math.Max(0, px - Math.Max(200, (ClientW - ChannelColWidth) / 3));
        ClampScroll();
        Invalidate();
    }

    private int RowTop(int index) => HeaderHeight + index * RowHeight - _scrollY;

    // ---------------------------------------------------------------- painting

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(BackColor);
        _hits.Clear();

        if (Rows.Count == 0)
        {
            using var hint = new SolidBrush(SystemColors.GrayText);
            using var f = new Font("Segoe UI", 10f);
            g.DrawString("No channels with a guide yet — the EPG loads in the background.",
                f, hint, 12, 12);
            return;
        }

        ClampScroll();
        var now = DateTimeOffset.UtcNow;
        var first = FirstVisibleRow;
        var last = LastVisibleRow;
        if (last < first) return;

        for (var i = first; i <= last; i++)
        {
            var row = Rows[i];
            var y = RowTop(i);
            if (i % 2 == 1)
                using (var stripe = new SolidBrush(Color.FromArgb(0xF6, 0xF7, 0xF9)))
                    g.FillRectangle(stripe, ChannelColWidth, y, ClientW - ChannelColWidth, RowHeight);
            DrawBlocks(g, row, y, now);
        }

        DrawChannelColumn(g, first, last);
        DrawHeader(g, now);

        using var sep = new Pen(SystemColors.ControlDark);
        g.DrawLine(sep, ChannelColWidth - 1, 0, ChannelColWidth - 1, ClientH);
        g.DrawLine(sep, 0, HeaderHeight - 1, ClientW, HeaderHeight - 1);

        if (_hoverBlock is { } hb)
            using (var hp = new Pen(SystemColors.Highlight, 2))
                g.DrawRectangle(hp, hb.Rect);
    }

    private void DrawBlocks(Graphics g, EpgGridRow row, int y, DateTimeOffset now)
    {
        foreach (var p in row.Schedule.Programs)
        {
            // the airing programme may start before the window: clamp its left
            // edge so it stays visible
            var from = p.Start < WindowStart ? WindowStart : p.Start;
            var x0 = ChannelColWidth + (int)((from - WindowStart).TotalMinutes * _pxPerMinute) - _scrollX;
            var x1 = ChannelColWidth + (int)((p.End - WindowStart).TotalMinutes * _pxPerMinute) - _scrollX;
            x0 = Math.Max(ChannelColWidth, x0);
            x1 = Math.Min(ClientW, x1);
            if (x1 - x0 < 2) continue;

            var r = new Rectangle(x0, y + 3, x1 - x0, RowHeight - 6);
            var isNow = p.Start <= now && p.End > now;
            var past = p.End <= now;
            DrawBlock(g, r, p, isNow, past, ReferenceEquals(SelectedChannel, row.Channel));
            _hits.Add(new HitBlock(r, p, row.Channel));
        }
    }

    private void DrawBlock(Graphics g, Rectangle r, ProviderProgram p, bool isNow, bool past, bool selected)
    {
        var fill = ShowColor(p.Title);
        if (past) fill = Blend(fill, SystemColors.Control, 0.55f);
        if (isNow) fill = Brighten(fill, 1.12f);

        using (var path = RoundRect(r, 5))
        {
            using (var b = new SolidBrush(fill))
                g.FillPath(b, path);
            using var edge = new Pen(
                selected ? SystemColors.Highlight
                : isNow ? Color.FromArgb(130, 55, 55, 55)
                : Color.FromArgb(60, 0, 0, 0),
                selected ? 2 : 1);
            g.DrawPath(edge, path);
        }

        if (r.Width < 34) return;   // too narrow for text
        var dark = Luminance(fill) > 0.55f;
        using (var titleFont = new Font("Segoe UI", 9f, isNow ? FontStyle.Bold : FontStyle.Regular))
        using (var timeFont = new Font("Segoe UI", 7.75f))
        using (var titleBrush = new SolidBrush(dark ? Color.FromArgb(22, 22, 26) : Color.White))
        using (var timeBrush = new SolidBrush(dark ? Color.FromArgb(115, 115, 120) : Color.FromArgb(215, 255, 255, 255)))
        {
            g.DrawString(Truncate(g, p.Title, r.Width - 10, titleFont), titleFont, titleBrush, r.X + 5, r.Y + 4);
            g.DrawString($"{p.Start.LocalDateTime:HH:mm}", timeFont, timeBrush, r.X + 5, r.Y + r.Height - 18);
        }
    }

    private void DrawChannelColumn(Graphics g, int first, int last)
    {
        using var bg = new SolidBrush(SystemColors.Control);
        g.FillRectangle(bg, 0, HeaderHeight, ChannelColWidth - 1, ClientH - HeaderHeight);

        for (var i = first; i <= last; i++)
        {
            var row = Rows[i];
            var y = RowTop(i);
            if (y + RowHeight < HeaderHeight || y > ClientH) continue;

            var logoUrl = !string.IsNullOrWhiteSpace(row.Channel.ShowIconUrl)
                ? row.Channel.ShowIconUrl
                : row.Channel.PosterUrl;
            DrawLogo(g, row, logoUrl, new Rectangle(8, y + (RowHeight - 40) / 2, 40, 40));

            var name = string.IsNullOrWhiteSpace(row.Channel.Name)
                ? row.Channel.ChannelCode ?? "?"
                : row.Channel.Name!;
            var isSel = ReferenceEquals(SelectedChannel, row.Channel);
            var textRect = new Rectangle(54, y + 8, ChannelColWidth - 62, RowHeight - 16);
            using (var f = new Font("Segoe UI", 9.25f, isSel ? FontStyle.Bold : FontStyle.Regular))
                g.DrawString(Truncate(g, name, textRect.Width, f), f, Brushes.Black, textRect.X, textRect.Y);

            var src = SourceLabel?.Invoke(row.Channel);
            if (!string.IsNullOrEmpty(src))
                using (var f = new Font("Segoe UI", 7.5f))
                using (var grey = new SolidBrush(SystemColors.GrayText))
                    g.DrawString(src, f, grey, textRect.X, textRect.Y + 24);
        }
    }

    private void DrawLogo(Graphics g, EpgGridRow row, string? url, Rectangle box)
    {
        Image? img = null;
        if (!string.IsNullOrWhiteSpace(url))
        {
            if (!_logos.TryGetValue(url!, out img)) RequestLogo(url!);
        }

        if (img is not null)
        {
            var scale = Math.Min((double)box.Width / img.Width, (double)box.Height / img.Height);
            var w = Math.Max(1, (int)(img.Width * scale));
            var h = Math.Max(1, (int)(img.Height * scale));
            g.DrawImage(img, box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
            return;
        }

        // placeholder: initials on a grey tile
        using (var path = RoundRect(box, 4))
        using (var b = new SolidBrush(Color.FromArgb(0xDD, 0xDF, 0xE3)))
            g.FillPath(b, path);
        var name = row.Channel.Name ?? row.Channel.ChannelCode ?? "?";
        var initials = name.Length >= 2 ? name[..2].ToUpperInvariant() : name.ToUpperInvariant();
        using var f = new Font("Segoe UI", 9f, FontStyle.Bold);
        var size = g.MeasureString(initials, f);
        using var grey = new SolidBrush(SystemColors.GrayText);
        g.DrawString(initials, f, grey,
            box.X + (box.Width - size.Width) / 2, box.Y + (box.Height - size.Height) / 2);
    }

    private void RequestLogo(string url)
    {
        if (LogoLoader is null || !_logoLoading.Add(url)) return;
        _ = Task.Run(async () =>
        {
            Image? img = null;
            try { img = await LogoLoader(url).ConfigureAwait(false); }
            catch { img = null; }
            _logos[url] = img;
            _logoLoading.Remove(url);
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => Invalidate());
        });
    }

    private void DrawHeader(Graphics g, DateTimeOffset now)
    {
        using var bg = new SolidBrush(SystemColors.Control);
        g.FillRectangle(bg, ChannelColWidth, 0, ClientW - ChannelColWidth, HeaderHeight - 1);

        var stepMin = _pxPerMinute >= 8 ? 30 : 60;
        var start = new DateTimeOffset(WindowStart.Year, WindowStart.Month, WindowStart.Day,
            WindowStart.Hour, WindowStart.Minute - WindowStart.Minute % stepMin, 0, WindowStart.Offset);
        var end = WindowStart.AddHours(TimelineHours);
        using var pen = new Pen(SystemColors.ControlDark);
        using var dayPen = new Pen(Color.FromArgb(150, 90, 90, 90));
        using var grey = new SolidBrush(SystemColors.GrayText);
        using var f = new Font("Segoe UI", 8.25f);

        for (var t = start; t < end; t = t.AddMinutes(stepMin))
        {
            var x = ChannelColWidth + (int)((t - WindowStart).TotalMinutes * _pxPerMinute) - _scrollX;
            if (x < ChannelColWidth - 40 || x > ClientW) continue;
            g.DrawLine(pen, x, HeaderHeight - 6, x, HeaderHeight - 1);
            g.DrawString($"{t.LocalDateTime:HH:mm}", f, grey, x + 3, 6);
            if (t.Hour == 0 && t.Minute == 0)
                g.DrawLine(dayPen, x, 0, x, HeaderHeight - 1);   // midnight boundary
        }

        var nowX = ChannelColWidth + (int)((now - WindowStart).TotalMinutes * _pxPerMinute) - _scrollX;
        if (nowX >= ChannelColWidth && nowX <= ClientW)
        {
            using var lp = new Pen(Color.FromArgb(190, 200, 40, 40));
            g.DrawLine(lp, nowX, HeaderHeight, nowX, ClientH);
            using var marker = new SolidBrush(Color.FromArgb(210, 40, 40));
            g.FillRectangle(marker, nowX - 2, HeaderHeight - 8, 4, 8);
        }
    }

    // ---------------------------------------------------------------- interaction

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var delta = Math.Sign(e.Delta);
        if (Control.ModifierKeys == Keys.Control) ZoomBy(-delta);
        else if (Control.ModifierKeys == Keys.Shift) _scrollX -= delta * 120;
        else _scrollY -= delta * RowHeight;
        ClampScroll();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        if (e.X > ChannelColWidth)
        {
            _dragging = true;
            _dragStart = e.Location;
            _dragScrollX = _scrollX;
            _dragScrollY = _scrollY;
            Cursor = Cursors.SizeAll;
        }
        else
        {
            var row = RowAt(e.Y);
            if (row >= 0 && row < Rows.Count)
            {
                SelectedChannel = Rows[row].Channel;
                ProgrammeClicked?.Invoke(Rows[row].Channel, Rows[row].Schedule.Programs.FirstOrDefault()
                    ?? new ProviderProgram("", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null));
                Invalidate();
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            _scrollX = _dragScrollX - (e.X - _dragStart.X);
            _scrollY = _dragScrollY - (e.Y - _dragStart.Y);
            ClampScroll();
            Invalidate();
            return;
        }
        var block = HitTest(e.Location);
        var row = RowAt(e.Y);
        if (!Equals(block, _hoverBlock) || row != _hoverRow)
        {
            _hoverBlock = block;
            _hoverRow = row;
            Cursor = block is not null || (row >= 0 && e.X <= ChannelColWidth) ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    private int _hoverRow = -1;

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Cursor = Cursors.Default;
        // a press that did not drag selects the programme under the pointer
        if (Math.Abs(e.X - _dragStart.X) < 4 && Math.Abs(e.Y - _dragStart.Y) < 4)
        {
            var hit = HitTest(e.Location);
            if (hit is { } h)
            {
                SelectedChannel = h.Channel;
                ProgrammeClicked?.Invoke(h.Channel, h.Program);
                Invalidate();
            }
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (HitTest(e.Location) is { } h) ProgrammeActivated?.Invoke(h.Channel, h.Program);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var moved = false;
        switch (e.KeyCode)
        {
            case Keys.Down: _scrollY += RowHeight; moved = true; break;
            case Keys.Up: _scrollY -= RowHeight; moved = true; break;
            case Keys.PageDown: _scrollY += RowHeight * 8; moved = true; break;
            case Keys.PageUp: _scrollY -= RowHeight * 8; moved = true; break;
            case Keys.Right: _scrollX += 160; moved = true; break;
            case Keys.Left: _scrollX -= 160; moved = true; break;
            case Keys.Home: _scrollX = 0; _scrollY = 0; moved = true; break;
            case Keys.End: ScrollToNow(); return;
            case Keys.Add or Keys.Oemplus: ZoomBy(1); return;
            case Keys.Subtract or Keys.OemMinus: ZoomBy(-1); return;
        }
        if (moved) { ClampScroll(); Invalidate(); }
    }

    private int RowAt(int y) => y < HeaderHeight ? -1 : _scrollY / RowHeight + (y - HeaderHeight) / RowHeight;

    private HitBlock? HitTest(Point p)
    {
        for (var i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].Rect.Contains(p)) return _hits[i];
        return null;
    }

    // ------------------------------------------------------------------ helpers

    private readonly struct HitBlock
    {
        public HitBlock(Rectangle rect, ProviderProgram program, Channel channel)
        {
            Rect = rect;
            Program = program;
            Channel = channel;
        }

        public Rectangle Rect { get; }
        public ProviderProgram Program { get; }
        public Channel Channel { get; }
    }

    private static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        if (r.Width < d || r.Height < d) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static string Truncate(Graphics g, string text, int maxWidth, Font font)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 8) return "";
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        if (TextRenderer.MeasureText(g, text, font, new Size(maxWidth, 0), flags).Width <= maxWidth)
            return text;
        var t = text;
        while (t.Length > 1 &&
               TextRenderer.MeasureText(g, t + "…", font, new Size(maxWidth, 0), flags).Width > maxWidth)
            t = t[..^1];
        return t + "…";
    }

    /// <summary>Deterministic hue per show title, so each programme keeps its
    /// own colour across refreshes.</summary>
    private static Color ShowColor(string title)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (var c in title) h = (h ^ c) * 16777619u;
            return ColorFromHsv(h % 360, 0.45, 0.95);
        }
    }

    private static Color ColorFromHsv(double hue, double sat, double val)
    {
        var hi = (int)(hue / 60) % 6;
        var f = hue / 60 - Math.Floor(hue / 60);
        var p = val * (1 - sat);
        var q = val * (1 - f * sat);
        var t = val * (1 - (1 - f) * sat);
        return hi switch
        {
            0 => Color.FromArgb((int)(val * 255), (int)(t * 255), (int)(p * 255)),
            1 => Color.FromArgb((int)(q * 255), (int)(val * 255), (int)(p * 255)),
            2 => Color.FromArgb((int)(p * 255), (int)(val * 255), (int)(t * 255)),
            3 => Color.FromArgb((int)(p * 255), (int)(q * 255), (int)(val * 255)),
            4 => Color.FromArgb((int)(t * 255), (int)(p * 255), (int)(val * 255)),
            _ => Color.FromArgb((int)(val * 255), (int)(p * 255), (int)(q * 255)),
        };
    }

    private static float Luminance(Color c) => (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R * t + b.R * (1 - t)),
        (int)(a.G * t + b.G * (1 - t)),
        (int)(a.B * t + b.B * (1 - t)));

    private static Color Brighten(Color c, float f) => Color.FromArgb(
        Math.Min(255, (int)(c.R * f)), Math.Min(255, (int)(c.G * f)), Math.Min(255, (int)(c.B * f)));
}