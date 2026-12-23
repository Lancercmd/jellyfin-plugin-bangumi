using Jellyfin.Plugin.Bangumi.Parser.BangumiPlusParser;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Jellyfin.Plugin.Bangumi.Test;

/// <summary>
/// Regression tests for standalone special tags such as "[SP][01]".
/// The tag lives in its own bracket, separate from the episode-number bracket,
/// so the number bracket alone looks like a regular episode.
/// </summary>
[TestClass]
public class EpisodeNumberParserTests
{
    [TestMethod]
    [DataRow("[DMG][Joker_Game][SP][01][720P][GB]", 1, true)]
    [DataRow("[DMG][Joker_Game][SP][02 END][720P][GB]", 2, true)]
    [DataRow("[DMG][Joker_Game][01][720P][GB]", 1, false)]
    [DataRow("[DMG][Joker_Game][02 END][720P][GB]", 2, false)]
    [DataRow("[Group] Show [OVA][02]", 2, true)]
    [DataRow("[Group] Show (SP)[03]", 3, true)]
    [DataRow("[Group] Show [OAD][04]", 4, true)]
    [DataRow("[Group] Show [SP 01]", 1, true)]
    [DataRow("[Group] Show [01]", 1, false)]
    [DataRow("[U2-Rip] Saki [01][Hi10p_720p][x264_flac]", 1, false)]
    [DataRow("[Nekomoe kissaten] Kyokou Suiri 02 [BDRip 1080p HEVC-10bit FLAC]", 2, false)]
    [DataRow("[SubGroup] Title [OVA01] [1080p]", 1, true)]
    public void Extract_StandaloneSpecialTag(string stem, double number, bool special)
    {
        var extracted = EpisodeNumberParser.Extract(stem);
        Assert.IsNotNull(extracted, stem);
        Assert.AreEqual(number, extracted!.Number, stem);
        Assert.AreEqual(special, extracted.IsSpecial, stem);
    }

    [TestMethod]
    public void Extract_TitledExtraIsStillSpecial()
    {
        var extracted = EpisodeNumberParser.Extract(
            "[U2-Rip] Saki [Picture Drama 01][Hi10p_720p][x264_flac]");
        Assert.IsNotNull(extracted);
        Assert.AreEqual(1, extracted!.Number);
        Assert.IsTrue(extracted.IsSpecial);
        Assert.AreEqual("Picture Drama 01", extracted.Label);
    }

    [TestMethod]
    public void Extract_BareEpisodeBracketIsRegular()
    {
        var extracted = EpisodeNumberParser.Extract("Title [1080p]");
        Assert.IsTrue(extracted is null || extracted.Number != 1080);
    }

    [TestMethod]
    public void Extract_SpecialTagWithoutNumberBracketIsStillFlagged()
    {
        // No pure number bracket at all: the number comes from the free text.
        var extracted = EpisodeNumberParser.Extract("[Group] Joker Game SP 07 [1080p]");
        Assert.IsNotNull(extracted);
        Assert.AreEqual(7, extracted!.Number);
        Assert.IsTrue(extracted.IsSpecial);
    }
}
