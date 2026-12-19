using ApeRadar.History;
using ApeRadar.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ApeRadar.Tests;

internal sealed class EncounterTestHistory : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"ApeRadar.Tests.{Guid.NewGuid():N}");
    internal SqliteHistoryRepository Repository { get; }
    public EncounterTestHistory() => Repository = new(Path.Combine(directory, "history.db"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}

public sealed class EncounterProfileTests : IDisposable
{
    private readonly EncounterTestHistory fixture = new();
    private SqliteHistoryRepository repository => fixture.Repository;

    [Fact]
    public async Task Encounters_UseOnlyIdentifiedOtherPlayersInSingleBattles()
    {
        BattlePlayerRecord[] roster =
        [
            Player("100001", "Owner", "0"),
            Player("200001", "Other", "2"),
            Player("-1", "Other", "1"),
            Player("0", "Placeholder", "1"),
            Player("200003", "Unverified", "1", "AUTO"),
            Player("200002", "UnknownSide", "-1")
        ];
        long id = await repository.UpsertDraftAsync(Battle(1), roster, null);
        Assert.Equal(id, await repository.UpsertDraftAsync(Battle(1), roster, null));
        BattleRecord merged = Battle(2);
        merged.BattleCount = 3;
        merged.Source = BattleMetricSource.ApiMerged;
        merged.Completeness = BattleCompleteness.Partial;
        merged.WinCount = 2;
        await repository.UpsertDraftAsync(merged, roster, null);

        PlayerEncounter row = Assert.Single(await repository.GetEncountersAsync("ASIA", "100001"));
        Assert.Equal(id, row.BattleId);
        Assert.Equal("ASIA:200001", row.PlayerKey);
        Assert.Equal("Other", row.PlayerName);
        Assert.Equal("2", row.Relation);
        Assert.Equal("Des Moines", row.ShipName);
        Assert.Equal("Yamato", row.MyShipName);
        Assert.Equal("Northern Lights", row.MapName);
        Assert.Equal(BattleResult.Unknown, row.Result);
        Assert.Null(row.Won);
        Assert.Empty(await repository.GetEncountersAsync("ASIA", ""));
        Assert.Empty(await repository.GetEncountersAsync("ASIA", "-1"));
        Assert.Empty(await repository.GetEncountersAsync("ASIA", "0"));
    }

    [Fact]
    public async Task Encounters_DistinguishConfirmedNonWinFromUnconfirmedResult()
    {
        BattlePlayerRecord[] roster = [Player("200001", "Other", "1")];
        BattleRecord nonWin = Battle(1);
        nonWin.Result = BattleResult.UnknownNonWin;
        nonWin.Source = BattleMetricSource.ApiExact;
        nonWin.Completeness = BattleCompleteness.Complete;
        nonWin.WinCount = 0;
        await repository.UpsertDraftAsync(nonWin, roster, null);
        BattleRecord pending = Battle(2);
        pending.WinCount = 0;
        await repository.UpsertDraftAsync(pending, roster, null);

        var rows = await repository.GetEncountersAsync("ASIA", "100001");
        Assert.Null(rows[0].Won);
        Assert.False(rows[1].Won);
        Assert.Equal(BattleResult.UnknownNonWin, rows[1].Result);
        var profile = Assert.Single(EncounterProfile.Build(rows));
        Assert.Equal((2, 1, 0), (profile.Allies, profile.KnownAllies, profile.AllyWins));
    }

    [Fact]
    public async Task Encounters_ResolveLegacyOwnerOnlyUntilAnotherAccountOnThatServerSharesTheName()
    {
        BattlePlayerRecord[] roster = [Player("200002", "Visitor", "1")];
        long legacy = await repository.UpsertDraftAsync(Battle(1, owner: "-1"), roster, null);
        long current = await repository.UpsertDraftAsync(Battle(2), roster, null);
        await repository.UpsertDraftAsync(Battle(3, server: "EU"), roster, null);

        var rows = await repository.GetEncountersAsync("ASIA", "100001");
        Assert.Equal(new[] { current, legacy }, rows.Select(r => r.BattleId));

        long other = await repository.UpsertDraftAsync(Battle(4, owner: "100002"), roster, null);
        Assert.Equal(current, Assert.Single(await repository.GetEncountersAsync("ASIA", "100001")).BattleId);
        Assert.Equal(other, Assert.Single(await repository.GetEncountersAsync("ASIA", "100002")).BattleId);
    }

    [Fact]
    public async Task Profiles_GroupRenamesByServerAndId_AndUseKnownResultsForEachSide()
    {
        Task<long> Add(int hour, BattlePlayerRecord player, BattleResult result = BattleResult.Unknown)
        {
            BattleRecord battle = Battle(hour);
            if (result != BattleResult.Unknown)
            {
                battle.Source = BattleMetricSource.ApiExact;
                battle.Completeness = BattleCompleteness.Complete;
                battle.Result = result;
                battle.WinCount = result == BattleResult.Win ? 1 : 0;
            }
            return repository.UpsertDraftAsync(battle, [player], null);
        }

        await Add(1, Player("200001", "EarlierName", "1"), BattleResult.Win);
        await Add(2, Player("200001", "NewName", "1"));
        await Add(3, Player("200001", "NewName", "2"), BattleResult.Loss);
        await Add(4, Player("200001", "NewName", "2"), BattleResult.Win);
        await Add(6, Player("200001", "NewName", "2", "EU"));
        await Add(5, Player("200002", "NewName", "1"));

        var rows = await repository.GetEncountersAsync("ASIA", "100001");
        Assert.Equal(new bool?[] { null, null, true, false, null, true }, rows.Select(r => r.Won));
        var profiles = EncounterProfile.Build(rows);
        Assert.Equal(new[] { "ASIA:200001", "EU:200001", "ASIA:200002" }, profiles.Select(p => p.PlayerKey));
        var frequent = profiles[0];
        Assert.Equal("NewName", frequent.Name);
        Assert.Equal(4, frequent.Total);
        Assert.Equal((2, 1, 1), (frequent.Allies, frequent.KnownAllies, frequent.AllyWins));
        Assert.Equal((2, 2, 1), (frequent.Opponents, frequent.KnownOpponents, frequent.OpponentWins));
        Assert.Equal(0, profiles[1].KnownOpponents);
        Assert.True(frequent.Matches("EarlierName"));
        Assert.True(frequent.Matches("NewName"));
        Assert.True(frequent.Matches("200001"));
        Assert.False(profiles[1].Matches("EarlierName"));
        Assert.False(frequent.Matches("200002"));
    }

    private static BattleRecord Battle(int hour, string owner = "100001", string server = "ASIA") => new()
    {
        BattleKey = $"arena:{hour}", StartedAt = new DateTimeOffset(2026, 11, 23, hour, 0, 0, TimeSpan.Zero),
        Server = server, Mode = "RandomBattle", AccountId = owner, AccountName = "Owner",
        ShipId = "101", ShipName = "Yamato", MapName = "Northern Lights"
    };

    private static BattlePlayerRecord Player(string id, string name, string relation, string server = "ASIA") => new()
    {
        PlayerKey = id == "-1" ? $"{server}:name:{name.ToLowerInvariant()}" : $"{server}:{id}",
        AccountId = id, AccountName = name, Relation = relation,
        ShipId = relation == "0" ? "101" : "202", ShipName = relation == "0" ? "Yamato" : "Des Moines"
    };

    public void Dispose() => fixture.Dispose();
}
