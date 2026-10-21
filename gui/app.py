#!/usr/bin/env python3
"""GUI for the osu!lazer replay renderer: Qt Quick + Material 3 (UI in gui/qml, logic in gui/backend.py)."""
import sys
from pathlib import Path

from PySide6.QtCore import QUrl
from PySide6.QtGui import QGuiApplication
from PySide6.QtQml import QQmlApplicationEngine
from PySide6.QtQuickControls2 import QQuickStyle

sys.path.insert(0, str(Path(__file__).resolve().parent))
from backend import Backend  # noqa: E402

QML_DIR = Path(__file__).resolve().parent / "qml"


def create(app: QGuiApplication):
    """Create the QML engine + backend. Returns (engine, backend)."""
    QQuickStyle.setStyle("Material")
    engine = QQmlApplicationEngine()
    backend = Backend(engine)
    engine.rootContext().setContextProperty("backend", backend)
    engine.load(QUrl.fromLocalFile(str(QML_DIR / "Main.qml")))
    app.aboutToQuit.connect(backend.shutdown)
    return engine, backend


def main():
    app = QGuiApplication(sys.argv)
    app.setApplicationName("osu! lazer render")
    engine, backend = create(app)
    if not engine.rootObjects():
        return 1
    if len(sys.argv) > 1 and sys.argv[1].lower().endswith(".osr"):
        backend.openReplay(sys.argv[1])
    return app.exec()


if __name__ == "__main__":
    sys.exit(main())
