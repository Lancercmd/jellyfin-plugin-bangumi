using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Bangumi.Parser.BangumiPlusParser;

/// <summary>
/// Episode number extracted from a fansub-style filename.
/// </summary>
public sealed record ExtractedEpisode(
    double Number,
    string Raw,
    string? Prefix,
    bool ForcedSpecial = false,
    string? Label = null)
{
    public bool IsSpecial =>
        ForcedSpecial
        || (Prefix is not null
            && (Prefix.Equals("OVA", StringComparison.OrdinalIgnoreCase)
                || Prefix.Equals("OAD", StringComparison.OrdinalIgnoreCase)
                || Prefix.Equals("SP", StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// Fansub filename episode number parser ported from the Bangumi+ CLI tool.
/// Handles bracket notation [01], [OVA01], SxxEyy, 第xx话, EP/ep prefixes, etc.
/// Includes noise elimination from BasicEpisodeParser to avoid false matches
/// from resolution/codec/version strings.
/// </summary>
public static class EpisodeNumberParser
{
    private static readonly Regex BracketsRegex = new(@"\[([^\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex TrailingInLabelRegex = new(
        @"(?:^|(?<=\s))(?<prefix>OAD|OVA|SP)?\s*(?<ep>[\d.]{1,4})$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PureBracketRegex = new(
        @"^(?<prefix>OAD|OVA|SP)?\s*(?<ep>[\d.]{2,4})\s?(?<suffix>v\d+|END)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// A special tag sitting in its own bracket or parentheses, separate from the
    /// episode-number bracket: "[DMG][Joker_Game][SP][01]". The [01] bracket alone
    /// looks like a regular episode, so without this the file would be matched to
    /// the TV episode instead of the special.
    /// </summary>
    private static readonly Regex StandaloneSpecialTagRegex = new(
        @"[\[\(]\s*(?:SPs?|Specials?|OVA|OAD)\s*[\]\)]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Noise elimination: remove non-episode tokens before matching.
    // Ported from BasicEpisodeParser to prevent false episode number extraction.
    private static readonly Regex[] NoisePatterns =
    [
        new(@"[\[\(][0-9A-F]{8}[\]\)]", RegexOptions.Compiled),       // CRC32
        new(@"(?<=\d\.)(?:19|20)\d{2}(?=\.|$)", RegexOptions.Compiled), // release year
        new(@"yuv[4|2|0]{3}p(10|8)?", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\d{3,4}p", RegexOptions.IgnoreCase | RegexOptions.Compiled),          // resolution
        new(@"\d{3,4}x\d{3,4}", RegexOptions.Compiled),                // resolution
        new(@"(Hi)?10p", RegexOptions.IgnoreCase | RegexOptions.Compiled),           // 10-bit
        new(@"(8|10)bit", RegexOptions.Compiled),                      // bit depth
        new(@"(x|h)(264|265)", RegexOptions.Compiled),                 // codec
        new(@"\d{2,}FPS", RegexOptions.Compiled),                      // frame rate
        new(@"\[\d{2}(0[1-9]|1[0-2])(0[1-9]|1[0-9]|2[0-9]|3[0-1])]", RegexOptions.Compiled), // date
        new(@"(?<=[^P])V\d+", RegexOptions.Compiled),                  // version (uppercase)
    ];

    private static readonly Regex[] FallbackPatterns =
    [
        new(@"S\d{2}E(?<ep>\d{1,4})", RegexOptions.Compiled),
        new(@"(?:S\d{2})?\b\s*-\s*(?<prefix>OAD|OVA|SP)?(?<ep>[\d.]{2,4})\s", RegexOptions.Compiled),
        new(@"第(?<ep>[\d.]{2,4})[话話集]", RegexOptions.Compiled),
        new(@"第(?<ep>\d+)巻", RegexOptions.Compiled),
        new(@"#(?<ep>[\d.]{1,3})\s", RegexOptions.Compiled),
        new(@"(?:^|[^\w])(?:E|EP|e|ep)(?<ep>\d{1,4})(?:[^\w]|$)", RegexOptions.Compiled),
        new(@"(?:^|(?<=\s))(?<prefix>OAD|OVA|SP)?\s*(?<ep>[\d.]{2,4})(?=[^\w]|$)", RegexOptions.Compiled),
    ];

    public static ExtractedEpisode? Extract(string? filenameStem)
    {
        if (string.IsNullOrWhiteSpace(filenameStem))
            return null;

        // Phase 0: noise elimination — strip non-episode tokens before matching
        var cleaned = filenameStem;
        foreach (var noise in NoisePatterns)
        {
            if (noise.IsMatch(cleaned))
                cleaned = noise.Replace(cleaned, " ");
        }

        var brackets = BracketsRegex.Matches(cleaned);

        // Carried into every pass so a tagged file never degrades into a regular
        // episode just because the tag lives in its own bracket.
        var forcedSpecial = StandaloneSpecialTagRegex.IsMatch(cleaned);

        // Pass 1: pure brackets like [01], [01v2], [OVA01]
        foreach (Match bracket in brackets)
        {
            var content = bracket.Groups[1].Value.Trim();
            var pure = PureBracketRegex.Match(content);
            if (pure.Success)
                return FromMatch(pure, forcedSpecial);
        }

        // Pass 2: non-bracket patterns (S01E01, - 05, 第01话, EP01, etc.)
        var withoutBrackets = BracketsRegex.Replace(cleaned, " ");
        foreach (var pattern in FallbackPatterns)
        {
            var match = pattern.Match(withoutBrackets);
            if (!match.Success) continue;
            var parsed = FromMatch(match, forcedSpecial);
            if (parsed is not null) return parsed;
        }

        // Pass 3: titled extras in brackets like [Picture Drama 01] → special
        foreach (Match bracket in brackets)
        {
            var content = bracket.Groups[1].Value.Trim();
            if (!content.Any(char.IsWhiteSpace)) continue;
            var lastToken = content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[^1];
            var trailing = TrailingInLabelRegex.Match(lastToken);
            if (trailing.Success)
                return FromMatch(trailing, forcedSpecial: true, label: content);
        }

        return null;
    }

    private static ExtractedEpisode? FromMatch(Match match, bool forcedSpecial = false, string? label = null)
    {
        var raw = match.Groups["ep"].Value;
        if (!double.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            return null;

        var prefix = match.Groups["prefix"].Success ? match.Groups["prefix"].Value : null;
        if (string.IsNullOrEmpty(prefix)) prefix = null;

        return new ExtractedEpisode(number, raw, prefix, forcedSpecial, label);
    }
}
