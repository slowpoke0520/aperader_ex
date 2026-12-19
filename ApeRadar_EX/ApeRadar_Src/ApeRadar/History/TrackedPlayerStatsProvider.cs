using ApeRadar.Models;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.History
{
    internal sealed class TrackedPlayerStatsProvider : ITrackedPlayerStatsProvider
    {
        private readonly Func<string, CancellationToken, Task<string>> get;
        public TrackedPlayerStatsProvider(Func<string, CancellationToken, Task<string>>? get = null) =>
            this.get = get ?? NetworkUtils.HttpGet;

        public async Task<ShipStatSnapshot?> GetCurrentShipStatsAsync(BattleRecord battle, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(battle.AccountId) ||
                battle.AccountId.StartsWith("name:", StringComparison.OrdinalIgnoreCase) ||
                !long.TryParse(battle.AccountId, out long accountId) || accountId <= 0 ||
                battle.Server == "AUTO") return null;
            Server server = ServerExt.GetServerByName(battle.Server);
            APIType apiType = APITypeExt.GetAPITypeByName(Properties.Settings.Default.APITypeSelection);
            return apiType == APIType.VORTEX || server is Server.RU or Server.CN
                ? await GetVortexAsync(battle, server, cancellationToken)
                : await GetWgAsync(battle, server, apiType == APIType.WG_PUBLIC_WITH_YUYUKO_PROXY, cancellationToken);
        }

        private async Task<ShipStatSnapshot?> GetVortexAsync(BattleRecord battle, Server server, CancellationToken token)
        {
            string domain = ServerExt.GetFullUrlStringByServer(server);
            string url = $"https://vortex.{domain}/api/accounts/{battle.AccountId}/ships/pvp/";
            JObject response = JsonUtils.Parse(await ApiUtils.VortexHttpGetAllowNotFoundAsync(() => get(url, token), token));
            JToken? pvp = response["data"]?[battle.AccountId]?["statistics"]?[battle.ShipId]?["pvp"];
            if (response["status"]?.Value<string>() != "ok" || pvp?.HasValues != true) return null;
            return CreateSnapshot(battle, "VORTEX", pvp, "battles_count");
        }

        private async Task<ShipStatSnapshot?> GetWgAsync(BattleRecord battle, Server server, bool proxy, CancellationToken token)
        {
            const string fields = "ship_id%2Cpvp.wins%2Cpvp.losses%2Cpvp.battles%2Cpvp.damage_dealt%2Cpvp.frags";
            string url = ApiUtils.WgRequestUrl(server, proxy, Properties.Settings.Default.WgApplicationId, "ships/stats",
                $"fields={fields}&account_id={battle.AccountId}&ship_id={battle.ShipId}");
            JObject response = JsonUtils.Parse(await get(url, token));
            JArray? ships = response["data"]?[battle.AccountId] as JArray;
            JToken? pvp = ships?.FirstOrDefault(x => x["ship_id"]?.Value<string>() == battle.ShipId)?["pvp"];
            if (response["status"]?.Value<string>() != "ok" || pvp?.HasValues != true) return null;
            return CreateSnapshot(battle, proxy ? "WG_PROXY" : "WG_PUBLIC", pvp, "battles");
        }

        private static ShipStatSnapshot CreateSnapshot(BattleRecord battle, string provider, JToken pvp, string battlesField) => new()
        {
            CapturedAt = DateTimeOffset.UtcNow,
            Provider = provider,
            AccountId = battle.AccountId,
            ShipId = battle.ShipId,
            Battles = pvp[battlesField]?.Value<double>() ?? 0,
            Wins = pvp["wins"]?.Value<double>() ?? 0,
            Losses = pvp["losses"]?.Value<double>(),
            Damage = pvp["damage_dealt"]?.Value<double>() ?? 0,
            Frags = pvp["frags"]?.Value<double>() ?? 0
        };
    }
}
