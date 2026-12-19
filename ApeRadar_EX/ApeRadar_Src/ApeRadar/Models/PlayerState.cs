namespace ApeRadar.Models
{
    internal readonly record struct PlayerIdentity(
        string Name,
        string AccountId,
        Server Server,
        string Relation,
        string ShipId)
    {
        public bool HasAccountId => !string.IsNullOrWhiteSpace(AccountId) && AccountId is not ("-1" or "0");

        public Player CreatePlayer() => new(Name, Server, Relation, ShipId) { ID = AccountId };

        public bool MatchesResult(PlayerIdentity result) =>
            result.HasAccountId && (!HasAccountId || AccountId == result.AccountId) &&
            Name == result.Name && Relation == result.Relation && Server == result.Server && ShipId == result.ShipId;
    }

    internal readonly record struct PlayerAvailability(
        bool HasAccountId,
        bool IsHidden,
        bool IsDataStale,
        bool IsDataFetchFailed)
    {
        public bool IsUnavailable => !IsHidden && (!HasAccountId || IsDataFetchFailed);

        public bool IsPartial => !IsHidden && (!HasAccountId || IsDataStale || IsDataFetchFailed);
    }
}
