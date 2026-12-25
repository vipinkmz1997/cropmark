"""The parts of Windows that Cropmark talks to directly."""
import ctypes
import io
import os
import queue
import threading
from ctypes import wintypes as w

from PIL import ImageGrab

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
dwmapi = ctypes.WinDLL("dwmapi")
shell32 = ctypes.WinDLL("shell32")

EnumProc = ctypes.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
user32.EnumWindows.argtypes = [EnumProc, w.LPARAM]
user32.MonitorFromPoint.argtypes = [w.POINT, w.DWORD]
user32.MonitorFromPoint.restype = w.HANDLE
user32.SetClipboardData.argtypes = [w.UINT, w.HANDLE]
user32.SetClipboardData.restype = w.HANDLE
user32.OpenClipboard.argtypes = [w.HWND]
user32.GetParent.argtypes = [w.HWND]
user32.GetParent.restype = w.HWND
user32.FindWindowW.argtypes = [w.LPCWSTR, w.LPCWSTR]
user32.FindWindowW.restype = w.HWND
user32.SetForegroundWindow.argtypes = [w.HWND]
user32.GetDpiForWindow.argtypes = [w.HWND]
user32.ShowWindow.argtypes = [w.HWND, ctypes.c_int]
kernel32.GlobalAlloc.argtypes = [w.UINT, ctypes.c_size_t]
kernel32.GlobalAlloc.restype = w.HGLOBAL
kernel32.GlobalLock.argtypes = [w.HGLOBAL]
kernel32.GlobalLock.restype = w.LPVOID
kernel32.GlobalUnlock.argtypes = [w.HGLOBAL]
kernel32.GlobalFree.argtypes = [w.HGLOBAL]
kernel32.CreateMutexW.argtypes = [w.LPVOID, w.BOOL, w.LPCWSTR]
kernel32.CreateMutexW.restype = w.HANDLE
dwmapi.DwmGetWindowAttribute.argtypes = [w.HWND, w.DWORD, w.LPVOID, w.DWORD]
dwmapi.DwmSetWindowAttribute.argtypes = [w.HWND, w.DWORD, w.LPVOID, w.DWORD]


class MonitorInfo(ctypes.Structure):
    _fields_ = [("size", w.DWORD), ("monitor", w.RECT), ("work", w.RECT), ("flags", w.DWORD)]


user32.GetMonitorInfoW.argtypes = [w.HANDLE, ctypes.POINTER(MonitorInfo)]


def desktop_bounds():
    """x, y, width, height of all monitors together, in physical pixels."""
    return tuple(user32.GetSystemMetrics(i) for i in (76, 77, 78, 79))


def grab_desktop():
    return ImageGrab.grab(all_screens=True).convert("RGB")


def cursor():
    p = w.POINT()
    user32.GetCursorPos(ctypes.byref(p))
    return p.x, p.y


def monitor_at_cursor():
    """left, top, right, bottom of the monitor under the pointer."""
    info = MonitorInfo(size=ctypes.sizeof(MonitorInfo))
    user32.GetMonitorInfoW(user32.MonitorFromPoint(w.POINT(*cursor()), 2), ctypes.byref(info))
    r = info.monitor
    return r.left, r.top, r.right, r.bottom


def visible_windows():
    """Bounds of other apps' windows, topmost first."""
    found = []

    @EnumProc
    def visit(hwnd, _):
        pid = w.DWORD()
        user32.GetWindowThreadProcessId(w.HWND(hwnd), ctypes.byref(pid))
        if pid.value == os.getpid() or not user32.IsWindowVisible(w.HWND(hwnd)) or user32.IsIconic(w.HWND(hwnd)):
            return True
        cloaked = w.DWORD()
        dwmapi.DwmGetWindowAttribute(hwnd, 14, ctypes.byref(cloaked), 4)
        name = ctypes.create_unicode_buffer(64)
        user32.GetClassNameW(w.HWND(hwnd), name, 64)
        click_through = user32.GetWindowLongW(w.HWND(hwnd), -20) & 0x20
        if cloaked.value or click_through or not user32.GetWindowTextLengthW(w.HWND(hwnd)) or name.value in ("Progman", "WorkerW"):
            return True
        r = w.RECT()
        if dwmapi.DwmGetWindowAttribute(hwnd, 9, ctypes.byref(r), 16) == 0 and r.right - r.left > 20 and r.bottom - r.top > 20:
            found.append((r.left, r.top, r.right, r.bottom))
        return True

    user32.EnumWindows(visit, 0)
    return found


def set_dwm(hwnd, attribute, value):
    dwmapi.DwmSetWindowAttribute(hwnd, attribute, ctypes.byref(ctypes.c_int(value)), 4)


def copy_image(image, hwnd=None):
    """Puts the image on the clipboard as a bitmap and as PNG. False if another app holds the clipboard."""
    bmp, png = io.BytesIO(), io.BytesIO()
    image.convert("RGB").save(bmp, "BMP")
    image.save(png, "PNG")
    if not user32.OpenClipboard(hwnd):
        return False
    try:
        user32.EmptyClipboard()
        ok = _put(8, bmp.getvalue()[14:])  # CF_DIB is a BMP file without its 14-byte file header
        _put(user32.RegisterClipboardFormatW("PNG"), png.getvalue())
        return ok
    finally:
        user32.CloseClipboard()


def _put(fmt, data):
    block = kernel32.GlobalAlloc(2, len(data))
    if not block:
        return False
    ctypes.memmove(kernel32.GlobalLock(block), data, len(data))
    kernel32.GlobalUnlock(block)
    if not user32.SetClipboardData(fmt, block):
        kernel32.GlobalFree(block)
        return False
    return True


class _FileOp(ctypes.Structure):
    _fields_ = [("hwnd", w.HWND), ("func", w.UINT), ("src", w.LPCWSTR), ("dst", w.LPCWSTR), ("flags", ctypes.c_ushort),
                ("aborted", w.BOOL), ("maps", w.LPVOID), ("title", w.LPCWSTR)]


def recycle(path):
    """Moves a file to the Recycle Bin."""
    # 0x40 keeps it recoverable; 0x4000 asks first if it can only be deleted for good.
    op = _FileOp(func=3, src=os.path.abspath(path) + "\0", flags=0x40 | 0x10 | 0x4000)
    code = shell32.SHFileOperationW(ctypes.byref(op))
    if code or op.aborted:
        raise OSError("Windows did not delete the file.")


def claim_single_instance(name, title):
    """True for the first copy. Otherwise brings the running copy forward and returns False."""
    claim_single_instance.handle = kernel32.CreateMutexW(None, False, name)
    if ctypes.get_last_error() != 183:
        return True
    hwnd = user32.FindWindowW(None, title)
    if hwnd:
        user32.ShowWindow(hwnd, 9)
        user32.SetForegroundWindow(hwnd)
    return False


class Hotkeys:
    """Listens for Ctrl+Alt+letter on its own thread and puts the index of each press in `presses`."""

    def __init__(self, letters):
        self.presses = queue.Queue()
        self.ok = [False] * len(letters)
        ready = threading.Event()

        def listen():
            for i, letter in enumerate(letters):
                self.ok[i] = bool(user32.RegisterHotKey(None, i + 1, 0x4000 | 2 | 1, ord(letter)))
            ready.set()
            msg = w.MSG()
            while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
                if msg.message == 0x0312:
                    self.presses.put(msg.wParam - 1)

        threading.Thread(target=listen, daemon=True).start()
        ready.wait(2)
