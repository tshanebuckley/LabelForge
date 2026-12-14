using LabelForge.Core.Conditions;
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
        var activeLines = schema.Lines
            .Where((l, i) => IsShown(l.ShowIf, values) && !(l.Toggle && values.HiddenLines.Contains(FieldValues.LineId(schema, i))))
            .ToList();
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

    /// <summary>Template lines → this label's lines: "forEach" lines become one line per item (e.g. per section).</summary>
    private static (List<LineDef> Lines, List<string> Texts) ExpandLines(List<LineDef> templateLines, LabelRecord rec)
    {
        var lines = new List<LineDef>();
        var texts = new List<string>();
        foreach (var l in templateLines)
        {
            if (l.ForEach is null)
            {
                var text = Clean(TemplateString.Render(l.Text, rec.Vars));
                if (text.Length == 0) continue; // e.g. an optional condition that's switched off: no empty row
                lines.Add(l);
                texts.Add(text);
                continue;
            }
            if (!rec.Lists.TryGetValue(l.ForEach, out var items)) continue;
            foreach (var item in items)
            {
                var vars = new Dictionary<string, VarValue>(rec.Vars);
                foreach (var (k, v) in item) vars[k] = v;
                var t = Clean(TemplateString.Render(l.Text, vars));
                if (t.Length == 0) continue;
                lines.Add(l);
                texts.Add(t);
            }
        }
        return (lines, texts);
    }

    // Trim and collapse runs of spaces (a removed optional condition leaves a gap; length is tape).
    private static string Clean(string s) => RecordRenderer.Tidy(s);

    /// <summary>Byte capacity of QR versions 1-25 at error correction level M (ISO/IEC 18004).</summary>
    private static readonly int[] QrCapacityM =
        { 14, 26, 42, 62, 84, 106, 122, 152, 180, 213, 251, 287, 331, 362, 412, 450, 504, 560, 624, 666, 711, 779, 857, 911, 997 };

    /// <summary>
    /// True if a scanner would treat the text as a link: it begins with a URI scheme ("word:"), other than the
    /// real web addresses http(s): that a template might deliberately encode.
    /// </summary>
    public static bool LooksLikeLink(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, "^[A-Za-z][A-Za-z0-9+.-]*:");
        return m.Success && !m.Value.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Module (cell) size in mm for this text in a square of the given size, or null if it won't fit at all.</summary>
    public static double? QrModuleMm(string text, double sizeMm)
    {
        var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
        var version = Array.FindIndex(QrCapacityM, c => c >= bytes) + 1;
        if (version == 0) return null;
        var modules = 17 + 4 * version; // drawn edge to edge; the label margin is the quiet zone
        return sizeMm / modules;
    }

    private LabelLayout LayoutOne(LabelGeometry g, List<LineDef> templateLines, QrDef? qr, LabelRecord rec, double tapeW)
    {
        var layout = new LabelLayout { Index = rec.Index, WidthMm = tapeW };
        var m = g.MarginMm;
        var innerH = tapeW - 2 * m;
        var (lines, texts) = ExpandLines(templateLines, rec);

        // QR block on the left.
        double qrSize = 0, textX = m, qrX = m;
        string? qrText = null;
        if (qr is not null)
        {
            qrText = qr.Content == "all" ? rec.AllData : TemplateString.Render(qr.Text, rec.Vars);
            if (qrText.Length > 0)
            {
                // Edge → QR and QR → text spacing are adjustable; by default both equal the label margin.
                var edge = qr.EdgeMm ?? m;
                var gap = qr.GapMm ?? Math.Max(m, 0.4);
                qrSize = Math.Min(tapeW - 2 * edge, qr.SizeMm ?? tapeW - 2 * edge);
                qrX = edge;
                // Same spacing everywhere: label edge → QR = margin, QR → text = margin (at least 0.4 mm of quiet zone).
                textX = edge + qrSize + (lines.Count > 0 ? gap : 0);
                if (LooksLikeLink(qrText))
                    layout.Warnings.Add($"Label {rec.Index}: the QR text starts like a web address (\"{qrText.Split(':')[0]}:\"); phones will try to open it in a browser. Start it with something other than a word followed by a colon.");
                var module = QrModuleMm(qrText, qrSize);
                if (module is null)
                    layout.Warnings.Add($"Label {rec.Index}: the QR code holds too much text ({System.Text.Encoding.UTF8.GetByteCount(qrText)} bytes) to fit.");
                else if (module < 0.25)
                    layout.Warnings.Add($"Label {rec.Index}: QR cells are only {module:0.00} mm; phones may not scan it. Make the QR code bigger or put less in it.");
            }
        }

        // Share the height between lines by weight.
        var totalWeight = lines.Sum(l => l.Size);
        var sizes = lines.Select(l => totalWeight > 0 ? innerH * l.Size / (totalWeight * g.LineSpacing) : 0).ToList();
        if (sizes.Count > 0 && sizes.Max() > g.MaxFontMm)
        {
            var k = g.MaxFontMm / sizes.Max();
            for (var i = 0; i < sizes.Count; i++) sizes[i] *= k;
        }
        // Per-line size factors (from the Print screen or the template); if the block outgrows the tape, shrink all.
        for (var i = 0; i < sizes.Count; i++) sizes[i] *= lines[i].Scale;
        var block = sizes.Sum(sz => sz * g.LineSpacing);
        if (block > innerH && block > 0)
            for (var i = 0; i < sizes.Count; i++) sizes[i] *= innerH / block;
        var fonts = lines.Select(l => l.Font ?? g.EffectiveFont).ToList();

        // Each line keeps a slot sized before any width-shrinking, so rows stay aligned across labels.
        var shares = sizes.Select(sz => sz * g.LineSpacing).ToList();

        // Text may not run past the max (or fixed) length: shrink lines that would.
        var limitLen = g.LengthMode == "fixed" ? g.FixedLengthMm : g.MaxLengthMm;
        var maxTextW = Math.Max(0, limitLen - m - textX);
        var widths = new double[lines.Count];
        var fullWidths = new double[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var w = _measure.MeasureWidthMm(texts[i], sizes[i], lines[i].Bold, fonts[i]);
            if (w > maxTextW && w > 0)
            {
                var shrunk = sizes[i] * maxTextW / w;
                if (shrunk < g.MinFontMm)
                {
                    layout.Warnings.Add($"Label {rec.Index}: \"{texts[i]}\" doesn't fit in {limitLen:0.#} mm and will be cut off. Shorten it or raise the max length.");
                    shrunk = Math.Min(sizes[i], g.MinFontMm);
                }
                sizes[i] = shrunk;
                w = _measure.MeasureWidthMm(texts[i], sizes[i], lines[i].Bold, fonts[i]);
            }
            if (sizes[i] < g.MinFontMm && texts[i].Length > 0)
                layout.Warnings.Add($"Label {rec.Index}: line {i + 1} is only {sizes[i]:0.0} mm tall; it may be hard to read.");
            fullWidths[i] = w;
            widths[i] = Math.Min(w, maxTextW);
        }

        var contentW = (textX - m) + (widths.Length > 0 ? widths.Max() : 0);
        double length = g.LengthMode == "fixed"
            ? g.FixedLengthMm
            : Math.Clamp(contentW + 2 * m, g.MinLengthMm, g.MaxLengthMm);
        layout.LengthMm = Math.Round(length, 2);

        // Emit ops. Lines are stacked from the top, each centred vertically in its share.
        if (qrText is not null && qrSize > 0) layout.Ops.Add(new QrOp(qrText, qrX, Math.Round((tapeW - qrSize) / 2, 3), qrSize)); // centred across the tape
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
                layout.Ops.Add(new TextOp(texts[i], textX, Math.Round(baseline, 3), Math.Round(sizes[i], 3), lines[i].Bold, fonts[i], Math.Round(widths[i], 3), Math.Round(fullWidths[i], 3)));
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
