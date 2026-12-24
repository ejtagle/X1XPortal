namespace X1XPortalClient.UI;

/// <summary>
/// Tiny generated icons shown in the lists to mark where a row came from: a
/// YouTube glyph for YouTube, per-service glyphs for the provider plugins
/// (Plex, Pluto TV, Mercado Play, Flow, Canela TV, CineAr), a generic puzzle
/// for any other plugin, and a film icon for portal results — all drawn at
/// runtime, no external assets and no network fetch needed.
/// </summary>
internal static class SourceIcons
{
    private static readonly Lazy<Bitmap> Youtube = new(() => DrawYoutube(), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Film = new(() => DrawFilm(), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Puzzle = new(() => DrawPuzzle(), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Plex = new(() => DrawBadge("P", Color.FromArgb(32, 32, 32), Color.FromArgb(229, 160, 0)), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Pluto = new(() => DrawBadge("TV", Color.FromArgb(0, 114, 206), Color.White), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Mercado = new(() => DrawBadge("MP", Color.FromArgb(255, 224, 27), Color.FromArgb(51, 51, 51)), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Flow = new(() => DrawBadge("F", Color.FromArgb(45, 127, 249), Color.White), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Canela = new(() => DrawBadge("C", Color.FromArgb(142, 36, 52), Color.White), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> CineAr = new(() => DrawBadge("CA", Color.FromArgb(107, 78, 155), Color.White), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Bitmap> Socks5 = new(() => DrawBadge("S5", Color.FromArgb(37, 99, 235), Color.White), LazyThreadSafetyMode.ExecutionAndPublication);

    public static Image YoutubeIcon => Youtube.Value;
    public static Image FilmIcon => Film.Value;
    public static Image PuzzleIcon => Puzzle.Value;
    public static Image PlexIcon => Plex.Value;
    public static Image PlutoIcon => Pluto.Value;
    public static Image MercadoIcon => Mercado.Value;
    public static Image FlowIcon => Flow.Value;
    public static Image CanelaIcon => Canela.Value;
    public static Image CineArIcon => CineAr.Value;
    public static Image Socks5Icon => Socks5.Value;

    /// <summary>Icon for a provider id: a distinct glyph per known service
    /// (by id), the puzzle icon for any unknown plugin.</summary>
    public static Image ForProvider(string providerId) => providerId.ToLowerInvariant() switch
    {
        "youtube" => YoutubeIcon,
        "plex" => PlexIcon,
        "plutotv" => PlutoIcon,
        "mercadoplay" => MercadoIcon,
        "flow" => FlowIcon,
        "canelatv" => CanelaIcon,
        "cinear" => CineArIcon,
        "socks5" => Socks5Icon,
        _ => PuzzleIcon,
    };

    /// <summary>Rounded-square badge with centred service initials — the
    /// generic per-service glyph shape.</summary>
    private static Bitmap DrawBadge(string text, Color background, Color foreground)
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (var path = new System.Drawing.Drawing2D.GraphicsPath())
        {
            const int r = 3;
            path.AddArc(0, 0, r * 2, r * 2, 180, 90);
            path.AddArc(16 - r * 2, 0, r * 2, r * 2, 270, 90);
            path.AddArc(16 - r * 2, 16 - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(0, 16 - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using var bg = new SolidBrush(background);
            g.FillPath(bg, path);
        }
        using var fg = new SolidBrush(foreground);
        using var font = new Font("Segoe UI", text.Length > 1 ? 6.5f : 9f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, fg, new RectangleF(0, 0, 16, 16), sf);
        return bmp;
    }

    private static Bitmap DrawYoutube()
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var body = new SolidBrush(Color.FromArgb(255, 0, 0)))
            g.FillRectangle(body, 1, 3, 14, 10);
        using (var tri = new SolidBrush(Color.White))
            g.FillPolygon(tri, new[] { new Point(6, 6), new Point(6, 10), new Point(10, 8) });
        return bmp;
    }

    private static Bitmap DrawFilm()
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var body = new SolidBrush(Color.FromArgb(70, 70, 78)))
            g.FillRectangle(body, 1, 2, 14, 12);
        using (var hole = new SolidBrush(Color.White))
        {
            for (var x = 3; x <= 11; x += 4)
            {
                g.FillRectangle(hole, x, 3, 2, 2);
                g.FillRectangle(hole, x, 11, 2, 2);
            }
        }
        using (var screen = new SolidBrush(Color.FromArgb(120, 170, 220)))
            g.FillRectangle(screen, 4, 6, 8, 4);
        return bmp;
    }

    private static Bitmap DrawPuzzle()
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var body = new SolidBrush(Color.FromArgb(90, 160, 90)))
            g.FillRectangle(body, 2, 4, 9, 9);
        using (var knob = new SolidBrush(Color.FromArgb(90, 160, 90)))
            g.FillEllipse(knob, 8, 1, 5, 5);
        return bmp;
    }
}
