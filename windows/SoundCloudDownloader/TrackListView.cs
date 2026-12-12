using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace SoundCloudDownloader;

/// <summary>
/// The list of tracks: artwork, title, status line, progress bar, and on the right the buy-page
/// link and a status icon (Show in Explorer once saved). Drawn by hand, double-buffered, so rows
/// don't flicker while three downloads update them.
/// </summary>
sealed class TrackListView : Panel
{
    public static readonly Color Accent = Color.FromArgb(255, 85, 0);
    const string IconFontName = "Segoe MDL2 Assets";
    const string FolderGlyph = "";
    const string LinkGlyph = "";
    const string WarningGlyph = "";
    const string StopGlyph = "";
    const string ClockGlyph = "";
    const string MusicGlyph = "";

    enum HitRegion
    {
        None,
        Text,
        Link,
        Status,
    }

    readonly Dictionary<Uri, Image?> artwork = new();
    readonly ToolTip toolTip = new();
    readonly System.Windows.Forms.Timer spinnerTimer = new() { Interval = 60 };
    IReadOnlyList<TrackItem> items = Array.Empty<TrackItem>();
    int hoveredRow = -1;
    string? shownTip;
    Font? fontsFor;
    Font detailFont = SystemFonts.DefaultFont;
    Font iconFont = SystemFonts.DefaultFont;

    public TrackListView()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScroll = true;
        TabStop = true;
        SetStyle(ControlStyles.Selectable, true);
        BackColor = SystemColors.Window;
        spinnerTimer.Tick += (_, _) => InvalidateActiveRows();
    }

    /// <summary>Shown in the middle while the list is empty.</summary>
    public string EmptyText { get; set; } = "";

    /// <summary>Shows <paramref name="newItems"/>; call again whenever they change.</summary>
    public void SetItems(IReadOnlyList<TrackItem> newItems)
    {
        items = newItems;
        var height = items.Count * RowHeight;
        if (AutoScrollMinSize.Height != height)
        {
            AutoScrollMinSize = new Size(0, height);
        }
        spinnerTimer.Enabled = items.Any(IsBusy);
        Invalidate();
    }

    /// <summary>The second line of a row, as the Mac app words it.</summary>
    public static string DetailText(TrackItem item)
    {
        var artist = item.Subtitle;
        return item.Status switch
        {
            TrackStatus.Resolving => "Looking up link…",
            TrackStatus.Queued => Join(artist, "Waiting"),
            TrackStatus.Preparing => Join(artist, "Preparing…"),
            TrackStatus.Downloading => Join(artist, item.FormatLabel, $"{(int)(item.Fraction * 100)}%"),
            TrackStatus.Finishing => Join(artist, item.FormatLabel, "Saving…"),
            TrackStatus.Done => Join(artist, item.FormatLabel ?? "Saved"),
            TrackStatus.Skipped => Join(artist, "Already in the folder"),
            TrackStatus.Failed => item.FailureMessage ?? "Failed",
            _ => Join(artist, "Stopped"),
        };
    }

    static string Join(params string?[] parts) => string.Join(" · ", parts.Select(Strings.NonEmpty).OfType<string>());

    static bool IsBusy(TrackItem item) => item.IsActive || item.Status == TrackStatus.Resolving;

    // Geometry, in pixels at the control's DPI

    int Scaled(int logicalPixels) => (int)Math.Round(logicalPixels * DeviceDpi / 96.0);

    int RowHeight => Scaled(56);
    int ArtworkSize => Scaled(40);

    Rectangle RowBounds(int index) => new(0, index * RowHeight + AutoScrollPosition.Y, ClientSize.Width, RowHeight);

    Rectangle StatusBounds(Rectangle row) =>
        new(row.Right - Scaled(8) - Scaled(28), row.Top + (row.Height - Scaled(28)) / 2, Scaled(28), Scaled(28));

    Rectangle LinkBounds(Rectangle row, TrackItem item)
    {
        if (item.PurchaseUrl == null)
        {
            return Rectangle.Empty;
        }
        var status = StatusBounds(row);
        return new Rectangle(status.Left - Scaled(4) - status.Width, status.Top, status.Width, status.Height);
    }

    Rectangle ArtworkBounds(Rectangle row) =>
        new(row.Left + Scaled(8), row.Top + (row.Height - ArtworkSize) / 2, ArtworkSize, ArtworkSize);

    Rectangle TextBounds(Rectangle row, TrackItem item)
    {
        var left = ArtworkBounds(row).Right + Scaled(10);
        var link = LinkBounds(row, item);
        var right = (link.IsEmpty ? StatusBounds(row).Left : link.Left) - Scaled(8);
        return new Rectangle(left, row.Top, Math.Max(0, right - left), row.Height);
    }

    (int Row, HitRegion Region) HitTest(Point point)
    {
        var row = (point.Y - AutoScrollPosition.Y) / RowHeight;
        if (point.Y < 0 || row < 0 || row >= items.Count)
        {
            return (-1, HitRegion.None);
        }
        var bounds = RowBounds(row);
        var item = items[row];
        if (LinkBounds(bounds, item).Contains(point))
        {
            return (row, HitRegion.Link);
        }
        if (StatusBounds(bounds).Contains(point))
        {
            return (row, HitRegion.Status);
        }
        return (row, HitRegion.Text);
    }

    // Painting

    void EnsureFonts()
    {
        if (ReferenceEquals(fontsFor, Font))
        {
            return;
        }
        if (fontsFor != null)
        {
            detailFont.Dispose();
            iconFont.Dispose();
        }
        fontsFor = Font;
        detailFont = new Font(Font.FontFamily, Font.SizeInPoints * 0.92f, FontStyle.Regular, GraphicsUnit.Point);
        iconFont = new Font(IconFontName, Font.SizeInPoints * 1.25f, FontStyle.Regular, GraphicsUnit.Point);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        EnsureFonts();
        var g = e.Graphics;
        if (items.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Font, ClientRectangle, SystemColors.GrayText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        var first = Math.Max(0, (e.ClipRectangle.Top - AutoScrollPosition.Y) / RowHeight);
        var last = Math.Min(items.Count - 1, (e.ClipRectangle.Bottom - AutoScrollPosition.Y) / RowHeight);
        for (var index = first; index <= last; index++)
        {
            DrawRow(g, index, items[index]);
        }
    }

    void DrawRow(Graphics g, int index, TrackItem item)
    {
        var row = RowBounds(index);
        if (index == hoveredRow)
        {
            using var hover = new SolidBrush(Blend(SystemColors.Window, SystemColors.Highlight, 0.07f));
            g.FillRectangle(hover, row);
        }
        using (var separator = new Pen(SystemColors.ControlLight))
        {
            g.DrawLine(separator, row.Left + Scaled(8), row.Bottom - 1, row.Right - Scaled(8), row.Bottom - 1);
        }

        DrawArtwork(g, ArtworkBounds(row), item.ArtworkUrl);

        var text = TextBounds(row, item);
        var detailColor = item.IsFailed ? Color.Firebrick : SystemColors.GrayText;
        var showProgress = item.Status == TrackStatus.Downloading;
        var barHeight = Scaled(4);
        var blockHeight = Font.Height + Scaled(2) + detailFont.Height + (showProgress ? Scaled(5) + barHeight : 0);
        var top = row.Top + (row.Height - blockHeight) / 2;
        const TextFormatFlags lineFlags = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, item.Title, Font, new Rectangle(text.Left, top, text.Width, Font.Height), SystemColors.WindowText, lineFlags);
        top += Font.Height + Scaled(2);
        TextRenderer.DrawText(g, DetailText(item), detailFont, new Rectangle(text.Left, top, text.Width, detailFont.Height), detailColor, lineFlags);
        if (showProgress)
        {
            top += detailFont.Height + Scaled(5);
            var track = new Rectangle(text.Left, top, text.Width, barHeight);
            using var trackBrush = new SolidBrush(SystemColors.ControlLight);
            using var fillBrush = new SolidBrush(Accent);
            g.FillRectangle(trackBrush, track);
            g.FillRectangle(fillBrush, track with { Width = (int)(track.Width * Math.Clamp(item.Fraction, 0, 1)) });
        }

        var link = LinkBounds(row, item);
        if (!link.IsEmpty)
        {
            DrawGlyph(g, LinkGlyph, link, Accent);
        }
        DrawStatus(g, StatusBounds(row), item);
    }

    void DrawArtwork(Graphics g, Rectangle bounds, Uri? url)
    {
        using (var placeholder = new SolidBrush(SystemColors.Control))
        {
            g.FillRectangle(placeholder, bounds);
        }
        if (LoadArtwork(url) is { } image)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, bounds);
        }
        else
        {
            DrawGlyph(g, MusicGlyph, bounds, SystemColors.GrayText);
        }
    }

    void DrawStatus(Graphics g, Rectangle bounds, TrackItem item)
    {
        switch (item.Status)
        {
            case TrackStatus.Done or TrackStatus.Skipped:
                DrawGlyph(g, FolderGlyph, bounds, Accent);
                break;
            case TrackStatus.Failed:
                DrawGlyph(g, WarningGlyph, bounds, Color.DarkOrange);
                break;
            case TrackStatus.Stopped:
                DrawGlyph(g, StopGlyph, bounds, SystemColors.GrayText);
                break;
            case TrackStatus.Queued:
                DrawGlyph(g, ClockGlyph, bounds, SystemColors.GrayText);
                break;
            default:
                // A turning arc while the item is being looked up or downloaded.
                var arc = Rectangle.Inflate(bounds, -Scaled(7), -Scaled(7));
                var angle = (int)(Environment.TickCount64 / 3 % 360);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Accent, Scaled(2)))
                {
                    g.DrawArc(pen, arc, angle, 270);
                }
                g.SmoothingMode = SmoothingMode.Default;
                break;
        }
    }

    void DrawGlyph(Graphics g, string glyph, Rectangle bounds, Color color) =>
        TextRenderer.DrawText(g, glyph, iconFont, bounds, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

    static Color Blend(Color background, Color tint, float amount) => Color.FromArgb(
        (int)(background.R + (tint.R - background.R) * amount),
        (int)(background.G + (tint.G - background.G) * amount),
        (int)(background.B + (tint.B - background.B) * amount));

    void InvalidateActiveRows()
    {
        var any = false;
        for (var index = 0; index < items.Count; index++)
        {
            if (IsBusy(items[index]))
            {
                any = true;
                var status = StatusBounds(RowBounds(index));
                if (status.IntersectsWith(ClientRectangle))
                {
                    Invalidate(status);
                }
            }
        }
        spinnerTimer.Enabled = any;
    }

    // Artwork thumbnails, loaded when a row first shows them

    Image? LoadArtwork(Uri? url)
    {
        if (url == null)
        {
            return null;
        }
        if (artwork.TryGetValue(url, out var image))
        {
            return image;
        }
        artwork[url] = null;
        _ = LoadArtworkAsync(url);
        return null;
    }

    async Task LoadArtworkAsync(Uri url)
    {
        try
        {
            var data = await Net.DataAsync(url, CancellationToken.None);
            using var stream = new MemoryStream(data);
            using var original = Image.FromStream(stream);
            var size = ArtworkSize;
            var thumbnail = new Bitmap(size, size);
            using (var g = Graphics.FromImage(thumbnail))
            {
                // Fill the square, cropping the longer side.
                var scale = Math.Max(size / (float)original.Width, size / (float)original.Height);
                var width = original.Width * scale;
                var height = original.Height * scale;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(original, (size - width) / 2, (size - height) / 2, width, height);
            }
            if (IsDisposed)
            {
                thumbnail.Dispose();
                return;
            }
            artwork[url] = thumbnail;
            Invalidate();
        }
        catch (Exception error) when (error is HttpRequestException or TimeoutException or IOException or SCException or ArgumentException or ExternalException)
        {
            // A missing thumbnail is cosmetic: the row keeps its placeholder.
            System.Diagnostics.Debug.WriteLine($"No artwork from {url}: {error.Message}");
        }
    }

    // Mouse

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var (row, region) = HitTest(e.Location);
        if (row != hoveredRow)
        {
            if (hoveredRow >= 0 && hoveredRow < items.Count)
            {
                Invalidate(RowBounds(hoveredRow));
            }
            hoveredRow = row;
            if (row >= 0)
            {
                Invalidate(RowBounds(row));
            }
        }
        var item = row >= 0 ? items[row] : null;
        Cursor = item != null && (region == HitRegion.Link || (region == HitRegion.Status && item.IsSaved)) ? Cursors.Hand : Cursors.Default;
        var tip = item == null ? null : region switch
        {
            HitRegion.Link => $"Open the uploader's buy / download page ({item.PurchaseUrl?.Host}), where a better-quality file is often available.",
            HitRegion.Status when item.IsSaved => "Show in Explorer",
            HitRegion.Text => $"{item.Title}\n{DetailText(item)}",
            _ => null,
        };
        if (tip != shownTip)
        {
            shownTip = tip;
            toolTip.SetToolTip(this, tip);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoveredRow >= 0 && hoveredRow < items.Count)
        {
            Invalidate(RowBounds(hoveredRow));
        }
        hoveredRow = -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus(); // so the mouse wheel scrolls the list
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        var (row, region) = HitTest(e.Location);
        if (row < 0)
        {
            return;
        }
        var item = items[row];
        if (region == HitRegion.Link && item.PurchaseUrl is { } page)
        {
            Shell.OpenWebPage(page);
        }
        else if (region == HitRegion.Status && item.IsSaved && item.FilePath is { } path)
        {
            Shell.ShowInExplorer(path);
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var (row, region) = HitTest(e.Location);
        if (row >= 0 && region == HitRegion.Text && items[row] is { IsSaved: true, FilePath: { } path })
        {
            Shell.ShowInExplorer(path);
        }
    }

    // Scrolling repaints everything: rows are drawn relative to the scroll position.

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            spinnerTimer.Dispose();
            toolTip.Dispose();
            if (fontsFor != null)
            {
                detailFont.Dispose();
                iconFont.Dispose();
            }
            foreach (var image in artwork.Values)
            {
                image?.Dispose();
            }
            artwork.Clear();
        }
        base.Dispose(disposing);
    }
}
