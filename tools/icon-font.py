"""Builds app/Assets/Fonts/WinZapIcons.ttf, the small icons that stand in a line
of text (what a message is, in the chat list, a quote or the reply bar; the
ticks after a message's time), and app/KindShapes.cs, the same icons as shapes.

Most are Microsoft's Fluent UI System Icons 1.1.348 (16, regular; MIT, see
app/Assets/Fonts/FluentIcons-LICENSE.txt), as the rest of WinZap's. The ticks,
the clock before them and the arrows in the cameras are drawn here: Fluent has
no tick for "delivered", nor a video call that comes or goes.

    pip install fonttools skia-pathops
    python tools/icon-font.py

The code points are KindGlyphs' and TickShape's; some stand in MainWindow.xaml.
"""

from pathlib import Path

import pathops
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.transformPen import TransformPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.svgLib.path import parse_path

APP = Path(__file__).resolve().parent.parent / "app"
EM = 2048

# An icon's grid of 16, to the text's size: a line of one pixel at 14.
SCALE = 1.12
# What an icon is centred on, over the line the text stands on: between the
# middle of its small letters and of its capitals.
MIDDLE = 0.33
# Before an icon and after it: what follows in the line needs no space.
BEFORE, AFTER = 0.07, 0.33
# How high the font says its letters are.
HIGH = 0.85
# Icons with no words after them, each on its own at the end of a chat's row: as
# much after them as before, and in the middle of the font's height, so that
# they are in the middle of where they are put.
ALONE = ("Pin", "Muted")

# The ticks: how high, how thick, how far the second is from the first, and
# what is clear between the two.
TICK, THICK, STEP, CLEAR = 0.62, 0.108, 0.385, 0.085
# All that stands after a time is as wide, so that a message doesn't move as it
# is sent, delivered and read; its right end is where the bubble's text ends.
STAMP, STAMP_AFTER = 1.72, 0.20
CLOCK = 0.78

FLUENT = {
    "Photo": (  # image
        "M11.5 5.5a1 1 0 1 1-2 0 1 1 0 0 1 2 0M2 4.5A2.5 2.5 0 0 1 4.5 2h7A2.5 2.5 0 0 1 14 4.5v7a2.5 2.5 "
        "0 0 1-2.5 2.5h-7A2.5 2.5 0 0 1 2 11.5zM4.5 3C3.67 3 3 3.67 3 4.5v7q0 .35.15.65L6.8 8.49a1.7 1.7 "
        "0 0 1 2.4 0l3.65 3.66q.15-.3.15-.65v-7c0-.83-.67-1.5-1.5-1.5zm7.65 9.85L8.5 9.2a.7.7 0 0 0-1 "
        "0l-3.65 3.65q.3.15.65.15h7q.35 0 .65-.15"
    ),
    "Video": (  # video
        "M3.5 3A2.5 2.5 0 0 0 1 5.5v5A2.5 2.5 0 0 0 3.5 13h5a2.5 2.5 0 0 0 2.5-2.5v-.13l2.04 1.4c.82.58 "
        "1.96-.01 1.96-1.02v-5.5c0-1-1.14-1.6-1.96-1.03L11 5.62V5.5A2.5 2.5 0 0 0 8.5 3zM11 "
        "6.84l2.6-1.8c.17-.1.4.01.4.21v5.5c0 .2-.23.32-.4.2L11 9.16zM2 5.5C2 4.67 2.67 4 3.5 4h5c.83 0 "
        "1.5.67 1.5 1.5v5c0 .83-.67 1.5-1.5 1.5h-5A1.5 1.5 0 0 1 2 10.5z"
    ),
    "Voice": (  # mic
        "M5.5 4.5a2.5 2.5 0 0 1 5 0V8a2.5 2.5 0 0 1-5 0zM8 3c-.83 0-1.5.67-1.5 1.5V8a1.5 1.5 0 1 0 3 "
        "0V4.5C9.5 3.67 8.83 3 8 3M4 7.5c.28 0 .5.22.5.5a3.5 3.5 0 1 0 7 0 .5.5 0 0 1 1 0 4.5 4.5 0 0 1-4 "
        "4.47v1.03a.5.5 0 0 1-1 0v-1.03A4.5 4.5 0 0 1 3.5 8c0-.28.22-.5.5-.5"
    ),
    "Document": (  # document
        "M5 1a2 2 0 0 0-2 2v10c0 1.1.9 2 2 2h6a2 2 0 0 0 2-2V5.41c0-.4-.16-.78-.44-1.06L9.65 1.44A1.5 1.5 "
        "0 0 0 8.59 1zM4 3a1 1 0 0 1 1-1h3v2.5C8 5.33 8.67 6 9.5 6H12v7a1 1 0 0 1-1 1H5a1 1 0 0 "
        "1-1-1zm7.8 2H9.5a.5.5 0 0 1-.5-.5V2.2z"
    ),
    "Sticker": (  # sticker
        "M6 5a.75.75 0 1 1 0 1.5A.75.75 0 0 1 6 5m4 0a.75.75 0 1 1 0 1.5.75.75 0 0 1 0-1.5m1.5-3A2.5 2.5 "
        "0 0 1 14 4.5v4.17c0 .66-.26 1.3-.73 1.77l-2.83 2.83a2.5 2.5 0 0 1-1.77.73H4.5A2.5 2.5 0 0 1 2 "
        "11.5v-7A2.5 2.5 0 0 1 4.5 2zm-7 1C3.67 3 3 3.67 3 4.5v7c0 .83.67 1.5 1.5 1.5h4.17q.16 0 "
        ".33-.04v-1.54q-.46.08-1 .08a4 4 0 0 1-2.28-.58q-.34-.25-.5-.44-.14-.19-.17-.26a.5.5 0 0 1 "
        ".9-.44q0-.02 0 0c.02.03.11.16.33.3.28.2.8.42 1.72.42q.55 0 1-.1v-.03A1.5 1.5 0 0 1 10.5 "
        "9h2.46q.04-.16.04-.33V4.5c0-.83-.67-1.5-1.5-1.5zm6 7a.5.5 0 0 0-.5.5v1.8l2.3-2.3z"
    ),
    "ViewOnce": (  # number_circle_1
        "M8 2a6 6 0 1 0 0 12A6 6 0 0 0 8 2M1 8a7 7 0 1 1 14 0A7 7 0 0 1 1 8m7.55-3.25a.5.5 0 0 1 "
        ".45.5v5.25a.5.5 0 0 1-1 0V6.99a4 4 0 0 1-1.04.72.5.5 0 1 1-.42-.92 2.7 2.7 0 0 0 "
        "1.42-1.5l.06-.17a.5.5 0 0 1 .53-.37"
    ),
    "Deleted": (  # prohibited
        "M11.87 3.42a6 6 0 0 0-8.45 8.45zm.71.7-8.45 8.46a6 6 0 0 0 8.45-8.45M3.05 3.06a7 7 0 1 1 9.9 9.9 "
        "7 7 0 0 1-9.9-9.9"
    ),
    "Gif": (  # gif
        "M5.05 6.7c.48-.04.85.04.99.1a.5.5 0 1 0 .45-.89 3 3 0 0 0-1.54-.2c-.96.1-1.95.94-1.95 2.3 0 1.38 "
        "1.05 2.3 2.3 2.3.58 0 1.1-.27 1.4-.55.26-.25.3-.58.3-.79v-.96a.5.5 0 0 0-.5-.5h-.8a.5.5 0 1 0 0 "
        "1H6v.53c-.15.13-.42.27-.7.27C4.57 9.3 4 8.8 4 8c0-.82.57-1.25 1.05-1.3M9 6.2a.5.5 0 0 0-1 "
        "0v3.6a.5.5 0 1 0 1 0zm1.5-.5a.5.5 0 0 0-.5.5v3.6a.5.5 0 0 0 1 0V8.5h1a.5.5 0 0 0 "
        "0-1h-1v-.8h1.5a.5.5 0 0 0 0-1zM3.5 2A2.5 2.5 0 0 0 1 4.5v7A2.5 2.5 0 0 0 3.5 14h9a2.5 2.5 0 0 0 "
        "2.5-2.5v-7A2.5 2.5 0 0 0 12.5 2zM2 4.5C2 3.67 2.67 3 3.5 3h9c.83 0 1.5.67 1.5 1.5v7c0 .83-.67 "
        "1.5-1.5 1.5h-9A1.5 1.5 0 0 1 2 11.5z"
    ),
    "Location": (  # location
        "M8 1a6 6 0 0 1 6 6c0 2.87-3.1 6.02-4.84 7.56-.67.59-1.65.59-2.32 0C5.1 13.02 2 9.87 2 7a6 6 0 0 "
        "1 6-6m0 1a5 5 0 0 0-5 5c0 1.1.61 2.4 1.57 3.68a21 21 0 0 0 2.93 3.13c.3.25.7.25 1 0 .84-.75 "
        "2-1.87 2.93-3.13C12.4 9.4 13 8.11 13 7a5 5 0 0 0-5-5m0 2.75a2.25 2.25 0 1 1 0 4.5 2.25 2.25 0 0 "
        "1 0-4.5m0 1a1.25 1.25 0 1 0 0 2.5 1.25 1.25 0 0 0 0-2.5"
    ),
    "Contact": (  # contact_card
        "M1 4.75C1 3.78 1.78 3 2.75 3h10.5c.97 0 1.75.78 1.75 1.75v6.5c0 .97-.78 1.75-1.75 1.75H2.75C1.78 "
        "13 1 12.22 1 11.25zM2.75 4a.75.75 0 0 0-.75.75v6.5c0 .41.34.75.75.75h10.5c.41 0 "
        ".75-.34.75-.75v-6.5a.75.75 0 0 0-.75-.75zM9.5 6a.5.5 0 0 0 0 1h3a.5.5 0 0 0 0-1zm0 3a.5.5 0 0 0 "
        "0 1h3a.5.5 0 0 0 0-1zM5.26 7.71a1.36 1.36 0 1 0 0-2.71 1.36 1.36 0 0 0 0 2.71m-1.4.68a.86.86 0 0 "
        "0-.86.86c0 .77.52 1.43 1.27 1.62l.05.01q.95.24 1.88 0h.06a1.7 1.7 0 0 0 1.26-1.63.86.86 0 0 "
        "0-.86-.86z"
    ),
    "Group": (  # people
        "M7.5 9a2 2 0 0 1 2 2c0 .97-.6 1.73-1.41 2.23-.82.5-1.91.77-3.09.77a6 6 0 0 1-3.09-.77C1.1 "
        "12.73.5 11.97.5 11c0-1.1.9-2 2-2zm-5 1a1 1 0 0 0-1 1c0 .5.3 1 .93 1.38S3.97 13 5 13s1.94-.24 "
        "2.57-.62q.94-.6.93-1.38a1 1 0 0 0-1-1zm11.65-1a1.5 1.5 0 0 1 1.35 1.5c0 .77-.47 1.4-1.1 "
        "1.83-.64.42-1.49.67-2.4.67a5 5 0 0 1-1.92-.4q.24-.43.35-.95.66.33 1.57.35c.74 0 1.4-.2 "
        "1.84-.5.46-.3.66-.67.66-1a.5.5 0 0 0-.4-.49L14 10h-3.67a3 3 0 0 0-.58-.98L10 "
        "9h4.15m-1.92-5.5a2.25 2.25 0 0 1 2.02 2.25v.23A2.25 2.25 0 0 1 12 8L11.77 8a2.25 2.25 0 0 "
        "1-2-2.01l-.02-.23c0-1.24 1-2.25 2.25-2.25zM5 2.5A2.75 2.75 0 1 1 5 8a2.75 2.75 0 0 1 0-5.5m7 "
        "2A1.25 1.25 0 1 0 12 7a1.25 1.25 0 0 0 0-2.5m-7-1A1.75 1.75 0 1 0 5 7a1.75 1.75 0 0 0 0-3.5"
    ),
    "Poll": (  # poll
        "M8 1a2 2 0 0 0-2 2v10a2 2 0 1 0 4 0V3a2 2 0 0 0-2-2m1 2v10a1 1 0 1 1-2 0V3a1 1 0 0 1 2 0M3 7a2 2 "
        "0 0 0-2 2v4a2 2 0 1 0 4 0V9a2 2 0 0 0-2-2m1 6a1 1 0 1 1-2 0V9a1 1 0 0 1 2 0zm7-6a2 2 0 1 1 4 "
        "0v6a2 2 0 1 1-4 0zm3 0a1 1 0 1 0-2 0v6a1 1 0 1 0 2 0z"
    ),
    "Event": (  # calendar
        "M5.25 9a.75.75 0 1 0 0-1.5.75.75 0 0 0 0 1.5M6 10.75a.75.75 0 1 1-1.5 0 .75.75 0 0 1 1.5 0M8 "
        "9a.75.75 0 1 0 0-1.5A.75.75 0 0 0 8 9m.75 1.75a.75.75 0 1 1-1.5 0 .75.75 0 0 1 1.5 "
        "0m2-1.75a.75.75 0 1 0 0-1.5.75.75 0 0 0 0 1.5M14 4.5A2.5 2.5 0 0 0 11.5 2h-7A2.5 2.5 0 0 0 2 "
        "4.5v7A2.5 2.5 0 0 0 4.5 14h7a2.5 2.5 0 0 0 2.5-2.5zM3 6h10v5.5c0 .83-.67 1.5-1.5 1.5h-7A1.5 1.5 "
        "0 0 1 3 11.5zm1.5-3h7c.83 0 1.5.67 1.5 1.5V5H3v-.5C3 3.67 3.67 3 4.5 3"
    ),
    "Mention": (  # mention
        "M8 1a7 7 0 0 1 7 7c0 2.13-1.1 3.5-2.5 3.5-.89 0-1.65-.55-2.1-1.49a3.2 3.2 0 0 1-2.65 1.49C5.92 "
        "11.5 4.5 9.9 4.5 8s1.42-3.5 3.25-3.5c.89 0 1.67.37 2.25.97V5a.5.5 0 0 1 1 0v3c0 1.87.9 2.5 1.5 "
        "2.5S14 9.87 14 8a6 6 0 1 0-3.75 5.56c.2-.08.44-.04.6.11.24.24.18.65-.14.79Q9.45 14.99 8 15A7 7 0 "
        "0 1 8 1m-.25 4.5C6.55 5.5 5.5 6.58 5.5 8s1.05 2.5 2.25 2.5S10 9.42 10 8 8.95 5.5 7.75 5.5"
    ),
    "Phone": (  # call
        "M3.71 5.26c-.19-1.26.7-2.39 2.06-2.8a1 1 0 0 1 1.2.6l.44 1.15a1 1 0 0 1-.26 1.1L5.86 6.48a.5.5 0 "
        "0 0-.15.47l.01.05.16.58a7 7 0 0 0 1.8 2.89l.1.1.04.03a.5.5 0 0 0 .48.1l1.67-.53a1 1 0 0 1 "
        "1.07.32l.8.96c.33.4.29 1-.1 1.34-1.03.97-2.46 1.17-3.45.37a12.7 12.7 0 0 1-4.58-7.91m3.05 1.76 "
        "1.07-.98a2 2 0 0 0 .52-2.18L7.92 2.7a2 2 0 0 0-2.45-1.2C3.8 2 2.44 3.52 2.72 5.4a13.73 13.73 0 0 "
        "0 4.94 8.54c1.5 1.2 3.48.8 4.77-.4.76-.72.84-1.9.18-2.71l-.8-.96a2 2 0 0 0-2.14-.64l-1.39.44a7 7 "
        "0 0 1-.93-1.23 6 6 0 0 1-.6-1.42"
    ),
    "CallOut": (  # call_outbound
        "M10 2.5c0-.28.22-.5.5-.5h3c.28 0 .5.22.5.5v3a.5.5 0 1 1-1 0V3.7L9.85 6.86a.5.5 0 0 1-.7-.7L12.29 "
        "3H10.5a.5.5 0 0 1-.5-.5m-5.63-.38c.86-.32 1.81.06 2.2.89l.58 1.22a1.5 1.5 0 0 1-.19 1.6l-.94 "
        "1.16A4 4 0 0 0 7.37 9.3l1.5-.27c.5-.1 1.01.07 1.36.44l.8.84c.68.7.65 1.82-.05 2.48l-.3.28c-1.13 "
        "1.06-2.88 1.3-4.13.25a14 14 0 0 1-2.92-3.21 12 12 0 0 1-1.59-4.55 3.1 3.1 0 0 1 2.07-3.34zm2.87 "
        "7.72-.3.4-.13-.1A5 5 0 0 1 4.99 6.9V6.9l.5-.06-.5.05a.5.5 0 0 1 .11-.36L6.2 5.19a.5.5 0 0 0 "
        ".06-.53l-.58-1.22a.75.75 0 0 0-.94-.38l-.27.1c-.98.36-1.58 1.28-1.43 2.24.2 1.26.6 2.86 1.44 "
        "4.17a13 13 0 0 0 2.72 2.98c.8.67 1.98.57 2.8-.2l.3-.28c.3-.3.32-.77.03-1.07l-.81-.84a.5.5 0 0 "
        "0-.45-.15l-1.73.32a.5.5 0 0 1-.38-.08z"
    ),
    "CallIn": (  # call_inbound
        "M13.85 2.15c.2.2.2.5 0 .7L10.71 6h1.8a.5.5 0 1 1 0 1H9.5a.5.5 0 0 1-.5-.5v-3a.5.5 0 1 1 1 "
        "0v1.8l3.15-3.15c.2-.2.5-.2.7 0m-9.48-.03c.86-.32 1.81.06 2.2.89l.58 1.22a1.5 1.5 0 0 1-.19 "
        "1.6l-.94 1.16A4.2 4.2 0 0 0 7.37 9.3l1.5-.27c.5-.1 1.01.07 1.36.44l.8.84c.68.7.65 1.82-.05 "
        "2.48l-.3.28c-1.13 1.06-2.88 1.3-4.13.25a14 14 0 0 1-2.92-3.21 12 12 0 0 1-1.59-4.55 3.1 3.1 0 0 "
        "1 2.07-3.34zm2.87 7.72-.3.4-.13-.1A5 5 0 0 1 4.99 6.9V6.9l.5-.06-.5.05a.5.5 0 0 1 .11-.36L6.2 "
        "5.19a.5.5 0 0 0 .06-.53l-.58-1.22a.75.75 0 0 0-.94-.38l-.27.1c-.98.36-1.58 1.28-1.43 2.24.2 "
        "1.26.6 2.86 1.44 4.17a13 13 0 0 0 2.72 2.98c.8.67 1.98.57 "
        "2.8-.2l.3-.28c.3-.3.32-.77.03-1.07l-.81-.84a.5.5 0 0 0-.45-.15l-1.73.32a.5.5 0 0 1-.38-.08z"
    ),
    "CallMissed": (  # call_dismiss
        "m5.76 7.02 1.07-.98a2 2 0 0 0 .52-2.18L6.92 2.7a2 2 0 0 0-2.45-1.2C2.8 2 1.44 3.52 1.72 "
        "5.4a13.73 13.73 0 0 0 4.94 8.54c1.5 1.2 3.48.8 4.77-.4.76-.72.84-1.9.18-2.71l-.8-.96a2 2 0 0 "
        "0-2.14-.64l-1.39.44a7 7 0 0 1-.93-1.23 6 6 0 0 1-.6-1.42M2.7 5.26c-.19-1.26.7-2.39 2.06-2.8a1 1 "
        "0 0 1 1.2.6l.44 1.15a1 1 0 0 1-.26 1.1L4.86 6.48a.5.5 0 0 0-.15.47l.01.05.16.58a7 7 0 0 0 1.8 "
        "2.89l.1.1.04.03a.5.5 0 0 0 .48.1l1.67-.53a1 1 0 0 1 1.07.32l.8.96c.33.4.29 1-.1 "
        "1.34-1.03.97-2.46 1.17-3.45.37a12.7 12.7 0 0 1-4.58-7.91m11.64-3.61c.2.2.2.5 0 .7L12.71 4l1.64 "
        "1.65a.5.5 0 0 1-.7.7L12 4.71l-1.65 1.64a.5.5 0 0 1-.7-.7L11.29 4 9.65 2.35a.5.5 0 1 1 .7-.7L12 "
        "3.29l1.65-1.64c.2-.2.5-.2.7 0"
    ),
    "ReplyTo": (  # arrow_reply
        "M6.35 3.65c.2.2.2.5 0 .7L3.71 7H8.5a5.5 5.5 0 0 1 5.5 5.5.5.5 0 0 1-1 0A4.5 4.5 0 0 0 8.5 "
        "8H3.7l2.65 2.65a.5.5 0 0 1-.7.7l-3.5-3.5a.5.5 0 0 1 0-.7l3.5-3.5c.2-.2.5-.2.7 0"
    ),
    "Pin": (  # pin
        "M10.06 2.45a1.5 1.5 0 0 0-2.39.35L5.65 6.59l-2.8.94a.5.5 0 0 0-.2.82l2.14 2.15-2.64 2.65L2 "
        "14l.85-.15 2.65-2.64 2.15 2.14a.5.5 0 0 0 .82-.2l.94-2.8 3.78-2.03a1.5 1.5 0 0 0 "
        ".35-2.38zm-1.5.82a.5.5 0 0 1 .8-.12l3.48 3.5a.5.5 0 0 1-.12.8l-3.96 2.1a.5.5 0 0 0-.23.3l-.75 "
        "2.22-3.85-3.85 2.23-.75a.5.5 0 0 0 .28-.23z"
    ),
    "Muted": (  # alert_off
        "m11.3 12 2.85 2.85a.5.5 0 0 0 .7-.7l-13-13a.5.5 0 1 0-.7.7L3.9 4.62A4.5 4.5 0 0 0 3.5 "
        "6.5v2.4l-.96 2.41A.5.5 0 0 0 3 12h3a2 2 0 1 0 4 0zm-1-1H3.73l.72-1.82L4.5 9V6.5q0-.58.18-1.11zM8 "
        "13a1 1 0 0 1-1-1h2a1 1 0 0 1-1 1m3.69-3.43-.15-.39L11.5 9V6.5a3.5 3.5 0 0 "
        "0-5.64-2.77l-.72-.7A4.5 4.5 0 0 1 12.5 6.5v2.4l.96 2.4.02.05z"
    ),
    "Shop": (  # shopping_bag
        "M5 5V3a2 2 0 0 1 3-1.73A2 2 0 0 1 11 3v2h.5c.83 0 1.5.67 1.5 1.5V13a2 2 0 0 1-2 2H5a2 2 0 0 "
        "1-2-2V6.5C3 5.67 3.67 5 4.5 5zm1-2v2h2V3a1 1 0 0 0-2 0m5 11a1 1 0 0 0 1-1V6.5a.5.5 0 0 0-.5-.5H10v7a1 "
        "1 0 0 0 1 1M9 6H4.5a.5.5 0 0 0-.5.5V13a1 1 0 0 0 1 1h4.27A2 2 0 0 1 9 13zm0-3v2h1V3a1 1 0 0 "
        "0-1.25-.97A2 2 0 0 1 9 3"
    ),
    "Cart": (  # cart
        "M2.5 2a.5.5 0 0 0 0 1h.25a.5.5 0 0 1 .48.36L4.8 8.91A1.5 1.5 0 0 0 6.25 10h4.57a1.5 1.5 0 0 0 "
        "1.4-.94l1.47-3.69A1 1 0 0 0 12.76 4H4.45l-.26-.91A1.5 1.5 0 0 0 2.75 2zm3.27 6.64L4.73 5h8.03L11.3 "
        "8.69a.5.5 0 0 1-.47.31H6.25a.5.5 0 0 1-.48-.36M6.5 14a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3m0-1a.5.5 0 1 "
        "1 0-1 .5.5 0 0 1 0 1m4 1a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3m0-1a.5.5 0 1 1 0-1 .5.5 0 0 1 0 1"
    ),
    "Payment": (  # payment
        "M10.5 10a.5.5 0 0 0 0 1h2a.5.5 0 0 0 0-1zM1 5.5A2.5 2.5 0 0 1 3.5 3h9A2.5 2.5 0 0 1 15 5.5v5a2.5 2.5 0 "
        "0 1-2.5 2.5h-9A2.5 2.5 0 0 1 1 10.5zM14 6v-.5c0-.83-.67-1.5-1.5-1.5h-9C2.67 4 2 4.67 2 5.5V6zM2 "
        "7v3.5c0 .83.67 1.5 1.5 1.5h9c.83 0 1.5-.67 1.5-1.5V7z"
    ),
    "Form": (  # clipboard_checkmark
        "M5.09 2c.2-.58.76-1 1.41-1h3c.65 0 1.2.42 1.41 1h.59c.83 0 1.5.67 1.5 1.5v2.7q-.49-.13-1-.18V3.5a.5.5 "
        "0 0 0-.5-.5h-.59c-.2.58-.76 1-1.41 1h-3a1.5 1.5 0 0 1-1.41-1H4.5a.5.5 0 0 0-.5.5v10c0 "
        ".28.22.5.5.5h2.1q.27.54.66 1H4.5A1.5 1.5 0 0 1 3 13.5v-10C3 2.67 3.67 2 4.5 2zM6.5 2a.5.5 0 0 0 0 "
        "1h3a.5.5 0 0 0 0-1zm9.5 9.5a4.5 4.5 0 1 1-9 0 4.5 4.5 0 0 1 9 0m-2.15-1.85a.5.5 0 0 0-.7 0l-2.65 "
        "2.64-.65-.64a.5.5 0 0 0-.7.7l1 1c.2.2.5.2.7 0l3-3a.5.5 0 0 0 0-.7"
    ),
    "Receipt": (  # receipt
        "M3.75 2C2.78 2 2 2.78 2 3.75v7.75A2.5 2.5 0 0 0 4.5 14h7a2.5 2.5 0 0 0 2.5-2.5V10h-3V3.75C11 2.78 "
        "10.22 2 9.25 2zM11 11h2v.5c0 .83-.67 1.5-1.5 1.5H11zM3 3.75c0-.41.34-.75.75-.75h5.5c.41 0 "
        ".75.34.75.75V13H4.5A1.5 1.5 0 0 1 3 11.5zM4.5 5.5c0-.28.22-.5.5-.5h3a.5.5 0 0 1 0 1H5a.5.5 0 0 "
        "1-.5-.5m0 2.5c0-.28.22-.5.5-.5h3a.5.5 0 0 1 0 1H5a.5.5 0 0 1-.5-.5m.5 2a.5.5 0 0 0 0 1h1.5a.5.5 0 0 0 "
        "0-1z"
    ),
}

# Name: its code point.
CODES = {
    "Sent": 0xE001, "Delivered": 0xE002, "Pending": 0xE003, "ListSent": 0xE004, "ListDelivered": 0xE005,
    "Failed": 0xE006,
    "Photo": 0xE010, "Video": 0xE011, "Voice": 0xE012, "Document": 0xE013, "Sticker": 0xE014, "ViewOnce": 0xE015,
    "Deleted": 0xE016, "Gif": 0xE017, "Location": 0xE018, "Contact": 0xE019, "Group": 0xE01A, "Poll": 0xE01B,
    "Event": 0xE01C, "Mention": 0xE01D, "Phone": 0xE01E, "CallOut": 0xE01F, "CallIn": 0xE020, "CallMissed": 0xE021,
    "VideoCallOut": 0xE022, "VideoCallIn": 0xE023, "ReplyTo": 0xE024, "Pin": 0xE025, "Muted": 0xE026,
    "Shop": 0xE027, "Cart": 0xE028, "Payment": 0xE029, "Form": 0xE02A, "Receipt": 0xE02B,
}


def moved(path, x=0.0, y=0.0, scale=1.0, up=False):
    """The path, larger and elsewhere; `up`: from y down to y up."""
    out = pathops.Path()
    path.draw(TransformPen(out.getPen(glyphSet=None), (scale, 0, 0, -scale if up else scale, x, y)))
    return out


def fluent(name):
    path = pathops.Path()
    parse_path(FLUENT[name], path.getPen(glyphSet=None))
    path.simplify(fix_winding=True)
    return path


def drawn(thick, *lines):
    """Lines with round ends and corners, as an outline."""
    path = pathops.Path()
    pen = path.getPen(glyphSet=None)
    for line in lines:
        pen.moveTo(line[0])
        for point in line[1:]:
            pen.lineTo(point)
        pen.endPath()
    path.stroke(thick, pathops.LineCap.ROUND_CAP, pathops.LineJoin.ROUND_JOIN, 4)
    path.convertConicsToQuads()
    path.simplify(fix_winding=True)
    return path


def ring(middle, radius, thick):
    """A circle's line."""
    def circle(r):
        k, path = r * 0.5523, pathops.Path()
        pen = path.getPen(glyphSet=None)
        x, y = middle
        pen.moveTo((x + r, y))
        pen.curveTo((x + r, y + k), (x + k, y + r), (x, y + r))
        pen.curveTo((x - k, y + r), (x - r, y + k), (x - r, y))
        pen.curveTo((x - r, y - k), (x - k, y - r), (x, y - r))
        pen.curveTo((x + k, y - r), (x + r, y - k), (x + r, y))
        pen.closePath()
        return path
    return less(circle(radius + thick / 2), circle(radius - thick / 2))


def both(one, other):
    return pathops.op(one, other, pathops.PathOp.UNION, fix_winding=True)


def less(one, other):
    return pathops.op(one, other, pathops.PathOp.DIFFERENCE, fix_winding=True)


def ticks():
    """One tick, and two: the first whole, the second from where it comes out
    from behind it."""
    unit = TICK / 7

    def tick(x, thick):
        return drawn(thick, [(x, 3.75 * unit), (x + 2.95 * unit, 6.7 * unit), (x + 8.6 * unit, 0.1 * unit)])

    one = tick(0, THICK)
    second = less(tick(STEP, THICK), tick(0, THICK + 2 * CLEAR))
    # Not the crumb on the first one's other side.
    seen = pathops.Path()
    max(second.contours, key=lambda contour: contour.bounds[2]).draw(seen.getPen(glyphSet=None))
    return one, both(one, seen)


def clock():
    radius = (CLOCK - THICK * 0.85) / 2
    hands = drawn(THICK * 0.85, [(0, -radius * 0.52), (0, 0.02), (radius * 0.42, 0.02)])
    return both(ring((0, 0), radius, THICK * 0.85), hands)


def failed():
    """An exclamation mark in the clock's ring: it wasn't sent."""
    radius = (CLOCK - THICK * 0.85) / 2
    mark = drawn(THICK * 0.95, [(0, -radius * 0.48), (0, radius * 0.1)], [(0, radius * 0.48), (0, radius * 0.49)])
    return both(ring((0, 0), radius, THICK * 0.85), mark)


def icons():
    """Each icon in the text's sizes, y up from the line it stands on, and how
    far the next letter is."""
    size = SCALE / 16
    grid = {name: fluent(name) for name in FLUENT}
    # A camera with where the call goes in it.
    arrow = [(4.35, 9.65), (7.65, 6.35)]
    grid["VideoCallOut"] = both(grid["Video"], drawn(1, arrow, [(5.25, 6.35), (7.65, 6.35), (7.65, 8.75)]))
    grid["VideoCallIn"] = both(grid["Video"], drawn(1, arrow, [(4.35, 7.25), (4.35, 9.65), (6.75, 9.65)]))
    for name, path in grid.items():
        left, top, right, bottom = path.bounds
        after, foot = AFTER, MIDDLE + SCALE / 2
        if name in ALONE:
            after, foot = BEFORE, HIGH / 2 + (top + bottom) / 2 * size
        yield name, moved(path, BEFORE - left * size, foot, size, up=True), BEFORE + (right - left) * size + after

    one, two = ticks()
    for name, path in (("Sent", one), ("Delivered", two), ("Pending", clock()), ("Failed", failed())):
        _, top, right, bottom = path.bounds
        # The ticks stand on the line, the clock in the middle of the digits.
        foot = bottom if name in ("Sent", "Delivered") else (top + bottom) / 2 + 0.345
        yield name, moved(path, STAMP - STAMP_AFTER - right, foot, up=True), STAMP
    for name, path in (("ListSent", one), ("ListDelivered", two)):
        left, _, right, bottom = path.bounds
        yield name, moved(path, BEFORE - left, bottom, up=True), BEFORE + right - left + AFTER


def font(made):
    names, glyphs, widths = [".notdef", "space"], {}, {".notdef": EM // 2, "space": round(0.3 * EM)}
    for name in names:
        glyphs[name] = TTGlyphPen(None).glyph()
    for name, path, wide in made:
        pen = TTGlyphPen(None)
        moved(path, scale=EM).draw(Cu2QuPen(pen, 1.0))
        glyphs[name], widths[name] = pen.glyph(), round(wide * EM)
        names.append(name)
    build = FontBuilder(EM, isTTF=True)
    build.setupGlyphOrder(names)
    build.setupCharacterMap({0x20: "space", 0xA0: "space", **{CODES[name]: name for name, _, _ in made}})
    build.setupGlyf(glyphs)
    build.setupHorizontalMetrics({name: (widths[name], getattr(glyphs[name], "xMin", 0)) for name in names})
    # Low and with nothing under its line, so that a line of text with an icon
    # in it is as high as the others.
    high = round(HIGH * EM)
    build.setupHorizontalHeader(ascent=high, descent=0)
    # Regular (bit 6), and its height is the one here (bit 7, which came with
    # version 4): without that Windows takes usWinAscent.
    build.setupOS2(version=4, fsSelection=0x00C0, sTypoAscender=high, sTypoDescender=0, sTypoLineGap=0,
                   usWinAscent=EM, usWinDescent=0)
    build.setupNameTable({
        "familyName": "WinZap Icons", "styleName": "Regular", "uniqueFontIdentifier": "WinZap Icons",
        "fullName": "WinZap Icons", "psName": "WinZapIcons", "version": "Version 1.000",
        "copyright": "Icons (c) 2020 Microsoft Corporation (Fluent UI System Icons, MIT); ticks, clock and call arrows by WinZap.",
    })
    build.setupPost()
    # The same font from the same icons, whenever it is made.
    build.updateHead(created=0, modified=0)
    build.font.recalcTimestamp = False
    return build.font


def shape(path):
    """The path for XAML, in the font's units and y down."""
    out, at = ["F1"], None
    number = lambda value: str(round(value))
    for verb, points in moved(path, scale=EM, up=True).segments:
        spots = [f"{number(x)},{number(y)}" for x, y in points]
        if verb == "moveTo":
            out.append("M" + spots[0])
        elif verb == "lineTo":
            out.append("L" + spots[0])
        elif verb == "curveTo":
            out.append("C" + " ".join(spots))
        elif verb == "qCurveTo":
            # What is between two of its points is on the line too.
            for here, then in zip(points[:-1], points[1:]):
                last = then is points[-1]
                x, y = then if last else ((here[0] + then[0]) / 2, (here[1] + then[1]) / 2)
                out.append(f"Q{number(here[0])},{number(here[1])} {number(x)},{number(y)}")
        elif verb in ("closePath", "endPath"):
            out.append("Z")
    return " ".join(out).replace("F1 M", "F1M", 1)


SHAPES = '''namespace WinZap;

/// <summary>
/// The icons of WinZapIcons (<see cref="KindGlyphs"/>, <see cref="TickShape"/>)
/// as shapes, in the font's units (<see cref="Em"/> to the font's size), y
/// down. For an icon that stands alone in the middle of something: a letter
/// stands on a line, whose height isn't the icon's, and it stood a few pixels
/// high in its circle; a shape is as big as what is drawn of it. Written by
/// tools\\\\icon-font.py, with the font.
/// </summary>
internal static class KindShapes
{
    /// <summary>The font's size in the shapes' units.</summary>
    public const double Em = %d;

    /// <summary>The icon's outline, or "" for a glyph that isn't one of the font's.</summary>
    public static string Of(string glyph) => glyph switch
    {
%s        _ => "",
    };
}
'''


def main():
    made = list(icons())
    assert {name for name, _, _ in made} == set(CODES)
    font(made).save(APP / "Assets/Fonts/WinZapIcons.ttf")
    lines = "".join(
        f'        {"TickShape" if name in ("Sent", "Delivered", "Pending", "Failed") else "KindGlyphs"}.{name} => "{shape(path)}",\n'
        for name, path, _ in sorted(made, key=lambda one: CODES[one[0]]) if not name.startswith("List"))
    (APP / "KindShapes.cs").write_text(SHAPES.replace("\\\\", "\\") % (EM, lines), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
