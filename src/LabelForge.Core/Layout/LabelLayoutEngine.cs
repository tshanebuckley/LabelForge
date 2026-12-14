using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;
using LabelForge.Core.Text;

namespace LabelForge.Core.Layout;

/// <summary>
/// Lays out each label so it uses as little tape as possible:
/// text fills the tape width (lines share it by their size weights), and the label is only
/// as long as its widest line plus margins, clamped to the template's min/max length.
/// </summary>
public sealed class LabelLayoutEngine
{
    /// <summary>Baseline position within a line box, as a fraction of em size (typical sans-serif).</summary>
    public const double BaselineRatio = 0.80;

    private readonly ITextMeasurer _measure;

    public LabelLayoutEngine(ITextMeasurer measurer) => _measure = measurer;

    public List<LabelLayout> LayoutAll(LabelSchema schema, IReadOnlyList<LabelRecord> labels, FieldValues values, double tapeWidthMm)
    {
        var g = schema.Label;
        var activeLines = schema.Lines.Where(l => IsShown(l.ShowIf, values)).ToList();
        var qr = schema.Qr is { } q && IsShown(q.ShowIf, values) ? q : null;

        var layouts = labels.Select(l => LayoutOne(g, activeLines, qr, l, tapeWidthMm)).ToList();

        if (g.UniformLength && g.LengthMode == "auto" && layouts.Count > 1)
        {
            var max = layouts.Max(l => l.LengthMm);
            foreach (var l in layouts) Realign(l, max);
        }
        return layouts;
    }

    private static bool IsShown(string? showIf, FieldValues values) => showIf is null || values[showIf] is true;

    private LabelLayout LayoutOne(LabelGeometry g, List<LineDef> lines, QrDef? qr, LabelRecord rec, double tapeW)
    {
        var layout = new LabelLayout { Index = rec.Index, WidthMm = tapeW };
        var m = g.MarginMm;
        var innerH = tapeW - 2 * m;

        // QR block on the left uses the full inner height.
        double qrSize = 0, textX = m;
        string? qrText = null;
        if (qr is not null)
        {
            qrText = TemplateString.Render(qr.Text, rec.Vars);
            if (qrText.Length > 0)
            {
                qrSize = innerH;
                textX = m + qrSize + (lines.Count > 0 ? Math.Max(m, 0.8) : 0);
            }
        }

        // Share the height between lines by weight.
        var totalWeight = lines.Sum(l => l.Size);
        // Trim and collapse runs of spaces (a removed optional condition leaves a gap; length is tape).
        var texts = lines.Select(l => System.Text.RegularExpressions.Regex.Replace(TemplateString.Render(l.Text, rec.Vars), " {2,}", " ").Trim()).ToList();
        var sizes = lines.Select(l => totalWeight > 0 ? innerH * l.Size / (totalWeight * g.LineSpacing) : 0).ToList();
        if (sizes.Count > 0 && sizes.Max() > g.MaxFontMm)
        {
            var k = g.MaxFontMm / sizes.Max();
            for (var i = 0; i < sizes.Count; i++) sizes[i] *= k;
        }
        // Each line keeps a slot sized before any width-shrinking, so rows stay aligned across labels.
        var shares = sizes.Select(sz => sz * g.LineSpacing).ToList();

        // Text may not run past the max (or fixed) length: shrink lines that would.
        var limitLen = g.LengthMode == "fixed" ? g.FixedLengthMm : g.MaxLengthMm;
        var maxTextW = Math.Max(0, limitLen - m - textX);
        var widths = new double[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var w = _measure.MeasureWidthMm(texts[i], sizes[i], lines[i].Bold, g.Condensed);
            if (w > maxTextW && w > 0)
            {
                var shrunk = sizes[i] * maxTextW / w;
                if (shrunk < g.MinFontMm)
                {
                    layout.Warnings.Add($"Label {rec.Index}: \"{texts[i]}\" doesn't fit in {limitLen:0.#} mm and will be cut off. Shorten it or raise the max length.");
                    shrunk = Math.Min(sizes[i], g.MinFontMm);
                }
                sizes[i] = shrunk;
                w = _measure.MeasureWidthMm(texts[i], sizes[i], lines[i].Bold, g.Condensed);
            }
            if (sizes[i] < g.MinFontMm && texts[i].Length > 0)
                layout.Warnings.Add($"Label {rec.Index}: line {i + 1} is only {sizes[i]:0.0} mm tall; it may be hard to read.");
            widths[i] = Math.Min(w, maxTextW);
        }

        var contentW = (textX - m) + (widths.Length > 0 ? widths.Max() : 0);
        double length = g.LengthMode == "fixed"
            ? g.FixedLengthMm
            : Math.Clamp(contentW + 2 * m, g.MinLengthMm, g.MaxLengthMm);
        layout.LengthMm = Math.Round(length, 2);

        // Emit ops. Lines are stacked from the top, each centred vertically in its share.
        if (qrText is not null && qrSize > 0) layout.Ops.Add(new QrOp(qrText, m, m, qrSize));
        var y = m + (innerH - shares.Sum()) / 2;
        for (var i = 0; i < lines.Count; i++)
        {
            var share = shares[i];
            var lineBox = sizes[i] * g.LineSpacing;
            var top = y + (share - lineBox) / 2;
            var baseline = top + (lineBox - sizes[i]) / 2 + sizes[i] * BaselineRatio;
            if (texts[i].Length > 0)
            {
                layout.TextAligns.Add((layout.Ops.Count, lines[i].Align));
                layout.Ops.Add(new TextOp(texts[i], textX, Math.Round(baseline, 3), Math.Round(sizes[i], 3), lines[i].Bold, g.Condensed, Math.Round(widths[i], 3)));
            }
            y += share;
        }
        layout.ContentStartX = textX;
        layout.Margin = m;
        AlignText(layout);
        return layout;
    }

    /// <summary>Positions each text op horizontally between the content start and the label's right margin.</summary>
    private static void AlignText(LabelLayout layout)
    {
        var areaW = layout.LengthMm - layout.Margin - layout.ContentStartX;
        foreach (var (opIndex, align) in layout.TextAligns)
        {
            var op = (TextOp)layout.Ops[opIndex];
            var x = align switch
            {
                "center" => layout.ContentStartX + Math.Max(0, (areaW - op.WidthMm) / 2),
                "right" => layout.ContentStartX + Math.Max(0, areaW - op.WidthMm),
                _ => layout.ContentStartX,
            };
            layout.Ops[opIndex] = op with { X = Math.Round(x, 3) };
        }
    }

    private static void Realign(LabelLayout layout, double newLength)
    {
        layout.LengthMm = newLength;
        AlignText(layout);
    }
}
