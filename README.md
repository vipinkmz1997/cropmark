# Cropmark

A Windows screenshot app: capture an area, a window or a screen, mark it up, then copy or save it.
Shortcuts from any app: Ctrl+Alt+A (area), Ctrl+Alt+W (window), Ctrl+Alt+S (screen).
Captures are saved in `Pictures\Cropmark`. There are two versions with the same tools.

## Python version (`python\`)

Needs Python 3.12 or later on Windows.

    pip install -r python\requirements.txt
    pythonw python\Cropmark.pyw

It has no tray icon: closing the window exits. Minimize it to keep the shortcuts working.
Checks: `python python\test_cropmark.py`

## Windows version (`src\`)

Run `build.cmd` first; the programs it makes are not kept in this repository.
`CropmarkSetup.exe` installs Cropmark for your account, with a Start menu entry. Remove it in Settings > Apps > Installed apps.

- `build.cmd` builds `Cropmark.exe` and `CropmarkSetup.exe` with the C# compiler included in Windows.
- `build.cmd test` builds and runs the checks in `tests\`.

Both programs are unsigned. Smart App Control checks programs every time they start, so while it is on
it may block Cropmark even after it was installed with the protection off. The Python version works either way.
