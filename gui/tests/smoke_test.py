"""Headless GUI test (needs a working osu! install).

  QT_QPA_PLATFORM=offscreen QT_QUICK_BACKEND=software gui/.venv/bin/python gui/tests/smoke_test.py REPLAY.osr [SCREENSHOT_DIR]

Checks: QML loads without any warning, skins load, settings round-trip (default + user ini), replay info loads,
a 10 s preview renders through the backend, and (optionally) writes screenshots of the window to SCREENSHOT_DIR.
"""
import os
import shutil
import sys
import tempfile
import time
from pathlib import Path

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
os.environ.setdefault("QT_QUICK_BACKEND", "software")
sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from PySide6.QtCore import QEventLoop, QPointF, QTimer, QtMsgType, qInstallMessageHandler
from PySide6.QtQuick import QQuickItem
from PySide6.QtGui import QGuiApplication

messages = []
IGNORED = ("propagateSizeHints", "Populating font family aliases", "Using Qt multimedia", "qt.multimedia.ffmpeg")


def handler(mode, ctx, msg):
    if mode in (QtMsgType.QtWarningMsg, QtMsgType.QtCriticalMsg, QtMsgType.QtFatalMsg) and not any(i in msg for i in IGNORED):
        messages.append(msg)


qInstallMessageHandler(handler)

import app as gui  # noqa: E402
import backend as be  # noqa: E402

replay = sys.argv[1] if len(sys.argv) > 1 else None
shot_dir = Path(sys.argv[2]) if len(sys.argv) > 2 else None
if shot_dir:
    shot_dir.mkdir(parents=True, exist_ok=True)

a = QGuiApplication([])
engine, backend = gui.create(a)
assert engine.rootObjects(), "QML failed to load: " + "\n".join(messages)
win = engine.rootObjects()[0]


def wait(cond, timeout=180):
    loop = QEventLoop()
    t = QTimer()
    start = time.time()

    def tick():
        if cond() or time.time() - start > timeout:
            loop.quit()

    t.timeout.connect(tick)
    t.start(100)
    loop.exec()
    t.stop()
    return cond()


def settle(ms=500):
    wait(lambda: False, ms / 1000)


def visible_in_window(name):
    item = win.findChild(QQuickItem, name)
    assert item is not None, name
    y = item.mapToScene(QPointF(0, 0)).y() + item.height()
    return y <= win.height() + 0.5, y


def shot(name):
    if not shot_dir:
        return
    settle(400)
    img = win.grabWindow()
    img.save(str(shot_dir / f"{name}.png"))
    print("screenshot", name)


# 1. skins load asynchronously
assert wait(lambda: not backend.skinsLoading and len(backend.skins) > 3), "skins did not load"
assert backend.skins[0]["name"] == "user", backend.skins[:3]
print("skins:", len(backend.skins))

# 2. settings round trip: default + user ini -> backend -> collect -> ini copy -> parse
orig = be.parse_ini(be.DEFAULT_INI)
orig.update(be.parse_ini(be.SETTINGS_INI))
collected = backend.collect()
for k in be.ALL_KEYS:
    if k in orig:
        x, y = orig[k], collected[k]
        try:
            same = abs(float(x) - float(y)) < 1e-6
        except ValueError:
            same = x.lower() == y.lower()
        assert same, f"round-trip mismatch {k}: file={x!r} backend={y!r}"
tmp = Path(tempfile.mkdtemp()) / "s.ini"
shutil.copy(be.DEFAULT_INI, tmp)
backend.setSetting("BackgroundDim", 0.42)
backend.setSetting("Vertical", True)
backend.setSetting("VerticalImage", "/tmp/a #b.png")
be.write_ini(tmp, backend.collect())
back = be.parse_ini(tmp)
assert back["BackgroundDim"] == "0.42" and back["Vertical"] == "true" and back["VerticalImage"] == "/tmp/a #b.png", back
assert tmp.read_text().count("#") >= be.DEFAULT_INI.read_text().count("#") - 1, "comments lost"
print("settings round-trip ok;", len(be.ALL_KEYS), "keys")
backend.loadSettings()
backend.setSetting("Vertical", False)  # screenshots start from the horizontal layout, whatever the user's ini says
shot("1-empty")

# 2b. the osu! data dir is read-only: outputs inside it are refused, default output moves to ~/Movies/osu-lazer-render
from pathlib import Path as _P  # noqa: E402
assert be.inside_user_osu(be.USER_OSU_DIR / "exports" / "x.mp4") and not be.inside_user_osu(_P("/tmp/x.mp4"))
backend.outputPath = "/tmp/ok-output.mp4"
backend.outputPath = str(be.USER_OSU_DIR / "exports" / "x.mp4")
assert backend.outputPath == "/tmp/ok-output.mp4", "output inside the osu! dir was accepted"
backend._replay_path = str(be.USER_OSU_DIR / "exports" / "a.osr")
assert backend.defaultOutput().startswith(str(_P.home() / "Movies" / "osu-lazer-render")), backend.defaultOutput()
backend._replay_path = ""
backend.outputPath = ""
print("output-dir safety ok")

# 3. arguments
args = backend.settings_args(True)
assert "--preset" in args and "Width=480" in args, args[:6]

# 4. replay info + 10 s preview through the backend
if replay:
    backend.openReplay(replay)
    assert wait(lambda: backend.hasReplay), "no replay info: " + backend.replayError
    print("replay:", backend.replayInfo["display"])
    assert backend.replayInfo.get("backgroundUrl"), "no background in --info"
    shot("2-replay")
    for n in ("renderButton", "renderProgress"):
        ok, bottom = visible_in_window(n)
        assert ok, f"{n} is cut off at 1280x800 (bottom at {bottom}px)"
    print("render button + progress visible at 1280x800 without scrolling")
    t0 = time.time()
    backend.startPreview(0, 10)
    assert wait(lambda: not backend.busy, 300)
    assert backend.previewUrl.isValid() and Path(backend.previewUrl.toLocalFile()).exists(), "preview not rendered: " + backend.log[-400:]
    print(f"preview ok ({time.time() - t0:.1f}s): {backend.previewUrl.toLocalFile()}")
    wait(lambda: False, 2.5)  # let the player show the first frames
    shot("3-preview")
    backend.setSetting("Vertical", True)
    win.setProperty("section", 5)
    settle(500)
    shot("4-vertical")
    win.setProperty("width", 1000)
    win.setProperty("height", 680)
    settle(600)
    shot("8-min-1000x680-vertical")
    backend.setSetting("Vertical", False)
    settle(400)
    shot("9-min-1000x680")
    backend.setSetting("Vertical", True)
    win.setProperty("width", 1280)
    win.setProperty("height", 1120)
    settle(500)
    shot("6-vertical-full")
    win.setProperty("height", 800)
    backend.setSetting("Vertical", False)
    win.setProperty("section", 2)
    settle(300)
    shot("7-skin-section")
    backend.setSetting("CursorTrailStyle", "Rainbow")
    backend.setSetting("CursorGlow", True)
    win.setProperty("section", 6)
    settle(300)
    shot("10-cursor-section")
    backend.setSetting("CursorTrailStyle", "Skin")
    backend.setSetting("CursorGlow", False)
    # light theme
    win.setProperty("useLightTheme", True)
    settle(500)
    shot("5-light")
    win.setProperty("useLightTheme", False)

# no QML warning of any kind is allowed
assert not messages, "warnings:\n" + "\n".join(messages)
print("no QML warnings")
backend.shutdown()
