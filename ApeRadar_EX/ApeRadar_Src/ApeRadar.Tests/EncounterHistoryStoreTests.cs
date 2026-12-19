using ApeRadar.Models;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;
using System.IO;
using Xunit;

namespace ApeRadar.Tests;

public sealed class EncounterHistoryStoreTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"ApeRadar.recent.{Guid.NewGuid():N}.json");
    private const string Prior = """
        {"FixedTeammates":[{"PlayerKey":"ASIA:99","Name":"Earlier","future":7}],"Battles":[],"layout":"keep"}
        """;
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 15, 30, 0, TimeSpan.FromHours(8));

    private static Player Guest(string id = "10", string name = "Guest", string side = "1", Server realm = Server.ASIA) =>
        new(name, realm, side, "123") { ID = id, ShipName = "Example" };

    [Theory]
    [InlineData("{broken")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("""{"Battles":[null]}""")]
    [InlineData("""{"FixedTeammates":[null]}""")]
    [InlineData("""{"Battles":[{"BattleID":"old","Players":[null]}]}""")]
    [InlineData("""{"Battles":[],"Battles":[]}""")]
    [InlineData("""{"Battles":[]}{}""")]
    public void UnreadableHistoryStaysUntouchedAndCanRecoverInPlace(string text)
    {
        File.WriteAllText(path, text);
        var store = new EncounterHistoryStore(path);
        var guest = Guest();
        guest.RecentEncounterDetails = "earlier";
        guest.RecentEncounterCount = 1;

        Assert.Null(store.GetFixedTeammateKeys());
        Assert.False(store.ApplyRecentEncounterMarkers([guest], "current", Now));
        Assert.False(store.ToggleFixedTeammate(guest));
        Assert.False(store.RecordBattle([guest], "current", Now));
        Assert.Equal("earlier", guest.RecentEncounterDetails);
        Assert.Equal(1, guest.RecentEncounterCount);
        Assert.False(guest.IsFixedTeammate);
        Assert.Equal(text, File.ReadAllText(path));

        File.WriteAllText(path, Prior);
        Assert.True(store.ToggleFixedTeammate(guest));
        Assert.True(guest.IsFixedTeammate);
        Assert.Equal(0, guest.RecentEncounterCount);
        Assert.Empty(guest.RecentEncounterDetails);
        Assert.True(store.RecordBattle([guest], "current", Now));
        Assert.Equal(["ASIA:10", "ASIA:99"], new EncounterHistoryStore(path).GetFixedTeammateKeys()!.Order());
        var file = JObject.Parse(File.ReadAllText(path));
        Assert.Equal("keep", (string?)file["layout"]);
        Assert.Equal(7, (int?)file["FixedTeammates"]![0]!["future"]);
    }

    [Theory]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.None)]
    public void LockedFileNeverLeavesAnUnsavedToggleBehind(FileShare share)
    {
        File.WriteAllText(path, Prior);
        var store = new EncounterHistoryStore(path);
        var guest = Guest();
        using (File.Open(path, FileMode.Open, FileAccess.Read, share))
        {
            Assert.False(store.ToggleFixedTeammate(guest));
            Assert.False(guest.IsFixedTeammate);
            Assert.False(store.RecordBattle([guest], "locked", Now));
        }
        Assert.Equal(Prior, File.ReadAllText(path));
        Assert.True(store.RecordBattle([guest], "unlocked", Now));
        Assert.Equal("ASIA:99", Assert.Single(store.GetFixedTeammateKeys()!));
        var saved = JObject.Parse(File.ReadAllText(path));
        Assert.Equal("unlocked", (string?)Assert.Single((JArray)saved["Battles"]!)["BattleID"]);
        Assert.True(store.ToggleFixedTeammate(guest));
        using (File.Open(path, FileMode.Open, FileAccess.Read, share))
        {
            Assert.False(store.ToggleFixedTeammate(guest));
            Assert.True(guest.IsFixedTeammate);
        }
        Assert.True(store.ToggleFixedTeammate(guest));
        Assert.False(guest.IsFixedTeammate);
        Assert.Equal("ASIA:99", Assert.Single(store.GetFixedTeammateKeys()!));
    }

    [Fact]
    public void APreviouslySuccessfulReadCannotOverwriteAnotherEditOrLaterCorruption()
    {
        var store = new EncounterHistoryStore(path);
        Assert.Empty(store.GetFixedTeammateKeys()!);
        Assert.False(File.Exists(path));
        File.WriteAllText(path, Prior);
        Assert.True(store.RecordBattle([Guest()], "new", Now));
        Assert.Contains("ASIA:99", store.GetFixedTeammateKeys()!);
        File.WriteAllText(path, "{corrupt");
        Assert.False(store.RecordBattle([Guest()], "later", Now));
        Assert.False(store.ToggleFixedTeammate(Guest()));
        Assert.Equal("{corrupt", File.ReadAllText(path));
    }

    [Fact]
    public void OlderKeysAndNewShipDetailsShareThePreviousFiveBattleWindow()
    {
        const string legacy = """
            {"Battles":[{"BattleID":"old","BattleStartTime":"2026-11-04T15:30:00+08:00","PlayerKeys":["ASIA:10"]}]}
            """;
        File.WriteAllText(path, legacy);
        var store = new EncounterHistoryStore(path);
        var guest = Guest();
        Assert.True(store.RecordBattle([guest, guest, Guest("99", side: "0")], "prior", Now.AddHours(-2)));
        Assert.True(store.RecordBattle([guest], "current", Now));
        Assert.True(store.RecordBattle([guest], "next", Now.AddHours(1)));
        Assert.True(store.ApplyRecentEncounterMarkers([guest], "current", Now));
        Assert.Equal(2, guest.RecentEncounterCount);
        Assert.Contains("Example", guest.RecentEncounterDetails);
        Assert.True(store.ToggleFixedTeammate(guest));
        Assert.True(store.ApplyRecentEncounterMarkers([guest], "current", Now));
        Assert.Equal(0, guest.RecentEncounterCount);
        Assert.True(store.ToggleFixedTeammate(guest));
        for (int i = 1; i <= 7; i++)
            Assert.True(store.RecordBattle([guest], $"prior-{i}", Now.AddMinutes(-i)));
        Assert.True(store.ApplyRecentEncounterMarkers([guest], "current", Now));
        Assert.Equal(5, guest.RecentEncounterCount);
    }

    [Fact]
    public void DoNotMixServersUnknownPlayersOrBots()
    {
        var store = new EncounterHistoryStore(path);
        var john = Guest("0", "John");
        var paul = Guest("0", "Paul");
        var guest = Guest();
        var europe = Guest(realm: Server.EU);
        var bot = Guest("45", ":Bot:");
        var owner = Guest("11", "Self", "0");
        Assert.True(store.RecordBattle([john, guest, guest, bot, owner], "a", Now.AddDays(-1)));
        Assert.True(store.ApplyRecentEncounterMarkers([john, paul, guest, europe, bot, owner], "b", Now));
        Assert.Equal(1, john.RecentEncounterCount);
        Assert.Equal(1, guest.RecentEncounterCount);
        Assert.All(new[] { paul, europe, bot, owner }, p => Assert.Equal(0, p.RecentEncounterCount));
        Assert.All(new[] { john, bot, owner, Guest(side: "2") }, p => Assert.False(store.ToggleFixedTeammate(p)));
        Assert.True(store.ToggleFixedTeammate(guest));
        var opponent = Guest(side: "2");
        Assert.True(store.ApplyRecentEncounterMarkers([opponent, europe], "b", Now));
        Assert.True(opponent.IsFixedTeammate);
        Assert.False(europe.IsFixedTeammate);
        Assert.True(store.ToggleFixedTeammate(opponent));
    }

    [Fact]
    public void RepeatedSavesKeepOneBattleAndAtMostThirtyRecentEntries()
    {
        var store = new EncounterHistoryStore(path);
        for (int i = 0; i < 32; i++)
            Assert.True(store.RecordBattle([Guest()], $"battle-{i}", Now.AddMinutes(i)));
        Assert.True(store.RecordBattle([Guest("23")], "battle-31", Now.AddMinutes(31)));
        var battles = (JArray)JObject.Parse(File.ReadAllText(path))["Battles"]!;
        Assert.Equal(30, battles.Count);
        Assert.Equal(30, battles.Select(b => b["BattleID"]!.ToString()).Distinct().Count());
        Assert.Equal("ASIA:23", (string?)battles[0]!["PlayerKeys"]![0]);
        Assert.Equal("battle-2", (string?)battles.Last!["BattleID"]);
    }

    public void Dispose() => File.Delete(path);
}
