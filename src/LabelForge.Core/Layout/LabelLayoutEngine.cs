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

    public List<LabelLayout> LayoutAll(LabelSchema schema, IReadOnlyList<LabelRecord> labels, FieldValues values, double tapeWidthMm, PrinterLimits? limits = null)
    {
        _limits = limits ?? PrinterLimits.Default;
        var g = schema.Label;
        var activeLines = schema.Lines
            .Where((l, i) => IsShown(l.ShowIf, values) && !(l.Toggle && values.HiddenLines.Contains(FieldValues.LineId(schema, i))))
            .ToList();
        var qr = schema.Qr is { } q && IsShown(q.ShowIf, values) ? q : null;

        var layouts = labels.Select(l => LayoutOne(g, activeLines, qr, l, tapeWidthMm, null)).ToList();

        // "Automatic" QR placement is one decision for the batch: if any label needs the QR code on its own piece,
        // all of them get it, so the slides match and are cut the same way.
        if (qr?.EffectivePlacement == QrDef.Placements.Auto && layouts.Any(l => l.QrPieceMm > 0) && layouts.Any(l => l.QrPieceMm == 0 && l.Ops.OfType<QrOp>().Any()))
            layouts = labels.Select(l => LayoutOne(g, activeLines, qr, l, tapeWidthMm, QrDef.Placements.Separate)).ToList();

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

    /// <summary>Smallest reliable QR cell: 3 whole dots at 300 dpi (cells are drawn in whole dots).</summary>
    public const double MinCellMm = 0.255;

    /// <summary>Module (cell) size in mm for this text in a square of the given size, or null if it won't fit at all.</summary>
    public static double? QrModuleMm(string text, double sizeMm)
    {
        var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
        var version = Array.FindIndex(QrCapacityM, c => c >= bytes) + 1;
        if (version == 0) return null;
        var modules = 17 + 4 * version; // drawn edge to edge; the label margin is the quiet zone
        return sizeMm / modules;
    }

    private PrinterLimits _limits = PrinterLimits.Default;

    private LabelLayout LayoutOne(LabelGeometry g, List<LineDef> templateLines, QrDef? qr, LabelRecord rec, double tapeW, string? placementOverride)
    {
        var (lines, texts) = ExpandLines(templateLines, rec);
        string? qrText = null;
        if (qr is not null)
        {
            qrText = qr.Content switch
            {
                QrDef.Contents.All => rec.AllData,
                QrDef.Contents.Link => rec.Link ?? rec.AllData, // no address yet: size it like the details it stands for
                QrDef.Contents.Code => rec.Code ?? rec.AllData, // nothing has a code here: size it like the details
                _ => TemplateString.Render(qr.Text, rec.Vars),
            };
            if (qrText.Length == 0) qrText = null;
        }
        if (qrText is null || qr is null) return LayoutWith(g, lines, texts, null, null, rec, tapeW, separate: false);
        // Nothing to print beside the code: a separate piece would only add a blank label.
        if (lines.Count == 0) return LayoutWith(g, lines, texts, qr, qrText, rec, tapeW, separate: false);

        switch (placementOverride ?? qr.EffectivePlacement)
        {
            case QrDef.Placements.Separate:
                var sep = LayoutWith(g, lines, texts, qr, qrText, rec, tapeW, separate: true);
                if (placementOverride is not null)
                    sep.Notes.Add("The text doesn't fit beside the QR code, so the QR code is printed on its own piece: cut at the dashed line and stick it on the other side of the slide.");
                return sep;
            case QrDef.Placements.Auto:
                // Beside the text unless a line gets cut off there: the own piece only adds width, so text that's
                // small for lack of height (many lines) stays beside the code.
                var inline = LayoutWith(g, lines, texts, qr, qrText, rec, tapeW, separate: false);
                if (!inline.Ops.OfType<TextOp>().Any(t => t.IsClipped)) return inline;
                var split = LayoutWith(g, lines, texts, qr, qrText, rec, tapeW, separate: true);
                split.Notes.Add("The text doesn't fit beside the QR code, so the QR code is printed on its own piece: cut at the dashed line and stick it on the other side of the slide.");
                return split;
            default:
                var l = LayoutWith(g, lines, texts, qr, qrText, rec, tapeW, separate: false);
                if (l.Ops.OfType<TextOp>().Any(t => t.IsClipped))
                    l.Warnings.Add($"Label {rec.Index}: the text doesn't fit beside the QR code. Under the QR code switch (On the label), set \"Where the QR code goes\" to its own piece, or make the QR code smaller.");
                return l;
        }
    }

    /// <summary>
    /// QR size: fixed, or automatic (cells of <see cref="QrDef.CellMm"/>, default 4 printer dots), at most the printable
    /// height inside the edges.
    /// </summary>
    public static double QrSizeFor(QrDef qr, string text, double maxSize, PrinterLimits? limits = null)
    {
        limits ??= PrinterLimits.Default;
        if (qr.SizeMm is double fixedSize) return Math.Min(maxSize, fixedSize);
        var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
        var version = Array.FindIndex(QrCapacityM, c => c >= bytes) + 1;
        if (version == 0) return maxSize;
        var modules = 17 + 4 * version;
        var target = Math.Round(modules * (qr.CellMm ?? limits.TargetCellMm), 2);
        if (target <= maxSize) return target;
        // Too big for the tape: cells are printed in whole dots, so a code of maxSize prints with the largest whole
        // number of dots that fits anyway. Size it to exactly that and give the rest to the text.
        var dots = (int)Math.Floor(maxSize / (modules * limits.DotMm) + 1e-6);
        return dots >= 3 ? Math.Min(maxSize, Math.Ceiling(modules * dots * limits.DotMm * 100 - 1e-6) / 100) : maxSize;
    }

    /// <summary>Whole printer dots per QR cell for this code at this size (cells are drawn in whole dots).</summary>
    public static int QrDotsPerCell(string text, double sizeMm, PrinterLimits limits)
    {
        var module = QrModuleMm(text, sizeMm);
        return module is null ? 0 : (int)Math.Floor(module.Value / limits.DotMm + 1e-6);
    }

    private LabelLayout LayoutWith(LabelGeometry g, List<LineDef> lines, List<string> texts, QrDef? qr, string? qrText,
                                   LabelRecord rec, double tapeW, bool separate)
    {
        var layout = new LabelLayout { Index = rec.Index, WidthMm = tapeW };
        var m = g.MarginMm;
        // Across the tape, keep inside what the print head covers (e.g. the middle 15.75 mm of 19 mm tape on the M211).
        var dead = _limits.PrintableWidthMm is double pw && pw < tapeW ? (tapeW - pw) / 2 : 0;
        var my = Math.Max(m, dead + 0.3);
        if (dead == 0) my = m;
        var innerH = tapeW - 2 * my;

        // QR block at the start of the label. Inline: beside the text. Separate: its own piece, ending in a cut line;
        // the text then starts a fresh label with its own margins and gets the whole length.
        double qrSize = 0, textX = m, qrX = m, piece = 0;
        if (qr is not null && qrText is not null)
        {
            var edge = qr.EdgeMm ?? m;
            var gap = qr.GapMm ?? Math.Max(m, 0.4);
            qrSize = QrSizeFor(qr, qrText, tapeW - 2 * Math.Max(edge, dead), _limits);
            qrX = edge;
            if (separate)
            {
                piece = edge + qrSize + edge;
                textX = piece + m;
            }
            else textX = edge + qrSize + (lines.Count > 0 ? gap : 0);
            if (LooksLikeLink(qrText))
                layout.Warnings.Add($"Label {rec.Index}: the QR text starts like a web address (\"{qrText.Split(':')[0]}:\"); phones will try to open it in a browser. Start it with something other than a word followed by a colon.");
            var module = QrModuleMm(qrText, qrSize);
            if (module is null)
                layout.Warnings.Add($"Label {rec.Index}: the QR code holds too much text ({System.Text.Encoding.UTF8.GetByteCount(qrText)} bytes) to fit.");
            else if (QrDotsPerCell(qrText, qrSize, _limits) < 3)
                layout.Warnings.Add($"Label {rec.Index}: QR cells are only {QrDotsPerCell(qrText, qrSize, _limits)} printer dot(s) ({module:0.00} mm at {_limits.Dpi} dpi); phones may not scan it. Put less in the code (switch it to the template's short QR text, or switch off conditions), or use wider tape.");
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

        // Text may not run past the max (or fixed) length (for a separate QR piece: of the text part): shrink lines
        // that would, down to the smallest text size; below that they're cut off.
        var limitLen = g.LengthMode == "fixed" ? g.FixedLengthMm : g.MaxLengthMm;
        var maxTextW = Math.Max(0, piece + limitLen - m - textX);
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
                    if (qr is null || separate)
                        layout.Warnings.Add($"Label {rec.Index}: \"{texts[i]}\" doesn't fit in {limitLen:0.#} mm and will be cut off. Shorten it or raise the max length.");
                    shrunk = Math.Min(sizes[i], g.MinFontMm);
                }
                sizes[i] = shrunk;
                w = _measure.MeasureWidthMm(texts[i], sizes[i], lines[i].Bold, fonts[i]);
            }
            if (sizes[i] < g.MinFontMm && texts[i].Length > 0)
            {
                layout.TextTooSmall = true;
                layout.Warnings.Add($"Label {rec.Index}: line {i + 1} is only {sizes[i]:0.0} mm tall; it may be hard to read.");
            }
            fullWidths[i] = w;
            widths[i] = Math.Min(w, maxTextW);
        }

        var contentW = (textX - piece - m) + (widths.Length > 0 ? widths.Max() : 0);
        double textPart = g.LengthMode == "fixed"
            ? g.FixedLengthMm
            : Math.Clamp(contentW + 2 * m, g.MinLengthMm, g.MaxLengthMm);
        layout.LengthMm = Math.Round(piece + textPart, 2);

        // Emit ops. Lines are stacked from the top, each centred vertically in its share.
        if (qrText is not null && qrSize > 0) layout.Ops.Add(new QrOp(qrText, qrX, Math.Round((tapeW - qrSize) / 2, 3), qrSize)); // centred across the tape
        if (piece > 0)
        {
            // Where to cut the QR code off: a dashed line across the tape with solid ticks at both edges.
            layout.Ops.Add(new LineOp(piece, 0, piece, tapeW, 0.15, DashMm: 0.6));
            // Ticks inside the band the printer prints (on the M211 the outer 1.5 mm of each edge never prints).
            layout.Ops.Add(new LineOp(piece, dead, piece, dead + 1.2, 0.25));
            layout.Ops.Add(new LineOp(piece, tapeW - dead - 1.2, piece, tapeW - dead, 0.25));
            layout.QrPieceMm = Math.Round(piece, 2);
        }
        var y = my + (innerH - shares.Sum()) / 2;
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
