"""Line icons on a 20 by 20 grid, drawn in code so there are no image files to ship."""
import customtkinter as ctk
from PIL import Image, ImageDraw

SHAPES = {
    "Area": [[(3, 7), (3, 3), (7, 3)], [(13, 3), (17, 3), (17, 7)], [(17, 13), (17, 17), (13, 17)], [(7, 17), (3, 17), (3, 13)]],
    "Window": [[(3, 4), (17, 4), (17, 16), (3, 16), (3, 4)], [(3, 8), (17, 8)]],
    "Screen": [[(2, 4), (18, 4), (18, 14), (2, 14), (2, 4)], [(7, 17), (13, 17)], [(10, 14), (10, 17)]],
    "Undo": [[(7, 4), (3, 8), (7, 12)], [(3, 8), (12, 8), (14, 8.5), (15.5, 10), (16, 12), (15.5, 14), (14, 15.5), (12, 16), (8, 16)]],
    "Redo": [[(13, 4), (17, 8), (13, 12)], [(17, 8), (8, 8), (6, 8.5), (4.5, 10), (4, 12), (4.5, 14), (6, 15.5), (8, 16), (12, 16)]],
    "Settings": [[(3, 6), (17, 6)], [(3, 14), (17, 14)], [(7, 4), (7, 8)], [(13, 12), (13, 16)]],
    "Arrow": [[(4, 16), (16, 4)], [(8, 4), (16, 4), (16, 12)]],
    "Box": [[(3, 5), (17, 5), (17, 15), (3, 15), (3, 5)]],
    "Pen": [[(3, 17), (4, 13), (14, 3), (17, 6), (7, 16), (3, 17)], [(12, 5), (15, 8)]],
    "Highlight": [[(3, 18), (17, 18)], [(6, 14), (5, 10), (12, 3), (16, 7), (9, 14), (6, 14)]],
    "Text": [[(4, 6), (4, 4), (16, 4), (16, 6)], [(10, 4), (10, 16)], [(8, 16), (12, 16)]],
    "Pixelate": [[(x, y), (x + 5, y), (x + 5, y + 5), (x, y + 5), (x, y)] for x, y in ((2.5, 2.5), (12.5, 2.5), (7.5, 7.5), (2.5, 12.5), (12.5, 12.5))],
    "Crop": [[(6, 2), (6, 14), (18, 14)], [(2, 6), (14, 6), (14, 18)]],
}


def _draw(name, color):
    k = 16
    im = Image.new("RGBA", (20 * k, 20 * k), color + "00")
    d = ImageDraw.Draw(im)
    r = 0.8 * k
    for line in SHAPES[name]:
        pts = [(x * k, y * k) for x, y in line]
        d.line(pts, fill=color, width=round(2 * r), joint="curve")
        for x, y in pts:
            d.ellipse((x - r, y - r, x + r, y + r), fill=color)
    return im.resize((80, 80), Image.Resampling.LANCZOS)


def icon(name, light, dark):
    return ctk.CTkImage(_draw(name, light), _draw(name, dark), size=(20, 20))
