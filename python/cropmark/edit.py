"""Annotations and undo history. Nothing here touches the screen."""
import math
from dataclasses import dataclass, field

from PIL import Image, ImageDraw, ImageFont, ImageStat

ARROW, BOX, PEN, HIGHLIGHT, TEXT, PIXELATE, CROP = "Arrow", "Box", "Pen", "Highlight", "Text", "Pixelate", "Crop"
TOOLS = [ARROW, BOX, PEN, HIGHLIGHT, TEXT, PIXELATE, CROP]


def text_px(size):
    return round(10 + size * 4)


def font(size):
    for name in ("seguisb.ttf", "segoeui.ttf"):
        try:
            return ImageFont.truetype(name, text_px(size))
        except OSError:
            pass
    return ImageFont.load_default(text_px(size))


def arrow_shape(a, b, size):
    """The end of the shaft and the three corners of the head."""
    dx, dy = b[0] - a[0], b[1] - a[1]
    length = math.hypot(dx, dy) or 1
    dx, dy = dx / length, dy / length
    head = min(size * 5, length)
    neck = (b[0] - dx * head, b[1] - dy * head)
    half = head * 0.52
    shaft = (neck[0] + dx * head * 0.2, neck[1] + dy * head * 0.2)
    return shaft, [b, (neck[0] - dy * half, neck[1] + dx * half), (neck[0] + dy * half, neck[1] - dx * half)]


@dataclass(frozen=True)
class Mark:
    """One drawing, in image pixels."""
    kind: str
    points: tuple
    color: str = "#E60074"
    size: float = 5
    text: str = ""

    @property
    def bounds(self):
        (x1, y1), (x2, y2) = self.points[0], self.points[-1]
        return min(x1, x2), min(y1, y2), max(x1, x2), max(y1, y2)

    def draw(self, image):
        if self.kind == TEXT:
            ImageDraw.Draw(image).text(self.points[0], self.text, fill=self.color, font=font(self.size))
            return
        # Draw enlarged on a mask of just this mark's region, then shrink it for smooth edges.
        pad = math.ceil(self.size * 3) + 2
        xs, ys = [p[0] for p in self.points], [p[1] for p in self.points]
        left, top = max(0, int(min(xs)) - pad), max(0, int(min(ys)) - pad)
        right, bottom = min(image.width, int(max(xs)) + pad), min(image.height, int(max(ys)) + pad)
        if right <= left or bottom <= top:
            return
        area = (right - left) * (bottom - top)
        k = 4 if area < 1_000_000 else 2
        mask = Image.new("L", ((right - left) * k, (bottom - top) * k))
        d = ImageDraw.Draw(mask)
        pts = [((x - left) * k, (y - top) * k) for x, y in self.points]
        width = max(1, round(self.size * k))
        if self.kind == HIGHLIGHT:
            x1, y1, x2, y2 = self.bounds
            d.rectangle(((x1 - left) * k, (y1 - top) * k, (x2 - left) * k, (y2 - top) * k), fill=90)
        elif self.kind == BOX:
            x1, y1, x2, y2 = self.bounds
            o = self.size / 2
            d.rounded_rectangle(((x1 - o - left) * k, (y1 - o - top) * k, (x2 + o - left) * k, (y2 + o - top) * k), radius=width, outline=255, width=width)
        elif self.kind == PEN:
            r = width / 2
            d.line(pts, fill=255, width=width, joint="curve")
            for x, y in (pts[0], pts[-1]):
                d.ellipse((x - r, y - r, x + r, y + r), fill=255)
        elif self.kind == ARROW:
            shaft, head = arrow_shape(pts[0], pts[-1], width)
            d.line([pts[0], shaft], fill=255, width=width)
            d.polygon(head, fill=255)
        mask = mask.resize((right - left, bottom - top), Image.Resampling.BOX)
        image.paste(self.color, (left, top), mask)


@dataclass(frozen=True)
class State:
    """One step in the undo history."""
    image: Image.Image
    marks: tuple = ()

    def flatten(self):
        if not self.marks:
            return self.image
        out = self.image.copy()
        for m in self.marks:
            m.draw(out)
        return out

    def apply(self, mark):
        """The state after adding a mark, or None if the drag was too small to mean anything."""
        x1, y1, x2, y2 = (round(v, 3) for v in mark.bounds)  # so 200.0000001 does not add a pixel
        if mark.kind in (CROP, PIXELATE):
            box = (max(0, math.floor(x1)), max(0, math.floor(y1)), min(self.image.width, math.ceil(x2)), min(self.image.height, math.ceil(y2)))
            if box[2] - box[0] < 4 or box[3] - box[1] < 4:
                return None
            flat = self.flatten()
            return State(flat.crop(box)) if mark.kind == CROP else State(pixelate(flat, box))
        if mark.kind in (PEN, TEXT) or (x2 - x1) + (y2 - y1) >= 4:
            return State(self.image, self.marks + (mark,))
        return None


def pixelate(image, box):
    """Replaces the pixels themselves with block averages, so the original is not in the saved file."""
    out = image.copy()
    x1, y1, x2, y2 = box
    block = max(16, min(x2 - x1, y2 - y1) // 5)
    for y in range(y1, y2, block):
        for x in range(x1, x2, block):
            b = (x, y, min(x + block, x2), min(y + block, y2))
            out.paste(tuple(round(v) for v in ImageStat.Stat(image.crop(b)).mean), b)
    return out


@dataclass(eq=False)
class Capture:
    """A screenshot with its own undo history."""
    name: str
    path: str = None
    history: list = field(default_factory=list)
    at: int = -1
    saved_at: int = -2

    LIMIT = 40

    @property
    def state(self):
        return self.history[self.at]

    @property
    def dirty(self):
        return self.at >= 0 and self.at != self.saved_at

    def push(self, state):
        if self.saved_at > self.at:
            self.saved_at = -2  # the saved version is on a discarded branch
        del self.history[self.at + 1:]
        self.history.append(state)
        if len(self.history) > self.LIMIT:
            del self.history[0]
            self.saved_at = self.saved_at - 1 if self.saved_at > 0 else -2
        self.at = len(self.history) - 1

    def step(self, by):
        if 0 <= self.at + by < len(self.history):
            self.at += by
            return True
        return False

    def mark_saved(self):
        self.saved_at = self.at
