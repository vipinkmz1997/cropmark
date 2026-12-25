"""The main window."""
import os
import queue
import tkinter as tk
from datetime import datetime
from pathlib import Path
from tkinter import filedialog, messagebox

import customtkinter as ctk
from PIL import Image, ImageTk

from . import edit, store, win
from .edit import CROP, HIGHLIGHT, PEN, PIXELATE, TEXT, TOOLS, Capture, Mark, State
from .icons import icon
from .overlay import Selector, countdown, crop_marks

TITLE = "Cropmark for Python"
# (light, dark)
BASE, PANEL, BENCH = ("#E6ECF0", "#202A33"), ("#FFFFFF", "#2E3B46"), ("#D3DDE4", "#151C23")
INK, MUTED, HOVER = ("#16242E", "#EDF2F5"), ("#50616E", "#A3B2BE"), ("#CBD6DD", "#3B4A56")
ACCENT, ACCENT_HOVER, ON_ACCENT = ("#D0006A", "#FF6BAE"), ("#AD0058", "#FF8DC1"), ("#FFFFFF", "#1B1016")
COLORS = [("Magenta", "#E60074"), ("Red", "#E5341D"), ("Yellow", "#FFC400"), ("Blue", "#1273EB"), ("Black", "#101820"), ("White", "#FFFFFF")]
MODES, KEYS = ["Area", "Window", "Screen"], "AWS"
TOOL_KEYS = dict(zip("abphtxc", TOOLS))
BUSY = "Another app is using the clipboard. Choose Copy to try again."


class Tip:
    """A short label shown after resting on a control."""

    def __init__(self, widget, text):
        self.widget, self.text, self.job, self.top = widget, text, None, None
        widget.bind("<Enter>", self.wait, add="+")
        widget.bind("<Leave>", self.hide, add="+")
        widget.bind("<ButtonPress>", self.hide, add="+")

    def wait(self, _):
        self.hide()
        self.job = self.widget.after(450, self.show)

    def show(self):
        self.job = None
        self.top = tk.Toplevel(self.widget, bg="#16242E")
        self.top.overrideredirect(True)
        self.top.attributes("-topmost", True)
        tk.Label(self.top, text=self.text, bg="#16242E", fg="white", font=("Segoe UI", 9), padx=8, pady=4).pack()
        self.top.geometry("+%d+%d" % (self.widget.winfo_rootx(), self.widget.winfo_rooty() + self.widget.winfo_height() + 6))

    def hide(self, _=None):
        if self.job:
            self.widget.after_cancel(self.job)
        if self.top:
            self.top.destroy()
        self.job = self.top = None


class App(ctk.CTk):
    def __init__(self, settings, hotkeys=None):
        super().__init__(fg_color=BASE)
        self.settings, self.hotkeys = settings, hotkeys
        self.items, self.current, self.busy = [], None, False
        self.tool, self.ink, self.stroke = TOOLS[0], COLORS[0][1], 5
        self.live, self.entry, self.fitted, self.sheet = None, None, None, None
        self.view = (0, 0, 1.0)  # left, top, scale
        self.title(TITLE)
        # Centre the window and keep all of it above the taskbar.
        s, (left, top, right, bottom) = self.scale, win.monitor_at_cursor()
        w, h = min(1120, int((right - left) / s) - 40), min(740, int((bottom - top) / s) - 110)
        self.geometry("%dx%d+%d+%d" % (w, h, left + (right - left - w * s) // 2, top + max(8, (bottom - top - h * s) // 2 - 45 * s)))
        self.minsize(900, 640)
        ico = Path(__file__).parents[2] / "assets" / "app.ico"
        if ico.exists():
            self.iconbitmap(str(ico))
        self.font = ctk.CTkFont("Segoe UI", 14)
        self.build()
        self.bind("<Key>", self.on_key)
        self.protocol("WM_DELETE_WINDOW", self.quit_app)
        self.mode = None
        self.watch()
        for path in store.recent(settings.folder):
            self.items.append(Capture(Path(path).stem, path))
        self.fill_strip()
        self.select(self.items[0] if self.items else None)

    @property
    def scale(self):
        return win.user32.GetDpiForWindow(self.winfo_id()) / 96

    # ---- layout ----------------------------------------------------------------------------

    def button(self, parent, text="", image=None, command=None, width=38, **kw):
        opts = dict(fg_color="transparent", hover_color=HOVER, text_color=INK, corner_radius=6, height=38, font=self.font)
        opts.update(kw)
        return ctk.CTkButton(parent, text=text, image=image, command=command, width=width, **opts)

    def build(self):
        self.grid_columnconfigure(1, weight=1)
        self.grid_rowconfigure(1, weight=1)

        bar = ctk.CTkFrame(self, fg_color="transparent")
        bar.grid(row=0, column=0, columnspan=2, sticky="ew", padx=16, pady=(10, 10))
        for i, name in enumerate(MODES):
            primary = i == 0
            b = self.button(bar, name, icon(name, *(ON_ACCENT if primary else INK)), lambda m=name: self.begin(m), 96,
                            fg_color=ACCENT if primary else PANEL, hover_color=ACCENT_HOVER if primary else HOVER, text_color=ON_ACCENT if primary else INK)
            b.pack(side="left", padx=(0, 8))
            free = self.hotkeys and self.hotkeys.ok[i]
            Tip(b, f"Capture {name.lower()}" + (f" (Ctrl+Alt+{KEYS[i]})" if free else ""))
        ctk.CTkLabel(bar, text="Delay", text_color=MUTED, font=self.font).pack(side="left", padx=(12, 8))
        self.delay = self.segments(bar, ["Off", "3 s", "10 s"])
        self.delay.set("Off")
        self.delay.pack(side="left")

        def right(text, command, tip, image=None):
            b = self.button(bar, text, image, command)
            b.pack(side="right", padx=(2, 0))
            Tip(b, tip)
            return b
        self.settings_btn = right("", self.toggle_settings, "Settings", icon("Settings", *INK))
        self.save_as_btn = right("Save as", self.save_as, "Ctrl+Shift+S")
        self.save_btn = right("Save", self.save, "Ctrl+S")
        self.copy_btn = right("Copy", self.copy, "Ctrl+C")
        self.step_icons = {n: (icon(n, "#A9B6BF", "#56646F"), icon(n, *INK)) for n in ("Undo", "Redo")}
        self.redo_btn = right("", lambda: self.step(1), "Redo (Ctrl+Y)", self.step_icons["Redo"][1])
        self.undo_btn = right("", lambda: self.step(-1), "Undo (Ctrl+Z)", self.step_icons["Undo"][1])

        rail = ctk.CTkFrame(self, fg_color="transparent")
        rail.grid(row=1, column=0, sticky="n", padx=(16, 10))
        self.tool_btns, self.tool_icons = {}, {}
        for key, name in TOOL_KEYS.items():
            self.tool_icons[name] = icon(name, *INK), icon(name, *PANEL)
            b = self.button(rail, "", self.tool_icons[name][0], lambda t=name: self.pick_tool(t))
            b.pack(pady=(0, 3))
            Tip(b, f"{name} ({key.upper()})")
            self.tool_btns[name] = b
        grid = ctk.CTkFrame(rail, fg_color="transparent")
        grid.pack(pady=(8, 8))
        self.color_btns = {}
        for i, (name, value) in enumerate(COLORS):
            b = ctk.CTkButton(grid, text="", width=20, height=20, corner_radius=10, fg_color=value, hover_color=value, border_color=INK, command=lambda v=value: self.pick_color(v))
            b.grid(row=i // 2, column=i % 2, padx=2, pady=2)
            Tip(b, name)
            self.color_btns[value] = b
        self.size_btns = {}
        for name, size, dot in (("Thin", 3, 2), ("Medium", 5, 4), ("Thick", 9, 8)):
            bars = []
            for pair in (INK, PANEL):
                ims = []
                for c in pair:
                    im = Image.new("RGBA", (80, 80), c + "00")
                    im.paste(c, (4, 40 - dot * 2, 76, 40 + dot * 2))
                    ims.append(im)
                bars.append(ctk.CTkImage(*ims, size=(20, 20)))
            b = self.button(rail, "", bars[0], lambda s=size: self.pick_size(s), height=26)
            b.pack(pady=(0, 2))
            Tip(b, name)
            self.size_btns[size] = b, bars

        self.canvas = tk.Canvas(self, highlightthickness=0, bd=0)
        self.canvas.grid(row=1, column=1, sticky="nsew", padx=(0, 16))
        self.canvas.bind("<Configure>", lambda e: self.redraw(True))
        self.canvas.bind("<ButtonPress-1>", self.press)
        self.canvas.bind("<B1-Motion>", self.drag)
        self.canvas.bind("<ButtonRelease-1>", self.release)
        self.canvas.bind("<Motion>", self.hover)

        self.strip = ctk.CTkScrollableFrame(self, orientation="horizontal", height=92, fg_color="transparent",
                                            scrollbar_button_color=MUTED, scrollbar_button_hover_color=INK)
        foot = ctk.CTkFrame(self, fg_color="transparent")
        foot.grid(row=3, column=0, columnspan=2, sticky="ew", padx=16, pady=(4, 10))
        self.size_label = ctk.CTkLabel(foot, text="", text_color=INK, font=ctk.CTkFont("Bahnschrift", 14))
        self.size_label.pack(side="left")
        self.status = ctk.CTkLabel(foot, text="", text_color=MUTED, font=ctk.CTkFont("Segoe UI", 13))
        self.status.pack(side="left", padx=12)
        self.button(foot, "Open folder", command=self.open_folder, height=30).pack(side="right")
        self.delete_btn = self.button(foot, "Delete", command=self.delete, height=30)
        self.delete_btn.pack(side="right", padx=4)
        Tip(self.delete_btn, "Move this capture to the Recycle Bin (Del)")
        self.pick_tool(self.tool)
        self.pick_color(self.ink)
        self.pick_size(self.stroke)

    def segments(self, parent, values):
        return ctk.CTkSegmentedButton(parent, values=values, font=self.font, height=32, fg_color=PANEL, unselected_color=PANEL,
                                      unselected_hover_color=HOVER, selected_color=HOVER, selected_hover_color=HOVER, text_color=INK)

    def toggle_settings(self):
        if self.sheet:
            self.sheet.destroy()
            self.sheet = None
            return
        f = self.sheet = ctk.CTkFrame(self, fg_color=PANEL, corner_radius=8, border_width=1, border_color=HOVER)
        f.place(relx=1, x=-16, y=54, anchor="ne")
        for text, key in (("Copy each capture", "auto_copy"), ("Save each capture", "auto_save")):
            var = tk.BooleanVar(value=getattr(self.settings, key))

            def changed(k=key, v=var):
                setattr(self.settings, k, v.get())
                self.settings.save()
            ctk.CTkSwitch(f, text=text, variable=var, command=changed, font=self.font, text_color=INK, progress_color=ACCENT).pack(anchor="w", padx=18, pady=(14, 0))
        ctk.CTkLabel(f, text="Save folder", font=self.font, text_color=INK).pack(anchor="w", padx=18, pady=(12, 0))
        ctk.CTkLabel(f, text=self.settings.folder, text_color=MUTED, wraplength=270, justify="left", font=ctk.CTkFont("Segoe UI", 12)).pack(anchor="w", padx=18)
        self.button(f, "Change folder", command=self.choose_folder, fg_color=BASE, height=34).pack(fill="x", padx=18, pady=10)
        ok = self.hotkeys.ok if self.hotkeys else [False] * 3
        lines = [f"{m}: " + (f"Ctrl+Alt+{KEYS[i]}" if ok[i] else "shortcut in use by another app") for i, m in enumerate(MODES)]
        ctk.CTkLabel(f, text="\n".join(lines), text_color=MUTED, justify="left", font=ctk.CTkFont("Segoe UI", 12)).pack(anchor="w", padx=18, pady=(0, 14))

    def watch(self):
        """Picks up shortcut presses and Windows theme changes."""
        mode = ctk.get_appearance_mode()
        if mode != self.mode:
            self.mode = mode
            dark = mode == "Dark"
            self.canvas.configure(bg=BENCH[dark])
            hwnd = win.user32.GetParent(self.winfo_id())
            win.set_dwm(hwnd, 3, 1)  # hide instantly, so the window never appears in a capture
            win.set_dwm(hwnd, 35, 0x332A20 if dark else 0xF0ECE6)  # title bar matches the window (0x00BBGGRR)
            self.redraw()
        try:
            while self.hotkeys:
                self.begin(MODES[self.hotkeys.presses.get_nowait()])
        except queue.Empty:
            pass
        self.after(60, self.watch)

    # ---- capturing -------------------------------------------------------------------------

    def begin(self, mode):
        if self.busy:
            return
        self.busy = True
        self.end_text(True)
        if self.sheet:
            self.toggle_settings()
        self.was_visible = self.state() != "iconic"
        self.withdraw()
        seconds = {"Off": 0, "3 s": 3, "10 s": 10}[self.delay.get()]
        if seconds:
            countdown(self, seconds, self.scale, lambda: self.freeze(mode))
        else:
            self.after(200, self.freeze, mode)

    def freeze(self, mode):
        try:
            bounds = win.desktop_bounds()
            windows = win.visible_windows()
            image = win.grab_desktop()
            if mode == "Screen":
                l, t, r, b = win.monitor_at_cursor()
                self.captured(image.crop((l - bounds[0], t - bounds[1], r - bounds[0], b - bounds[1])))
            else:
                Selector(self, image, bounds, windows, mode == "Window", self.scale, lambda box: self.captured(image.crop(box) if box else None))
        except Exception as e:  # the window is hidden here, so always bring it back
            self.captured(None, f"The capture failed: {e}")

    def captured(self, image, error=""):
        self.busy = False
        if image is None and not error and not self.was_visible:
            self.iconify()
            return
        self.deiconify()
        self.lift()
        self.focus_force()
        if image is None:
            self.say(error)
            return
        self.add(image)

    def add(self, image):
        c = Capture("Screenshot " + datetime.now().strftime("%Y-%m-%d %H.%M.%S"))
        c.push(State(image))
        self.items.insert(0, c)
        self.current = c
        saved = self.settings.auto_save and self.store(c)
        copied = self.settings.auto_copy and win.copy_image(image)
        self.fill_strip()
        self.refresh()
        if self.settings.auto_save and not saved:
            return  # store() has already explained the problem
        if self.settings.auto_copy and not copied:
            self.say(BUSY)
        else:
            self.say({(1, 1): "Copied and saved", (1, 0): "Saved", (0, 1): "Copied, not saved yet", (0, 0): "Not saved yet"}[bool(saved), bool(copied)])

    # ---- the current capture ---------------------------------------------------------------

    def fill_strip(self):
        for child in self.strip.winfo_children():
            child.destroy()
        self.cells = {}
        for c in list(self.items):
            cell = ctk.CTkFrame(self.strip, fg_color=BENCH, corner_radius=4, border_width=2, border_color=BENCH)
            label = tk.Label(cell, bd=0, cursor="hand2")
            label.pack(padx=4, pady=4)
            dot = ctk.CTkFrame(cell, width=11, height=11, corner_radius=6, fg_color=ACCENT)
            label.bind("<Button-1>", lambda e, c=c: self.select(c))
            Tip(label, c.name)
            self.cells[c] = cell, label, dot
            try:
                self.thumb(c)
            except (OSError, ValueError):  # not a readable image
                self.items.remove(c)
                del self.cells[c]
                cell.destroy()
                continue
            cell.pack(side="left", padx=(0, 8))
        if self.items:
            self.strip.grid(row=2, column=0, columnspan=2, sticky="ew", padx=10, pady=(8, 0))
        else:
            self.strip.grid_remove()

    def thumb(self, c):
        im = (c.state.flatten() if c.at >= 0 else store.read_image(c.path)).copy()
        im.thumbnail((round(180 * self.scale), round(76 * self.scale)))
        label = self.cells[c][1]
        label.image = ImageTk.PhotoImage(im)
        label.configure(image=label.image)

    def select(self, c):
        self.end_text(True)
        if c and c.at < 0:
            try:
                c.push(State(store.read_image(c.path)))
                c.mark_saved()
            except OSError:
                self.items.remove(c)
                self.fill_strip()
                self.say(f"{c.name} can't be opened. It may have been moved or deleted.")
                return
        self.current = c
        self.say("")
        self.refresh()

    def refresh(self):
        c = self.current
        self.fitted = None
        for b in (self.copy_btn, self.save_as_btn, self.delete_btn, *self.tool_btns.values(), *(b for b, _ in self.size_btns.values())):
            b.configure(state="normal" if c else "disabled")
        self.save_btn.configure(state="normal" if c and c.dirty else "disabled")
        for b, n, on in ((self.undo_btn, "Undo", bool(c and c.at > 0)), (self.redo_btn, "Redo", bool(c and c.at < len(c.history) - 1))):
            b.configure(state="normal" if on else "disabled", image=self.step_icons[n][on])
        self.size_label.configure(text="%d × %d" % c.state.image.size if c else "")
        for item, (cell, _, dot) in self.cells.items():
            cell.configure(border_color=ACCENT if item is c else BENCH)
            if item.dirty:
                dot.place(relx=1, x=-5, y=5, anchor="ne")
            else:
                dot.place_forget()
        self.redraw()

    def redraw(self, resized=False):
        cv = self.canvas
        if resized:
            self.end_text(True)
            self.fitted = None
        cv.delete("all")
        dark, s = ctk.get_appearance_mode() == "Dark", self.scale
        w, h = cv.winfo_width(), cv.winfo_height()
        if w < 20:
            return
        if not self.current:
            box = (w / 2 - 170 * s, h / 2 - 85 * s, w / 2 + 170 * s, h / 2 + 85 * s)
            crop_marks(cv, box, ACCENT[dark], s)
            cv.create_text(w / 2, h / 2 - 16 * s, text="Capture your screen", fill=INK[dark], font=("Bahnschrift", -round(30 * s)))
            ok = self.hotkeys and self.hotkeys.ok[0]
            cv.create_text(w / 2, h / 2 + 22 * s, text="Choose Area, or press Ctrl+Alt+A from any app." if ok else "Choose Area and drag over what you want to keep.",
                           fill=MUTED[dark], font=("Segoe UI", -round(14 * s)))
            return
        if not self.fitted:
            im = self.current.state.flatten()
            pad = 34 * s
            k = min(1.0, max(1, w - 2 * pad) / im.width, max(1, h - 2 * pad) / im.height)
            size = max(1, round(im.width * k)), max(1, round(im.height * k))
            self.view = (w - size[0]) // 2, (h - size[1]) // 2, k
            self.fitted = ImageTk.PhotoImage(im if k == 1 else im.resize(size, Image.Resampling.LANCZOS))
        x, y, _ = self.view
        cv.create_image(x, y, image=self.fitted, anchor="nw")
        crop_marks(cv, (x, y, x + self.fitted.width(), y + self.fitted.height()), MUTED[dark], s)

    def say(self, text):
        self.status.configure(text=text)

    def step(self, by):
        self.end_text(False)
        if self.current and self.current.step(by):
            self.changed()

    def changed(self):
        self.thumb(self.current)
        self.say("")
        self.refresh()

    def copy(self):
        self.end_text(True)
        if self.current:
            self.say("Copied" if win.copy_image(self.current.state.flatten()) else BUSY)

    def store(self, c):
        try:
            path = c.path or store.free_path(self.settings.folder, c.name)
            store.write_image(c.state.flatten(), path)
        except OSError as e:
            self.say(f"Couldn't save to {self.settings.folder}. {e.strerror or e}")
            return False
        c.path = path
        c.mark_saved()
        return True

    def save(self):
        self.end_text(True)
        c = self.current
        if c and c.dirty and self.store(c):
            self.refresh()
            self.say("Saved")

    def save_as(self):
        self.end_text(True)
        c = self.current
        if not c:
            return
        path = filedialog.asksaveasfilename(parent=self, initialfile=c.name, defaultextension=".png", initialdir=self.settings.folder,
                                            filetypes=[("PNG image", "*.png"), ("JPEG image", "*.jpg")])
        if not path:
            return
        try:
            store.write_image(c.state.flatten(), path)
        except OSError as e:
            self.say(f"Couldn't save the file. {e.strerror or e}")
            return
        if not c.path:
            c.path = path
            c.mark_saved()
        self.refresh()
        self.say(f"Saved to {path}")

    def delete(self):
        self.end_text(False)
        c = self.current
        if not c:
            return
        if not c.path:
            # Nothing on disk means nothing to recover from the Recycle Bin.
            if not messagebox.askokcancel("Cropmark", "This capture was never saved, so it can't be recovered. Delete it?", parent=self):
                return
        elif os.path.exists(c.path):
            try:
                win.recycle(c.path)
            except OSError as e:
                self.say(f"Couldn't delete the file. {e}")
                return
        i = self.items.index(c)
        self.items.remove(c)
        self.fill_strip()
        self.select(self.items[min(i, len(self.items) - 1)] if self.items else None)
        self.say("Moved to the Recycle Bin" if c.path else "Deleted")

    def open_folder(self):
        try:
            os.makedirs(self.settings.folder, exist_ok=True)
            os.startfile(self.settings.folder)
        except OSError as e:
            self.say(f"Couldn't open the folder. {e.strerror or e}")

    def choose_folder(self):
        folder = filedialog.askdirectory(parent=self, initialdir=self.settings.folder, title="Choose where new captures are saved")
        if folder:
            self.settings.folder = str(Path(folder))
            self.settings.save()
            self.toggle_settings()
            self.say(f"New captures will be saved to {self.settings.folder}")

    # ---- drawing ---------------------------------------------------------------------------

    def pick_tool(self, tool):
        self.end_text(True)
        self.tool = tool
        for name, b in self.tool_btns.items():
            on = name == tool
            b.configure(fg_color=INK if on else "transparent", hover_color=INK if on else HOVER, image=self.tool_icons[name][on])

    def pick_color(self, value):
        self.ink = value
        for v, b in self.color_btns.items():
            b.configure(border_width=3 if v == value else 0)

    def pick_size(self, size):
        self.stroke = size
        for s, (b, bars) in self.size_btns.items():
            on = s == size
            b.configure(fg_color=INK if on else "transparent", hover_color=INK if on else HOVER, image=bars[on])

    def image_stroke(self):
        # Keep strokes a similar visual weight on small crops and 4K screens.
        return self.stroke * max(1, self.current.state.image.width / 1600)

    def to_image(self, e):
        x, y, k = self.view
        w, h = self.current.state.image.size
        return max(0, min(w, (e.x - x) / k)), max(0, min(h, (e.y - y) / k))

    def inside(self, e):
        x, y, _ = self.view
        return bool(self.current and self.fitted) and x <= e.x < x + self.fitted.width() and y <= e.y < y + self.fitted.height()

    def hover(self, e):
        self.canvas.configure(cursor=("xterm" if self.tool == TEXT else "crosshair") if self.inside(e) else "")

    def press(self, e):
        if self.sheet:
            self.toggle_settings()
        if self.entry:
            self.end_text(True)
            return
        self.canvas.focus_set()
        if not self.inside(e):
            return
        if self.tool == TEXT:
            self.begin_text(self.to_image(e))
        else:
            self.live = [self.to_image(e)]

    def drag(self, e):
        if not self.live:
            return
        p = self.to_image(e)
        if self.tool == PEN:
            self.live.append(p)
        else:
            self.live = [self.live[0], p]
        # A quick preview; the finished mark is drawn into the image on release.
        cv, (x, y, k) = self.canvas, self.view
        cv.delete("live")
        pts = [(x + px * k, y + py * k) for px, py in self.live]
        width = max(1, self.image_stroke() * k)
        a, b = pts[0], pts[-1]
        if self.tool == PEN:
            cv.create_line(*pts, fill=self.ink, width=width, capstyle="round", joinstyle="round", tags="live")
        elif self.tool == edit.ARROW:
            shaft, head = edit.arrow_shape(a, b, width)
            cv.create_line(a, shaft, fill=self.ink, width=width, tags="live")
            cv.create_polygon(*head, fill=self.ink, tags="live")
        elif self.tool == HIGHLIGHT:
            cv.create_rectangle(a, b, fill=self.ink, outline="", stipple="gray25", tags="live")
        elif self.tool in (CROP, PIXELATE):
            cv.create_rectangle(a, b, outline="#E60074", width=2, dash=(6, 4), tags="live")
        else:
            cv.create_rectangle(a, b, outline=self.ink, width=width, tags="live")

    def release(self, _):
        if self.live:
            points, self.live = self.live, None
            self.commit(Mark(self.tool, tuple(points), self.ink, self.image_stroke()))

    def commit(self, mark):
        new = self.current.state.apply(mark)
        if new:
            self.current.push(new)
            self.changed()
        else:
            self.redraw()

    def begin_text(self, at):
        x, y, k = self.view
        size = self.image_stroke()
        e = tk.Entry(self.canvas, font=("Segoe UI Semibold", -max(8, round(edit.text_px(size) * k))), fg=self.ink, insertbackground=self.ink,
                     bg="#101820" if self.ink != "#101820" else "#FFFFFF", bd=0, highlightthickness=0, width=18)
        self.canvas.create_window(x + at[0] * k, y + at[1] * k, window=e, anchor="nw")
        self.entry = e, at, self.ink, size
        e.bind("<Return>", lambda _: self.end_text(True))
        e.bind("<Escape>", lambda _: self.end_text(False))
        e.focus_set()

    def end_text(self, keep):
        if not self.entry:
            return
        (e, at, color, size), self.entry = self.entry, None
        text = e.get().strip()
        e.destroy()
        if keep and text and self.current:
            self.commit(Mark(TEXT, (at,), color, size, text))
        else:
            self.redraw()

    def on_key(self, e):
        if self.entry:
            return
        ctrl, shift, alt = e.state & 4, e.state & 1, e.state & 0x20000
        key = e.keysym.lower()
        if ctrl and not alt:
            action = {"c": self.copy, "s": self.save_as if shift else self.save, "z": lambda: self.step(-1), "y": lambda: self.step(1)}.get(key)
            if action:
                action()
        elif not alt and key == "delete":
            self.delete()
        elif not alt and self.current and key in TOOL_KEYS:
            self.pick_tool(TOOL_KEYS[key])

    # ---- closing ---------------------------------------------------------------------------

    def quit_app(self):
        self.end_text(True)
        dirty = [c for c in self.items if c.dirty]
        if dirty:
            what = "1 capture" if len(dirty) == 1 else f"{len(dirty)} captures"
            answer = messagebox.askyesnocancel("Cropmark", f"Save changes to {what} before exiting?", parent=self)
            if answer is None or (answer and not all(self.store(c) for c in dirty)):
                return
        self.destroy()


def main():
    if not win.claim_single_instance("Local\\Cropmark.Python.Running", TITLE):
        return
    ctk.set_appearance_mode("system")
    App(store.Settings.load(), win.Hotkeys(KEYS)).mainloop()
