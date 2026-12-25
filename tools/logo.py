"""Draws WinZap's icon at every size Windows asks for: a round bubble whose lower
left corner is its tail, and a bolt that parts it in a light and a dark half.

    pip install pillow
    python tools/logo.py                writes the icons in app/Assets
    python tools/logo.py --paths        prints the shapes app/Logo.cs draws

The small ones are not the large one made smaller: each has its bubble and its
bolt on whole pixels, no shadow, and up to 20 pixels (32 in the tray, where one
colour has to say it all) a sharp corner, or the bubble looks like a square.
"""

import io
import math
import struct
import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageFilter

ASSETS = Path(__file__).resolve().parent.parent / "app" / "Assets"

# 100 to 400 % of what Windows shows: 16 (title bars, the tray), 24 (the
# taskbar), 32, 48 and more (the desktop, Start), and its own large one.
APP_SIZES = [16, 20, 24, 28, 30, 32, 36, 40, 42, 48, 56, 60, 64, 72, 80, 96, 128, 256]
TRAY_SIZES = [16, 20, 24, 28, 32, 40, 48, 64]

# The bolt, from its upper tip and round by its left, with how round each
# corner is: on a grid of 256, and by hand on those of the smallest sizes.
BOLT = [(151, 43), (76, 140), (119, 140), (103, 213), (180, 113), (137, 113)]
ROUND = [5, 8, 5, 5, 8, 5]
SMALL = {
    16: ([(10.3, 2.2), (4.3, 9), (7.6, 9), (5.7, 13.8), (11.7, 7), (8.4, 7)], [0.2, 0.3, 0.1, 0.2, 0.3, 0.1]),
    20: ([(12.6, 3), (5.4, 11), (9.5, 11), (7.4, 17), (14.6, 9), (10.5, 9)], [0.4, 0.6, 0.3, 0.4, 0.6, 0.3]),
    24: ([(14.4, 4), (6.8, 13), (11.2, 13), (9.6, 20), (17.2, 11), (12.8, 11)], [0.5, 0.7, 0.4, 0.5, 0.7, 0.4]),
    32: ([(19, 5.6), (9.6, 17.5), (15, 17.5), (13, 26.4), (22.4, 14.5), (17, 14.5)], [0.7, 1, 0.6, 0.7, 1, 0.6]),
}

LIGHT = ((0.1, 0, 0.5, 1), "#3bd08a", "#0f9d69")
DARK = ((0.3, 0, 0.8, 1), "#0f8a66", "#07505a")
WHITE = ((0, 0, 0, 1), "#ffffff", "#dcf8ea")
SHADOW = "#00302f"


class Shape:
    """An outline of lines and arcs: as points to fill, or as a path to print."""

    def __init__(self, *start):
        self.points, self.path = [start], f"M{number(start[0])},{number(start[1])}"

    def line(self, x, y):
        self.points.append((x, y))
        self.path += f" L{number(x)},{number(y)}"
        return self

    def arc(self, centre, radius, x, y, clockwise=True):
        """Round a centre to a point, the shorter way."""
        cx, cy = centre
        start = math.atan2(self.points[-1][1] - cy, self.points[-1][0] - cx)
        turn = (math.atan2(y - cy, x - cx) - start) % math.tau
        turn = turn if clockwise else turn - math.tau
        steps = max(4, int(abs(turn) * 60))
        self.points += [
            (cx + radius * math.cos(start + turn * i / steps), cy + radius * math.sin(start + turn * i / steps))
            for i in range(1, steps)
        ] + [(x, y)]
        self.path += f" A{number(radius)},{number(radius)},0,0,{int(clockwise)},{number(x)},{number(y)}"
        return self


def number(value):
    return f"{value:.2f}".rstrip("0").rstrip(".")


def rounded(corners, radii):
    """A polygon with each of its corners rounded."""
    shape = None
    for index, ((x, y), radius) in enumerate(zip(corners, radii)):
        ways = []
        for other in (corners[index - 1], corners[(index + 1) % len(corners)]):
            length = math.dist((x, y), other)
            ways.append(((other[0] - x) / length, (other[1] - y) / length))
        (ax, ay), (bx, by) = ways
        half = math.acos(ax * bx + ay * by) / 2
        far = radius / math.tan(half)
        middle = math.hypot(ax + bx, ay + by)
        centre = (x + (ax + bx) / middle * radius / math.sin(half), y + (ay + by) / middle * radius / math.sin(half))
        start, end = (x + ax * far, y + ay * far), (x + bx * far, y + by * far)
        shape = shape.line(*start) if shape else Shape(*start)
        shape.arc(centre, radius, *end, clockwise=ax * by - ay * bx < 0)
    return shape


def drawing(size, tray=False):
    """The bubble, its light half and the bolt at a size, and what they are drawn on."""
    grid = size if size < 256 else 256
    edge = max(1, int(size / 16 + 0.49)) if size < 256 else 16
    far, radius = grid - edge, grid / 2 - edge
    middle = grid / 2
    if size <= 20 or (tray and size <= 32):
        corner = 0.034 * grid
    else:
        corner = 0.13 * (grid - 2 * edge)
    if size in SMALL:
        bolt, radii = SMALL[size]
    else:
        scale = (grid - 2 * edge) / 224
        bolt = [(middle + (x - 128) * scale, middle + (y - 128) * scale) for x, y in BOLT]
        radii = [value * scale for value in ROUND]
        if size < 256:
            # Its level edges on whole pixels: the rest slants anyway.
            bolt = [(x, y if index in (0, 3) else round(y)) for index, (x, y) in enumerate(bolt)]

    bubble = Shape(middle, edge).arc((middle, middle), radius, far, middle).arc((middle, middle), radius, middle, far)
    bubble.line(edge + corner, far).arc((edge + corner, far - corner), corner, edge, far - corner)
    bubble.line(edge, middle).arc((middle, middle), radius, middle, edge)

    # The light half ends along the bolt, from its upper tip to its lower one,
    # and goes on from both to the bubble's edge.
    (tx, ty), (lx, ly) = bolt[0], bolt[3]
    lean = 0.32
    a, b = 1 + lean * lean, (tx - middle) * lean - (ty - middle)
    up = (-b + math.sqrt(b * b - a * ((tx - middle) ** 2 + (ty - middle) ** 2 - radius**2))) / a
    light = Shape(tx + lean * up, ty - up).arc((middle, middle), radius, edge, middle, clockwise=False)
    light.line(edge, far - corner).arc((edge + corner, far - corner), corner, edge + corner, far, clockwise=False)
    light.line(lx - lean * (far - ly), far).line(lx, ly).line(tx, ty)
    return grid, bubble, light, rounded(bolt, radii)


def mask(shape, size, grid, fine):
    """A shape's part of each pixel: each cut in fine by fine, and those counted
    whose middles are inside. (Pillow's own polygons are a little too wide.)"""
    side = size * fine
    points = [(x * side / grid, y * side / grid) for x, y in shape.points]
    crossed = [[] for _ in range(side)]
    for (x1, y1), (x2, y2) in zip(points, points[1:] + points[:1]):
        if y1 > y2:
            x1, y1, x2, y2 = x2, y2, x1, y1
        for row in range(max(0, math.ceil(y1 - 0.5)), min(side, math.ceil(y2 - 0.5))):
            crossed[row].append(x1 + (row + 0.5 - y1) / (y2 - y1) * (x2 - x1))
    cells = bytearray(side * side)
    for row, places in enumerate(crossed):
        places.sort()
        for start, end in zip(places[::2], places[1::2]):
            start, end = max(0, math.ceil(start - 0.5)), min(side, math.ceil(end - 0.5))
            cells[row * side + start : row * side + end] = b"\xff" * max(0, end - start)
    return Image.frombytes("L", (side, side), bytes(cells)).resize((size, size), Image.Resampling.BOX)


def shade(size, box, colours):
    """A picture of a gradient's colours over a box, from one point of it to another."""
    (x1, y1, x2, y2), *ends = colours
    first, last = (tuple(int(end[i : i + 2], 16) for i in (1, 3, 5)) for end in ends)
    left, top, wide, tall = box
    across, down = x2 - x1, y2 - y1
    pixels = []
    for y in range(size):
        for x in range(size):
            at = ((x + 0.5 - left) / wide - x1) * across + ((y + 0.5 - top) / tall - y1) * down
            at = min(1, max(0, at / (across**2 + down**2)))
            pixels.append(tuple(round(a + (b - a) * at) for a, b in zip(first, last)))
    image = Image.new("RGB", (size, size))
    image.putdata(pixels)
    return image


def fill(image, shape, size, grid, colours, fine):
    xs, ys = zip(*shape.points)
    unit = size / grid
    box = (min(xs) * unit, min(ys) * unit, (max(xs) - min(xs)) * unit, (max(ys) - min(ys)) * unit)
    over(image, shade(size, box, colours), mask(shape, size, grid, fine))


def over(image, colour, cover):
    image.alpha_composite(Image.merge("RGBA", (*colour.split(), cover)))


def app_icon(size):
    grid, bubble, light, bolt = drawing(size)
    fine = 16 if size <= 96 else 8
    image = Image.new("RGBA", (size, size))
    fill(image, bubble, size, grid, DARK, fine)
    fill(image, light, size, grid, LIGHT, fine)
    if size >= 40:
        unit = size / 256
        shadow = ImageChops.offset(mask(bolt, size, grid, fine), 0, round(5 * unit))
        shadow = shadow.filter(ImageFilter.GaussianBlur(6 * unit)).point(lambda value: value * 0.4)
        shadow = ImageChops.multiply(shadow, mask(bubble, size, grid, fine))
        over(image, Image.new("RGB", (size, size), SHADOW), shadow)
    fill(image, bolt, size, grid, WHITE if size >= 40 else (WHITE[0], "#ffffff", "#ffffff"), fine)
    return image


def tray_icon(size, ink, dot=None):
    """One colour, the bolt cut out of it; with a dot, there is something unread."""
    grid, bubble, _, bolt = drawing(size, tray=True)
    cover = ImageChops.subtract(mask(bubble, size, grid, 16), mask(bolt, size, grid, 16))
    image = Image.new("RGBA", (size, size))
    if not dot:
        over(image, Image.new("RGB", (size, size), ink), cover)
        return image
    radius = 2.7 * grid / 16
    centre = (grid - 2.8 * grid / 16, 2.8 * grid / 16)

    def circle(around):
        return Shape(centre[0] - around, centre[1]).arc(centre, around, centre[0], centre[1] - around).arc(
            centre, around, centre[0] + around, centre[1]).arc(centre, around, centre[0], centre[1] + around).arc(
            centre, around, centre[0] - around, centre[1])

    gap = mask(circle(radius + 0.95 * grid / 16), size, grid, 16)
    over(image, Image.new("RGB", (size, size), ink), ImageChops.subtract(cover, gap))
    over(image, Image.new("RGB", (size, size), dot), mask(circle(radius), size, grid, 16))
    return image


def save_icon(path, images):
    """An .ico with each picture as a PNG."""
    pictures = []
    for image in images:
        data = io.BytesIO()
        image.save(data, "PNG", optimize=True)
        pictures.append(data.getvalue())
    head, at = struct.pack("<HHH", 0, 1, len(images)), 6 + 16 * len(images)
    for image, data in zip(images, pictures):
        side = image.width % 256
        head += struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(data), at)
        at += len(data)
    path.write_bytes(head + b"".join(pictures))


def main():
    if "--paths" in sys.argv:
        for name, shape in zip(("Bubble", "Light", "Bolt"), drawing(256)[1:]):
            print(f"{name}: {shape.path} Z")
        return
    save_icon(ASSETS / "WinZap.ico", [app_icon(size) for size in APP_SIZES])
    app_icon(256).save(ASSETS / "WinZap-256.png", optimize=True)
    for taskbar, ink, dot in (("dark", "#ffffff", "#3fe08f"), ("light", "#1b1b1b", "#0f9d58")):
        save_icon(ASSETS / f"Tray-{taskbar}.ico", [tray_icon(size, ink) for size in TRAY_SIZES])
        save_icon(ASSETS / f"Tray-{taskbar}-unread.ico", [tray_icon(size, ink, dot) for size in TRAY_SIZES])


if __name__ == "__main__":
    main()
