using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace osu.Desktop.Render
{
    public enum SettingType
    {
        Int,
        Float01,
        Float,
        Bool,
        Text,
        Hud,
        Path,
        TrailStyle,
        Colour,
        BorderStyle,
        Quality,
        Codec,
    }

    public record SettingDef(string Key, string Default, SettingType Type, string? OsuKey, string Description, double Min = 0, double Max = 1);

    /// <summary>
    /// All user customisable render settings. Layers (lowest to highest priority):
    /// built-in defaults &lt; user's game.ini (only with UseUserSettings = true) &lt; render-settings.ini &lt; command line.
    /// </summary>
    public static class RenderSettings
    {
        public static readonly SettingDef[] Defs =
        {
            new("Width", "1920", SettingType.Int, null, "video width in pixels", 64, 16384),
            new("Height", "1080", SettingType.Int, null, "video height in pixels", 64, 16384),
            new("Fps", "60", SettingType.Int, null, "frames per second", 1, 480),
            new("Quality", "Balanced", SettingType.Quality, null, "video quality preset: Compact | Balanced | High | Custom (Custom uses Crf / Preset)"),
            new("Codec", "H.264", SettingType.Codec, null, "H.264 (plays everywhere) or HEVC (about 40% smaller, slower to encode)"),
            new("Encoder", "libx264", SettingType.Text, null, "software (libx264 / libx265, small files) or hardware (h264_videotoolbox / hevc_videotoolbox, fast, bigger files); Codec picks the family"),
            new("Crf", "18", SettingType.Int, null, "CRF for Quality = Custom, lower = better/bigger (0..51)", 0, 51),

            new("BackgroundDim", "0.7", SettingType.Float01, "DimLevel", "background dim, 0 = bright .. 1 = black"),
            new("BackgroundBlur", "0", SettingType.Float01, "BlurLevel", "background blur, 0 = none .. 1 = max"),
            new("BackgroundParallax", "true", SettingType.Bool, null, "background parallax following the replay cursor (osu!standard only)"),
            new("BackgroundParallaxAmount", "0.5", SettingType.Float01, null, "parallax strength, 0..1 (0.5 default, 1 = osu! menu strength)"),
            new("ShowStoryboard", "true", SettingType.Bool, "ShowStoryboard", "show the beatmap storyboard (and video, see ShowVideo)"),
            new("ShowVideo", "false", SettingType.Bool, null, "show the beatmap video (implies ShowStoryboard, the video file is copied from your library)"),
            new("BeatmapSkins", "true", SettingType.Bool, "BeatmapSkins", "use skins bundled with beatmaps"),
            new("BeatmapColours", "true", SettingType.Bool, "BeatmapColours", "use combo colours of beatmaps"),
            new("BeatmapHitsounds", "true", SettingType.Bool, "BeatmapHitsounds", "use hit sounds bundled with beatmaps"),
            new("LightenDuringBreaks", "true", SettingType.Bool, "LightenDuringBreaks", "lighten the background during breaks"),
            new("FadePlayfieldWhenHealthLow", "true", SettingType.Bool, "FadePlayfieldWhenHealthLow", "fade the playfield when health is low"),

            new("Skin", "default", SettingType.Text, null, "user | default | classic | <skin name>"),

            new("HUDVisibilityMode", "Always", SettingType.Hud, "HUDVisibilityMode", "Always | Never | HideDuringGameplay"),
            new("ShowLeaderboard", "true", SettingType.Bool, "GameplayLeaderboard", "the score panel on the left"),
            new("ShowKeyCounter", "true", SettingType.Bool, "KeyOverlay", "key counter"),
            new("ShowHealthDisplay", "true", SettingType.Bool, null, "health bar"),
            new("ShowScoreCounter", "true", SettingType.Bool, null, "score counter"),
            new("ShowAccuracyCounter", "true", SettingType.Bool, null, "accuracy counter"),
            new("ShowComboCounter", "true", SettingType.Bool, null, "combo counter"),
            new("ShowPerformanceCounter", "true", SettingType.Bool, null, "PP counter"),
            new("ShowHitErrorMeter", "true", SettingType.Bool, null, "hit error meter(s)"),
            new("ShowSongProgress", "true", SettingType.Bool, null, "song progress bar"),
            new("ShowModDisplay", "true", SettingType.Bool, null, "mod icons"),
            new("ShowJudgementCounter", "true", SettingType.Bool, null, "judgement counter (300/100/50/miss counts)"),
            new("ShowBpmCounter", "true", SettingType.Bool, null, "BPM counter"),
            new("ShowClicksPerSecond", "true", SettingType.Bool, null, "clicks per second counter"),
            new("ShowPlayerAvatar", "true", SettingType.Bool, null, "player avatar / flag"),
            new("ShowUnstableRate", "true", SettingType.Bool, null, "unstable rate counter"),
            new("SnakingInSliders", "true", SettingType.Bool, null, "sliders snake in (osu!std)"),
            new("SnakingOutSliders", "true", SettingType.Bool, null, "sliders snake out (osu!std)"),
            new("ShowCursorRipples", "false", SettingType.Bool, null, "ripples under the cursor on key press (osu!std)"),
            new("ShowCursorTrail", "true", SettingType.Bool, null, "the skin's cursor trail (osu!std)"),
            new("HitAnimations", "true", SettingType.Bool, null, "hit / miss animations of objects (osu!std)"),
            new("ShowJudgements", "true", SettingType.Bool, null, "300/100/50/miss pop-ups on the playfield"),
            new("PlayfieldBorderStyle", "None", SettingType.BorderStyle, null, "playfield border: None | Corners | Full (osu!std)"),
            new("GameplayCursorSize", "1.0", SettingType.Float, "GameplayCursorSize", "cursor size multiplier", 0.1, 2),
            new("AutoCursorSize", "false", SettingType.Bool, "AutoCursorSize", "scale the cursor with circle size"),
            new("HitLighting", "true", SettingType.Bool, "HitLighting", "hit lighting"),

            new("MusicVolume", "1.0", SettingType.Float01, null, "music volume"),
            new("HitsoundVolume", "0.6", SettingType.Float01, "HitsoundVolume", "hit sound volume"),
            new("MasterVolume", "1.0", SettingType.Float, null, "gain applied to the whole mix", 0, 4),
            new("PositionalHitsoundsLevel", "0.2", SettingType.Float01, "PositionalHitsoundsLevel", "stereo panning of hit sounds by position (osu!std)"),

            new("SkipIntro", "false", SettingType.Bool, null, "skip the intro before the first object (like the SKIP button)"),

            new("Vertical", "false", SettingType.Bool, null, "vertical (Shorts) post-processing: blurred background + centred video, optional image"),
            new("VerticalWidth", "1080", SettingType.Int, null, "vertical output width", 64, 8192),
            new("VerticalHeight", "1920", SettingType.Int, null, "vertical output height", 64, 8192),
            new("VerticalBlurSigma", "30", SettingType.Float, null, "background blur sigma", 0, 500),
            new("VerticalImage", "", SettingType.Path, null, "optional overlay image (PNG with alpha)"),
            new("VerticalImageGap", "16", SettingType.Int, null, "gap between image bottom and gameplay top in pixels", 0, 8192),
            new("VerticalImageMaxWidth", "0", SettingType.Int, null, "scale image to this width (0 = frame width)", 0, 8192),
            new("VerticalImageFadeInStart", "2", SettingType.Float, null, "image fade-in start (s)", 0, 3600),
            new("VerticalImageFadeInDuration", "2", SettingType.Float, null, "image fade-in duration (s)", 0, 3600),
            new("VerticalImageFadeOutStart", "5", SettingType.Float, null, "image fade-out start (s)", 0, 3600),
            new("VerticalImageFadeOutDuration", "2", SettingType.Float, null, "image fade-out duration (s)", 0, 3600),
            new("VerticalFadeIn", "3", SettingType.Float, null, "video+audio fade-in from black/silence (s)", 0, 3600),
            new("VerticalFadeOut", "3", SettingType.Float, null, "video+audio fade-out at the end (s)", 0, 3600),

            new("CursorTrailStyle", "Skin", SettingType.TrailStyle, null, "cursor trail: Skin (unchanged) | Rainbow | Color"),
            new("CursorTrailLength", "300", SettingType.Int, null, "custom trail lifetime in ms", 50, 3000),
            new("CursorTrailSize", "24", SettingType.Int, null, "custom trail width in pixels", 2, 400),
            new("CursorTrailColor", "#FF66AA", SettingType.Colour, null, "trail colour for CursorTrailStyle = Color (hex)"),
            new("CursorGlow", "false", SettingType.Bool, null, "soft additive halo following the cursor"),
            new("CursorGlowColor", "#FF66AA", SettingType.Colour, null, "glow colour (hex)"),
            new("CursorGlowSize", "90", SettingType.Int, null, "glow diameter in pixels", 4, 1000),
            new("CursorClickRipple", "false", SettingType.Bool, null, "expanding ring at the cursor on every key press"),
            new("CursorClickPulse", "false", SettingType.Bool, null, "the glow pulses (1.3x) on every key press"),

            new("UseUserSettings", "false", SettingType.Bool, null, "take unspecified settings from your game.ini instead of osu! defaults"),
        };

        public static SettingDef? Find(string key) => Defs.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        /// <summary>Validate and normalise a value. Throws <see cref="ArgumentException"/> with a readable message.</summary>
        public static string Normalise(SettingDef def, string raw)
        {
            raw = raw.Trim();

            switch (def.Type)
            {
                case SettingType.Int:
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) || i < def.Min || i > def.Max)
                        throw new ArgumentException($"{def.Key}: '{raw}' is not an integer in {def.Min}..{def.Max}");
                    return i.ToString(CultureInfo.InvariantCulture);

                case SettingType.Float01:
                case SettingType.Float:
                    if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || d < def.Min || d > def.Max)
                        throw new ArgumentException($"{def.Key}: '{raw}' is not a number in {def.Min.ToString(CultureInfo.InvariantCulture)}..{def.Max.ToString(CultureInfo.InvariantCulture)}");
                    return d.ToString("0.###", CultureInfo.InvariantCulture);

                case SettingType.Bool:
                    switch (raw.ToLowerInvariant())
                    {
                        case "true": case "yes": case "on": case "1": return "true";
                        case "false": case "no": case "off": case "0": return "false";
                        default: throw new ArgumentException($"{def.Key}: '{raw}' is not true/false");
                    }

                case SettingType.Hud:
                    switch (raw.ToLowerInvariant().Replace("-", "").Replace("_", ""))
                    {
                        case "always": return "Always";
                        case "never": return "Never";
                        case "hideduringgameplay": case "hide": return "HideDuringGameplay";
                        default: throw new ArgumentException($"{def.Key}: '{raw}' must be Always, Never or HideDuringGameplay");
                    }

                case SettingType.Path:
                    return raw;

                case SettingType.TrailStyle:
                    switch (raw.ToLowerInvariant())
                    {
                        case "skin": return "Skin";
                        case "rainbow": return "Rainbow";
                        case "color": case "colour": return "Color";
                        default: throw new ArgumentException($"{def.Key}: '{raw}' must be Skin, Rainbow or Color");
                    }

                case SettingType.BorderStyle:
                    switch (raw.ToLowerInvariant())
                    {
                        case "none": return "None";
                        case "corners": return "Corners";
                        case "full": return "Full";
                        default: throw new ArgumentException($"{def.Key}: '{raw}' must be None, Corners or Full");
                    }

                case SettingType.Quality:
                    switch (raw.ToLowerInvariant())
                    {
                        case "compact": return VideoProfile.Compact;
                        case "balanced": return VideoProfile.Balanced;
                        case "high": return VideoProfile.High;
                        case "custom": return VideoProfile.Custom;
                        default: throw new ArgumentException($"{def.Key}: '{raw}' must be Compact, Balanced, High or Custom");
                    }

                case SettingType.Codec:
                    switch (raw.ToLowerInvariant().Replace(".", "").Replace("-", ""))
                    {
                        case "h264": case "avc": case "x264": return "H.264";
                        case "hevc": case "h265": case "x265": return "HEVC";
                        default: throw new ArgumentException($"{def.Key}: '{raw}' must be H.264 or HEVC");
                    }

                case SettingType.Colour:
                    string hex = raw.TrimStart('#');
                    if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                        throw new ArgumentException($"{def.Key}: '{raw}' is not a hex colour like #FF66AA");
                    return "#" + hex.ToUpperInvariant();

                default:
                    if (raw.Length == 0) throw new ArgumentException($"{def.Key}: empty value");
                    return raw;
            }
        }

        /// <summary>Parse a simple Key = Value file ('#' starts a comment; values containing '#' can be written in double quotes).</summary>
        public static Dictionary<string, string> ParseFile(string path)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int n = 0;

            foreach (string rawLine in File.ReadAllLines(path))
            {
                n++;
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                int eq = line.IndexOf('=');
                if (eq < 0) throw new ArgumentException($"{path}:{n}: expected 'Key = Value'");

                string key = line.Substring(0, eq).Trim();
                string rest = line.Substring(eq + 1).TrimStart();
                string value;

                if (rest.StartsWith('"'))
                {
                    // quoted value: may contain '#'
                    int close = rest.IndexOf('"', 1);
                    if (close < 0) throw new ArgumentException($"{path}:{n}: unterminated quote");
                    value = rest.Substring(1, close - 1);
                }
                else
                {
                    int hash = rest.IndexOf('#');
                    value = (hash >= 0 ? rest.Substring(0, hash) : rest).Trim();
                }

                var def = Find(key) ?? throw new ArgumentException($"{path}:{n}: unknown setting '{key}'");

                try
                {
                    result[def.Key] = Normalise(def, value);
                }
                catch (ArgumentException e)
                {
                    throw new ArgumentException($"{path}:{n}: {e.Message}");
                }
            }

            return result;
        }
    }
}
