"""Backend of the render GUI: all logic lives here, the UI (Qt Quick / Material 3) is in gui/qml.

Everything heavy is done by render.sh in a QProcess, so the UI never blocks. Replay info and the skin list come from the
renderer (`--info`, `--list-skins --json`); settings are loaded from render-settings.default.ini + the user's
render-settings.ini and saved to the latter (comments are kept).
"""
import json
import os
import re
import shutil
import signal
import subprocess
import tempfile
import time
from pathlib import Path

from PySide6.QtCore import Property, QObject, QProcess, QProcessEnvironment, QSettings, QUrl, Signal, Slot
from PySide6.QtGui import QDesktopServices, QImage

ROOT = Path(os.environ.get("OSU_RENDER_ROOT") or Path(__file__).resolve().parent.parent)
RENDER_SH = ROOT / "render.sh"
USER_OSU_DIR = Path.home() / "Library" / "Application Support" / "osu"  # the user's real data dir: strictly read-only
SETTINGS_INI = ROOT / "render-settings.ini"  # the user's own file (untracked)
DEFAULT_INI = ROOT / "render-settings.default.ini"  # pristine defaults (tracked, never written)

# key -> (kind, default)   kinds: int, float, bool, text
SCHEMA = {
    "Width": ("int", "1920"), "Height": ("int", "1080"), "Fps": ("int", "60"), "Quality": ("text", "Balanced"), "Codec": ("text", "H.264"), "Encoder": ("text", "libx264"), "Crf": ("int", "18"),
    "SkipIntro": ("bool", "false"),
    "BackgroundDim": ("float", "0.7"), "BackgroundBlur": ("float", "0"),
    "BackgroundParallax": ("bool", "true"), "BackgroundParallaxAmount": ("float", "0.5"),
    "ShowStoryboard": ("bool", "true"), "ShowVideo": ("bool", "false"), "BeatmapSkins": ("bool", "true"),
    "BeatmapColours": ("bool", "true"), "BeatmapHitsounds": ("bool", "true"), "LightenDuringBreaks": ("bool", "true"),
    "FadePlayfieldWhenHealthLow": ("bool", "true"),
    "Skin": ("text", "default"), "UseUserSettings": ("bool", "false"),
    "HUDVisibilityMode": ("text", "Always"), "ShowLeaderboard": ("bool", "true"), "ShowKeyCounter": ("bool", "true"),
    "ShowHealthDisplay": ("bool", "true"), "GameplayCursorSize": ("float", "1.0"), "AutoCursorSize": ("bool", "false"),
    "HitLighting": ("bool", "true"),
    "ShowScoreCounter": ("bool", "true"), "ShowAccuracyCounter": ("bool", "true"), "ShowComboCounter": ("bool", "true"), "ShowPerformanceCounter": ("bool", "true"), "ShowHitErrorMeter": ("bool", "true"), "ShowSongProgress": ("bool", "true"),
    "ShowModDisplay": ("bool", "true"), "ShowJudgementCounter": ("bool", "true"), "ShowBpmCounter": ("bool", "true"), "ShowClicksPerSecond": ("bool", "true"), "ShowPlayerAvatar": ("bool", "true"), "ShowUnstableRate": ("bool", "true"),
    "SnakingInSliders": ("bool", "true"), "SnakingOutSliders": ("bool", "true"), "ShowCursorRipples": ("bool", "false"),
    "ShowCursorTrail": ("bool", "true"), "HitAnimations": ("bool", "true"), "ShowJudgements": ("bool", "true"), "PlayfieldBorderStyle": ("text", "None"),
    "MusicVolume": ("float", "1.0"), "HitsoundVolume": ("float", "0.6"), "MasterVolume": ("float", "1.0"),
    "PositionalHitsoundsLevel": ("float", "0.2"),
    "CursorTrailStyle": ("text", "Skin"), "CursorTrailLength": ("int", "300"), "CursorTrailSize": ("int", "24"),
    "CursorTrailColor": ("text", "#FF66AA"), "CursorGlow": ("bool", "false"), "CursorGlowColor": ("text", "#FF66AA"),
    "CursorGlowSize": ("int", "90"), "CursorClickRipple": ("bool", "false"), "CursorClickPulse": ("bool", "false"),
    "Vertical": ("bool", "false"), "VerticalWidth": ("int", "1080"), "VerticalHeight": ("int", "1920"),
    "VerticalBlurSigma": ("float", "30"), "VerticalImage": ("text", ""), "VerticalImageGap": ("int", "16"),
    "VerticalImageMaxWidth": ("int", "0"), "VerticalImageFadeInStart": ("float", "2"), "VerticalImageFadeInDuration": ("float", "2"),
    "VerticalImageFadeOutStart": ("float", "5"), "VerticalImageFadeOutDuration": ("float", "2"),
    "VerticalFadeIn": ("float", "3"), "VerticalFadeOut": ("float", "3"),
}
ALL_KEYS = list(SCHEMA)
FIXED_SKINS = [("user", "Мой текущий скин (user)"), ("default", "Стандартный (default / Argon)"), ("classic", "Classic (classic)")]


def fmt_float(v: float) -> str:
    s = f"{v:.3f}".rstrip("0").rstrip(".")
    return s if s else "0"


def to_text(kind: str, v) -> str:
    if kind == "bool":
        return "true" if v else "false"
    if kind == "int":
        return str(int(round(float(v))))
    if kind == "float":
        return fmt_float(float(v))
    return str(v)


def from_text(kind: str, text: str):
    text = text.strip()
    if kind == "bool":
        return text.lower() in ("true", "1", "yes", "on")
    if kind == "int":
        return int(float(text))
    if kind == "float":
        return float(text)
    return text


# ----------------------------------------------------------------------------------------------------------------- ini files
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


# ----------------------------------------------------------------------------------------------------------------- processes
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
            except (ProcessLookupError, PermissionError):
                pass


def inside_user_osu(path) -> bool:
    """True if the path is the user's osu! data directory or inside it (compared case-insensitively, symlinks resolved)."""
    try:
        p = Path(path).expanduser().resolve()
        d = USER_OSU_DIR.resolve()
    except OSError:
        return False
    return p == d or str(p).lower().startswith(str(d).lower() + os.sep)


def fmt_time(seconds: float) -> str:
    s = int(max(0, seconds))
    return f"{s // 60}:{s % 60:02d}"


class Backend(QObject):
    settingsChanged = Signal()
    skinsChanged = Signal()
    skinsLoadingChanged = Signal()
    replayChanged = Signal()
    replayLoadingChanged = Signal()
    runStateChanged = Signal()
    progressChanged = Signal()
    logChanged = Signal()
    previewUrlChanged = Signal()
    toast = Signal(str, str, str, str)  # message, kind (info/error/success), action label, action path
    previewReady = Signal(QUrl)
    outputPathChanged = Signal()
    darkThemeChanged = Signal()

    def __init__(self, parent=None):
        super().__init__(parent)
        self._settings: dict = {}
        self._skins: list = []
        self._skins_loading = False
        self._replay_path = ""
        self._replay_info: dict = {}
        self._replay_loading = False
        self._error = ""
        self._run_kind = ""  # "", "preview", "render"
        self._progress = 0.0
        self._status = ""
        self._eta = ""
        self._log: list[str] = []
        self._preview_url = QUrl()
        self._proc: QProcess | None = None
        self._buf = ""
        self._cancelled = False
        self._proc_out = ""
        self._total = 1.0
        self._t0 = 0.0
        self._start_offset = 0.0
        self._first_game = None
        self._is_preview = False
        self._helpers: list[QProcess] = []
        self._output = ""
        self._tmp = Path(tempfile.mkdtemp(prefix="osu-render-gui-"))
        self.loadSettings()
        self.loadSkins()

    # ------------------------------------------------------------------ properties
    @Property("QVariantMap", notify=settingsChanged)
    def settings(self):
        return self._settings

    @Property("QVariantList", notify=skinsChanged)
    def skins(self):
        return self._skins

    @Property(bool, notify=skinsLoadingChanged)
    def skinsLoading(self):
        return self._skins_loading

    @Property(str, notify=replayChanged)
    def replayPath(self):
        return self._replay_path

    @Property("QVariantMap", notify=replayChanged)
    def replayInfo(self):
        return self._replay_info

    @Property(bool, notify=replayChanged)
    def hasReplay(self):
        return bool(self._replay_info)

    @Property(bool, notify=replayLoadingChanged)
    def replayLoading(self):
        return self._replay_loading

    @Property(str, notify=replayLoadingChanged)
    def replayError(self):
        return self._error

    @Property(str, notify=runStateChanged)
    def runKind(self):
        return self._run_kind

    @Property(bool, notify=runStateChanged)
    def busy(self):
        return bool(self._run_kind)

    @Property(str, notify=runStateChanged)
    def status(self):
        return self._status

    @Property(float, notify=progressChanged)
    def progress(self):
        return self._progress

    @Property(str, notify=progressChanged)
    def eta(self):
        return self._eta

    @Property(str, notify=logChanged)
    def log(self):
        return "\n".join(self._log)

    @Property(QUrl, notify=previewUrlChanged)
    def previewUrl(self):
        return self._preview_url

    def _get_output(self):
        return self._output

    def _set_output(self, v):
        if v and self._refuse_output(v):
            return
        if v != self._output:
            self._output = v
            self.outputPathChanged.emit()

    outputPath = Property(str, _get_output, _set_output, notify=outputPathChanged)

    def _get_dark(self):
        return QSettings("osu-lazer-render", "gui").value("darkTheme", True, type=bool)

    def _set_dark(self, v):
        if bool(v) != self._get_dark():
            QSettings("osu-lazer-render", "gui").setValue("darkTheme", bool(v))
            self.darkThemeChanged.emit()

    # persisted UI preference (QSettings, outside any osu! directory)
    darkTheme = Property(bool, _get_dark, _set_dark, notify=darkThemeChanged)

    @Property(str, constant=True)
    def settingsFile(self):
        return str(SETTINGS_INI)

    # ------------------------------------------------------------------ settings
    @Slot()
    def loadSettings(self):
        raw = {k: d for k, (_kind, d) in SCHEMA.items()}
        raw.update(parse_ini(DEFAULT_INI))
        raw.update(parse_ini(SETTINGS_INI))  # keys missing from an old user file fall back to the defaults
        s = {}
        for k, (kind, d) in SCHEMA.items():
            try:
                s[k] = from_text(kind, raw.get(k, d))
            except ValueError:
                s[k] = from_text(kind, d)
        self._settings = s
        self.settingsChanged.emit()

    @Slot(str, "QVariant")
    def setSetting(self, key, value):
        if key not in SCHEMA:
            return
        kind = SCHEMA[key][0]
        try:
            v = from_text(kind, to_text(kind, value))
        except (ValueError, TypeError):
            return
        if self._settings.get(key) == v:
            return
        self._settings = {**self._settings, key: v}
        self.settingsChanged.emit()

    def collect(self) -> dict:
        return {k: to_text(SCHEMA[k][0], self._settings[k]) for k in ALL_KEYS}

    @Slot()
    def saveSettings(self):
        try:
            if not SETTINGS_INI.exists() and DEFAULT_INI.exists():
                shutil.copy(DEFAULT_INI, SETTINGS_INI)  # keeps the comments
            write_ini(SETTINGS_INI, self.collect())
            self.toast.emit("Настройки сохранены в render-settings.ini", "success", "", "")
        except Exception as e:
            self.toast.emit(f"Не удалось сохранить: {e}", "error", "", "")

    # ------------------------------------------------------------------ helpers (renderer subprocesses)
    def _env(self):
        env = QProcessEnvironment.systemEnvironment()
        env.insert("OSU_RENDER_ROOT", str(ROOT))
        return env

    def _run_helper(self, args, on_done):
        p = QProcess(self)
        p.setProcessEnvironment(self._env())
        p.setProcessChannelMode(QProcess.MergedChannels)
        chunks = []
        p.readyReadStandardOutput.connect(lambda: chunks.append(bytes(p.readAllStandardOutput()).decode("utf-8", "replace")))

        def finished(code, status):
            self._helpers.remove(p)
            on_done(code, "".join(chunks))
            p.deleteLater()

        p.finished.connect(finished)
        self._helpers.append(p)
        p.start(str(RENDER_SH), args)

    @Slot()
    def loadSkins(self):
        self._skins_loading = True
        self.skinsLoadingChanged.emit()

        def done(code, out):
            self._skins_loading = False
            self.skinsLoadingChanged.emit()
            m = re.search(r"OSU_RENDER_SKINS:(\[.*\])", out)
            skins = [{"name": n, "label": l} for n, l in FIXED_SKINS]
            if m:
                for sk in json.loads(m.group(1)):
                    label = sk["name"] + ("  ·  текущий" if sk.get("current") else "")
                    skins.append({"name": sk["name"], "label": label})
            else:
                self.toast.emit("Не удалось загрузить список скинов", "error", "", "")
            self._skins = skins
            self.skinsChanged.emit()

        self._run_helper(["--list-skins", "--json"], done)

    # ------------------------------------------------------------------ replay
    @Slot(str)
    def openReplay(self, path):
        if path.startswith("file://"):
            path = QUrl(path).toLocalFile()
        path = path.strip()
        if not path:
            return
        if not path.lower().endswith(".osr") or not Path(path).is_file():
            self.toast.emit("Нужен существующий файл .osr", "error", "", "")
            return
        self._replay_path = path
        self._replay_info = {}
        self._error = ""
        self._replay_loading = True
        self.replayChanged.emit()
        self.replayLoadingChanged.emit()

        def done(code, out):
            self._replay_loading = False
            m = re.search(r"OSU_RENDER_INFO:(\{.*\})", out)
            if m:
                info = json.loads(m.group(1))
                info["modsText"] = info["mods"]
                info["lengthText"] = fmt_time(info["length_ms"] / 1000)
                info["accuracyText"] = f"{info['accuracy'] * 100:.2f}%"
                info["scoreText"] = f"{info['total_score']:,}".replace(",", " ")
                info["backgroundUrl"] = QUrl.fromLocalFile(info["background"]).toString() if info.get("background") else ""
                self._replay_info = info
            else:
                errs = [l for l in out.splitlines() if l.startswith("error")] or [out.strip()[-200:]]
                self._error = errs[0]
                self.toast.emit(self._error, "error", "", "")
            if self._replay_info:
                self._set_output(self.defaultOutput())
            self.replayChanged.emit()
            self.replayLoadingChanged.emit()

        self._run_helper([path, "--info"], done)

    @Slot(result=str)
    def defaultOutput(self):
        """Next to the replay, except when the replay lives in the osu! data dir: then ~/Movies/osu-lazer-render."""
        if not self._replay_path:
            return str(Path.home() / "Movies" / "osu-lazer-render" / "render.mp4")
        if inside_user_osu(self._replay_path):
            return str(Path.home() / "Movies" / "osu-lazer-render" / (Path(self._replay_path).stem + ".mp4"))
        return str(Path(self._replay_path).with_suffix(".mp4"))

    def _refuse_output(self, out) -> bool:
        if inside_user_osu(out):
            self.toast.emit("Нельзя сохранять в папку данных osu! — выберите другое место", "error", "", "")
            return True
        return False

    @Slot(str)
    def revealFile(self, path):
        subprocess.run(["open", "-R", path])

    @Slot(str)
    def openFile(self, path):
        QDesktopServices.openUrl(QUrl.fromLocalFile(path))

    # ------------------------------------------------------------------ command lines
    def settings_args(self, preview: bool):
        s = self.collect()
        vertical = s["Vertical"] == "true"
        if preview:
            def q(v):
                return str(max(2, int(round(float(v) / 4)) // 2 * 2))

            if vertical:
                s["Width"], s["Height"] = "480", "270"  # quarter of the 1920x1080 source
                s["VerticalWidth"] = q(s["VerticalWidth"])
                s["VerticalHeight"] = q(s["VerticalHeight"])
                s["VerticalBlurSigma"] = fmt_float(float(s["VerticalBlurSigma"]) / 4)
                s["VerticalImageGap"] = str(int(round(int(s["VerticalImageGap"]) / 4)))
                img = s["VerticalImage"]
                if img and Path(img).is_file():
                    img_w = QImage(img).width()
                    maxw = int(s["VerticalImageMaxWidth"])
                    base = min(maxw, img_w) if maxw > 0 else img_w
                    s["VerticalImageMaxWidth"] = str(max(1, base // 4))
            else:
                s["Width"] = q(s["Width"])
                s["Height"] = q(s["Height"])
            for k in ("CursorTrailSize", "CursorGlowSize"):  # px settings follow the quarter-size preview
                s[k] = str(max(1, int(round(int(s[k]) / 4))))
            s["Encoder"] = "libx264"
            s["Quality"] = "Custom"  # the preview is a quick low-res look: fixed CRF, H.264
            s["Codec"] = "H.264"
            s["Crf"] = "30"
            s["Fps"] = str(min(int(s["Fps"]), 60))  # the preview stays fast: no more than 60 fps
        elif vertical:
            s["Width"], s["Height"] = "1920", "1080"
        args = []
        for k in ALL_KEYS:
            args += ["--set", f"{k}={s[k]}"]
        if preview:
            args += ["--preset", "ultrafast"]
        return args

    def _estimated_total(self, limit):
        """Total span of GAME time (ms of the beatmap timeline) the progress is measured against.
        Game time advances `rate` times faster than video time (DT/HT/custom rates), and the playable length
        (BeatmapInfo.Length) is not the render length, so the end of the replay is used."""
        info = self._replay_info
        rate = float(info.get("rate", 1.0)) if info else 1.0
        if limit is not None:
            return limit * rate
        if info and info.get("replay_end_ms"):
            return float(info["replay_end_ms"]) / 1000.0 + 2.0
        return 120.0

    # ------------------------------------------------------------------ preview / render
    def _can_start(self):
        if self._proc is not None:
            return False
        if not self._replay_info:
            self.toast.emit("Сначала откройте реплей (.osr)", "error", "", "")
            return False
        return True

    @Slot(float, float)
    def startPreview(self, start, length):
        if not self._can_start():
            return
        out = str(self._tmp / "preview.mp4")
        Path(out).unlink(missing_ok=True)
        self._preview_url = QUrl()
        self.previewUrlChanged.emit()
        args = [self._replay_path, "-o", out, "--start", fmt_float(start), "--duration-limit", fmt_float(length)] + self.settings_args(True)
        self._start_offset = start
        self._run("preview", args, length, out)

    @Slot(str)
    def startRender(self, out):
        if not self._can_start():
            return
        out = out.strip() or self.defaultOutput()
        if self._refuse_output(out):
            return
        Path(out).parent.mkdir(parents=True, exist_ok=True)
        args = [self._replay_path, "-o", out] + self.settings_args(False)
        self._start_offset = 0.0
        self._run("render", args, None, out)

    def _run(self, kind, args, limit, out):
        self._run_kind = kind
        self._proc_out = out
        self._buf = ""
        self._total = self._estimated_total(limit)
        self._first_game = None
        self._is_preview = limit is not None
        self._progress = 0.0
        self._eta = ""
        self._status = "Запуск…"
        self._t0 = time.time()
        self._log = ["$ render.sh " + " ".join(a if " " not in a else f'"{a}"' for a in args)]
        self.logChanged.emit()
        self.progressChanged.emit()
        self.runStateChanged.emit()

        p = QProcess(self)
        p.setProcessEnvironment(self._env())
        p.setProcessChannelMode(QProcess.MergedChannels)
        p.readyReadStandardOutput.connect(self._on_output)
        p.finished.connect(self._on_finished)
        self._proc = p
        p.start(str(RENDER_SH), args)

    def _set_progress(self, p, status=None):
        self._progress = max(0.0, min(1.0, p))
        if status:
            self._status = status
            self.runStateChanged.emit()
        elapsed = time.time() - self._t0
        self._eta = f"осталось ~{fmt_time(elapsed * (1 - self._progress) / self._progress)}" if self._progress > 0.04 and self._progress < 0.95 else ""
        self.progressChanged.emit()

    def _on_output(self):
        data = bytes(self._proc.readAllStandardOutput()).decode("utf-8", "replace")
        self._buf += data
        parts = re.split(r"[\r\n]", self._buf)
        self._buf = parts.pop()
        for line in parts:
            line = line.rstrip()
            if not line:
                continue
            m = re.search(r"game time (-?[\d.]+)s", line)
            if m and "video," in line:
                game = float(m.group(1))
                fps = re.search(r"([\d.]+) fps", line)
                if self._first_game is None:
                    self._first_game = game
                span = self._total if self._is_preview else self._total - self._first_game
                done = (game - self._first_game) / max(0.001, span)
                self._set_progress(done * 0.94, f"{'Предпросмотр' if self._run_kind == 'preview' else 'Рендер'}: игровое время {game:.1f} с, {fps.group(1) if fps else '?'} fps")
                continue
            self._log.append(line)
            self.logChanged.emit()
            if line.startswith("Rendering audio"):
                self._set_progress(0.96, "Рендер звука…")
            elif line.startswith("Vertical post-processing"):
                self._set_progress(0.98, "Вертикальная постобработка…")
            elif line.startswith("Captured"):
                self._set_progress(0.95, "Завершение видео…")

    def _on_finished(self, code, status):
        if self._buf.strip():
            self._log.append(self._buf.strip())
            self.logChanged.emit()
        kind = self._run_kind
        self._proc.deleteLater()
        self._proc = None
        self._run_kind = ""
        cancelled, self._cancelled = self._cancelled, False
        if cancelled:
            self._status = "Отменено"
            self._progress = 0.0
        elif code == 0 and Path(self._proc_out).exists():
            self._progress = 1.0
            self._status = "Готово"
            if kind == "preview":
                self._preview_url = QUrl.fromLocalFile(self._proc_out)
                self.previewUrlChanged.emit()
                self.previewReady.emit(self._preview_url)
            else:
                self.toast.emit("Готово: " + Path(self._proc_out).name, "success", "Открыть", self._proc_out)
        else:
            self._status = f"Ошибка (код {code})"
            errs = [l for l in self._log if l.startswith("error")]
            self.toast.emit(errs[-1] if errs else f"Рендер завершился с ошибкой (код {code}), см. журнал", "error", "", "")
        self._eta = ""
        self.progressChanged.emit()
        self.runStateChanged.emit()

    @Slot()
    def cancel(self):
        if self._proc is None:
            return
        self._cancelled = True
        self._status = "Отмена…"
        self.runStateChanged.emit()
        pid = self._proc.processId()
        if pid:
            kill_tree(pid)
        else:
            self._proc.kill()

    @Slot()
    def shutdown(self):
        if self._proc is not None:
            self.cancel()
        shutil.rmtree(self._tmp, ignore_errors=True)
