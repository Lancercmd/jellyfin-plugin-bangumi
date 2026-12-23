using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Bangumi.Model;

namespace Jellyfin.Plugin.Bangumi.Parser.BangumiPlusParser;

/// <summary>
/// Maps a local filename episode number onto a Bangumi episode.
/// Strategy: direct match (offset=0) first, then offset match.
/// Auto-computes offset when Bangumi's first sort is neither 0 nor 1.
/// </summary>
public static class EpisodeMatcher
{
    /// <summary>
    /// Compute the offset needed to align local episode numbers with Bangumi sort values.
    /// Returns 0 when auto is disabled, list is empty, or first sort is already 0/1.
    /// </summary>
    public static double ComputeOffset(IReadOnlyList<Episode> episodes, bool auto)
    {
        if (!auto || episodes.Count == 0) return 0;

        var regular = episodes.Where(e => e.Type == EpisodeType.Normal).ToList();
        var pool = regular.Count > 0 ? regular : episodes;
        var first = pool.MinBy(e => e.Order);
        if (first is null) return 0;

        if (first.Order is 0 or 1) return 0;

        return 1 - first.Order;
    }

    /// <summary>
    /// Match a local episode number to a Bangumi episode.
    /// Tries direct match first (local number == Bangumi sort), then offset match.
    /// </summary>
    public static Episode? Match(
        IReadOnlyList<Episode> episodes,
        ExtractedEpisode? extracted,
        double offset,
        int? videoCount = null)
    {
        if (videoCount == 1 && episodes.Count == 1)
            return episodes[0];

        if (extracted is null) return null;

        // Direct match first (local number == Bangumi sort)
        var directHit = FindByNumber(episodes, extracted, 0);
        if (directHit is not null) return directHit;

        // Offset match
        if (offset != 0)
        {
            var offsetHit = FindByNumber(episodes, extracted, offset);
            if (offsetHit is not null) return offsetHit;
        }

        return null;
    }

    private static Episode? FindByNumber(IReadOnlyList<Episode> episodes, ExtractedEpisode extracted, double offset)
    {
        var typed = new List<Episode>();
        var fallback = new List<Episode>();
        foreach (var ep in episodes)
        {
            if (Math.Abs((ep.Order + offset) - extracted.Number) > 0.001) continue;

            var isSpecialType = ep.Type != EpisodeType.Normal;
            if (extracted.IsSpecial ? isSpecialType : !isSpecialType)
                typed.Add(ep);
            else
                fallback.Add(ep);
        }

        if (extracted.IsSpecial)
            return typed.Count > 0 ? typed[0] : null;

        return typed.Count > 0 ? typed[0] : fallback.Count > 0 ? fallback[0] : null;
    }
}
