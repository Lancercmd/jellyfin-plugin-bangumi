using Jellyfin.Plugin.Bangumi.Model;
using Jellyfin.Plugin.Bangumi.Providers;
using Jellyfin.Plugin.Bangumi.Test.Util;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TvSeason = MediaBrowser.Controller.Entities.TV.Season;

namespace Jellyfin.Plugin.Bangumi.Test;

/// <summary>
/// A season whose Bangumi subject is really the parent series' subject has no
/// metadata of its own: it must keep the season name but must not copy the
/// series' overview, rating or air date (otherwise "特典" shows the TV synopsis).
/// </summary>
[TestClass]
[DoNotParallelize]
public class SeasonMetadataTests
{
    private Bangumi.Plugin _plugin = null!;
    private bool _previousSeasonTitle;

    [TestInitialize]
    public void SaveConfiguration()
    {
        _plugin = ServiceLocator.GetService<Bangumi.Plugin>();
        _previousSeasonTitle = _plugin.Configuration.UseBangumiSeasonTitle;
        _plugin.Configuration.UseBangumiSeasonTitle = false;
    }

    [TestCleanup]
    public void RestoreConfiguration()
    {
        _plugin.Configuration.UseBangumiSeasonTitle = _previousSeasonTitle;
    }

    private static Subject SeriesSubject() => new()
    {
        Id = 142812,
        OriginalNameRaw = "ジョーカー・ゲーム",
        ChineseNameRaw = "鬼牌游戏",
        SummaryRaw = "昭和12年秋，帝国陆军的结城中佐在暗中设立了间谍养成部门“D机关”。",
        Date = "2016-04-05",
        Rating = new Rating { Score = 7.2f, Total = 1000, Rank = 100 },
    };

    [TestMethod]
    public void InheritedSubject_KeepsSpecialsNameOnly()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(result, SeriesSubject(), indexNumber: 0, isSeriesSubject: true);

        Assert.IsNotNull(result.Item);
        Assert.AreEqual("特典", result.Item!.Name);
        Assert.AreEqual("142812", result.Item.ProviderIds[Constants.ProviderName]);

        // None of the series-level fields may leak into the season.
        Assert.IsNull(result.Item.Overview);
        Assert.IsNull(result.Item.CommunityRating);
        Assert.IsNull(result.Item.PremiereDate);
        Assert.IsNull(result.Item.OriginalTitle);
    }

    [TestMethod]
    public void InheritedSubject_KeepsMainSeasonNameOnly()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(result, SeriesSubject(), indexNumber: 1, isSeriesSubject: true);

        Assert.IsNotNull(result.Item);
        Assert.AreEqual("正片", result.Item!.Name);
        Assert.IsNull(result.Item.Overview);
        Assert.IsNull(result.Item.CommunityRating);
        Assert.IsNull(result.Item.PremiereDate);
    }

    [TestMethod]
    public void OwnSubject_StillCopiesSubjectFields()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(result, SeriesSubject(), indexNumber: 1, isSeriesSubject: false);

        Assert.IsNotNull(result.Item);
        Assert.AreEqual("正片", result.Item!.Name);
        Assert.IsNotNull(result.Item.Overview);
        StringAssert.Contains(result.Item.Overview, "D机关");
        Assert.AreEqual(7.2f, result.Item.CommunityRating);
        Assert.IsNotNull(result.Item.PremiereDate);
        Assert.AreEqual(2016, result.Item.PremiereDate!.Value.Year);
    }

    [TestMethod]
    public void InheritedSubject_SecondSeasonGetsOrdinalName()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(result, SeriesSubject(), indexNumber: 3, isSeriesSubject: true);

        Assert.IsNotNull(result.Item);
        Assert.AreEqual("第 3 季", result.Item!.Name);
        Assert.IsNull(result.Item.Overview);
    }

    /// <summary>
    /// Jellyfin rewrites season 0's name to the library's SeasonZeroDisplayName
    /// on every save unless the Name field is locked, so season 0 must claim the
    /// lock — but only when the merge is guaranteed to keep our value.
    /// </summary>
    [TestMethod]
    public void SeasonZero_EmptyCurrentName_ClaimsNameLock()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(
            result, SeriesSubject(), indexNumber: 0, isSeriesSubject: true, currentName: null);

        Assert.AreEqual("特典", result.Item!.Name);
        CollectionAssert.Contains(result.Item.LockedFields, MetadataField.Name);
    }

    [TestMethod]
    public void SeasonZero_NameAlreadyOurs_ClaimsNameLock()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(
            result, SeriesSubject(), indexNumber: 0, isSeriesSubject: true, currentName: "特典");

        Assert.AreEqual("特典", result.Item!.Name);
        CollectionAssert.Contains(result.Item.LockedFields, MetadataField.Name);
    }

    /// <summary>
    /// A foreign non-empty name is only replaced when the refresh replaces
    /// data; locking then could pin "Specials" forever, so the lock is refused.
    /// </summary>
    [TestMethod]
    public void SeasonZero_ForeignName_DoesNotClaimNameLock()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(
            result, SeriesSubject(), indexNumber: 0, isSeriesSubject: true, currentName: "Specials");

        Assert.AreEqual("特典", result.Item!.Name);
        CollectionAssert.DoesNotContain(result.Item.LockedFields, MetadataField.Name);
    }

    [TestMethod]
    public void MainSeason_NeverClaimsNameLock()
    {
        var result = new MetadataResult<TvSeason>();
        SeasonProvider.FillSeasonMetadata(
            result, SeriesSubject(), indexNumber: 1, isSeriesSubject: true, currentName: null);

        Assert.AreEqual("正片", result.Item!.Name);
        CollectionAssert.DoesNotContain(result.Item.LockedFields, MetadataField.Name);
    }
}
