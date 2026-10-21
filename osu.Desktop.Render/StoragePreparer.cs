using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using osu.Framework.Logging;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Prepares the renderer's own storage directory from a read-only view of the user's osu! data directory.
    ///
    /// SAFETY: the user data directory is only ever opened for reading (plain file copies).
    /// Every write goes to <see cref="TargetPath"/>, which is verified to be a different directory that is not inside the user's.
    /// </summary>
    public class StoragePreparer
    {
        public string UserPath { get; }
        public string TargetPath { get; }

        /// <summary>Skin id (guid) the user has selected, if any.</summary>
        public string? UserSkinId { get; private set; }

        public double MasterVolume { get; private set; } = 1;
        public double MusicVolume { get; private set; } = 1;
        public double EffectVolume { get; private set; } = 1;
        public double HitsoundVolume { get; private set; } = 0.6;
        public double PositionalLevel { get; private set; } = 0.2;
        public bool BeatmapHitsounds { get; private set; } = true;

        private readonly RenderOptions options;

        public StoragePreparer(RenderOptions options, string targetPath)
        {
            this.options = options;
            UserPath = Path.GetFullPath(options.UserDataPath).TrimEnd(Path.DirectorySeparatorChar);
            TargetPath = Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar);

            if (TargetPath == UserPath
                || TargetPath.StartsWith(UserPath + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || UserPath.StartsWith(TargetPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException($"Refusing to run: renderer storage '{TargetPath}' overlaps the user's osu! data directory '{UserPath}'.");
        }

        /// <summary>
        /// Copy the user's realm database and (filtered) settings into the renderer's storage.
        /// </summary>
        public void Prepare()
        {
            Directory.CreateDirectory(TargetPath);

            string srcRealm = Path.Combine(UserPath, "client.realm");
            if (!File.Exists(srcRealm))
                throw new FileNotFoundException($"osu! database not found at {srcRealm}. Is osu!(lazer) installed for this user?");

            // always start from a fresh snapshot of the database. Stale lock / note files of our own previous runs are removed too.
            foreach (string f in new[] { "client.realm", "client.realm.lock", "client.realm.note" })
                deleteOwn(Path.Combine(TargetPath, f));
            if (Directory.Exists(Path.Combine(TargetPath, "client.realm.management")))
                Directory.Delete(Path.Combine(TargetPath, "client.realm.management"), true);

            copyFromUser(srcRealm, Path.Combine(TargetPath, "client.realm"));

            readUserSettings();
        }

        private static readonly HashSet<string> extra_user_settings = new HashSet<string>(StringComparer.Ordinal)
        {
            "ScoreDisplayMode", "ComboColourNormalisationAmount", "CursorRotation", "UIScale", "IncreaseFirstObjectVisibility", "AlwaysPlayFirstComboBreak", "ShowHealthDisplayWhenCantFail",
        };

        private void readUserSettings()
        {
            // the user's game.ini is read (read-only) in any case: it tells us which skin is "user". Its other values are only used with UseUserSettings = true.
            var user = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var extras = new List<string>();
            string gameIni = Path.Combine(UserPath, "game.ini");

            if (File.Exists(gameIni))
            {
                foreach (string line in readAllLinesShared(gameIni))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();

                    if (key == "Skin")
                    {
                        UserSkinId = value;
                        continue;
                    }

                    var def = RenderSettings.Defs.FirstOrDefault(d => d.OsuKey == key);

                    if (def != null)
                    {
                        try
                        {
                            user[def.Key] = RenderSettings.Normalise(def, value);
                        }
                        catch (ArgumentException)
                        {
                        }
                    }
                    else if (extra_user_settings.Contains(key))
                        extras.Add($"{key} = {value}");
                }
            }

            double userMusic = 1, userEffect = 1;
            string frameworkIni = Path.Combine(UserPath, "framework.ini");

            if (File.Exists(frameworkIni))
            {
                foreach (string line in readAllLinesShared(frameworkIni))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    if (!double.TryParse(line.Substring(eq + 1).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) continue;

                    if (key == "VolumeMusic") userMusic = d;
                    else if (key == "VolumeEffect") userEffect = d;
                }
            }

            bool useUser = options.UseUserSettings;

            if (useUser)
            {
                user["MusicVolume"] = userMusic.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                EffectVolume = userEffect;
            }

            options.Resolve(useUser ? user : null);
            var eff = options.Effective;
            var inv = System.Globalization.CultureInfo.InvariantCulture;

            MusicVolume = double.Parse(eff["MusicVolume"], inv);
            HitsoundVolume = double.Parse(eff["HitsoundVolume"], inv);
            PositionalLevel = double.Parse(eff["PositionalHitsoundsLevel"], inv);
            MasterVolume = double.Parse(eff["MasterVolume"], inv);
            BeatmapHitsounds = eff["BeatmapHitsounds"] == "true";

            var lines = new List<string>();

            foreach (var d in RenderSettings.Defs)
            {
                if (d.OsuKey == null) continue;

                string v = eff[d.Key];
                if (d.Key == "ShowStoryboard" && eff["ShowVideo"] == "true") v = "true";
                if (d.Type == SettingType.Bool) v = v == "true" ? "True" : "False";
                lines.Add($"{d.OsuKey} = {v}");
            }

            if (useUser) lines.AddRange(extras);

            // renderer-specific, always forced.
            lines.Add("Scaling = Off");
            lines.Add("ShowFpsDisplay = False");
            lines.Add("AutomaticallyDownloadMissingBeatmaps = False");
            lines.Add("ReleaseStream = Lazer");
            lines.Add("ShowFirstRunSetup = False");
            lines.Add("ReplaySettingsOverlay = False");
            lines.Add("ReplayPlaybackControlsExpanded = False");

            File.WriteAllLines(Path.Combine(TargetPath, "game.ini"), lines);
        }

        /// <summary>
        /// Copy a single content-addressed file from the user's <c>files</c> directory into our own.
        /// </summary>
        public bool CopyHashedFile(string hash)
        {
            if (hash.Length < 3 || !hash.All(Uri.IsHexDigit))
                return false;

            string rel = Path.Combine("files", hash.Substring(0, 1), hash.Substring(0, 2), hash);
            string dst = Path.Combine(TargetPath, rel);

            if (File.Exists(dst))
                return true;

            string src = Path.Combine(UserPath, rel);

            if (!File.Exists(src))
            {
                Logger.Log($"File {hash} is missing from the user's files directory.", LoggingTarget.Runtime, LogLevel.Important);
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            copyFromUser(src, dst);
            return true;
        }

        private void copyFromUser(string src, string dst)
        {
            assertInsideTarget(dst);

            // plain read-only copy: open source for reading only, sharing everything so we never interfere with the running game.
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                input.CopyTo(output, 1 << 20);
        }

        private IEnumerable<string> readAllLinesShared(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            var all = new List<string>();
            string? l;
            while ((l = sr.ReadLine()) != null) all.Add(l);
            return all;
        }

        private void deleteOwn(string path)
        {
            assertInsideTarget(path);
            if (File.Exists(path)) File.Delete(path);
        }

        private void assertInsideTarget(string path)
        {
            string full = Path.GetFullPath(path);

            if (!full.StartsWith(TargetPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException($"Refusing to write outside of the renderer storage: {full}");
        }
    }
}
