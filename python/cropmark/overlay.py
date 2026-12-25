"""Full-screen selection over a frozen copy of the desktop, and the countdown."""
import tkinter as tk

from PIL import Image, ImageTk

from . import win

MAGENTA, INK, FONT = "#E60074", "#16242E", "Bahnschrift"


def span(a, b, size):
    """The selected box, counting the pixel under the pointer at both ends."""
    return (max(0, min(a[0], b[0])), max(0, min(a[1], b[1])), min(size[0], max(a[0], b[0]) + 1), min(size[1], max(a[1], b[1]) + 1))


def crop_marks(canvas, box, color, scale=1, width=2, tag="marks"):
    """Printer's crop marks: short lines just outside each corner."""
    gap, length = 6 * scale, 14 * scale
    x1, y1, x2, y2 = box
    for x, dx in ((x1, -1), (x2, 1)):
        for y, dy in ((y1, -1), (y2, 1)):
            canvas.create_line(x + dx * gap, y, x + dx * (gap + length), y, fill=color, width=width, tags=tag)
            canvas.create_line(x, y + dy * gap, x, y + dy * (gap + length), fill=color, width=width, tags=tag)


class Selector:
    """Calls done(box) with a box in image pixels, or done(None) if cancelled."""

    def __init__(self, root, image, bounds, windows, pick_window, scale, done):
        self.image, self.done, self.scale, self.pick_window = image, done, scale, pick_window
        self.ox, self.oy = bounds[:2]
        self.windows = [(l - self.ox, t - self.oy, r - self.ox, b - self.oy) for l, t, r, b in windows]
        self.start, self.pending = None, None
        self.cur = self.pointer()
        self.top = tk.Toplevel(root)
        self.top.withdraw()
        self.top.overrideredirect(True)
        self.top.geometry("%dx%d+%d+%d" % (bounds[2], bounds[3], self.ox, self.oy))
        self.top.attributes("-topmost", True)
        c = self.canvas = tk.Canvas(self.top, highlightthickness=0, bd=0, bg="black", cursor="hand2" if pick_window else "crosshair")
        c.pack(fill="both", expand=True)
        self.dim = ImageTk.PhotoImage(Image.blend(image, Image.new("RGB", image.size, (10, 18, 26)), 0.47))
        c.create_image(0, 0, image=self.dim, anchor="nw")
        c.bind("<ButtonPress-1>", self.press)
        c.bind("<Motion>", self.move)
        c.bind("<B1-Motion>", self.move)
        c.bind("<ButtonRelease-1>", self.release)
        c.bind("<ButtonRelease-3>", lambda e: self.finish(None))
        self.top.bind("<Escape>", lambda e: self.finish(None))
        self.top.deiconify()
        self.top.focus_force()
        self.redraw()

    def pointer(self):
        x, y = win.cursor()
        return x - self.ox, y - self.oy

    def target(self):
        if self.pick_window:
            x, y = self.cur
            for l, t, r, b in self.windows:
                if l <= x < r and t <= y < b:
                    return max(0, l), max(0, t), min(self.image.width, r), min(self.image.height, b)
            return None
        return span(self.start, self.cur, self.image.size) if self.start else None

    def press(self, e):
        self.cur = self.start = (e.x, e.y)
        self.redraw()

    def move(self, e):
        self.cur = (e.x, e.y)
        if not self.pending:  # draw once per batch of mouse events
            self.pending = self.top.after_idle(self.redraw)

    def release(self, e):
        if not self.start:
            return
        self.cur = (e.x, e.y)
        box = self.target()
        self.start = None
        # A stray click in area mode is not a selection.
        if box and box[2] - box[0] >= 3 and box[3] - box[1] >= 3:
            self.finish(box)
        else:
            self.redraw()

    def finish(self, box):
        if self.top is None:
            return
        top, self.top = self.top, None
        top.destroy()
        self.done(box)

    def redraw(self):
        self.pending = None
        if self.top is None:
            return
        c, s = self.canvas, self.scale
        c.delete("live")
        box = self.target()
        if box and box[2] > box[0] and box[3] > box[1]:
            self.bright = ImageTk.PhotoImage(self.image.crop(box))
            c.create_image(box[0], box[1], image=self.bright, anchor="nw", tags="live")
            c.create_rectangle(box[0] - 1, box[1] - 1, box[2], box[3], outline=MAGENTA, width=2, tags="live")
            crop_marks(c, (box[0] - 1, box[1] - 1, box[2], box[3]), "white", s, 2, "live")
            y = box[3] + 24 * s
            self.pill(f"{box[2] - box[0]} × {box[3] - box[1]}", box[0], y if y + 30 * s < self.image.height else box[3] - 40 * s, 14)
        if not self.pick_window:
            self.loupe()
        if not self.start:
            l, t, r, _ = win.monitor_at_cursor()
            text = "Click the window you want. Esc to cancel." if self.pick_window else "Drag to select an area. Esc to cancel."
            self.pill(text, (l + r) / 2 - self.ox, t - self.oy + 28 * s, 16, "n")

    def pill(self, text, x, y, size, anchor="nw"):
        s = self.scale
        dx = 0 if anchor == "n" else 10 * s
        t = self.canvas.create_text(x + dx, y + 5 * s, text=text, fill="white", font=(FONT, -round(size * s)), anchor=anchor, tags="live")
        x1, y1, x2, y2 = self.canvas.bbox(t)
        self.canvas.create_rectangle(x1 - 10 * s, y1 - 5 * s, x2 + 10 * s, y2 + 5 * s, fill=INK, outline="", tags="live")
        self.canvas.tag_raise(t)

    def loupe(self):
        n, cell = 15, round(8 * self.scale)
        size, off = n * cell, 24 * self.scale
        cx, cy = self.cur
        x = cx + off if cx + off + size < self.image.width else cx - off - size
        y = cy + off if cy + off + size < self.image.height else cy - off - size
        near = self.image.crop((cx - n // 2, cy - n // 2, cx + n // 2 + 1, cy + n // 2 + 1)).resize((size, size), Image.Resampling.NEAREST)
        self.zoomed = ImageTk.PhotoImage(near)
        c, m = self.canvas, n // 2 * cell
        c.create_image(x, y, image=self.zoomed, anchor="nw", tags="live")
        c.create_rectangle(x, y, x + size, y + size, outline="white", width=2, tags="live")
        c.create_rectangle(x + m, y + m, x + m + cell, y + m + cell, outline=MAGENTA, width=2, tags="live")


def countdown(root, seconds, scale, done):
    """Counts down in a small window that never takes focus, so open menus stay open."""
    size = round(96 * scale)
    top = tk.Toplevel(root, bg=MAGENTA)
    top.withdraw()
    top.overrideredirect(True)
    top.attributes("-topmost", True)
    left, _, right, bottom = win.monitor_at_cursor()
    top.geometry("%dx%d+%d+%d" % (size, size, (left + right - size) // 2, bottom - size - round(80 * scale)))
    label = tk.Label(top, bg=INK, fg="white", font=(FONT, -round(44 * scale)))
    label.pack(fill="both", expand=True, padx=3, pady=3)
    top.deiconify()

    def tick(n):
        if n == 0:
            top.destroy()
            root.after(100, done)
            return
        label.configure(text=str(n))
        root.after(1000, tick, n - 1)

    tick(seconds)
