"""Builds app/Assets/Fonts/Noto3DEmoji.ttf: Google's Noto 3D emoji as one font
Windows can draw.

Google's own 3D fonts are 150 to 230 MB and leave out the tables Windows wants.
This takes the flat Noto font's Windows build for its character map and its
sequences (families, flags, skin tones), and puts the 3D pictures in it at three
sizes, so that small and large emoji are both drawn from a picture of about
their own size.

    git clone --depth 1 https://github.com/googlefonts/noto-emoji
    pip install fonttools pillow imagequant
    python tools/emoji-font.py noto-emoji app/Assets/Fonts/Noto3DEmoji.ttf
"""

import copy
import io
import re
import sys
from multiprocessing import Pool
from pathlib import Path

import imagequant
from fontTools.ttLib import TTFont
from PIL import Image

FAMILY = "Noto Emoji 3D"

# The width of an emoji, in the font's 2048ths of its size: as wide as the picture.
ADVANCE = 2400

# Each picture size with the text size it is for, and how far it reaches above
# the line; the same proportions as Noto's own 128 pixels at 109, 101 above.
SIZES = [(32, 27, 25), (72, 61, 57), (128, 109, 101)]


def picture(path):
    """One picture as a PNG with a palette of its own, or whole when that is smaller."""
    image = Image.open(path).convert("RGBA")
    few = imagequant.quantize_pil_image(image, dithering_level=1.0, max_colors=256)
    tries = []
    for kind in (few, image):
        out = io.BytesIO()
        kind.save(out, "PNG", optimize=True)
        tries.append(out.getvalue())
    return min(tries, key=len)


def plain(sequence):
    """A sequence without the marks that only ask for the picture form."""
    return tuple(c for c in sequence if c != 0xFE0F)


def sequences(font):
    """Every glyph with all the character sequences that lead to it."""
    found = {}
    for code, glyph in font.getBestCmap().items():
        found.setdefault(glyph, {(code,)})
    ligatures = []
    for lookup in font["GSUB"].table.LookupList.Lookup:
        for table in lookup.SubTable:
            table = getattr(table, "ExtSubTable", table)
            for first, rest in getattr(table, "ligatures", {}).items():
                ligatures += [([first] + one.Component, one.LigGlyph) for one in rest]
    grown = True
    while grown:
        grown = False
        for parts, glyph in ligatures:
            if not all(part in found for part in parts):
                continue
            ways = [()]
            for part in parts:
                ways = [way + more for way in ways for more in found[part]]
            before = len(found.setdefault(glyph, set()))
            found[glyph].update(ways)
            grown |= len(found[glyph]) != before
    return {glyph: {plain(way) for way in ways} for glyph, ways in found.items()}


def pictures(folder):
    """The sequences a folder has pictures of, with the folder and the file's name."""
    found = {}
    for path in (folder / "128").iterdir():
        name = re.fullmatch(r"emoji_u([0-9a-f_]+)\.png", path.name)
        if name:
            found[plain(int(code, 16) for code in name[1].split("_"))] = (folder, path.name)
    return found


def same_as_another(path):
    """The sequences drawn as another one is: Google's list, "1f1e8_1f1f5;1f1eb_1f1f7"."""
    lines = (line.split("#")[0].strip() for line in path.read_text("utf-8").splitlines())
    return {plain(int(c, 16) for c in line.split(";")[0].split("_")) for line in lines if line}


def main(noto, target):
    noto = Path(noto)
    font = TTFont(noto / "2D/fonts/NotoColorEmoji_WindowsCompatible.ttf")
    solid, drawn = pictures(noto / "3D/png"), pictures(noto / "2D/png")
    twins = same_as_another(noto / "emoji_aliases.txt")

    flat = font["CBDT"].strikeData[0]
    known = sequences(font)
    chosen, older = {}, []
    for glyph in flat:
        # Several sequences can share a glyph (the flags of France and of
        # Clipperton): the picture is the one that isn't another's twin.
        ways = sorted(known[glyph], key=lambda way: (way in twins, way))
        way = next((way for way in ways if way in solid), None)
        if way:
            chosen[glyph] = solid[way]
            continue
        # The digits that keycaps start with have no 3D picture of their own,
        # and a flag cut short is the plain flag.
        way = next((way for way in ways if way in drawn), None)
        chosen[glyph] = drawn[way] if way else solid[min(ways)[:1]]
        older.append(ways[0])
    print(len(flat) - len(older), "of", len(flat), "emoji in 3D; the others:", older)

    strike = font["CBLC"].strikes[0]
    strikes, data = [], []
    with Pool() as pool:
        for size, text, above in SIZES:
            pngs = pool.map(picture, [folder / str(size) / name for folder, name in chosen.values()])
            ours = {}
            for glyph, png in zip(chosen, pngs):
                one = copy.copy(flat[glyph])
                one.metrics = copy.copy(one.metrics)
                one.metrics.width = one.metrics.height = one.metrics.Advance = size
                one.metrics.BearingX, one.metrics.BearingY = 0, above
                one.imageData = png
                ours[glyph] = one
            table = copy.deepcopy(strike)
            about = table.bitmapSizeTable
            about.ppemX = about.ppemY = text
            for line in (about.hori, about.vert):
                line.ascender, line.descender, line.widthMax = above, above - size, size
            for part in table.indexSubTables:
                part.names = [glyph for glyph in part.names if glyph in ours]
            table.indexSubTables = [part for part in table.indexSubTables if part.names]
            strikes.append(table)
            data.append(ours)
            print(size, "pixels:", round(sum(map(len, pngs)) / 1e6, 1), "MB")
    font["CBLC"].strikes, font["CBDT"].strikeData = strikes, data

    widths = font["hmtx"].metrics
    for glyph, (width, side) in list(widths.items()):
        if width:
            widths[glyph] = (ADVANCE, side)
    for record in font["name"].names:
        if record.nameID in (1, 3, 4, 16):
            record.string = FAMILY
        elif record.nameID == 6:
            record.string = FAMILY.replace(" ", "")
    font.save(target)


if __name__ == "__main__":
    main(*sys.argv[1:])
