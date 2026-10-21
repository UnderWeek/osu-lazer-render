"""Headless smoke test (needs a working osu! install): QT_QPA_PLATFORM=offscreen gui/.venv/bin/python gui/tests/smoke_test.py [REPLAY.osr [SCREENSHOT.png]]"""
import os
import shutil
import sys
import tempfile
from pathlib import Path

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from PySide6.QtCore import QEventLoop, QTimer
from PySide6.QtWidgets import QApplication

import app as gui

replay = sys.argv[1] if len(sys.argv) > 1 else None
shot = sys.argv[2] if len(sys.argv) > 2 else "gui.png"

a = QApplication([])
gui.apply_dark_theme(a)
w = gui.MainWindow()
w.show()


def wait(cond, timeout=120):
    loop = QEventLoop()
    t = QTimer()
    elapsed = [0]

    def tick():
        elapsed[0] += 0.2
        if cond() or elapsed[0] > timeout:
            loop.quit()

    t.timeout.connect(tick)
    t.start(200)
    loop.exec()
    t.stop()
    return cond()


# 1. skins load
assert wait(lambda: getattr(w, "skins_loaded", False)), "skins did not load"
n_skins = w.skin_combo.count()
assert n_skins > 3 and w.skin_combo.itemData(0) == "user", n_skins
print("skins:", n_skins)

# 2. settings round trip: ini -> widgets -> collect -> ini copy -> parse
orig = gui.parse_ini(gui.SETTINGS_INI)
collected = w.collect()
for k in gui.ALL_KEYS:
    if k in orig:
        a_, b_ = orig[k], collected[k]
        try:
            same = abs(float(a_) - float(b_)) < 1e-6
        except ValueError:
            same = a_.lower() == b_.lower()
        assert same, f"round-trip mismatch {k}: file={a_!r} widget={b_!r}"
tmp = Path(tempfile.mkdtemp()) / "s.ini"
shutil.copy(gui.SETTINGS_INI, tmp)
w.fields["BackgroundDim"].set("0.42")
w.fields["Vertical"].set("true")
w.fields["VerticalImage"].set("/tmp/x.png")
gui.write_ini(tmp, w.collect())
back = gui.parse_ini(tmp)
assert back["BackgroundDim"] == "0.42" and back["Vertical"] == "true" and back["VerticalImage"] == "/tmp/x.png", back
assert tmp.read_text().count("#") >= gui.SETTINGS_INI.read_text().count("#") - 1, "comments lost"
print("settings round-trip ok;", len(gui.ALL_KEYS), "keys")
w.load_settings()

# 3. arguments
args = w.settings_args(True)
assert "--preset" in args and "Width=480" in args, args[:6]
print("preview args ok")

# 4. replay info
if replay:
    w.set_replay(replay)
    assert wait(lambda: w.replay_info is not None), "no replay info"
    print("replay:", w.replay_info["display"])

w.resize(1280, 860)
a.processEvents()
w.grab().save(shot)
print("screenshot", shot)
w.close()
