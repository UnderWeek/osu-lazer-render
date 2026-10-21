#!/bin/zsh
# osu! lazer replay -> mp4 renderer. Usage: render.sh replay.osr [-o out.mp4] [--width 1920] [--height 1080] [--fps 60]
#   see README.md / render-settings.ini; render.sh --help lists every option.
set -e
ROOT="${0:A:h}"
export OSU_RENDER_ROOT="$ROOT"
# the user's own settings file is untracked; create it from the defaults on first run
[[ -f "$ROOT/render-settings.ini" ]] || cp "$ROOT/render-settings.default.ini" "$ROOT/render-settings.ini"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$HOME/.dotnet/tools:/opt/homebrew/bin:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
PROJ="$ROOT/osu.Desktop.Render/osu.Desktop.Render.csproj"
OUT="$ROOT/osu.Desktop.Render/bin/Release/net10.0"

# Build once; rebuild only when sources changed (dotnet's incremental build is a no-op otherwise).
if [[ "$1" != "-h" && "$1" != "--help" ]]; then
  BUILD_LOG="$(dotnet build "$PROJ" -c Release --nologo -v q 2>&1)" || { echo "$BUILD_LOG" | grep -E "error" >&2; echo "build failed" >&2; exit 1; }
fi
exec "$OUT/osu-replay-render" "$@"
