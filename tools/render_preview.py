"""Render exported strip display lists (JSON from the Core test runner) to PNG for a visual check.
Text is drawn in DejaVu Sans Condensed and squeezed to each op's measured width, so the layout
(positions, sizes, lengths) is exactly what the Core produced; glyph shapes on the phone will be Roboto."""
import json, sys, glob, os
import cairocffi as cairo
import qrcode

PX_PER_MM = 12  # preview scale
def render(path, out):
    d = json.load(open(path))
    w_mm = d["tapeWidthMm"]
    pad, gap = 4, 3
    strips = d["strips"]
    W = int((max(s["LengthMm"] for s in strips) + 2*pad) * PX_PER_MM)
    H = int((len(strips)*(w_mm+gap) + 2*pad + 4) * PX_PER_MM)
    surf = cairo.ImageSurface(cairo.FORMAT_RGB24, W, H)
    c = cairo.Context(surf)
    c.set_source_rgb(0.93, 0.93, 0.93); c.paint()
    c.scale(PX_PER_MM, PX_PER_MM)
    c.set_source_rgb(0.2, 0.2, 0.2)
    c.select_font_face("DejaVu Sans", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_NORMAL)
    c.set_font_size(2.2)
    c.move_to(pad, pad + 1)
    c.show_text(f'{d["name"]}: {d["labels"]} labels, {len(strips)} strip(s), {d["printedMm"]:.0f} mm printed, tape {w_mm} mm')
    y0 = pad + 3
    for s in strips:
        c.save(); c.translate(pad, y0)
        c.set_source_rgb(1, 1, 1); c.rectangle(0, 0, s["LengthMm"], w_mm); c.fill()
        c.rectangle(0, 0, s["LengthMm"], w_mm); c.clip()
        c.set_source_rgb(0, 0, 0)
        for o in s["ops"]:
            if o["kind"] == "text":
                c.select_font_face("DejaVu Sans Condensed", cairo.FONT_SLANT_NORMAL,
                                   cairo.FONT_WEIGHT_BOLD if o["Bold"] else cairo.FONT_WEIGHT_NORMAL)
                c.set_font_size(o["FontSizeMm"])
                adv = c.text_extents(o["Text"])[4] or 1
                c.save(); c.translate(o["X"], o["BaselineY"]); c.scale(o["WidthMm"]/adv, 1)
                c.move_to(0, 0); c.show_text(o["Text"]); c.restore()
            elif o["kind"] == "qr":
                q = qrcode.QRCode(border=0, error_correction=qrcode.constants.ERROR_CORRECT_M)
                q.add_data(o["Text"]); q.make(fit=True)
                m = q.get_matrix(); n = len(m); cell = o["SizeMm"]/n
                for r, row in enumerate(m):
                    for k, v in enumerate(row):
                        if v: c.rectangle(o["X"]+k*cell, o["Y"]+r*cell, cell+0.01, cell+0.01)
                c.fill()
            elif o["kind"] == "line":
                c.set_line_width(o["WidthMm"])
                c.set_dash([o["DashMm"], o["DashMm"]] if o["DashMm"] > 0 else [])
                c.move_to(o["X1"], o["Y1"]); c.line_to(o["X2"], o["Y2"]); c.stroke(); c.set_dash([])
        c.restore()
        c.set_source_rgb(0.85, 0.1, 0.1); c.set_line_width(0.3)   # red = printer cut
        for x in (pad, pad + s["LengthMm"]):
            c.move_to(x, y0 - 0.8); c.line_to(x, y0 + w_mm + 0.8); c.stroke()
        y0 += w_mm + gap
    surf.write_to_png(out)

if __name__ == "__main__":
    src, dst = sys.argv[1], sys.argv[2]
    os.makedirs(dst, exist_ok=True)
    for f in sorted(glob.glob(os.path.join(src, "*.json"))):
        render(f, os.path.join(dst, os.path.basename(f)[:-5] + ".png"))
        print("rendered", os.path.basename(f))
