using LabelForge.Core.Layout;
using QRCoder;
using SkiaSharp;

namespace LabelForge.App.Services;

/// <summary>Draws strips with SkiaSharp: pure black on white, no anti-aliasing, for a thermal-transfer head.</summary>
public sealed class StripRenderer
{
    /// <summary>Renders a strip at <paramref name="dpi"/>. x runs along the tape, y across it (readable orientation).</summary>
    public SKBitmap Render(Strip strip, double dpi, bool showLabelOutlines = false)
    {
        var pxPerMm = (float)(dpi / 25.4);
        var w = Math.Max(1, (int)Math.Round(strip.LengthMm * pxPerMm));
        var h = Math.Max(1, (int)Math.Round(strip.WidthMm * pxPerMm));
        var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        canvas.Scale(pxPerMm);

        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };

        foreach (var (label, offset) in strip.Labels)
        {
            canvas.Save();
            canvas.Translate((float)offset, 0);
            // Clip each label so over-long text never bleeds into its neighbour.
            canvas.ClipRect(new SKRect(0, 0, (float)label.LengthMm, (float)label.WidthMm));
            foreach (var op in label.Ops)
            {
                // Preview only: lines that get cut off are drawn in red, with a red bar where they're cut.
                if (showLabelOutlines && op is TextOp { IsClipped: true } t)
                {
                    Draw(canvas, op, ClippedPaint, pxPerMm);
                    using var bar = new SKPaint { Color = ClippedPaint.Color, Style = SKPaintStyle.Fill, IsAntialias = true };
                    canvas.DrawRect((float)(label.LengthMm - 0.5), (float)(t.BaselineY - t.FontSizeMm * 0.85), 0.5f, (float)(t.FontSizeMm * 1.05), bar);
                }
                else Draw(canvas, op, paint, pxPerMm);
            }
            canvas.Restore();

            if (showLabelOutlines)
            {
                using var outline = new SKPaint { Color = new SKColor(0, 120, 215), IsStroke = true, StrokeWidth = 0.15f, IsAntialias = true };
                canvas.DrawRect((float)offset, 0, (float)label.LengthMm, (float)label.WidthMm, outline);
            }
        }
        foreach (var op in strip.Ops.OfType<LineOp>()) Draw(canvas, op, paint, pxPerMm);
        return bmp;
    }

    private static readonly SKPaint ClippedPaint = new() { Color = new SKColor(0xC6, 0x28, 0x28), IsAntialias = false, Style = SKPaintStyle.Fill };

    /// <summary>
    /// One label for the full-screen viewer. If text is cut off, the picture continues past the label's end on a
    /// grey background and shows the missing part in red, behind a dashed red line at the cut.
    /// </summary>
    public SKBitmap RenderWithOverflow(LabelLayout label, double dpi)
    {
        var pxPerMm = (float)(dpi / 25.4);
        var clipped = label.Ops.OfType<TextOp>().Where(t => t.IsClipped).ToList();
        var extent = clipped.Count == 0 ? label.LengthMm : Math.Max(label.LengthMm, clipped.Max(t => t.X + t.FullWidthMm) + 1);
        var w = Math.Max(1, (int)Math.Round(extent * pxPerMm));
        var h = Math.Max(1, (int)Math.Round(label.WidthMm * pxPerMm));
        var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(0xE6, 0xE6, 0xE6));
        canvas.Scale(pxPerMm);
        using var white = new SKPaint { Color = SKColors.White };
        canvas.DrawRect(0, 0, (float)label.LengthMm, (float)label.WidthMm, white);

        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, (float)label.LengthMm, (float)label.WidthMm));
        foreach (var op in label.Ops) Draw(canvas, op, paint, pxPerMm);
        canvas.Restore();

        if (clipped.Count > 0)
        {
            canvas.Save();
            canvas.ClipRect(new SKRect((float)label.LengthMm, 0, (float)extent, (float)label.WidthMm));
            foreach (var t in clipped) Draw(canvas, t with { WidthMm = t.FullWidthMm }, ClippedPaint, pxPerMm);
            canvas.Restore();
            using var cut = new SKPaint { Color = ClippedPaint.Color, IsStroke = true, StrokeWidth = 0.2f, IsAntialias = true,
                                          PathEffect = SKPathEffect.CreateDash(new[] { 0.6f, 0.4f }, 0) };
            canvas.DrawLine((float)label.LengthMm, 0, (float)label.LengthMm, (float)label.WidthMm, cut);
        }
        return bmp;
    }

    private static void Draw(SKCanvas canvas, DrawOp op, SKPaint paint, float pxPerMm)
    {
        switch (op)
        {
            case TextOp t:
                // Draw at real device-pixel size: glyph spacing at a tiny nominal size, scaled up, comes out uneven.
                canvas.Save();
                canvas.Scale(1 / pxPerMm);
                using (var font = LabelFonts.CreateFont(t.Bold, t.Font, (float)(t.FontSizeMm * pxPerMm)))
                {
                    font.Edging = SKFontEdging.Alias;
                    canvas.DrawText(t.Text, (float)(t.X * pxPerMm), (float)(t.BaselineY * pxPerMm), SKTextAlign.Left, font, paint);
                }
                canvas.Restore();
                break;

            case QrOp q:
                DrawQr(canvas, q, paint, pxPerMm);
                break;

            case LineOp l:
                using (var stroke = new SKPaint { Color = SKColors.Black, IsStroke = true, StrokeWidth = (float)l.WidthMm, IsAntialias = false })
                {
                    if (l.DashMm > 0) stroke.PathEffect = SKPathEffect.CreateDash(new[] { (float)l.DashMm, (float)l.DashMm }, 0);
                    canvas.DrawLine((float)l.X1, (float)l.Y1, (float)l.X2, (float)l.Y2, stroke);
                }
                break;
        }
    }

    /// <summary>
    /// Draws a QR code with whole-pixel modules (crisp edges scan far better on thermal prints). The symbol starts
    /// exactly at the box's left edge, so the label margin is the same with or without a QR code; any leftover from
    /// rounding to whole pixels is split above and below. The blank label margin serves as the quiet zone.
    /// </summary>
    private static void DrawQr(SKCanvas canvas, QrOp q, SKPaint paint, float pxPerMm)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(q.Text, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;            // includes a 4-module quiet zone on each side
        const int qz = 4;
        var n = matrix.Count - 2 * qz;
        var sizePx = (int)Math.Floor(q.SizeMm * pxPerMm);
        var cellPx = Math.Max(1, sizePx / n);
        var offsetY = (sizePx - cellPx * n) / 2;

        canvas.Save();
        canvas.Translate((float)q.X, (float)q.Y);
        canvas.Scale(1 / pxPerMm);                 // work in device pixels
        for (var r = 0; r < n; r++)
        for (var c = 0; c < n; c++)
            if (matrix[r + qz][c + qz])
                canvas.DrawRect(c * cellPx, offsetY + r * cellPx, cellPx, cellPx, paint);
        canvas.Restore();
    }

    /// <summary>Rotates a bitmap by 0/90/180/270 degrees clockwise.</summary>
    public static SKBitmap Rotate(SKBitmap src, int degrees)
    {
        degrees = ((degrees % 360) + 360) % 360;
        if (degrees == 0) return src.Copy();
        var swap = degrees is 90 or 270;
        var dst = new SKBitmap(swap ? src.Height : src.Width, swap ? src.Width : src.Height, src.ColorType, src.AlphaType);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.White);
        canvas.Translate(dst.Width / 2f, dst.Height / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-src.Width / 2f, -src.Height / 2f);
        canvas.DrawBitmap(src, 0, 0);
        return dst;
    }

    /// <summary>
    /// How the image sent to the printer is coded. Brady's SDK turns images into dots by its own rules, and a
    /// printer that prints only a black block is the classic sign that those rules read the image differently.
    /// </summary>
    public static class ImageStyles
    {
        /// <summary>Black on white (opaque), as rendered.</summary>
        public const string Standard = "standard";
        /// <summary>Strictly two colours: every pixel pure black or pure white.</summary>
        public const string Mono = "mono";
        /// <summary>Black ink on a transparent background (for software that prints every opaque pixel).</summary>
        public const string Transparent = "transparent";
        /// <summary>White on black: a diagnostic for software that prints the light parts.</summary>
        public const string Inverted = "inverted";
        public static readonly (string Value, string Label)[] All =
        {
            (Standard, "Black on white (standard)"),
            (Mono, "Pure black and white (no grey)"),
            (Transparent, "Black on transparent"),
            (Inverted, "Inverted (white on black) – for testing"),
        };
    }

    /// <summary>The image in the chosen <see cref="ImageStyles"/> coding (a new bitmap; the source is untouched).</summary>
    public static SKBitmap Finish(SKBitmap src, string? style)
    {
        style ??= ImageStyles.Standard;
        if (style == ImageStyles.Standard) return src.Copy();
        var alpha = style == ImageStyles.Transparent ? SKAlphaType.Unpremul : SKAlphaType.Opaque;
        var dst = new SKBitmap(new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, alpha));
        var pixels = src.Pixels;
        for (var i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            // Ink where the pixel is dark (anything clearly darker than mid-grey counts).
            var ink = c.Alpha > 127 && (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000 < 160;
            pixels[i] = style switch
            {
                ImageStyles.Transparent => ink ? SKColors.Black : new SKColor(255, 255, 255, 0),
                ImageStyles.Inverted => ink ? SKColors.White : SKColors.Black,
                _ => ink ? SKColors.Black : SKColors.White,
            };
        }
        dst.Pixels = pixels;
        return dst;
    }

    /// <summary>Share of an image (PNG etc.) that would print as ink: opaque and dark. Null if it can't be read.</summary>
    public static double? InkShare(byte[] image)
    {
        try
        {
            using var codec = SKCodec.Create(new SKMemoryStream(image));
            if (codec is null) return null;
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var bmp = new SKBitmap(info);
            if (codec.GetPixels(info, bmp.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
            var px = bmp.Pixels;
            if (px.Length == 0) return null;
            var ink = 0;
            foreach (var c in px)
                if (c.Alpha > 127 && (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000 < 128) ink++;
            return ink / (double)px.Length;
        }
        catch { return null; }
    }

    public static byte[] ToPng(SKBitmap bmp)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
