# Cropmark

A Windows screenshot app: capture an area, a window or a screen, mark it up, then copy or save it.
The Windows version also records an area or the whole screen as an MP4 video, with or without the computer's sound (not the microphone).

[Download the latest installer](https://github.com/vipinkmz1997/cropmark/raw/main/installer/CropmarkSetup.exe)

Shortcuts from any app: Ctrl+Alt+A (area), Ctrl+Alt+W (window), Ctrl+Alt+S (screen), and in the Windows version Ctrl+Alt+R (start or stop recording).
Captures are saved in `Pictures\Cropmark`. There are two versions with the same screenshot and markup tools.

## Python version (`python\`)

Needs Python 3.12 or later on Windows.

    pip install -r python\requirements.txt
    pythonw python\Cropmark.pyw

It has no tray icon: closing the window exits. Minimize it to keep the shortcuts working.
Checks: `python python\test_cropmark.py`

## Windows version (`src\`)

`installer\CropmarkSetup.exe` installs Cropmark for your account, with a Start menu entry. Remove it in Settings > Apps > Installed apps.

- `build.cmd` builds `Cropmark.exe` and `installer\CropmarkSetup.exe` with the C# compiler included in Windows.
- `build.cmd test` builds and runs the checks in `tests\`.

Both programs are unsigned. Smart App Control checks programs every time they start, so while it is on
it may block Cropmark even after it was installed with the protection off. The Python version works either way.

## Web page (`docs\`)

Served by GitHub Pages at https://vipinkmz1997.github.io/cropmark/. The top-level `index.html` sends visitors to `docs`. Its download link points at `installer\CropmarkSetup.exe` on `main`,
so pushing a new installer updates the download.
