#!/bin/zsh
# Starts the render GUI (PySide6). Creates gui/.venv on first run.
set -e
ROOT="${0:A:h}"
VENV="$ROOT/gui/.venv"
if [[ ! -x "$VENV/bin/python" || ! -f "$VENV/.deps-ok" ]]; then
  PY=""
  for c in python3.13 python3.12 python3.11 python3; do
    p="$(command -v $c 2>/dev/null || true)"; [[ -n "$p" ]] && { PY="$p"; break; }
  done
  [[ -z "$PY" ]] && { echo "python3 not found" >&2; exit 1; }
  echo "Creating venv with $PY ..." >&2
  rm -rf "$VENV"
  "$PY" -m venv "$VENV"
  "$VENV/bin/pip" install --quiet --upgrade pip
  "$VENV/bin/pip" install --quiet PySide6
  touch "$VENV/.deps-ok"
fi
export OSU_RENDER_ROOT="$ROOT"
[[ -f "$ROOT/render-settings.ini" ]] || cp "$ROOT/render-settings.default.ini" "$ROOT/render-settings.ini"
exec "$VENV/bin/python" "$ROOT/gui/app.py" "$@"
