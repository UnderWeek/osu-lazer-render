#!/usr/bin/env python3
"""GUI for the osu!lazer replay renderer (render.sh). PySide6.

All rendering is done by render.sh (never blocks the UI: QProcess). Replay info and the skin list come from the renderer
(`--info`, `--list-skins --json`), settings are loaded from / saved to render-settings.ini (comments are kept).
"""
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import tempfile
from pathlib import Path

from PySide6.QtCore import QProcess, QProcessEnvironment, Qt, QTimer, QUrl
from PySide6.QtGui import QColor, QImage, QPalette
from PySide6.QtMultimedia import QAudioOutput, QMediaPlayer
from PySide6.QtMultimediaWidgets import QVideoWidget
from PySide6.QtWidgets import (QApplication, QCheckBox, QComboBox, QDoubleSpinBox, QFileDialog, QFormLayout, QGroupBox,
                               QHBoxLayout, QLabel, QLineEdit, QMessageBox, QPlainTextEdit, QProgressBar, QPushButton,
                               QScrollArea, QSizePolicy, QSlider, QSpinBox, QSplitter, QVBoxLayout, QWidget)

ROOT = Path(os.environ.get("OSU_RENDER_ROOT") or Path(__file__).resolve().parent.parent)
RENDER_SH = ROOT / "render.sh"
SETTINGS_INI = ROOT / "render-settings.ini"  # the user's own file (untracked)
DEFAULT_INI = ROOT / "render-settings.default.ini"  # pristine defaults (tracked, never written)


# ----------------------------------------------------------------------------------------------------------------- settings schema
# (key, kind, label, default, extra)   kinds: int, float, bool, choice, slider, skin, path
GROUPS = [
    ("Video", [
        ("Width", "int", "Width", "1920", (64, 16384)),
        ("Height", "int", "Height", "1080", (64, 16384)),
        ("Fps", "int", "FPS", "60", (1, 480)),
        ("Encoder", "choice", "Encoder", "libx264", ["libx264", "h264_videotoolbox"]),
        ("Crf", "int", "CRF (libx264 quality, lower = better)", "18", (0, 51)),
    ]),
    ("Background", [
        ("BackgroundDim", "slider", "Dim", "0.7", (0, 1, 100)),
        ("BackgroundBlur", "slider", "Blur", "0", (0, 1, 100)),
        ("ShowStoryboard", "bool", "Storyboard", "true", None),
        ("ShowVideo", "bool", "Beatmap video", "false", None),
        ("BeatmapSkins", "bool", "Beatmap skins", "true", None),
        ("BeatmapColours", "bool", "Beatmap colours", "true", None),
        ("BeatmapHitsounds", "bool", "Beatmap hitsounds", "true", None),
        ("LightenDuringBreaks", "bool", "Lighten during breaks", "true", None),
        ("FadePlayfieldWhenHealthLow", "bool", "Fade playfield when health low", "true", None),
    ]),
    ("Skin", [
        ("Skin", "skin", "Skin", "default", None),
    ]),
    ("HUD", [
        ("HUDVisibilityMode", "choice", "HUD", "Always", ["Always", "Never", "HideDuringGameplay"]),
        ("ShowLeaderboard", "bool", "Score panel (left)", "true", None),
        ("ShowKeyCounter", "bool", "Key counter", "true", None),
        ("ShowHealthDisplay", "bool", "Health bar", "true", None),
        ("GameplayCursorSize", "slider", "Cursor size", "1.0", (0.1, 2, 100)),
        ("AutoCursorSize", "bool", "Auto cursor size", "false", None),
        ("HitLighting", "bool", "Hit lighting", "true", None),
    ]),
    ("Audio", [
        ("MusicVolume", "slider", "Music volume", "1.0", (0, 1, 100)),
        ("HitsoundVolume", "slider", "Hitsound volume", "0.6", (0, 1, 100)),
        ("MasterVolume", "slider", "Master gain", "1.0", (0, 3, 100)),
        ("PositionalHitsoundsLevel", "slider", "Positional hitsounds", "0.2", (0, 1, 100)),
    ]),
    ("Vertical / Shorts", [
        ("Vertical", "bool", "Vertical mode (post-process)", "false", None),
        ("VerticalWidth", "int", "Output width", "1080", (64, 8192)),
        ("VerticalHeight", "int", "Output height", "1920", (64, 8192)),
        ("VerticalBlurSigma", "float", "Background blur sigma", "30", (0, 500)),
        ("VerticalImage", "path", "Overlay image (PNG)", "", None),
        ("VerticalImageY", "int", "Image Y", "200", (-8192, 8192)),
        ("VerticalImageMaxWidth", "int", "Image max width (0 = original)", "0", (0, 8192)),
        ("VerticalImageFadeInStart", "float", "Image fade-in start (s)", "2", (0, 3600)),
        ("VerticalImageFadeInDuration", "float", "Image fade-in duration (s)", "2", (0, 3600)),
        ("VerticalImageFadeOutStart", "float", "Image fade-out start (s)", "5", (0, 3600)),
        ("VerticalImageFadeOutDuration", "float", "Image fade-out duration (s)", "2", (0, 3600)),
        ("VerticalFadeIn", "float", "Video/audio fade-in (s)", "3", (0, 3600)),
        ("VerticalFadeOut", "float", "Video/audio fade-out (s)", "3", (0, 3600)),
    ]),
    ("Misc", [
        ("SkipIntro", "bool", "Skip intro (start ~1 s before first object)", "false", None),
        ("UseUserSettings", "bool", "Take unspecified settings from my game.ini", "false", None),
    ]),
]

ALL_KEYS = [k for _, items in GROUPS for (k, *_rest) in items]
FIXED_SKINS = ["user", "default", "classic"]


def fmt_float(v: float) -> str:
    s = f"{v:.3f}".rstrip("0").rstrip(".")
    return s if s else "0"


def _split_value(rest: str) -> tuple[str, str]:
    """Split the text after '=' into (value, trailing comment). Quoted values may contain '#'."""
    rest = rest.lstrip()
    if rest.startswith('"'):
        close = rest.find('"', 1)
        if close > 0:
            return rest[1:close], rest[close + 1:].strip()
    value, hash_, comment = rest.partition("#")
    return value.strip(), (hash_ + comment).strip()


def parse_ini(path: Path) -> dict:
    values = {}
    if not path.exists():
        return values
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        k, v = line.split("=", 1)
        values[k.strip()] = _split_value(v)[0]
    return values


def write_ini(path: Path, values: dict) -> None:
    """Rewrite values in place, keeping comments / layout. Missing keys are appended."""
    def quote(v: str) -> str:
        return f'"{v}"' if "#" in v else v

    lines = path.read_text(encoding="utf-8").splitlines() if path.exists() else []
    seen = set()
    out = []
    for line in lines:
        m = re.match(r"^(\s*)([A-Za-z0-9_]+)(\s*=\s*)(.*)$", line)
        if m and m.group(2) in values and not line.lstrip().startswith("#"):
            key = m.group(2)
            seen.add(key)
            comment = _split_value(m.group(4))[1]
            head = f"{m.group(1)}{key}{m.group(3)}{quote(values[key])}"
            out.append(head + " " * max(2, 24 - len(head)) + comment if comment else head)
        else:
            out.append(line)
    for k, v in values.items():
        if k not in seen:
            out.append(f"{k} = {quote(v)}")
    path.write_text("\n".join(out) + "\n", encoding="utf-8")


# ----------------------------------------------------------------------------------------------------------------- widgets
class SliderField(QWidget):
    def __init__(self, lo, hi, scale):
        super().__init__()
        self.scale = scale
        self.slider = QSlider(Qt.Horizontal)
        self.slider.setRange(int(round(lo * scale)), int(round(hi * scale)))
        self.label = QLabel()
        self.label.setMinimumWidth(42)
        self.label.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        lay = QHBoxLayout(self)
        lay.setContentsMargins(0, 0, 0, 0)
        lay.addWidget(self.slider, 1)
        lay.addWidget(self.label)
        self.slider.valueChanged.connect(lambda v: self.label.setText(fmt_float(v / self.scale)))

    def get(self):
        return fmt_float(self.slider.value() / self.scale)

    def set(self, text):
        self.slider.setValue(int(round(float(text) * self.scale)))
        self.label.setText(fmt_float(self.slider.value() / self.scale))


class PathField(QWidget):
    def __init__(self):
        super().__init__()
        self.edit = QLineEdit()
        self.edit.setPlaceholderText("(none)")
        btn = QPushButton("...")
        btn.setFixedWidth(32)
        clr = QPushButton("x")
        clr.setFixedWidth(26)
        lay = QHBoxLayout(self)
        lay.setContentsMargins(0, 0, 0, 0)
        lay.addWidget(self.edit, 1)
        lay.addWidget(btn)
        lay.addWidget(clr)
        btn.clicked.connect(self.browse)
        clr.clicked.connect(lambda: self.edit.setText(""))

    def browse(self):
        p, _ = QFileDialog.getOpenFileName(self, "Overlay image", self.edit.text() or str(Path.home()), "Images (*.png *.jpg *.jpeg *.webp)")
        if p:
            self.edit.setText(p)

    def get(self):
        return self.edit.text().strip()

    def set(self, text):
        self.edit.setText(text)


class Field:
    """Uniform get()/set() access to a settings widget as a string value."""

    def __init__(self, kind, widget):
        self.kind, self.widget = kind, widget

    def get(self) -> str:
        w = self.widget
        if self.kind == "int":
            return str(w.value())
        if self.kind == "float":
            return fmt_float(w.value())
        if self.kind == "bool":
            return "true" if w.isChecked() else "false"
        if self.kind in ("choice", "skin"):
            data = w.currentData()
            return str(data if data is not None else w.currentText())
        return w.get()  # slider / path

    def set(self, text: str):
        w = self.widget
        text = text.strip()
        if self.kind == "int":
            w.setValue(int(float(text)))
        elif self.kind == "float":
            w.setValue(float(text))
        elif self.kind == "bool":
            w.setChecked(text.lower() in ("true", "1", "yes", "on"))
        elif self.kind in ("choice", "skin"):
            i = w.findData(text)
            if i < 0:
                i = w.findText(text)
            if i < 0:
                w.addItem(text, text)
                i = w.count() - 1
            w.setCurrentIndex(i)
        else:
            w.set(text)


# ----------------------------------------------------------------------------------------------------------------- process helpers
def descendants(pid: int):
    try:
        out = subprocess.run(["ps", "-A", "-o", "pid=,ppid="], capture_output=True, text=True).stdout
    except Exception:
        return []
    children = {}
    for line in out.splitlines():
        a = line.split()
        if len(a) == 2:
            children.setdefault(int(a[1]), []).append(int(a[0]))
    result, stack = [], [pid]
    while stack:
        p = stack.pop()
        for c in children.get(p, []):
            result.append(c)
            stack.append(c)
    return result


def kill_tree(pid: int):
    pids = descendants(pid) + [pid]
    for sig in (signal.SIGTERM, signal.SIGKILL):
        for p in reversed(pids):
            try:
                os.kill(p, sig)
            except ProcessLookupError:
                pass
            except PermissionError:
                pass


def fmt_time(ms: int) -> str:
    s = max(0, ms // 1000)
    return f"{s // 60}:{s % 60:02d}"


class MainWindow(QWidget):
    def __init__(self):
        super().__init__()
        self.setWindowTitle("osu! replay renderer")
        self.setAcceptDrops(True)
        self.resize(1280, 860)

        self.fields: dict[str, Field] = {}
        self.replay_path = ""
        self.replay_info = None
        self.proc: QProcess | None = None
        self.proc_kind = ""
        self.proc_buf = ""
        self.tmpdir = Path(tempfile.mkdtemp(prefix="osu-render-gui-"))
        self.progress_total = 1.0

        self._build_ui()
        self.load_settings()
        self.load_skins()

    # ------------------------------------------------------------------ UI
    def _build_ui(self):
        # --- left: settings
        left = QWidget()
        left_lay = QVBoxLayout(left)
        left_lay.setContentsMargins(0, 0, 0, 0)

        for title, items in GROUPS:
            box = QGroupBox(title)
            form = QFormLayout(box)
            for key, kind, label, default, extra in items:
                if kind == "int":
                    w = QSpinBox()
                    w.setRange(*extra)
                    w.setMaximumWidth(120)
                elif kind == "float":
                    w = QDoubleSpinBox()
                    w.setRange(*extra)
                    w.setDecimals(2)
                    w.setMaximumWidth(120)
                elif kind == "bool":
                    w = QCheckBox()
                elif kind == "choice":
                    w = QComboBox()
                    for it in extra:
                        w.addItem(it, it)
                elif kind == "skin":
                    w = QComboBox()
                    w.setSizeAdjustPolicy(QComboBox.AdjustToMinimumContentsLengthWithIcon)
                    w.setMinimumContentsLength(24)
                    for it in FIXED_SKINS:
                        w.addItem(it, it)
                    self.skin_combo = w
                elif kind == "slider":
                    w = SliderField(*extra)
                elif kind == "path":
                    w = PathField()
                else:
                    raise ValueError(kind)
                self.fields[key] = Field(kind, w)
                form.addRow(label, w)
            left_lay.addWidget(box)

        btn_row = QHBoxLayout()
        self.btn_reload = QPushButton("Reload from file")
        self.btn_save = QPushButton("Save as default")
        self.btn_reload.clicked.connect(self.load_settings)
        self.btn_save.clicked.connect(self.save_settings)
        btn_row.addWidget(self.btn_reload)
        btn_row.addWidget(self.btn_save)
        left_lay.addLayout(btn_row)
        left_lay.addStretch(1)

        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setWidget(left)
        scroll.setMinimumWidth(430)

        # --- right: replay, preview, render
        right = QWidget()
        rl = QVBoxLayout(right)

        rbox = QGroupBox("Replay (drop a .osr onto the window)")
        rlay = QVBoxLayout(rbox)
        row = QHBoxLayout()
        self.replay_edit = QLineEdit()
        self.replay_edit.setPlaceholderText("path/to/replay.osr")
        self.replay_edit.editingFinished.connect(lambda: self.set_replay(self.replay_edit.text()))
        browse = QPushButton("Open .osr...")
        browse.clicked.connect(self.browse_replay)
        row.addWidget(self.replay_edit, 1)
        row.addWidget(browse)
        rlay.addLayout(row)
        self.info_label = QLabel("No replay loaded.")
        self.info_label.setTextFormat(Qt.RichText)
        self.info_label.setWordWrap(True)
        rlay.addWidget(self.info_label)
        rl.addWidget(rbox)

        # preview
        pbox = QGroupBox("Preview (1/4 resolution)")
        pl = QVBoxLayout(pbox)
        prow = QHBoxLayout()
        self.start_spin = QDoubleSpinBox()
        self.start_spin.setRange(0, 36000)
        self.start_spin.setValue(0)
        self.start_spin.setSuffix(" s")
        self.len_spin = QDoubleSpinBox()
        self.len_spin.setRange(1, 600)
        self.len_spin.setValue(10)
        self.len_spin.setSuffix(" s")
        self.btn_preview = QPushButton("Preview")
        self.btn_preview.clicked.connect(self.start_preview)
        prow.addWidget(QLabel("Start"))
        prow.addWidget(self.start_spin)
        prow.addWidget(QLabel("Length"))
        prow.addWidget(self.len_spin)
        prow.addWidget(self.btn_preview)
        prow.addStretch(1)
        pl.addLayout(prow)

        self.video = QVideoWidget()
        self.video.setMinimumHeight(280)
        self.video.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Expanding)
        self.video.setStyleSheet("background:#000")
        self.player = QMediaPlayer()
        self.audio = QAudioOutput()
        self.player.setAudioOutput(self.audio)
        self.player.setVideoOutput(self.video)
        pl.addWidget(self.video, 1)

        crow = QHBoxLayout()
        self.btn_play = QPushButton("Play")
        self.btn_play.setEnabled(False)
        self.btn_play.clicked.connect(self.toggle_play)
        self.seek = QSlider(Qt.Horizontal)
        self.seek.setRange(0, 0)
        self.time_label = QLabel("0:00 / 0:00")
        crow.addWidget(self.btn_play)
        crow.addWidget(self.seek, 1)
        crow.addWidget(self.time_label)
        pl.addLayout(crow)
        self.seek.sliderMoved.connect(self.player.setPosition)
        self.player.positionChanged.connect(self._on_position)
        self.player.durationChanged.connect(self._on_duration)
        self.player.playbackStateChanged.connect(lambda s: self.btn_play.setText("Pause" if s == QMediaPlayer.PlayingState else "Play"))
        rl.addWidget(pbox, 3)

        # render
        rbox2 = QGroupBox("Render")
        r2 = QVBoxLayout(rbox2)
        orow = QHBoxLayout()
        self.out_edit = QLineEdit()
        self.out_edit.setPlaceholderText("output .mp4 (default: next to the replay)")
        obtn = QPushButton("...")
        obtn.setFixedWidth(32)
        obtn.clicked.connect(self.browse_output)
        self.btn_render = QPushButton("Render")
        self.btn_render.clicked.connect(self.start_render)
        self.btn_cancel = QPushButton("Cancel")
        self.btn_cancel.setEnabled(False)
        self.btn_cancel.clicked.connect(self.cancel)
        orow.addWidget(self.out_edit, 1)
        orow.addWidget(obtn)
        orow.addWidget(self.btn_render)
        orow.addWidget(self.btn_cancel)
        r2.addLayout(orow)
        self.progress = QProgressBar()
        self.progress.setRange(0, 1000)
        self.progress.setValue(0)
        self.status = QLabel("Idle")
        r2.addWidget(self.progress)
        r2.addWidget(self.status)
        self.log = QPlainTextEdit()
        self.log.setReadOnly(True)
        self.log.setMaximumBlockCount(2000)
        self.log.setMinimumHeight(110)
        self.log.setStyleSheet("font-family: Menlo, monospace; font-size: 11px;")
        r2.addWidget(self.log)
        rl.addWidget(rbox2, 2)

        split = QSplitter()
        split.addWidget(scroll)
        split.addWidget(right)
        split.setStretchFactor(0, 0)
        split.setStretchFactor(1, 1)
        lay = QHBoxLayout(self)
        lay.addWidget(split)

    # ------------------------------------------------------------------ settings
    def load_settings(self):
        vals = parse_ini(DEFAULT_INI)
        vals.update(parse_ini(SETTINGS_INI))  # keys missing from an old user file fall back to the defaults
        for key, kind, label, default, extra in [i for _, items in GROUPS for i in items]:
            try:
                self.fields[key].set(vals.get(key, default))
            except Exception as e:  # bad value in file: fall back to default
                self.log_line(f"warning: bad value for {key}: {e}")
                self.fields[key].set(default)

    def collect(self) -> dict:
        return {k: self.fields[k].get() for k in ALL_KEYS}

    def save_settings(self):
        try:
            if not SETTINGS_INI.exists() and DEFAULT_INI.exists():
                shutil.copy(DEFAULT_INI, SETTINGS_INI)  # keeps the comments
            write_ini(SETTINGS_INI, self.collect())
            self.status.setText(f"Saved {SETTINGS_INI.name}")
        except Exception as e:
            QMessageBox.warning(self, "Save failed", str(e))

    # ------------------------------------------------------------------ renderer helper processes
    def _run_helper(self, args, on_done):
        p = QProcess(self)
        env = QProcessEnvironment.systemEnvironment()
        env.insert("OSU_RENDER_ROOT", str(ROOT))
        p.setProcessEnvironment(env)
        p.setProcessChannelMode(QProcess.MergedChannels)
        buf = []
        p.readyReadStandardOutput.connect(lambda: buf.append(bytes(p.readAllStandardOutput()).decode("utf-8", "replace")))
        p.finished.connect(lambda code, st: on_done(code, "".join(buf)))
        p.start(str(RENDER_SH), args)
        return p

    def load_skins(self):
        def done(code, out):
            m = re.search(r"OSU_RENDER_SKINS:(\[.*\])", out)
            if not m:
                self.log_line("Could not load the skin list: " + out.strip()[-300:])
                return
            keep = self.fields["Skin"].get()
            combo = self.skin_combo
            combo.clear()
            for it in FIXED_SKINS:
                combo.addItem(it, it)
            for sk in json.loads(m.group(1)):
                combo.addItem(sk["name"] + ("   (current)" if sk.get("current") else ""), sk["name"])
            self.fields["Skin"].set(keep)
            self.skins_loaded = True

        self.skins_loaded = False
        self._run_helper(["--list-skins", "--json"], done)

    # ------------------------------------------------------------------ replay
    def browse_replay(self):
        p, _ = QFileDialog.getOpenFileName(self, "Open replay", str(Path.home()), "osu! replays (*.osr)")
        if p:
            self.set_replay(p)

    def dragEnterEvent(self, e):
        if e.mimeData().hasUrls() and any(u.toLocalFile().lower().endswith(".osr") for u in e.mimeData().urls()):
            e.acceptProposedAction()

    def dropEvent(self, e):
        for u in e.mimeData().urls():
            if u.toLocalFile().lower().endswith(".osr"):
                self.set_replay(u.toLocalFile())
                break

    def set_replay(self, path: str):
        path = path.strip()
        if not path or path == self.replay_path:
            return
        if not Path(path).is_file():
            self.info_label.setText(f"<span style='color:#e66'>File not found: {path}</span>")
            return
        self.replay_path = path
        self.replay_edit.setText(path)
        self.replay_info = None
        self.out_edit.setText("")
        self.info_label.setText("Reading replay...")
        self._run_helper([path, "--info"], self._info_done)

    def _info_done(self, code, out):
        m = re.search(r"OSU_RENDER_INFO:(\{.*\})", out)
        if not m:
            msg = [l for l in out.splitlines() if l.startswith("error")] or [out.strip()[-300:]]
            self.info_label.setText(f"<span style='color:#e66'>{msg[0]}</span>")
            return
        info = json.loads(m.group(1))
        self.replay_info = info
        mods = "+" + "".join(info["mods"]) if info["mods"] else "NoMod"
        self.info_label.setText(
            f"<b>{info['player']}</b> &mdash; {info['display']}<br>"
            f"{info['ruleset']} &nbsp; {mods} &nbsp; rank {info['rank']} &nbsp; score {info['total_score']:,} &nbsp; "
            f"acc {info['accuracy'] * 100:.2f}% &nbsp; max combo {info['max_combo']}x<br>"
            f"length {fmt_time(int(info['length_ms']))} &nbsp; {info['date']}")

    def browse_output(self):
        default = self.out_edit.text() or self.default_output()
        p, _ = QFileDialog.getSaveFileName(self, "Output video", default, "MP4 (*.mp4)")
        if p:
            self.out_edit.setText(p)

    def default_output(self):
        if not self.replay_path:
            return str(Path.home() / "render.mp4")
        return str(Path(self.replay_path).with_suffix(".mp4"))

    # ------------------------------------------------------------------ command lines
    def settings_args(self, preview: bool):
        s = self.collect()
        vertical = s["Vertical"] == "true"
        if preview:
            def q(v, m=2):
                return str(max(m, int(round(float(v) / 4)) // 2 * 2))

            if vertical:
                s["Width"], s["Height"] = "480", "270"  # quarter of the 1920x1080 source
                s["VerticalWidth"] = q(s["VerticalWidth"])
                s["VerticalHeight"] = q(s["VerticalHeight"])
                s["VerticalBlurSigma"] = fmt_float(float(s["VerticalBlurSigma"]) / 4)
                s["VerticalImageY"] = str(int(round(int(s["VerticalImageY"]) / 4)))
                img = s["VerticalImage"]
                if img and Path(img).is_file():
                    img_w = QImage(img).width()
                    maxw = int(s["VerticalImageMaxWidth"])
                    base = min(maxw, img_w) if maxw > 0 else img_w
                    s["VerticalImageMaxWidth"] = str(max(1, base // 4))
            else:
                s["Width"] = q(s["Width"])
                s["Height"] = q(s["Height"])
            s["Encoder"] = "libx264"
            s["Crf"] = "30"
        elif vertical:
            s["Width"], s["Height"] = "1920", "1080"
        args = []
        for k in ALL_KEYS:
            args += ["--set", f"{k}={s[k]}"]
        if preview:
            args += ["--preset", "ultrafast"]
        return args

    def estimated_total_seconds(self, kind: str, limit: float | None, start: float):
        if limit is not None:
            return limit
        if self.replay_info:
            rate = 1.5 if "DT" in self.replay_info["mods"] or "NC" in self.replay_info["mods"] else (0.75 if "HT" in self.replay_info["mods"] else 1.0)
            return max(1.0, self.replay_info["length_ms"] / 1000.0 / rate + 2.0)
        return 120.0

    # ------------------------------------------------------------------ run
    def start_preview(self):
        if not self.require_replay():
            return
        out = str(self.tmpdir / "preview.mp4")
        try:
            Path(out).unlink()
        except FileNotFoundError:
            pass
        self.player.stop()
        self.player.setSource(QUrl())
        length = self.len_spin.value()
        args = [self.replay_path, "-o", out, "--start", fmt_float(self.start_spin.value()), "--duration-limit", fmt_float(length)] + self.settings_args(True)
        self.run_render("preview", args, length, out)

    def start_render(self):
        if not self.require_replay():
            return
        out = self.out_edit.text().strip() or self.default_output()
        self.out_edit.setText(out)
        args = [self.replay_path, "-o", out] + self.settings_args(False)
        self.run_render("render", args, None, out)

    def require_replay(self):
        if self.proc is not None:
            return False
        if not self.replay_path:
            QMessageBox.information(self, "No replay", "Open or drop a .osr file first.")
            return False
        return True

    def run_render(self, kind, args, limit, out):
        self.proc_kind = kind
        self.proc_out = out
        self.proc_buf = ""
        self.progress_total = self.estimated_total_seconds(kind, limit, self.start_spin.value())
        self.progress.setRange(0, 1000)
        self.progress.setValue(0)
        self.status.setText("Starting...")
        self.log.clear()
        self.log_line("$ render.sh " + " ".join(a if " " not in a else f'"{a}"' for a in args))

        p = QProcess(self)
        env = QProcessEnvironment.systemEnvironment()
        env.insert("OSU_RENDER_ROOT", str(ROOT))
        p.setProcessEnvironment(env)
        p.setProcessChannelMode(QProcess.MergedChannels)
        p.readyReadStandardOutput.connect(self._on_output)
        p.finished.connect(self._on_finished)
        p.errorOccurred.connect(lambda e: self.log_line(f"process error: {e}"))
        self.proc = p
        for b in (self.btn_render, self.btn_preview):
            b.setEnabled(False)
        self.btn_cancel.setEnabled(True)
        p.start(str(RENDER_SH), args)

    def _on_output(self):
        data = bytes(self.proc.readAllStandardOutput()).decode("utf-8", "replace")
        self.proc_buf += data
        parts = re.split(r"[\r\n]", self.proc_buf)
        self.proc_buf = parts.pop()
        for line in parts:
            line = line.rstrip()
            if not line:
                continue
            m = re.search(r"game time (-?[\d.]+)s", line)
            if m and "video," in line:
                self._progress_line(line, float(m.group(1)))
                continue
            self.log_line(line)
            if line.startswith("Rendering audio"):
                self.status.setText("Rendering audio...")
                self.progress.setValue(960)
            elif line.startswith("Vertical post-processing"):
                self.status.setText("Vertical post-processing...")
                self.progress.setValue(980)
            elif line.startswith("Captured"):
                self.status.setText("Finishing video...")
                self.progress.setValue(950)

    def _progress_line(self, line, game_time):
        m = re.search(r"([\d.]+) fps", line)
        fps = m.group(1) if m else "?"
        if self.proc_kind == "preview":
            done = (game_time - self.start_spin.value()) / max(0.001, self.progress_total)
            # game_time advances faster than video time with DT, keep it a rough estimate
        else:
            done = game_time / max(0.001, self.progress_total)
        self.progress.setValue(int(max(0, min(done, 1)) * 940))
        self.status.setText(f"{self.proc_kind}: game time {game_time:.1f}s, {fps} fps")

    def _on_finished(self, code, status):
        if self.proc_buf.strip():
            self.log_line(self.proc_buf.strip())
        kind = self.proc_kind
        self.proc = None
        for b in (self.btn_render, self.btn_preview):
            b.setEnabled(True)
        self.btn_cancel.setEnabled(False)
        if self._cancelled:
            self.status.setText("Cancelled")
            self.progress.setValue(0)
            self._cancelled = False
            return
        if code == 0 and Path(self.proc_out).exists():
            self.progress.setValue(1000)
            self.status.setText("Done: " + self.proc_out)
            if kind == "preview":
                self.player.setSource(QUrl.fromLocalFile(self.proc_out))
                self.btn_play.setEnabled(True)
                self.player.play()
        else:
            self.status.setText(f"Failed (exit {code}) - see log")

    _cancelled = False

    def cancel(self):
        if self.proc is None:
            return
        self._cancelled = True
        self.status.setText("Cancelling...")
        pid = self.proc.processId()
        if pid:
            kill_tree(pid)
        else:
            self.proc.kill()

    # ------------------------------------------------------------------ player
    def toggle_play(self):
        if self.player.playbackState() == QMediaPlayer.PlayingState:
            self.player.pause()
        else:
            self.player.play()

    def _on_position(self, pos):
        if not self.seek.isSliderDown():
            self.seek.setValue(pos)
        self.time_label.setText(f"{fmt_time(pos)} / {fmt_time(self.player.duration())}")

    def _on_duration(self, dur):
        self.seek.setRange(0, dur)

    # ------------------------------------------------------------------ misc
    def log_line(self, text):
        self.log.appendPlainText(text)

    def closeEvent(self, e):
        if self.proc is not None:
            self.cancel()
        self.player.stop()
        shutil.rmtree(self.tmpdir, ignore_errors=True)
        super().closeEvent(e)


def apply_dark_theme(app: QApplication):
    app.setStyle("Fusion")
    pal = QPalette()
    bg, base, text = QColor(37, 37, 41), QColor(26, 26, 30), QColor(225, 225, 230)
    pal.setColor(QPalette.Window, bg)
    pal.setColor(QPalette.WindowText, text)
    pal.setColor(QPalette.Base, base)
    pal.setColor(QPalette.AlternateBase, bg)
    pal.setColor(QPalette.Text, text)
    pal.setColor(QPalette.Button, QColor(52, 52, 58))
    pal.setColor(QPalette.ButtonText, text)
    pal.setColor(QPalette.Highlight, QColor(255, 102, 170))
    pal.setColor(QPalette.HighlightedText, QColor(20, 20, 20))
    pal.setColor(QPalette.ToolTipBase, base)
    pal.setColor(QPalette.ToolTipText, text)
    pal.setColor(QPalette.Disabled, QPalette.ButtonText, QColor(120, 120, 125))
    pal.setColor(QPalette.Disabled, QPalette.Text, QColor(120, 120, 125))
    app.setPalette(pal)
    app.setStyleSheet("QGroupBox{border:1px solid #444;border-radius:6px;margin-top:10px;padding-top:8px}"
                      "QGroupBox::title{subcontrol-origin:margin;left:10px;padding:0 4px}")


def main():
    app = QApplication(sys.argv)
    apply_dark_theme(app)
    w = MainWindow()
    w.show()
    if len(sys.argv) > 1 and sys.argv[1].lower().endswith(".osr"):
        QTimer.singleShot(0, lambda: w.set_replay(sys.argv[1]))
    sys.exit(app.exec())


if __name__ == "__main__":
    main()
