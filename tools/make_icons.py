# -*- coding: utf-8 -*-
"""
Ribbon icons and the AVA Tools logo for the Navisworks plugin, in the Design Sync palette
(Design Sync\\revit\\design_tokens.py). Drawn at 8x and downsampled, so edges stay clean at 16 and 32 px.
Usage: python tools/make_icons.py   ->  bundle/Contents/Images/*.png, AvaTools.ico
"""
import os
from PIL import Image, ImageDraw

RED = (0xC7, 0x0D, 0x19, 255)        # BRAND_500 corporate red
DEEP = (0x8F, 0x0A, 0x12, 255)       # BRAND_700
INK = (0x3A, 0x3A, 0x41, 255)        # NEUTRAL_700 outlines (visible on light and dark ribbons)
GRID = (0x9D, 0x9D, 0xA6, 255)       # NEUTRAL_400
GRID_DARK = (0x71, 0x71, 0x7A, 255)  # NEUTRAL_500
WHITE = (0xFF, 0xFF, 0xFF, 255)
S = 8                                # supersampling factor

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "bundle", "Contents", "Images")


def canvas(px):
    return Image.new("RGBA", (px * S, px * S), (0, 0, 0, 0))


def finish(img, px):
    return img.resize((px, px), Image.LANCZOS)


def sheet(px):
    """Export Category Parameters: a worksheet - red header row, grid, one red 'category' column."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    x0, y0, x1, y1 = 3 * u, 4 * u, 29 * u, 28 * u
    d.rounded_rectangle([x0, y0, x1, y1], radius=2 * u, fill=WHITE, outline=INK, width=int(2 * u))
    d.rectangle([x0 + u, y0 + u, x1 - u, y0 + 7 * u], fill=RED)                       # header band
    for gy in (13, 18, 23):                                                            # rows
        d.line([x0 + u, gy * u, x1 - u, gy * u], fill=GRID, width=int(1.4 * u))
    for gx in (12, 20):                                                                # columns
        d.line([gx * u, y0 + 7 * u, gx * u, y1 - u], fill=GRID, width=int(1.4 * u))
    d.rectangle([x0 + 2 * u, 9 * u, 10.5 * u, 11.5 * u], fill=DEEP)                    # category cells
    d.rectangle([x0 + 2 * u, 14.5 * u, 10.5 * u, 16.8 * u], fill=DEEP)
    d.rectangle([x0 + 2 * u, 19.5 * u, 10.5 * u, 21.8 * u], fill=DEEP)
    return finish(im, px)


def tree(px):
    """Export Selection Tree: a tree list on a white card - red root, child, indented grandchild, child."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    d.rounded_rectangle([2 * u, 3 * u, 30 * u, 29 * u], radius=2 * u, fill=WHITE, outline=INK, width=int(2 * u))
    w = int(1.8 * u)
    d.line([8 * u, 10 * u, 8 * u, 25.5 * u], fill=GRID_DARK, width=w)              # trunk
    d.line([8 * u, 14 * u, 12 * u, 14 * u], fill=GRID_DARK, width=w)               # -> child 1
    d.line([15 * u, 16 * u, 15 * u, 20 * u], fill=GRID_DARK, width=w)              # child 1 -> grandchild
    d.line([15 * u, 20 * u, 18 * u, 20 * u], fill=GRID_DARK, width=w)
    d.line([8 * u, 25.5 * u, 12 * u, 25.5 * u], fill=GRID_DARK, width=w)           # -> child 2
    d.rounded_rectangle([5 * u, 6 * u, 15 * u, 10.5 * u], radius=1 * u, fill=RED)               # root
    d.rounded_rectangle([12 * u, 12 * u, 24 * u, 16 * u], radius=1 * u, fill=INK)                # child 1
    d.rounded_rectangle([18 * u, 18 * u, 27 * u, 22 * u], radius=1 * u, fill=GRID_DARK)          # grandchild
    d.rounded_rectangle([12 * u, 23.5 * u, 24 * u, 27.5 * u], radius=1 * u, fill=INK)            # child 2
    return finish(im, px)


def datalink(px):
    """DataTools Link Table: a worksheet (red header) joined to the model by a chain link."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    d.rounded_rectangle([2 * u, 2 * u, 22 * u, 22 * u], radius=2 * u, fill=WHITE, outline=INK, width=int(2 * u))
    d.rectangle([3 * u, 3 * u, 21 * u, 8 * u], fill=RED)
    for gy in (12.5, 17):
        d.line([3 * u, gy * u, 21 * u, gy * u], fill=GRID, width=int(1.4 * u))
    d.line([10 * u, 8 * u, 10 * u, 21 * u], fill=GRID, width=int(1.4 * u))
    # chain link: two overlapping rounded links (white halo keeps them readable over the card and on dark ribbons);
    # the left link is redrawn over the right one's left half so they look interlocked
    links = ([8 * u, 16 * u, 22 * u, 25 * u], [16 * u, 21 * u, 30 * u, 30 * u])
    for box in links:
        d.rounded_rectangle(box, radius=4.5 * u, outline=WHITE, width=int(5 * u))
    for box in links:
        d.rounded_rectangle(box, radius=4.5 * u, outline=DEEP, width=int(2.8 * u))
    d.rounded_rectangle(links[0], radius=4.5 * u, outline=WHITE, width=int(5 * u))
    d.rounded_rectangle(links[0], radius=4.5 * u, outline=RED, width=int(2.8 * u))
    d.line([18.5 * u, 23.4 * u, 22 * u, 23.4 * u], fill=DEEP, width=int(2.8 * u))     # right link passes over here
    return finish(im, px)


def colorcat(px):
    """Colour by Category: a white card with four colour swatches (red first), each with a category bar."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    d.rounded_rectangle([2 * u, 2 * u, 30 * u, 30 * u], radius=2 * u, fill=WHITE, outline=INK, width=int(2 * u))
    swatches = (RED, (0x1E, 0x9E, 0x5A, 255), (0x2E, 0x7B, 0xE0, 255), (0xE2, 0xA3, 0x2D, 255))   # Design Sync brand / success / info / warning 500
    for k, col in enumerate(swatches):
        y = 5 + k * 6
        d.rounded_rectangle([5 * u, y * u, 12 * u, (y + 4.5) * u], radius=1 * u, fill=col)
        d.rounded_rectangle([14.5 * u, (y + 1.3) * u, 27 * u, (y + 3.2) * u], radius=0.8 * u, fill=GRID_DARK)
    return finish(im, px)


def transparency(px):
    """Transparency: a solid red square behind a see-through square on a checkerboard (the usual transparency sign)."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    d.rounded_rectangle([2 * u, 2 * u, 20 * u, 20 * u], radius=2 * u, fill=RED, outline=INK, width=int(2 * u))     # solid
    front = [11 * u, 11 * u, 30 * u, 30 * u]
    d.rounded_rectangle(front, radius=2 * u, fill=WHITE)
    cell = 19 * u / 4.0                                                                                             # checkerboard
    for i in range(4):
        for j in range(4):
            if (i + j) % 2 == 0:
                d.rectangle([front[0] + i * cell, front[1] + j * cell, front[0] + (i + 1) * cell, front[1] + (j + 1) * cell], fill=(0xC9, 0xC9, 0xCF, 255))
    overlay = Image.new("RGBA", im.size, (0, 0, 0, 0)); od = ImageDraw.Draw(overlay)
    od.rectangle([11 * u, 11 * u, 20 * u, 20 * u], fill=(0xC7, 0x0D, 0x19, 120))                                     # red seen through
    im.alpha_composite(overlay); d = ImageDraw.Draw(im)
    d.rounded_rectangle(front, radius=2 * u, outline=INK, width=int(2 * u))
    return finish(im, px)


def exportifc(px):
    """Export to IFC: an isometric box (the model) with a red arrow leaving it."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    top = [(4 * u, 10 * u), (13 * u, 5 * u), (22 * u, 10 * u), (13 * u, 15 * u)]
    left = [(4 * u, 10 * u), (13 * u, 15 * u), (13 * u, 27 * u), (4 * u, 22 * u)]
    right = [(13 * u, 15 * u), (22 * u, 10 * u), (22 * u, 22 * u), (13 * u, 27 * u)]
    d.polygon(left, fill=(0xE2, 0xE2, 0xE5, 255)); d.polygon(right, fill=(0xB8, 0xB8, 0xBF, 255)); d.polygon(top, fill=WHITE)
    for poly in (top, left, right):
        d.line(poly + [poly[0]], fill=INK, width=int(1.8 * u), joint="curve")
    # arrow out to the right (white halo first, so it reads over the box and on dark ribbons)
    for col, w in ((WHITE, 6.5), (RED, 3.2)):
        d.line([(16 * u, 21 * u), (27 * u, 21 * u)], fill=col, width=int(w * u))
    d.polygon([(30.5 * u, 21 * u), (24.5 * u, 15.5 * u), (24.5 * u, 26.5 * u)], fill=WHITE)
    d.polygon([(29.5 * u, 21 * u), (25.5 * u, 17.3 * u), (25.5 * u, 24.7 * u)], fill=RED)
    return finish(im, px)


def exportdwg(px):
    """Export to DWG / DXF: a drawing sheet with a folded corner and a red 3D wireframe box (CAD lines, not a solid)."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    sheet_ = [(4 * u, 2 * u), (21 * u, 2 * u), (28 * u, 9 * u), (28 * u, 30 * u), (4 * u, 30 * u)]
    d.polygon(sheet_, fill=WHITE)
    d.line(sheet_ + [sheet_[0]], fill=INK, width=int(2 * u), joint="curve")
    d.polygon([(21 * u, 2 * u), (21 * u, 9 * u), (28 * u, 9 * u)], fill=(0xE2, 0xE2, 0xE5, 255))
    d.line([(21 * u, 2 * u), (21 * u, 9 * u), (28 * u, 9 * u)], fill=INK, width=int(1.6 * u))
    # wireframe box: front square and the one behind it, joined at the corners
    f = [(8 * u, 15 * u), (18 * u, 15 * u), (18 * u, 26 * u), (8 * u, 26 * u)]
    b = [(x + 5 * u, y - 4 * u) for x, y in f]
    w = int(1.9 * u)
    for poly in (b, f):
        d.line(poly + [poly[0]], fill=RED if poly is f else DEEP, width=w, joint="curve")
    for p0, p1 in zip(f, b):
        d.line([p0, p1], fill=DEEP, width=w)
    return finish(im, px)


def browser(px):
    """Properties Browser: a property panel (red tab bar, property / value rows) with a magnifier."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    d.rounded_rectangle([2 * u, 2 * u, 26 * u, 28 * u], radius=2 * u, fill=WHITE, outline=INK, width=int(2 * u))
    d.rectangle([3 * u, 3 * u, 25 * u, 8 * u], fill=RED)                                 # tab header
    for y in (11, 16, 21):
        d.rounded_rectangle([5 * u, y * u, 11 * u, (y + 2.4) * u], radius=0.8 * u, fill=INK)          # property
        d.rounded_rectangle([13 * u, y * u, 22 * u, (y + 2.4) * u], radius=0.8 * u, fill=GRID_DARK)   # value
    # magnifier: white halo, deep-red ring, handle
    d.line([24 * u, 24 * u, 29.5 * u, 29.5 * u], fill=WHITE, width=int(5.5 * u))
    d.ellipse([14.5 * u, 14.5 * u, 26.5 * u, 26.5 * u], outline=WHITE, width=int(5 * u))
    d.line([24 * u, 24 * u, 29.5 * u, 29.5 * u], fill=DEEP, width=int(3 * u))
    d.ellipse([15.5 * u, 15.5 * u, 25.5 * u, 25.5 * u], fill=(255, 255, 255, 230), outline=DEEP, width=int(2.6 * u))
    return finish(im, px)


def logo(px):
    """AVA Tools logo: corporate-red rounded square, white 'A' monogram with a tool-bar underline."""
    im = canvas(px); d = ImageDraw.Draw(im); u = px * S / 32.0
    d.rounded_rectangle([1 * u, 1 * u, 31 * u, 31 * u], radius=6 * u, fill=RED)
    d.polygon([(16 * u, 5 * u), (25.5 * u, 24 * u), (21 * u, 24 * u), (16 * u, 13.5 * u),
               (11 * u, 24 * u), (6.5 * u, 24 * u)], fill=WHITE)                         # A, outer strokes
    d.rectangle([11.5 * u, 17.5 * u, 20.5 * u, 20.5 * u], fill=WHITE)                    # crossbar
    d.rounded_rectangle([7 * u, 26 * u, 25 * u, 28 * u], radius=1 * u, fill=(255, 255, 255, 200))  # underline
    return finish(im, px)


def main():
    os.makedirs(OUT, exist_ok=True)
    for name, fn in (("ExportParameters", sheet), ("ExportSelectionTree", tree), ("DataToolsLink", datalink), ("ColorByCategory", colorcat), ("Transparency", transparency), ("ExportIfc", exportifc), ("ExportDwg", exportdwg), ("PropertiesBrowser", browser), ("AvaTools", logo)):
        for px in (16, 32):
            fn(px).save(os.path.join(OUT, "%s%d.png" % (name, px)))
    logo(256).save(os.path.join(OUT, "AvaTools256.png"))
    big = logo(256)
    big.save(os.path.join(OUT, "AvaTools.ico"), sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (256, 256)])
    print("written to", os.path.normpath(OUT))


if __name__ == "__main__":
    main()
