"""Checks on a made-up image. Run: python test_cropmark.py [folder for pictures of the interface]"""
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from PIL import Image, ImageDraw, ImageGrab

from cropmark import app as ui, edit, overlay, store
from cropmark.edit import Capture, Mark, State

PINK = (0xE6, 0, 0x74)


def sample(w=1600, h=1000):
    im = Image.linear_gradient("L").resize((w, h)).convert("RGB")
    d = ImageDraw.Draw(im)
    d.rectangle((w * .12, h * .15, w * .88, h * .85), fill="white")
    for i in range(6):
        d.text((w * .16, h * (.22 + i * .09)), f"Sample line {i + 1} for testing the editor", fill="black", font=edit.font(8))
    return im


class EditTests(unittest.TestCase):
    def setUp(self):
        self.im = sample()
        self.s = State(self.im)

    def test_marks_draw_and_leave_the_rest_alone(self):
        for kind, at in ((edit.BOX, (500, 300)), (edit.ARROW, (400, 350)), (edit.PEN, (500, 350))):
            pts = {edit.BOX: ((300, 300), (700, 420)), edit.ARROW: ((300, 300), (700, 500)), edit.PEN: ((300, 350), (700, 350))}[kind]
            out = self.s.apply(Mark(kind, pts, size=6)).flatten()
            self.assertEqual(out.getpixel(at), PINK, kind)
            self.assertEqual(out.getpixel((1500, 50)), self.im.getpixel((1500, 50)))
        self.assertEqual(self.s.flatten().tobytes(), sample().tobytes())

    def test_marks_at_the_edges(self):
        for kind in (edit.BOX, edit.ARROW, edit.PEN, edit.HIGHLIGHT):
            self.s.apply(Mark(kind, ((0, 0), (1600, 1000)), size=9)).flatten()
            self.s.apply(Mark(kind, ((1600, 1000), (1590, 990)), size=9)).flatten()

    def test_pixelate_is_uniform_and_destructive(self):
        out = self.s.apply(Mark(edit.PIXELATE, ((240, 210), (900, 290)))).image
        self.assertEqual(len(out.crop((240, 210, 256, 226)).getcolors()), 1)
        self.assertEqual(out.getpixel((239, 210)), self.im.getpixel((239, 210)))

    def test_crop(self):
        out = self.s.apply(Mark(edit.CROP, ((1000, 700), (200, 200)))).image
        self.assertEqual(out.size, (800, 500))
        self.assertEqual(out.getpixel((10, 10)), self.im.getpixel((210, 210)))

    def test_tiny_drags_do_nothing(self):
        for kind in (edit.CROP, edit.PIXELATE, edit.BOX, edit.ARROW):
            self.assertIsNone(self.s.apply(Mark(kind, ((10, 10), (11, 11)))))
            self.assertIsNone(self.s.apply(Mark(kind, ((10, 10),))))

    def test_history(self):
        c = Capture("x")
        c.push(self.s)
        self.assertTrue(c.dirty)
        c.mark_saved()
        c.push(self.s)
        self.assertTrue(c.dirty)
        c.step(-1)
        self.assertFalse(c.dirty)
        c.step(1)
        c.mark_saved()
        c.step(-1)
        c.push(self.s)
        self.assertTrue(c.dirty, "saved version was on the discarded branch")
        for _ in range(60):
            c.push(self.s)
        self.assertEqual(len(c.history), 40)
        self.assertTrue(c.dirty)

    def test_selection_box(self):
        self.assertEqual(overlay.span((300, 250), (1099, 749), (1600, 1000)), (300, 250, 1100, 750))
        self.assertEqual(overlay.span((1099, 749), (300, 250), (1600, 1000)), (300, 250, 1100, 750))
        self.assertEqual(overlay.span((0, 0), (1700, 1100), (1600, 1000)), (0, 0, 1600, 1000))


class AppTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        os.environ["CROPMARK_DATA"] = self.tmp.name
        self.set = store.Settings(auto_copy=False, folder=str(Path(self.tmp.name) / "out"))
        self.set.save()
        self.app = ui.App(self.set)
        self.app.report_callback_exception = lambda *a: self.errors.append(a)
        self.errors = []
        self.settle()

    def tearDown(self):
        self.app.destroy()
        self.tmp.cleanup()
        self.assertEqual(self.errors, [])

    def settle(self):
        end = time.time() + .5
        while time.time() < end:
            self.app.update()
            time.sleep(.01)

    def shoot(self, name):
        if not PICTURES:
            return
        self.app.lift()
        self.settle()
        ImageGrab.grab(window=ui.win.user32.GetParent(self.app.winfo_id())).save(Path(PICTURES) / (name + ".png"))

    def drag(self, tool, *points):
        x, y, k = self.app.view
        ev = [SimpleNamespace(x=x + a * k, y=y + b * k) for a, b in points]
        self.app.pick_tool(tool)
        self.app.press(ev[0])
        for e in ev[1:]:
            self.app.drag(e)
        self.app.release(ev[-1])

    def test_settings_survive(self):
        self.assertEqual(store.Settings.load(), self.set)

    def test_capture_edit_save_reload(self):
        self.shoot("py-empty")
        a = self.app
        a.add(sample(700, 900))
        a.add(sample())
        a.add(sample())
        self.settle()
        c = a.current
        self.assertEqual(len(os.listdir(self.set.folder)), 3)
        self.assertFalse(c.dirty)
        self.assertEqual(store.read_image(c.path).tobytes(), sample().tobytes())
        self.drag(edit.BOX, (300, 300), (700, 420))
        self.drag(edit.ARROW, (1200, 700), (720, 440))
        self.drag(edit.HIGHLIGHT, (250, 480), (800, 540))
        self.drag(edit.PEN, (900, 300), (950, 340), (1000, 290), (1050, 350))
        self.drag(edit.PIXELATE, (240, 570), (900, 640))
        a.pick_tool(edit.TEXT)
        x, y, k = a.view
        a.press(SimpleNamespace(x=x + 1000 * k, y=y + 720 * k))
        a.entry[0].insert(0, "Look here")
        a.end_text(True)
        self.assertEqual(c.at, 6)
        self.assertTrue(c.dirty)
        self.shoot("py-editor")
        ui.ctk.set_appearance_mode("dark")
        self.settle()
        a.toggle_settings()
        self.shoot("py-dark")
        ui.ctk.set_appearance_mode("system")
        a.save()
        self.assertFalse(c.dirty)
        self.assertEqual(store.read_image(c.path).tobytes(), c.state.flatten().tobytes())
        self.drag(edit.CROP, (200, 200), (1000, 700))
        self.assertEqual(c.state.image.size, (800, 500))
        a.step(-1)
        self.assertFalse(c.dirty)
        a.select(a.items[2])
        self.assertEqual(a.current.state.image.size, (700, 900))
        self.assertEqual(len(store.recent(self.set.folder)), 3)

    def test_cancel_failure_and_unreadable_files(self):
        self.app.was_visible = True
        self.app.captured(None)
        self.assertIsNone(self.app.current)
        self.app.captured(None, "The capture failed: x")
        self.assertIn("failed", self.app.status.cget("text"))
        with mock.patch.object(store, "write_image", side_effect=OSError(28, "No space left")):
            self.app.add(sample())
        self.assertIn("Couldn't save", self.app.status.cget("text"))
        self.assertTrue(self.app.current.dirty)
        bad = Path(self.set.folder) / "broken.png"
        bad.parent.mkdir(exist_ok=True)
        bad.write_bytes(b"not an image")
        self.app.items.append(Capture("broken", str(bad)))
        self.app.fill_strip()
        self.assertEqual(len(self.app.items), 1)


PICTURES = sys.argv.pop(1) if len(sys.argv) > 1 else None
if __name__ == "__main__":
    unittest.main(verbosity=2)
