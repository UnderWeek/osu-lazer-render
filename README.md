# osu!lazer replay -> mp4 renderer (macOS arm64)

    ./render.sh path/to/replay.osr [-o out.mp4] [--width 1920] [--height 1080] [--fps 60]
                                   [--skin user|default] [--duration-limit SECONDS]

Default output is next to the `.osr`, same name, `.mp4` (H.264 + AAC, music and hit sounds included).
The first run builds the renderer (`osu/osu.Desktop.Render`, Release); later runs are incremental no-ops.

Extra options: `--encoder h264_videotoolbox` (hardware encoder; default `libx264 -crf 18`), `--crf N`,
`--renderer opengl|metal`,
`--show-window` (debugging; the window is never shown otherwise), `--keep-temp`, `--ffmpeg PATH`.

Requirements: .NET 10 SDK in `~/.dotnet`, `ffmpeg` (`/opt/homebrew/bin/ffmpeg`), and the replay's beatmap present in your osu!lazer library.

## How it works

* The replay is decoded with `LegacyScoreDecoder`, played in a real `ReplayPlayer` (a stripped one: no replay overlay, no pausing,
  no skip button) inside an `OsuGameBase` subclass, on a custom `GameHost` (`RenderGameHost`, SDL/Metal) with a **frame stepped clock**:
  each update/draw pair advances *all* game time by exactly `1000/fps` ms (`DebugUtils.RealtimeClock`, scene graph clock, the beatmap
  track is a `DeterministicTrack`, the real-time stopwatch inside `InterpolatingFramedClock` is replaced). Rendering is therefore
  deterministic and independent of how long a frame takes. No frames are ever dropped or duplicated.
* After every frame is rendered (before present) the backbuffer is read back and piped as raw RGBA to `ffmpeg` (H.264).
* Audio is rendered offline: the beatmap music is placed using the recorded track position of every video frame (rate mods DT/HT via
  `atempo`, NC/DC via pitch shift), and every hit judgement (`JudgementResult`, incl. slider ticks/ends/repeats) adds its hit samples on the
  frame it happened on (beatmap samples -> your skin's samples -> built-in samples, same lookup order as the game; positional panning,
  hitsound/effect volume taken from your settings). Everything is mixed in C#, limited, AAC encoded and muxed.
* Settings: gameplay related settings (skin, dim, blur, HUD mode, key overlay, cursor size, storyboard, beatmap skins/hitsounds, hitsound volume, ...)
  are imported from your `game.ini`. Credentials/tokens are **not** copied.

## Safety / isolation (your running game is never touched)

* `~/Library/Application Support/osu` is only ever **read** (plain file copies, opened `FileAccess.Read`, `FileShare.ReadWrite`).
  The renderer verifies at startup that its storage dir is not inside/over the user dir and refuses every write outside its own storage.
* Own storage: `~/Library/Application Support/osu-replay-render` (host name `osu-replay-render`). On each run `client.realm` is copied there
  (Realm is only ever opened on the copy), only the needed hashed files (beatmap set files, skin files) are copied into its own `files/`.
  Video files of beatmaps are not copied. You can delete that directory at any time.
* No IPC (`HostOptions.IPCPipeName = null`), the API is a never-logged-in `DummyAPIAccess` (no network), the audio device is "No sound", volume 0,
  and no input handlers exist (mouse/keyboard are ignored).
* Focus: the SDL window is created hidden and **never shown** (the "show on first draw" is disabled), and SDL is told to run as a macOS
  background app (`SDL_MAC_BACKGROUND_APP`, set with real `setenv`). Without that, SDL's first event pump makes the Dock the frontmost app
  (this was observed and verified fixed). Metal renders fine into the hidden window.

## Known limitations

* Looped slider slide / spinner spin sounds, combo-break and fail sounds are not reproduced in the audio (hit sounds and music are).
* Beatmap videos are not rendered; storyboards render as far as the game renders them.
* Realtime-ish speed: about 0.8x realtime at 1080p60 (readback + x264); higher resolutions are slower.
* If the replay's beatmap is not in your library the tool stops with a clear message.
* The realm snapshot is a plain copy of a file the running game has open; in the unlikely event the copy is torn the tool fails at startup - just re-run.

# Настройки рендера (на русском)

Выходной файл по умолчанию лежит рядом с реплеем; если реплей в папке данных osu! (например `exports/`), то в `~/Movies/osu-lazer-render/`. Запись в папку данных osu! запрещена (`-o` туда и поле вывода в GUI отклоняются).

Файлы настроек: `render-settings.default.ini` (в git, эталон с комментариями, не меняется) и **твой личный** `render-settings.ini` (в .gitignore; создаётся копией default при первом запуске, GUI "Save as default" пишет только в него). Ключи, которых нет в твоём файле, берутся из default - так новые опции работают со старыми файлами. Формат (формат `Ключ = Значение`, комментарии через `#`; все опции описаны внутри).
Другой файл: `--config путь`. Приоритет: **командная строка > render-settings.ini > твой game.ini (только при `UseUserSettings = true`, по умолчанию false) > значения osu! по умолчанию**.
В начале каждого рендера печатаются итоговые настройки и откуда взято каждое значение.

| Ключ | По умолч. | Что делает | CLI |
|---|---|---|---|
| Width / Height / Fps | 1920 / 1080 / 60 | разрешение и частота кадров (в GUI: 30 / 60 / 120 / 144 / 240; предпросмотр ограничен 60 fps) | `--width --height --fps` |
| Encoder / Crf | libx264 / 18 | кодек (`h264_videotoolbox` - аппаратный) и качество | `--encoder --crf` |
| BackgroundDim | 0.7 | затемнение фона 0..1 | `--dim` |
| BackgroundBlur | 0 | размытие фона 0..1 | `--blur` |
| BackgroundParallax / BackgroundParallaxAmount | true / 0.5 | параллакс фона за курсором реплея (только osu!standard); сила 0..1: 0.5 по умолчанию (заметно), 1 как в меню osu! | `--set` |
| ShowStoryboard | true | сториборд | `--no-storyboard` / `--storyboard` |
| ShowVideo | false | видео карты (включает сториборд, файл копируется из твоей библиотеки) | `--video` |
| BeatmapSkins / BeatmapColours / BeatmapHitsounds | true | скины, цвета комбо и хитсаунды из самой карты | `--set Ключ=знач` |
| LightenDuringBreaks / FadePlayfieldWhenHealthLow | true | осветление в перерывах / затухание при низком HP | `--set` |
| Skin | default | `user` (твой текущий), `default` (argon), `classic`, либо имя скина (без учёта регистра) | `--skin`, список: `--list-skins` |
| HUDVisibilityMode | Always | Always / Never / HideDuringGameplay | `--hud` |
| ShowLeaderboard | true | левая панель со счётом | `--set` |
| ShowScoreCounter / ShowAccuracyCounter / ShowComboCounter | true | счёт, точность, комбо (работает со всеми скинами, в т.ч. legacy) | `--set` |
| ShowPerformanceCounter / ShowUnstableRate | true | счётчик PP / unstable rate | `--set` |
| ShowHitErrorMeter / ShowSongProgress / ShowModDisplay | true | hit error meter, полоска прогресса песни, иконки модов | `--set` |
| ShowJudgementCounter / ShowBpmCounter / ShowClicksPerSecond / ShowPlayerAvatar | true | счётчик оценок (300/100/50/miss), BPM, клики в секунду, аватар/флаг игрока (видны только если скин их содержит) | `--set` |
| SnakingInSliders / SnakingOutSliders | true | слайдеры вползают / уползают (osu!std) | `--set` |
| ShowJudgements | true | надписи 300/100/50/miss на поле (подсветка попаданий отдельно: `HitLighting`) | `--set` |
| HitAnimations / ShowCursorTrail / ShowCursorRipples | true / true / false | анимации исчезновения кругов, шлейф курсора скина, круги от курсора при нажатии (osu!std) | `--set` |
| PlayfieldBorderStyle | None | рамка игрового поля: None / Corners / Full | `--set` |
| ShowKeyCounter | true | счётчик клавиш | `--set` |
| ShowHealthDisplay | true | полоска HP | `--set` |
| GameplayCursorSize / AutoCursorSize / HitLighting | 1.0 / false / true | курсор и подсветка попаданий | `--set` |
| MusicVolume / HitsoundVolume / MasterVolume | 1.0 / 0.6 / 1.0 | громкости (идут в офлайн-микшер звука) | `--set` |
| PositionalHitsoundsLevel | 0.2 | стерео-панорама хитсаундов | `--set` |
| CursorTrailStyle | Skin | шлейф курсора (только osu!std, не зависит от скина): `Skin` - шлейф скина без изменений, `Rainbow` - радужный, `Color` - один цвет (шлейф скина скрывается) | `--set` |
| CursorTrailLength / CursorTrailSize | 300 / 24 | время жизни (мс) и толщина (px) своего шлейфа | `--set` |
| CursorTrailColor | #FF66AA | цвет шлейфа для `Color` (hex; в ini с `#` - в кавычках) | `--set` |
| CursorGlow / CursorGlowColor / CursorGlowSize | false / #FF66AA / 90 | мягкое аддитивное свечение вокруг курсора (размер в px) | `--set` |
| CursorClickRipple | false | кольцо от 20 до 120 px, затухает за 400 мс на каждое нажатие (цвет шлейфа, белое при `Skin`) | `--set` |
| CursorClickPulse | false | свечение вспыхивает 1.3x на нажатие и возвращается за 150 мс | `--set` |
| SkipIntro | false | пропустить интро как кнопкой SKIP (видео начинается за ~1 с до первого объекта; кадры до этого не рендерятся) | `--skip-intro` |
| UseUserSettings | false | брать незаданное из твоего game.ini | `--use-user-settings` |

Любую опцию можно задать из командной строки так: `--set BackgroundBlur=0.4`.

Элементы HUD скрываются по базовому типу компонента (прозрачность 0 на каждом кадре), поэтому работает с любым скином. Игровые настройки osu!std применяются к конфигу рулсета в хранилище рендерера (твоя папка osu! не трогается); с `UseUserSettings = true` значения, не заданные явно, остаются как в твоей игре. Полностью скрыть интерфейс - `HUDVisibilityMode = Never` (в GUI - переключатель "Скрыть всё").

Примеры:

    ./render.sh replay.osr --dim 0.6 --blur 0.5
    ./render.sh replay.osr --skin "Pixel Skin V3" --hud never
    ./render.sh replay.osr --video --width 2560 --height 1440 -o out.mp4
    ./render.sh --list-skins
    ./render.sh replay.osr --config ~/my-settings.ini

# GUI и вертикальный (Shorts) режим

Репозиторий самодостаточный: код рендерера - `osu.Desktop.Render/`, скрипты `render.sh`, `gui.sh`, настройки `render-settings.default.ini` + личный `render-settings.ini`, GUI в `gui/`
(оригинальный README osu! лежит в `README.osu.md`). Если значение в ini содержит `#` (например имя скина), его нужно писать в двойных кавычках - GUI делает это сам.


Запуск GUI: `./gui.sh` (при первом запуске создаёт `gui/.venv` и ставит PySide6, нужно ~600 МБ и пара минут). Интерфейс на Qt Quick с темой Material 3
(розовый акцент osu!, тёмная/светлая тема). Перетащи .osr в окно или нажми "Выбрать файл". Слева навигация по разделам настроек (Видео, Фон, Скин, HUD, Звук, Shorts, Курсор;
подсказка с именем ключа ini - при наведении), "Сохранить по умолчанию" пишет в личный `render-settings.ini` с сохранением комментариев.
Справа: карточка реплея (фон карты, игрок, моды, ранг, счёт, точность, комбо), предпросмотр 1/4 разрешения (16:9 или 9:16 в вертикальном режиме, со звуком,
play/pause/seek; воспроизведение в окне зависит от мультимедиа-бэкенда Qt, сам файл превью лежит во временной папке) и рендер с прогрессом, оценкой времени,
отменой (убивает renderer и ffmpeg), журналом и уведомлением "Готово" с кнопкой "Открыть". Логика - `gui/backend.py`, интерфейс - `gui/qml/`.

Новые флаги рендерера: `--info` (JSON о реплее), `--list-skins --json`, `--start СЕК` (симуляция без отрисовки до этого момента, счёт/комбо совпадают с полным рендером), `--preset`.

Вертикальный режим (`--vertical [--vertical-image logo.png]` или `Vertical = true` и ключи `Vertical*` в ini): размытый кадр на фоне, видео по центру,
необязательная картинка (fade in/out), fade-in/out видео и звука. Исходник рендерится в 1920x1080, затем ffmpeg собирает 1080x1920
(`h264_videotoolbox -q:v 65` или `libx264 -crf -preset slow`, без `reverse`/`areverse` - fade-out считается по длительности из ffprobe).

| Ключ | По умолч. | Что делает | CLI |
|---|---|---|---|
| Vertical | false | включить вертикальный режим (Shorts / Reels) | `--vertical` |
| VerticalWidth / VerticalHeight | 1080 / 1920 | размеры вертикального видео (px) | `--set` |
| VerticalBlurSigma | 30 | сигма размытия фона | `--set` |
| VerticalImage | (пусто) | PNG-картинка с альфа-каналом для оверлея | `--vertical-image FILE` |
| VerticalImageGap | 16 | зазор между нижним краем картинки и началом видео (px) | `--set` |
| VerticalImageMaxWidth | 0 | ширина картинки (0 = ширина кадра) | `--set` |
| VerticalImageFadeInStart / Duration | 2 / 2 | начало (с) и длительность (с) fade-in картинки | `--set` |
| VerticalImageFadeOutStart / Duration | 5 / 2 | начало (с) и длительность (с) fade-out картинки | `--set` |
| VerticalFadeIn | 3 | fade-in видео и звука в начале (с) | `--set` |
| VerticalFadeOut | 3 | fade-out видео и звука в конце (с) | `--set` |

Тест GUI без окна (QML без предупреждений, скины, настройки, инфо реплея, предпросмотр 10 с, скриншоты): `QT_QPA_PLATFORM=offscreen QT_QUICK_BACKEND=software gui/.venv/bin/python gui/tests/smoke_test.py replay.osr [папка_скриншотов]`.
