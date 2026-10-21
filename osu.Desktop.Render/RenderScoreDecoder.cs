using System;
using System.IO;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Scoring.Legacy;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Decodes a .osr, looking up its beatmap in the (snapshot) database and copying the files of that beatmap set out of the user's library.
    /// </summary>
    public class RenderScoreDecoder : LegacyScoreDecoder
    {
        private static readonly string[] video_extensions = { ".mp4", ".avi", ".flv", ".mov", ".mkv", ".m4v", ".webm", ".wmv", ".mpg", ".mpeg" };

        private readonly IRulesetStore rulesets;
        private readonly RealmAccess realm;
        private readonly BeatmapManager beatmaps;
        private readonly StoragePreparer preparer;
        private readonly RenderSession session;
        private readonly bool copyVideos;

        public RenderScoreDecoder(IRulesetStore rulesets, RealmAccess realm, BeatmapManager beatmaps, StoragePreparer preparer, RenderSession session, bool copyVideos)
        {
            this.copyVideos = copyVideos;
            this.rulesets = rulesets;
            this.realm = realm;
            this.beatmaps = beatmaps;
            this.preparer = preparer;
            this.session = session;
        }

        protected override Ruleset GetRuleset(int rulesetId) => rulesets.GetRuleset(rulesetId)?.CreateInstance();

        protected override WorkingBeatmap GetBeatmap(string md5Hash)
        {
            var files = realm.Run(r =>
            {
                var info = r.All<BeatmapInfo>().FirstOrDefault(b => b.MD5Hash == md5Hash);
                return info?.BeatmapSet?.Files.Select(f => (f.Filename, f.File.Hash)).ToList();
            });

            if (files != null)
            {
                foreach (var (name, hash) in files)
                {
                    if (!copyVideos && video_extensions.Contains(Path.GetExtension(name).ToLowerInvariant()))
                        continue;

                    if (preparer.CopyHashedFile(hash))
                        session.BeatmapFiles[name] = Path.Combine(preparer.TargetPath, "files", hash.Substring(0, 1), hash.Substring(0, 2), hash);
                }
            }

            return beatmaps.GetWorkingBeatmap(beatmaps.QueryBeatmap(b => b.MD5Hash == md5Hash));
        }
    }
}
