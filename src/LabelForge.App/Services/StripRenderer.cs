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
            foreach (var op in label.Ops) Draw(canvas, op, paint, pxPerMm);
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

    public static byte[] ToPng(SKBitmap bmp)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
