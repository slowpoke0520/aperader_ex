using ApeRadar.Models;
using ApeRadar.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace ApeRadar.Utils
{
    static internal class ApiUtils
    {
        private const string VortexNotFoundResponse = "{\"status\":\"error\",\"error\":\"Not Found\"}";

        internal static async Task<string> VortexHttpGetAllowNotFoundAsync(
            Func<Task<string>> request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await request().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (NetworkRequestException ex) when (ex.FailureKind == ApiFailureKind.NotFound)
            {
                // A missing account/ship/mode is a player-level absence, not a
                // roster-level outage.  Keep the Vortex JSON contract so the
                // caller can leave just that metric unavailable while the other
                // players and endpoints continue to load.
                return VortexNotFoundResponse;
            }
        }

        internal static string WgRequestUrl(Server server, bool proxy, string? applicationId, string path, string query)
        {
            if (proxy)
            {
                string region = ServerExt.GetNameByServer(server).ToLowerInvariant();
                return $"https://dev-proxy.wows.shinoaki.com:7700/dev/wows/{path}/{region}/?{query}";
            }

            string id = string.IsNullOrWhiteSpace(applicationId)
                ? "447ec579e994976e39dec0e7d0bac644"
                : Uri.EscapeDataString(applicationId.Trim());
            return $"https://api.{ServerExt.GetFullUrlStringByServer(server)}/wows/{path}/?application_id={id}&{query}";
        }

        internal static HashSet<Player> ApplyCachedStatistics(IEnumerable<Player> players, bool forceRefresh, IStatsCache cache)
        {
            HashSet<Player> missing = new();
            foreach (var player in players)
            {
                if (!player.Identity.HasAccountId) continue;
                if (forceRefresh || !cache.TryGet(player.Server, player.ID, player.ShipID, out var snapshot))
                {
                    // Two rows can share an account while referring to different ships.
                    missing.Add(player);
                    continue;
                }
                snapshot!.ApplyTo(player);
                player.IsDataStale = snapshot.IsExpired();
            }
            return missing;
        }

        private static async Task<ApiResult<List<Player>>> CompleteStatisticsAsync(
            ApiResult<Player>[] resolved, HashSet<Player> missing, IStatsCache cache,
            Func<Player, Task> load, CancellationToken token)
        {
            async Task<Player> LoadOne(Player player)
            {
                await load(player).ConfigureAwait(false);
                return player;
            }

            // A failed task must not discard a successful sibling, or leak a half-filled row.
            var results = await Task.WhenAll(resolved.Select(entry =>
                entry.Value is Player player && missing.Contains(player)
                    ? PlayerStatsProviderResult.CaptureAsync(() => LoadOne(player), token)
                    : Task.FromResult(entry))).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var complete = results.Where(r => r.IsSuccess).Select(r => r.Value!).ToList();
            foreach (var player in complete.Where(missing.Contains))
            {
                token.ThrowIfCancellationRequested();
                cache.Set(player.Server, player.ID, player.ShipID, PlayerDataSnapshot.FromPlayer(player));
            }
            var error = results.FirstOrDefault(r => !r.IsSuccess);
            return new ApiResult<List<Player>>(complete, error.Failure, error.Detail, error.RetryAfter);
        }

        private static NetworkRequestException InvalidResponse() => new(ApiFailureKind.InvalidResponse);

        private static JObject RequireData(JObject response)
        {
            if (response.Value<string>("status") != "ok" || response["data"] is not JObject data)
                throw InvalidResponse();
            return data;
        }

        private static void ApplyClan(Player player, JObject? data)
        {
            if (data?["clan"] is not JObject clan || clan.Value<string>("tag") is not { Length: > 0 } tag) return;
            player.ClanID = data.Value<string>("clan_id") ?? "-1";
            player.ClanTag = $"[{tag}]";
        }

        public static async Task<ApiResult<List<Player>>> WgPublicApiGetPlayersStatistics(
            List<Player> players, Server server, bool useYuyukoProxy, bool forceRefresh, CancellationToken token,
            PlayerStatisticsOptions? options, IStatsCache cache, Func<string, CancellationToken, Task<string>> get)
        {
            token.ThrowIfCancellationRequested();
            options ??= PlayerStatisticsOptions.Capture();
            async Task<JObject> Read(string path, string query)
            {
                var url = WgRequestUrl(server, useYuyukoProxy, options.WgApplicationId, path, query);
                return JsonUtils.Parse(await get(url, token).ConfigureAwait(false));
            }

            string names = string.Join("%2C", players.Where(p => !p.Identity.HasAccountId)
                .Select(p => Uri.EscapeDataString(p.Name)).Distinct());
            var search = names.Length == 0 ? null : Read(useYuyukoProxy ? "search" : "account/list", $"type=exact&search={names}");
            async Task<Player> Resolve(Player player)
            {
                if (player.Identity.HasAccountId) return player;
                var reply = await search!.ConfigureAwait(false);
                if (reply.Value<string>("status") != "ok" || reply["data"] is not JArray accounts)
                    throw InvalidResponse();
                var account = accounts.OfType<JObject>().FirstOrDefault(x => x.Value<string>("nickname") == player.Name);
                player.ID = account?.Value<string>("account_id") ?? "-1";
                if (!player.Identity.HasAccountId) throw new NetworkRequestException(ApiFailureKind.NotFound);
                return player;
            }

            var resolved = await Task.WhenAll(players.Select(p =>
                PlayerStatsProviderResult.CaptureAsync(() => Resolve(p), token))).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var missing = ApplyCachedStatistics(resolved.Where(r => r.IsSuccess).Select(r => r.Value!), forceRefresh, cache);
            var ids = string.Join("%2C", missing.Select(p => p.ID).Distinct());
            const string accountFields = "extra=statistics.pvp_solo%2Cstatistics.pvp_div2%2Cstatistics.pvp_div3&fields=hidden_profile%2Cstatistics.pvp.wins%2Cstatistics.pvp.battles%2Cstatistics.pvp_solo.wins%2Cstatistics.pvp_solo.battles%2Cstatistics.pvp_div2.wins%2Cstatistics.pvp_div2.battles%2Cstatistics.pvp_div3.wins%2Cstatistics.pvp_div3.battles";
            const string shipFields = "fields=ship_id%2Cpvp.wins%2Cpvp.battles%2Cpvp.damage_dealt%2Cpvp.frags";
            const string modeFields = "extra=pvp_solo%2Cpvp_div2%2Cpvp_div3&fields=pvp_solo.wins%2Cpvp_solo.battles%2Cpvp_solo.damage_dealt%2Cpvp_solo.frags%2Cpvp_div2.wins%2Cpvp_div2.battles%2Cpvp_div2.damage_dealt%2Cpvp_div2.frags%2Cpvp_div3.wins%2Cpvp_div3.battles%2Cpvp_div3.damage_dealt%2Cpvp_div3.frags";

            // WG batches account and clan data. Ship statistics belong to one account and ship.
            async Task<(JObject Accounts, JObject Clans)> ReadShared()
            {
                var accounts = Read("account/info", $"{accountFields}&account_id={ids}");
                var clans = Read("clans/accountinfo", $"extra=clan&fields=clan_id%2Cclan.tag&account_id={ids}");
                await Task.WhenAll(accounts, clans).ConfigureAwait(false);
                return (RequireData(await accounts), RequireData(await clans));
            }
            var shared = missing.Count == 0 ? null : ReadShared();
            async Task Load(Player player)
            {
                var (accounts, clans) = await shared!.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (accounts[player.ID] is not JObject account) throw InvalidResponse();
                ApplyClan(player, clans[player.ID] as JObject);
                if (account.Value<bool?>("hidden_profile") == true)
                {
                    player.IsHidden = true;
                    return;
                }
                ApplyAccount(player, account["statistics"] as JObject ?? throw InvalidResponse(), vortex: false);
                var ships = Read("ships/stats", $"{shipFields}&account_id={player.ID}");
                var modes = Read("ships/stats", $"{modeFields}&account_id={player.ID}&ship_id={player.ShipID}");
                await Task.WhenAll(ships, modes).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var all = WgShips(await ships, player.ID);
                var current = WgShips(await modes, player.ID).FirstOrDefault();
                var records = all.Select(row => (Id: row.Value<string>("ship_id") ?? "-1", Data: row["pvp"] as JObject));
                ApplyShips(player, records, current?["pvp_solo"], current?["pvp_div2"], current?["pvp_div3"], options, vortex: false);
            }

            return await CompleteStatisticsAsync(resolved, missing, cache, Load, token).ConfigureAwait(false);
        }

        private static IEnumerable<JObject> WgShips(JObject response, string id) =>
            RequireData(response)[id] switch
            {
                JArray rows => rows.OfType<JObject>(),
                JValue { Type: JTokenType.Null } => [],
                _ => throw InvalidResponse()
            };

        public static async Task<ApiResult<List<Player>>> VortexApiGetPlayersStatistics(
            List<Player> players, Server server, bool forceRefresh, CancellationToken token,
            PlayerStatisticsOptions? options, IStatsCache cache, Func<string, CancellationToken, Task<string>> get,
            PlayerIDCache identities)
        {
            token.ThrowIfCancellationRequested();
            options ??= PlayerStatisticsOptions.Capture();
            string root = $"https://vortex.{ServerExt.GetFullUrlStringByServer(server)}/api/accounts/";
            async Task<JObject> Read(string path)
            {
                var body = await VortexHttpGetAllowNotFoundAsync(() => get(root + path, token), token).ConfigureAwait(false);
                return JsonUtils.Parse(body);
            }

            async Task<Player> Resolve(Player player)
            {
                if (player.Identity.HasAccountId) return player;
                if (identities.TryGetID(server, player.Name, out string cachedId))
                {
                    player.ID = cachedId;
                    return player;
                }
                var reply = await Read($"search/{Uri.EscapeDataString(player.Name)}").ConfigureAwait(false);
                if (reply["data"] is JArray results && reply.Value<string>("status") == "ok")
                {
                    var match = results.OfType<JObject>().FirstOrDefault(account => account.Value<string>("name") == player.Name);
                    player.ID = match?.Value<string>("spa_id") ?? "-1";
                    if (player.Identity.HasAccountId) return player;
                }
                else if (!IsVortexNotFound(reply)) throw InvalidResponse();
                throw new NetworkRequestException(ApiFailureKind.NotFound);
            }

            var lookups = players.Where(p => !p.Identity.HasAccountId).ToArray();
            var resolved = await Task.WhenAll(players.Select(p =>
                PlayerStatsProviderResult.CaptureAsync(() => Resolve(p), token))).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (lookups.Length > 0) identities.Remember(server, lookups);
            var missing = ApplyCachedStatistics(resolved.Where(r => r.IsSuccess).Select(r => r.Value!), forceRefresh, cache);

            async Task Load(Player player)
            {
                string id = player.ID;
                string ship = $"{id}/ships/{player.ShipID}/";
                var account = Read($"{id}/");
                var clan = Read($"{id}/clans/");
                var all = Read($"{id}/ships/pvp/");
                var solo = Read(ship + "pvp_solo/");
                var div2 = Read(ship + "pvp_div2/");
                var div3 = Read(ship + "pvp_div3/");
                await Task.WhenAll(account, clan, all, solo, div2, div3).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                var profile = VortexData(await account)?[id] as JObject ?? throw new NetworkRequestException(ApiFailureKind.NotFound);
                ApplyClan(player, VortexData(await clan));
                if (profile.Value<bool?>("hidden_profile") == true)
                {
                    player.IsHidden = true;
                    return;
                }

                ApplyAccount(player, profile["statistics"] as JObject ?? throw InvalidResponse(), vortex: true);
                var ships = VortexShips(await all, id);
                JToken? Mode(JObject reply, string key) => (VortexShips(reply, id)?[player.ShipID] as JObject)?[key];
                var records = ships.Properties().Select(row => (Id: row.Name, Data: (row.Value as JObject)?["pvp"] as JObject));
                ApplyShips(player, records, Mode(await solo, "pvp_solo"), Mode(await div2, "pvp_div2"),
                    Mode(await div3, "pvp_div3"), options, vortex: true);
            }

            return await CompleteStatisticsAsync(resolved, missing, cache, Load, token).ConfigureAwait(false);
        }

        private static bool IsVortexNotFound(JObject reply) =>
            reply.Value<string>("status") == "error" && reply.Value<string>("error") == "Not Found";

        private static JObject? VortexData(JObject reply) => IsVortexNotFound(reply) ? null : RequireData(reply);

        private static JObject VortexShips(JObject reply, string id)
        {
            var data = VortexData(reply);
            if (data == null) return new JObject();
            if (data[id] is not JObject account) throw InvalidResponse();
            if (account.Value<bool?>("hidden_profile") == true) return new JObject();
            return account["statistics"] as JObject ?? throw InvalidResponse();
        }

        private readonly record struct ModeStats(double Battles, double Wins, double Damage, double Frags, double Experience)
        {
            internal double Winrate => Average(Wins);
            internal double AverageDamage => Average(Damage);
            internal double AverageExperience => Experience < 0 ? -1 : Average(Experience);
            private double Average(double total) => Battles > 0 ? total / Battles : 0;

            internal static ModeStats Read(JToken? raw, bool vortex)
            {
                if (raw is null or { Type: JTokenType.Null } || raw is JObject { HasValues: false })
                    return new(0, 0, 0, 0, vortex ? 0 : -1);
                if (raw is not JObject data) throw InvalidResponse();
                double battles = data.Value<double?>(vortex ? "battles_count" : "battles") ?? throw InvalidResponse();
                double wins = data.Value<double?>("wins") ?? 0;
                double damage = data.Value<double?>("damage_dealt") ?? 0;
                double frags = data.Value<double?>("frags") ?? 0;
                double experience = vortex ? data.Value<double?>("original_exp") ?? 0 : -1;
                if (!double.IsFinite(battles + wins + damage + frags + experience) ||
                    battles < 0 || wins < 0 || wins > battles || damage < 0 || frags < 0 || (vortex && experience < 0))
                    throw InvalidResponse();
                return new(battles, wins, damage, frags, experience);
            }
        }

        private static void ApplyAccount(Player player, JObject stats, bool vortex)
        {
            if (!stats.HasValues) throw InvalidResponse();
            if (vortex) player.Karma = (stats["basic"] as JObject)?.Value<double?>("karma") ?? 0;
            var total = ModeStats.Read(stats["pvp"], vortex);
            var solo = ModeStats.Read(stats["pvp_solo"], vortex);
            var div2 = ModeStats.Read(stats["pvp_div2"], vortex);
            var div3 = ModeStats.Read(stats["pvp_div3"], vortex);
            player.Battles = total.Battles;
            player.Wins = total.Wins;
            player.AccountWinrate = total.Winrate;
            player.TotalExp = total.Experience;
            player.AvgExpPerBattle = total.AverageExperience;
            player.Battles_Solo = solo.Battles;
            player.Wins_Solo = solo.Wins;
            player.AccountWinrate_Solo = solo.Winrate;
            player.TotalExp_Solo = solo.Experience;
            player.AvgExpPerBattle_Solo = solo.AverageExperience;
            player.Battles_Div2 = div2.Battles;
            player.Wins_Div2 = div2.Wins;
            player.AccountWinrate_Div2 = div2.Winrate;
            player.TotalExp_Div2 = div2.Experience;
            player.AvgExpPerBattle_Div2 = div2.AverageExperience;
            player.Battles_Div3 = div3.Battles;
            player.Wins_Div3 = div3.Wins;
            player.AccountWinrate_Div3 = div3.Winrate;
            player.TotalExp_Div3 = div3.Experience;
            player.AvgExpPerBattle_Div3 = div3.AverageExperience;
        }

        private static void ApplyShips(Player player, IEnumerable<(string Id, JObject? Data)> ships,
            JToken? soloData, JToken? div2Data, JToken? div3Data, PlayerStatisticsOptions options, bool vortex)
        {
            var byTier = new List<TierShipStatistics>();
            var total = ModeStats.Read(null, vortex);
            foreach (var (id, data) in ships)
            {
                if (data?.HasValues != true) continue;
                var stats = ModeStats.Read(data, vortex);
                if (id == player.ShipID) total = stats;
                byTier.Add(new TierShipStatistics(id, ShipInfoUtils.GetShipTierByID(id),
                    stats.Battles, stats.Wins, stats.Damage, stats.Frags));
            }

            var solo = ModeStats.Read(soloData, vortex);
            var div2 = ModeStats.Read(div2Data, vortex);
            var div3 = ModeStats.Read(div3Data, vortex);
            player.ShipBattles = total.Battles;
            player.ShipWins = total.Wins;
            player.ShipWinrate = total.Winrate;
            player.ShipTotalDmg = total.Damage;
            player.ShipAvgDmgPerBattle = total.AverageDamage;
            player.ShipTotalExp = total.Experience;
            player.ShipAvgExpPerBattle = total.AverageExperience;
            player.ShipBattles_Solo = solo.Battles;
            player.ShipWins_Solo = solo.Wins;
            player.ShipWinrate_Solo = solo.Winrate;
            player.ShipTotalDmg_Solo = solo.Damage;
            player.ShipAvgDmgPerBattle_Solo = solo.AverageDamage;
            player.ShipTotalExp_Solo = solo.Experience;
            player.ShipAvgExpPerBattle_Solo = solo.AverageExperience;
            player.ShipBattles_Div2 = div2.Battles;
            player.ShipWins_Div2 = div2.Wins;
            player.ShipWinrate_Div2 = div2.Winrate;
            player.ShipTotalDmg_Div2 = div2.Damage;
            player.ShipAvgDmgPerBattle_Div2 = div2.AverageDamage;
            player.ShipTotalExp_Div2 = div2.Experience;
            player.ShipAvgExpPerBattle_Div2 = div2.AverageExperience;
            player.ShipBattles_Div3 = div3.Battles;
            player.ShipWins_Div3 = div3.Wins;
            player.ShipWinrate_Div3 = div3.Winrate;
            player.ShipTotalDmg_Div3 = div3.Damage;
            player.ShipAvgDmgPerBattle_Div3 = div3.AverageDamage;
            player.ShipTotalExp_Div3 = div3.Experience;
            player.ShipAvgExpPerBattle_Div3 = div3.AverageExperience;
            player.ShipPR = PRUtils.CalculateShipPR(player.ShipID, total.Battles, total.Damage, total.Frags, total.Wins);
            player.WeightedWinrate = total.Battles == 0 ? player.AccountWinrate :
                WeightedWinrateCalculator.Calculate(options, player.AccountWinrate_Solo, player.Battles_Solo,
                    player.AccountWinrate_Div2, player.Battles_Div2, player.AccountWinrate_Div3, player.Battles_Div3,
                    total.Winrate, total.Battles);
            player.PR = PRUtils.CalculateAccountPR(byTier.Select(s => (s.ShipId, s.Battles, s.DamageDealt, s.Frags, s.Wins)));
            TierPerformanceUtils.ApplyTo(player, byTier);
        }

        internal static async Task<bool> TryPushYuyukoAsync(Battlefield battlefield,
            Func<string, string, string, CancellationToken, Task> post)
        {
            if (battlefield.Allies.Count == 0 && battlefield.Enemies.Count == 0) return false;

            try
            {
                // Only send the fields in the upload contract. Player also holds private notes and markers.
                var payload = new
                {
                    battleType = battlefield.BattleType,
                    time = battlefield.BattleStartTime.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
                    infoList = battlefield.Allies.Concat(battlefield.Enemies).Select(p => new
                    {
                        server = ServerExt.GetNameByServer(p.Server).ToLowerInvariant(),
                        accountId = long.Parse(p.ID, CultureInfo.InvariantCulture),
                        userName = p.Name,
                        shipId = long.Parse(p.ShipID, CultureInfo.InvariantCulture),
                        hidden = p.IsHidden,
                        clanId = long.Parse(p.ClanID, CultureInfo.InvariantCulture),
                        tag = p.ClanTag,
                        relation = int.Parse(p.Relation, CultureInfo.InvariantCulture)
                    })
                };
                await post("https://dev-proxy.wows.shinoaki.com:7700/upload/wows/game/player",
                    JsonConvert.SerializeObject(payload), "application/json", CancellationToken.None).ConfigureAwait(false);
                return true;
            }
            catch (Exception)
            {
                // A malformed record or a failed upload must not interrupt the local roster or expose the response.
                return false;
            }
        }
    }
}
