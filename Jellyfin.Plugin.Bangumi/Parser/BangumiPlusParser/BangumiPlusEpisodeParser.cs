using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.Bangumi.Model;
using Jellyfin.Plugin.Bangumi.Parser.BasicParser;
using Jellyfin.Plugin.Bangumi.Utils;

namespace Jellyfin.Plugin.Bangumi.Parser.BangumiPlusParser;

/// <summary>
/// Bangumi+ smart episode parser.
/// Uses enhanced filename-based matching with auto-offset alignment.
/// Strategy: extract episode number from filename → direct match → offset match.
/// Handles fansub naming conventions, bracket notation, and sort≠0/1 offsets.
/// </summary>
public class BangumiPlusEpisodeParser(
    EpisodeParserContext context,
    Logger<BangumiPlusEpisodeParser> log) : IEpisodeParser
{
    // Cache episode lists per subject to avoid redundant API calls during batch refresh.
    // Short TTL ensures fresh data is picked up between refresh runs.
    private static readonly ConcurrentDictionary<int, (List<Episode> Episodes, DateTime CachedAt)> _episodeCache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    public async Task<Episode?> GetEpisode()
    {
        var fileName = Path.GetFileName(context.Info.Path);
        if (string.IsNullOrEmpty(fileName))
            return null;

        // Skip misc files (CM/PV/NCOP etc.) unless explicitly overridden
        if (context.LocalConfiguration.GetForcedEpisodeType() == null && IsMisc())
        {
            log.Info("BangumiPlus: misc file matched, skipping metadata: {Path}", context.Info.Path);
            return null;
        }

        // Determine episode type from filename/path
        var type = context.LocalConfiguration.GetForcedEpisodeType()
            ?? (BasicEpisodeParser.IsSpecial(context.Info.Path, context.LibraryManager)
                ? EpisodeType.Special
                : GuessEpisodeTypeFromFileName(fileName));

        // Get associated Bangumi subject ID
        var subjectId = LocalConfigurationHelper.GetSeriesId(
            context.LocalConfiguration, context.Info, context.LibraryManager);

        // Trust existing Bangumi ID: skip matching, use saved episode ID directly
        if (context.Configuration.TrustExistedBangumiId
            && context.LocalConfiguration.GetForcedEpisodeType() == null)
        {
            if (int.TryParse(context.Info.ProviderIds?.GetValueOrDefault(Constants.ProviderName), out var savedEpisodeId))
            {
                log.Info("BangumiPlus: trusting saved episode ID {Id}, skipping match", savedEpisodeId);
                var saved = await context.Api.GetEpisode(savedEpisodeId, context.Token);
                if (saved != null)
                {
                    if (saved.Type == EpisodeType.Special || type == EpisodeType.Special)
                        saved.SeasonNumber = 0;
                    return saved;
                }
                log.Warn("BangumiPlus: saved episode ID {Id} not found, falling back to match", savedEpisodeId);
            }
        }

        // If no subject ID found yet, try to search from folder name
        if (subjectId == 0)
        {
            subjectId = await SearchSubjectFromFolderName(context, log);
            if (subjectId == 0)
            {
                log.Warn("BangumiPlus: no subject ID found for {Path}", context.Info.Path);
                return null;
            }
        }

        // Extract episode number from filename
        var extracted = EpisodeNumberParser.Extract(Path.GetFileNameWithoutExtension(fileName));
        log.Info(
            "BangumiPlus: {File} -> extracted={Number} special={Special} raw={Raw}",
            fileName,
            extracted?.Number,
            extracted?.IsSpecial,
            extracted?.Raw);

        // Get episode list from API (with per-subject cache)
        var episodes = await GetEpisodeListCached(subjectId, context, log);
        if (episodes == null || episodes.Count == 0)
        {
            log.Warn("BangumiPlus: no episodes found for subject {SubjectId}", subjectId);
            return null;
        }

        // Handle forced type (from local configuration)
        if (context.LocalConfiguration.GetForcedEpisodeType() is { } forcedType)
        {
            var max = episodes.Count > 0 ? episodes.Max(e => e.Order) : double.PositiveInfinity;
            var localNumber = extracted?.Number ?? context.Info.IndexNumber ?? 0;
            var adjustedNumber = localNumber + context.LocalConfiguration.Offset;
            return LocalConfigurationHelper.MatchDirectoryEpisode(episodes, forcedType, adjustedNumber);
        }

        // Count sibling video files for single-episode matching
        var videoCount = CountSiblingVideos(context.Info.Path);

        // Compute auto-offset
        var autoOffset = context.Configuration.AutoEpisodeOffset;
        var offset = EpisodeMatcher.ComputeOffset(episodes, autoOffset);
        if (autoOffset && offset != 0)
            log.Info("BangumiPlus: auto offset = {Offset} (first sort={FirstSort})",
                offset, episodes.Where(e => e.Type == EpisodeType.Normal).DefaultIfEmpty().MinBy(e => e?.Order)?.Order);

        // Match using our engine (direct match first, then offset match)
        var matched = EpisodeMatcher.Match(episodes, extracted, offset, videoCount);

        if (matched != null)
        {
            log.Info("BangumiPlus: matched to episode {Id} {Name} sort={Sort} type={Type}",
                matched.Id, matched.Name, matched.Order, matched.Type);

            // Special episodes get season 0
            if (type == EpisodeType.Special || matched.Type == EpisodeType.Special)
                matched.SeasonNumber = 0;

            return matched;
        }

        // Fallback: use Jellyfin's existing episode number with offset
        if (extracted != null)
        {
            var fallbackIndex = extracted.Number + offset;
            var fallbackMatch = episodes.FirstOrDefault(e =>
                Math.Abs(e.Order - fallbackIndex) < 0.1 && e.Type == type);
            if (fallbackMatch != null)
            {
                log.Info("BangumiPlus: fallback matched episode {Id} {Name} sort={Sort}",
                    fallbackMatch.Id, fallbackMatch.Name, fallbackMatch.Order);
                return fallbackMatch;
            }
        }

        // Last resort: single episode series
        if (episodes.Count == 1)
        {
            log.Info("BangumiPlus: single episode series, returning {Id}", episodes[0].Id);
            return episodes[0];
        }

        log.Warn("BangumiPlus: no match found for {File} (extracted={Number}, offset={Offset})",
            fileName, extracted?.Number, offset);
        return null;
    }

    private static async Task<List<Episode>?> GetEpisodeListCached(
        int subjectId, EpisodeParserContext context, Logger<BangumiPlusEpisodeParser> log)
    {
        var timer = Stopwatch.StartNew();
        if (_episodeCache.TryGetValue(subjectId, out var entry) && DateTime.Now - entry.CachedAt < CacheTtl)
        {
            // Debug on purpose: a hit is the common case and would add one line
            // per episode. The MISS line below is what a refresh actually needs.
            log.Debug(
                "BangumiPlus: episode list cache HIT subject={SubjectId} count={Count} in {Ms}ms",
                subjectId,
                entry.Episodes.Count,
                timer.ElapsedMilliseconds);
            return entry.Episodes;
        }

        var episodes = (await context.Api.GetSubjectEpisodeList(subjectId, null, 0, context.Token))?.ToList();
        log.Info(
            "BangumiPlus: episode list cache MISS subject={SubjectId} count={Count} in {Ms}ms",
            subjectId,
            episodes?.Count ?? 0,
            timer.ElapsedMilliseconds);
        if (episodes != null && episodes.Count > 0)
        {
            _episodeCache[subjectId] = (episodes, DateTime.Now);
            // Trim cache to avoid unbounded growth
            if (_episodeCache.Count > 100)
            {
                var oldest = _episodeCache.OrderBy(x => x.Value.CachedAt).First();
                _episodeCache.TryRemove(oldest.Key, out _);
            }
        }
        return episodes;
    }

    /// <summary>
    /// Search for a Bangumi subject from the folder name using TitleNormalizer.
    /// </summary>
    private static async Task<int> SearchSubjectFromFolderName(
        EpisodeParserContext context, Logger<BangumiPlusEpisodeParser> log)
    {
        var seriesFolder = PathHelper.GetSeriesFolder(context.Info.Path, pathIsFile: true);
        if (seriesFolder is null) return 0;

        var folderName = Path.GetFileName(seriesFolder);
        if (string.IsNullOrWhiteSpace(folderName)) return 0;

        var parsed = TitleNormalizer.Parse(folderName);
        var keyword = parsed.Title;
        if (string.IsNullOrWhiteSpace(keyword)) return 0;

        log.Info("BangumiPlus: searching Bangumi for '{Keyword}' (year={Year}, quarter={Quarter})",
            keyword, parsed.Year, parsed.Quarter);

        var results = await context.Api.SearchSubject(keyword, context.Token);
        if (results == null) return 0;

        // Prefer exact title match
        var exact = results.FirstOrDefault(s =>
            string.Equals(s.Name, keyword, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.ChineseName, keyword, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact.Id;

        // Filter by year/quarter if available
        var candidates = results.ToList();
        if (parsed.Year is int year)
        {
            var dated = candidates
                .Where(s => s.AirDate?.StartsWith(year.ToString(), StringComparison.Ordinal) == true)
                .ToList();
            if (dated.Count > 0) return dated[0].Id;
        }

        return candidates.Count > 0 ? candidates[0].Id : 0;
    }

    /// <summary>
    /// Count sibling video files in the same directory.
    /// Used to determine if this is a single-episode series.
    /// </summary>
    private static int CountSiblingVideos(string? path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;

        var videoExtensions = new[] { ".mkv", ".mp4", ".avi", ".ts", ".flv", ".wmv", ".mov", ".m2ts", ".webm" };
        return Directory.EnumerateFiles(dir)
            .Count(f => videoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
    }

    /// <summary>
    /// Guess episode type from filename (OP/ED/SP/PV patterns).
    /// </summary>
    private static EpisodeType? GuessEpisodeTypeFromFileName(string fileName)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(NC)?OP([^a-zA-Z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return EpisodeType.Opening;
        if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(NC)?ED([^a-zA-Z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return EpisodeType.Ending;
        if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(SPs?|Specials?|OVA|OAD)([^a-zA-Z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return EpisodeType.Special;
        if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"[^\w]PV([^a-zA-Z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return EpisodeType.Preview;
        return null;
    }

    /// <summary>
    /// Check if file matches misc exclude regex (CM/PV/NCOP etc.).
    /// Uses the same ExcludeRegexMatcher as the Torrent parser.
    /// </summary>
    private bool IsMisc()
    {
        return ExcludeRegexMatcher.IsMisc(
            context.Configuration,
            context.Info.Path,
            ExcludeRegexPathType.EpisodeFile,
            context.LibraryManager,
            log);
    }
}
