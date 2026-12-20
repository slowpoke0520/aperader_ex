using ApeRadar.Controls;
using ApeRadar.Models;
using Xunit;

namespace ApeRadar.Tests;

[Trait("Category", "Smoke")]
public class PlayerMenuTests
{
    [Theory]
    [InlineData("", "123")]
    [InlineData(":Bot:", "123")]
    [InlineData("Guest", "-1")]
    [InlineData("Guest", "0")]
    [InlineData("Guest", "12/34")]
    [InlineData("Guest", " ")]
    public void InvalidIdentityCannotOpenProfilesOrModifyAPlayer(string name, string id)
    {
        var player = new Player(name, Server.EU, "1", "40") { ID = id };
        foreach (var action in Enum.GetValues<PlayerAction>().Except([PlayerAction.Copy]))
            Assert.Equal("PlayerActionNoAccount", PlayerMenu.DisabledReason(player, action));
        Assert.Null(PlayerMenu.ProfileUrl(player, PlayerAction.Official));
        Assert.Null(PlayerMenu.ProfileUrl(player, PlayerAction.Numbers));
        Assert.Equal(name == "Guest", PlayerMenu.DisabledReason(player, PlayerAction.Copy) == null);
    }

    [Fact]
    public void FailedLookupCanRetryOrCopyKnownFieldsWithoutWritingAnUnknownAccount()
    {
        var player = new Player("Guest", Server.EU, "2", "40") { ID = "-1", IsDataFetchFailed = true };
        Assert.Null(PlayerMenu.DisabledReason(player, PlayerAction.Refresh));
        Assert.Null(PlayerMenu.DisabledReason(player, PlayerAction.Copy));
        Assert.Equal("PlayerActionNoAccount", PlayerMenu.DisabledReason(player, PlayerAction.EditNote));
        player.ID = "20";
        Assert.Null(PlayerMenu.DisabledReason(player, PlayerAction.EditNote));
    }

    [Theory]
    [InlineData(Server.CN, "wowsgame.cn", null)]
    [InlineData(Server.RU, "korabli.su", null)]
    [InlineData(Server.EU, "worldofwarships.eu", "wows-numbers.com")]
    [InlineData(Server.NA, "worldofwarships.com", "na.wows-numbers.com")]
    [InlineData(Server.ASIA, "worldofwarships.asia", "asia.wows-numbers.com")]
    public void ProfileAddressesUseSupportedServersAndEscapeTheName(Server server, string official, string? numbers)
    {
        var player = new Player("A /B?#", "123", server, WatchStatus.NONE);
        Assert.Equal($"https://profile.{official}/statistics/123/", PlayerMenu.ProfileUrl(player, PlayerAction.Official));
        Assert.Equal(numbers == null ? null : $"https://{numbers}/player/123%2CA%20%2FB%3F%23/", PlayerMenu.ProfileUrl(player, PlayerAction.Numbers));
        Assert.Equal(numbers == null ? "NumbersUnavailable" : null, PlayerMenu.DisabledReason(player, PlayerAction.Numbers));
    }

    [Theory]
    [InlineData(Server.AUTO)]
    [InlineData((Server)125)]
    public void UnknownServerCannotStartRequestsOrWriteWatchList(Server server)
    {
        var player = new Player("Guest", "20", server, WatchStatus.POSITIVE);
        foreach (var action in Enum.GetValues<PlayerAction>().Except([PlayerAction.Copy]))
            Assert.Equal("PlayerActionNoAccount", PlayerMenu.DisabledReason(player, action));
    }

    [Fact]
    public void MenuStatesDistinguishMissingFieldsAndExistingFlags()
    {
        var player = new Player("Guest", Server.ASIA, "2", "40") { ID = "20", Note = " " };
        Assert.Equal("PlayerNoteEmpty", PlayerMenu.DisabledReason(player, PlayerAction.ClearNote));
        Assert.Equal("FixedTeammateAllyOnly", PlayerMenu.DisabledReason(player, PlayerAction.FixedTeammate));
        Assert.Equal("PlayerNotWatched", PlayerMenu.DisabledReason(player, PlayerAction.WatchRemove));
        player.Note = "ok";
        player.IsFixedTeammate = true;
        player.WatchStatus = WatchStatus.NEGTIVE;
        Assert.Null(PlayerMenu.DisabledReason(player, PlayerAction.FixedTeammate));
        Assert.Null(PlayerMenu.DisabledReason(player, PlayerAction.ClearNote));
        Assert.Null(PlayerMenu.DisabledReason(player, PlayerAction.WatchRemove));
        Assert.Null(PlayerMenu.DisabledReason(player, PlayerAction.WatchCheater));
        Assert.Equal("PlayerAlreadyWatched", PlayerMenu.DisabledReason(player, PlayerAction.WatchNegative));
    }
}
