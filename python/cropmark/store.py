"""Settings and image files."""
import json
import os
from dataclasses import asdict, dataclass, field
from pathlib import Path

from PIL import Image


def data_dir():
    # CROPMARK_DATA lets tests run without touching the user's own settings.
    return Path(os.environ.get("CROPMARK_DATA") or Path(os.environ["APPDATA"]) / "Cropmark")


@dataclass
class Settings:
    auto_copy: bool = True
    auto_save: bool = True
    folder: str = field(default_factory=lambda: str(Path.home() / "Pictures" / "Cropmark"))

    @classmethod
    def load(cls):
        s = cls()
        try:
            raw = json.loads((data_dir() / "python-settings.json").read_text("utf-8"))
            for k, v in raw.items():
                if k in asdict(s) and type(v) is type(getattr(s, k)):
                    setattr(s, k, v)
        except (OSError, ValueError, AttributeError):
            pass
        return s

    def save(self):
        try:
            data_dir().mkdir(parents=True, exist_ok=True)
            (data_dir() / "python-settings.json").write_text(json.dumps(asdict(self), indent=2), "utf-8")
        except OSError:
            pass


def write_image(image, path):
    """Writes beside the target first, so a failed save never damages an existing file."""
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    jpeg = path.suffix.lower() in (".jpg", ".jpeg")
    try:
        image.save(tmp, "JPEG" if jpeg else "PNG", **({"quality": 92} if jpeg else {}))
        os.replace(tmp, path)
    finally:
        tmp.unlink(missing_ok=True)


def read_image(path):
    with Image.open(path) as im:
        return im.convert("RGB")


def free_path(folder, name):
    path, n = Path(folder) / (name + ".png"), 2
    while path.exists():
        path, n = Path(folder) / f"{name} ({n}).png", n + 1
    return str(path)


def recent(folder, limit=30):
    try:
        files = [(p.stat().st_mtime, p) for p in Path(folder).glob("*.png")]
    except OSError:
        return []
    return [str(p) for _, p in sorted(files, reverse=True)[:limit]]
