using System;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Bangumi.Parser.BangumiPlusParser;

/// <summary>
/// Parsed anime folder / file title.
/// </summary>
public sealed record ParsedTitle(string Title, int? Year, int? Quarter, string? BangumiId);

/// <summary>
/// Strips year/quarter suffixes and Bangumi IDs from folder names.
/// E.g. "葬送的芙莉莲 (2023 Q3) [bangumi-283846]" → Title="葬送的芙莉莲", Year=2023, Quarter=3, BangumiId="283846"
/// </summary>
public static partial class TitleNormalizer
{
    private static readonly Regex BangumiIdInNameRegex = new(
        @"\[bangumi(?:id)?-(?<id>\d+)\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex YearQuarterRegex = new(
        @"\s*[\(\[【](?<year>19\d{2}|20\d{2})\s*(?:[Qq季](?<quarter>[1-4])|[._\-](?<month>0?[1-9]|1[0-2]))?[\)\]】]\s*$",
        RegexOptions.Compiled);

    public static ParsedTitle Parse(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return new ParsedTitle(string.Empty, null, null, null);

        var working = name.Trim();
        string? bangumiId = null;
        var idMatch = BangumiIdInNameRegex.Match(working);
        if (idMatch.Success)
        {
            bangumiId = idMatch.Groups["id"].Value;
            working = BangumiIdInNameRegex.Replace(working, string.Empty).Trim();
        }

        int? year = null;
        int? quarter = null;
        var title = working;

        var match = YearQuarterRegex.Match(working);
        if (match.Success)
        {
            title = working[..match.Index].Trim();
            year = int.Parse(match.Groups["year"].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (match.Groups["quarter"].Success)
            {
                quarter = int.Parse(match.Groups["quarter"].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (match.Groups["month"].Success)
            {
                var month = int.Parse(match.Groups["month"].Value, System.Globalization.CultureInfo.InvariantCulture);
                quarter = ((month - 1) / 3) + 1;
            }
        }
        else
        {
            var splitAt = working.IndexOf(" (", StringComparison.Ordinal);
            if (splitAt > 0)
                title = working[..splitAt].Trim();
        }

        return new ParsedTitle(string.IsNullOrEmpty(title) ? working : title, year, quarter, bangumiId);
    }
}
