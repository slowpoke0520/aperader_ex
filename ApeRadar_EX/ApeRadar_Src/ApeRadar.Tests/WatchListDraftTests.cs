using System.IO;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ApeRadar.Tests;

public sealed class WatchListDraftTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"aperadar-watch-draft-{Guid.NewGuid():N}.json");
    private const string Data = """
        {
          "ASIA": {
            "101": { "name":"Harbor", "status":"Positive", "note":"可靠队友", "customMarker":true, "other":7 },
            "102": { "name":"Bridge", "status":"None", "note":"Blue" }
          },
          "EU": { "101": { "name":"River", "status":"None", "customMarker":true } }
        }
        """;

    private readonly WatchListDraft draft;

    public WatchListDraftTests()
    {
        File.WriteAllText(path, Data);
        draft = new WatchListDraft(WatchListDraft.ReadPlayers(WatchListUtils.ReadWatchList(path)));
    }

    [Fact]
    public void SearchAndUndoKeepOriginalData()
    {
        Assert.Equal(3, draft.Search("").Count());
        Assert.Equal(2, draft.Search("101").Count());
        Assert.Equal("River", Assert.Single(draft.Search("eu")).Name);
        Assert.Equal("Bridge", Assert.Single(draft.Search("  BLUE  ")).Name);
        Player row = Assert.Single(draft.Search("队友"));
        row.WatchStatus = WatchStatus.NEGTIVE;
        row.Note = "";
        row.IsCustomMarked = false;
        Assert.Single(draft.Changes);
        Assert.Empty(draft.Search("队友"));
        draft.Revert();
        Assert.Empty(draft.Changes);
        Assert.True(row.IsCustomMarked);
        Assert.Equal(WatchStatus.POSITIVE, row.WatchStatus);
        Assert.Equal("可靠队友", row.Note);
        Assert.Equal(Data, File.ReadAllText(path));
    }

    [Fact]
    public void SaveMergesOnlyEditedRowsAndKeepsStars()
    {
        Player first = Assert.Single(draft.Search("harbor"));
        first.WatchStatus = WatchStatus.NONE;
        first.Note = "";
        Assert.Single(draft.Search("bridge")).Note = "";
        JObject external = WatchListUtils.ReadWatchList(path);
        external["EU"]!["101"]!["note"] = "edited elsewhere";
        File.WriteAllText(path, external.ToString());
        int saves = 0;
        draft.Save(path, () => saves++);
        Assert.Equal(1, saves);
        JObject saved = WatchListUtils.ReadWatchList(path);
        Assert.Equal("edited elsewhere", saved["EU"]!["101"]!.Value<string>("note"));
        Assert.Null(saved["ASIA"]!["102"]);
        Assert.True(WatchListUtils.GetPlayerCustomMarker(saved, Server.ASIA, "101"));
        Assert.Equal("None", saved["ASIA"]!["101"]!.Value<string>("status"));
        Assert.Null(saved["ASIA"]!["101"]!["note"]);
        Assert.Equal(7, saved["ASIA"]!["101"]!.Value<int>("other"));
    }

    [Fact]
    public void FailedSettingsSaveRestoresNotesAndRetainsDraft()
    {
        Assert.Single(draft.Search("bridge")).Note = "revised";
        Assert.Throws<IOException>(() => draft.Save(path, () => throw new IOException("Test write failure")));
        Assert.Equal(Data, File.ReadAllText(path));
        Assert.Equal("revised", Assert.Single(draft.Changes).Note);
    }

    [Fact]
    public void ConcurrentNoteChangeIsNotOverwritten()
    {
        Assert.Single(draft.Search("bridge")).Note = "draft";
        string other = Data.Replace("Blue", "updated elsewhere");
        File.WriteAllText(path, other);
        bool saved = false;
        Assert.Throws<IOException>(() => draft.Save(path, () => saved = true));
        Assert.False(saved);
        Assert.Equal(other, File.ReadAllText(path));
    }

    public void Dispose() => File.Delete(path);
}
