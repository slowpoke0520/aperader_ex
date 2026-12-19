using ApeRadar.Models;
using ApeRadar.Services;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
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

        internal static Task<string> VortexHttpGetAllowNotFoundAsync(
            string url,
            CancellationToken cancellationToken = default) =>
            VortexHttpGetAllowNotFoundAsync(() => NetworkUtils.HttpGet(url, cancellationToken), cancellationToken);

        internal static HashSet<string> ApplyCachedStatistics(IEnumerable<Player> players, bool forceRefresh, IStatsCache cache)
        {
            HashSet<string> missing = new();
            foreach (var player in players)
            {
                if (!player.Identity.HasAccountId) continue;
                if (forceRefresh || !cache.TryGet(player.Server, player.ID, player.ShipID, out var snapshot))
                {
                    missing.Add(player.ID);
                    continue;
                }
                snapshot!.ApplyTo(player);
                player.IsDataStale = snapshot.IsExpired();
            }
            return missing;
        }

        public async static Task<List<Player>> WgPublicApiGetPlayersStatistics(List<Player> playerList, Server server, bool useYuyukoProxy, bool forceRefresh, CancellationToken cancellationToken, PlayerStatisticsOptions? statisticsOptions, IStatsCache cache)
        {
            cancellationToken.ThrowIfCancellationRequested();
            statisticsOptions ??= PlayerStatisticsOptions.Capture();
            string wgPublicApiApplicationId = string.IsNullOrWhiteSpace(statisticsOptions.WgApplicationId)
                ? "447ec579e994976e39dec0e7d0bac644"
                : statisticsOptions.WgApplicationId.Trim();
            const string YUYUKO_PROXY_URL = "dev-proxy.wows.shinoaki.com:7700/dev";

            LogUtils.WriteInfo("WG Public API");
            if(useYuyukoProxy)
            {
                LogUtils.WriteInfo("Yuyuko Proxy Enabled");
            }
            string yuyukoServerString = ServerExt.GetNameByServer(server).ToLower();
            string serverUrlString = ServerExt.GetFullUrlStringByServer(server);
            string requestUrl;
            string responseBodyAsText;
            string playerNameList = string.Join("%2C", playerList.Where(p => !p.Identity.HasAccountId)
                .Select(p => Uri.EscapeDataString(p.Name)));
            if (playerNameList.Length > 0)
            {
                requestUrl = useYuyukoProxy
                    ? $"https://{YUYUKO_PROXY_URL}/wows/search/{yuyukoServerString}/?type=exact&search={playerNameList}"
                    : $"https://api.{serverUrlString}/wows/account/list/?application_id={wgPublicApiApplicationId}&type=exact&search={playerNameList}";
                responseBodyAsText = await NetworkUtils.HttpGet(requestUrl, cancellationToken);
                JObject search = JsonUtils.Parse(responseBodyAsText);
                if (search.Value<string>("status") != "ok" || search["data"] is not JArray accounts)
                    throw new NetworkRequestException(ApiFailureKind.InvalidResponse);
                foreach (var account in accounts.OfType<JObject>())
                {
                    var player = playerList.Find(p => !p.Identity.HasAccountId && p.Name == account.Value<string>("nickname"));
                    if (player != null && account.Value<string>("account_id") is { Length: > 0 } id)
                        player.ID = id;
                }
            }

            var playersToFetch = ApplyCachedStatistics(playerList, forceRefresh, cache);
            if (playersToFetch.Count == 0) return playerList;
            string playerIdList = string.Join("%2C", playersToFetch);

            if (useYuyukoProxy)
            {
                requestUrl = $"https://{YUYUKO_PROXY_URL}/wows/account/info/{yuyukoServerString}/?extra=statistics.pvp_solo%2Cstatistics.pvp_div2%2Cstatistics.pvp_div3&fields=hidden_profile%2Cstatistics.pvp.wins%2Cstatistics.pvp.battles%2Cstatistics.pvp_solo.wins%2Cstatistics.pvp_solo.battles%2Cstatistics.pvp_div2.wins%2Cstatistics.pvp_div2.battles%2Cstatistics.pvp_div3.wins%2Cstatistics.pvp_div3.battles&account_id={playerIdList}";
            }
            else 
            {
                requestUrl = $"https://api.{serverUrlString}/wows/account/info/?application_id={wgPublicApiApplicationId}&extra=statistics.pvp_solo%2Cstatistics.pvp_div2%2Cstatistics.pvp_div3&fields=hidden_profile%2Cstatistics.pvp.wins%2Cstatistics.pvp.battles%2Cstatistics.pvp_solo.wins%2Cstatistics.pvp_solo.battles%2Cstatistics.pvp_div2.wins%2Cstatistics.pvp_div2.battles%2Cstatistics.pvp_div3.wins%2Cstatistics.pvp_div3.battles&account_id={playerIdList}";
            }

            responseBodyAsText = await NetworkUtils.HttpGet(requestUrl, cancellationToken);
            LogUtils.WriteDebug($"WgPublicApiGetPlayersAccountData Response:{responseBodyAsText}");
            JObject JObjectWgPublicApiPlayersAccountDataList = JsonUtils.Parse(responseBodyAsText);

            if (useYuyukoProxy)
            {
                requestUrl = $"https://{YUYUKO_PROXY_URL}/wows/clans/accountinfo/{yuyukoServerString}/?extra=clan&fields=clan_id%2Cclan.tag&account_id={playerIdList}";
            }
            else
            {
                requestUrl = $"https://api.{serverUrlString}/wows/clans/accountinfo/?application_id={wgPublicApiApplicationId}&extra=clan&fields=clan_id%2Cclan.tag&account_id={playerIdList}";
            }
            responseBodyAsText = await NetworkUtils.HttpGet(requestUrl, cancellationToken);
            LogUtils.WriteDebug($"WgPublicApiGetPlayersClanData Response:{responseBodyAsText}");
            JObject JObjectWgPublicApiPlayersClanDataList = JsonUtils.Parse(responseBodyAsText);

            foreach (Player p in playerList)
            {

                if (playersToFetch.Contains(p.ID))
                {
                    if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!.HasValues && JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["hidden_profile"]!.Value<string>() != "true" && JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!.HasValues)
                    {
                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp"]!.HasValues)
                        {
                            p.Wins = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp"]!["wins"]!.Value<double>();
                            p.Battles = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp"]!["battles"]!.Value<double>();
                            if (p.Battles == 0)
                            {
                                p.AccountWinrate = 0;
                            }
                            else
                            {
                                p.AccountWinrate = p.Wins / p.Battles;
                            }
                        }
                        else
                        {
                            p.Wins = 0;
                            p.Battles = 0;
                            p.AccountWinrate = 0;
                        }

                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_solo"]!.HasValues)
                        {
                            p.Wins_Solo = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_solo"]!["wins"]!.Value<double>();
                            p.Battles_Solo = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_solo"]!["battles"]!.Value<double>();

                            if (p.Battles_Solo == 0)
                            {
                                p.AccountWinrate_Solo = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Solo = p.Wins_Solo / p.Battles_Solo;
                            }
                        }
                        else
                        {
                            p.Wins_Solo = 0;
                            p.Battles_Solo = 0;
                            p.AccountWinrate_Solo = 0;
                        }


                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div2"]!.HasValues)
                        {
                            p.Wins_Div2 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div2"]!["wins"]!.Value<double>();
                            p.Battles_Div2 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div2"]!["battles"]!.Value<double>();

                            if (p.Battles_Div2 == 0)
                            {
                                p.AccountWinrate_Div2 = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Div2 = p.Wins_Div2 / p.Battles_Div2;
                            }
                        }
                        else
                        {
                            p.Wins_Div2 = 0;
                            p.Battles_Div2 = 0;
                            p.AccountWinrate_Div2 = 0;
                        }

                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div3"]!.HasValues)
                        {
                            p.Wins_Div3 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div3"]!["wins"]!.Value<double>();
                            p.Battles_Div3 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div3"]!["battles"]!.Value<double>();

                            if (p.Battles_Div3 == 0)
                            {
                                p.AccountWinrate_Div3 = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Div3 = p.Wins_Div3 / p.Battles_Div3;
                            }

                        }
                        else
                        {
                            p.Wins_Div3 = 0;
                            p.Battles_Div3 = 0;
                            p.AccountWinrate_Div3 = 0;
                        }
                    }
                    else
                    {
                        p.IsHidden = true;
                    }

                    if (JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!.HasValues && JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!["clan"]!.HasValues)
                    {
                        p.ClanID = JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!["clan_id"]!.Value<string>()!;
                        p.ClanTag = $"[{JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!["clan"]!["tag"]!.Value<string>()}]";
                    }
                }
            }

            List<Task<string>> taskListWgPublicApiGetPlayersShipsPvpData = new();
            List<Task<string>> taskListWgPublicApiGetPlayersShipsModesData = new();

            foreach (Player p in playerList)
            {
                if (playersToFetch.Contains(p.ID))
                {
                    string requestUrlPvpOnly;
                    string requestUrlModesOnly;
                    if (useYuyukoProxy)
                    {
                        requestUrlPvpOnly = $"https://{YUYUKO_PROXY_URL}/wows/ships/stats/{yuyukoServerString}/?fields=ship_id%2Cpvp.wins%2Cpvp.battles%2Cpvp.damage_dealt%2Cpvp.frags&account_id={p.ID}";
                        requestUrlModesOnly = $"https://{YUYUKO_PROXY_URL}/wows/ships/stats/{yuyukoServerString}/?extra=pvp_solo%2Cpvp_div2%2Cpvp_div3&fields=pvp_solo.wins%2Cpvp_solo.battles%2Cpvp_solo.damage_dealt%2Cpvp_solo.frags%2Cpvp_div2.wins%2Cpvp_div2.battles%2Cpvp_div2.damage_dealt%2Cpvp_div2.frags%2Cpvp_div3.wins%2Cpvp_div3.battles%2Cpvp_div3.damage_dealt%2Cpvp_div3.frags&account_id={p.ID}&ship_id={p.ShipID}";
                    }
                    else
                    {
                        requestUrlPvpOnly = $"https://api.{serverUrlString}/wows/ships/stats/?application_id={wgPublicApiApplicationId}&fields=ship_id%2Cpvp.wins%2Cpvp.battles%2Cpvp.damage_dealt%2Cpvp.frags&account_id={p.ID}";
                        requestUrlModesOnly = $"https://api.{serverUrlString}/wows/ships/stats/?application_id={wgPublicApiApplicationId}&extra=pvp_solo%2Cpvp_div2%2Cpvp_div3&fields=pvp_solo.wins%2Cpvp_solo.battles%2Cpvp_solo.damage_dealt%2Cpvp_solo.frags%2Cpvp_div2.wins%2Cpvp_div2.battles%2Cpvp_div2.damage_dealt%2Cpvp_div2.frags%2Cpvp_div3.wins%2Cpvp_div3.battles%2Cpvp_div3.damage_dealt%2Cpvp_div3.frags&account_id={p.ID}&ship_id={p.ShipID}";
                    }
                    taskListWgPublicApiGetPlayersShipsPvpData.Add(NetworkUtils.HttpGet(requestUrlPvpOnly, cancellationToken));
                    taskListWgPublicApiGetPlayersShipsModesData.Add(NetworkUtils.HttpGet(requestUrlModesOnly, cancellationToken));
                }
            }

            await Task.WhenAll(taskListWgPublicApiGetPlayersShipsPvpData.Concat(taskListWgPublicApiGetPlayersShipsModesData));

            foreach (Player p in playerList)
            {
                if (playersToFetch.Contains(p.ID))
                {
                    LogUtils.WriteDebug($"WgPublicApiGetPlayersShipsPvpData Response:{taskListWgPublicApiGetPlayersShipsPvpData[0].Result}");
                    JObject JObjectWgPublicApiPlayerShipsPvpData = JsonUtils.Parse(taskListWgPublicApiGetPlayersShipsPvpData[0].Result);
                    taskListWgPublicApiGetPlayersShipsPvpData.RemoveAt(0);

                    LogUtils.WriteDebug($"WgPublicApiGetPlayersShipsModesData Response:{taskListWgPublicApiGetPlayersShipsModesData[0].Result}");
                    JObject JObjectWgPublicApiPlayerShipsModesData = JsonUtils.Parse(taskListWgPublicApiGetPlayersShipsModesData[0].Result);
                    taskListWgPublicApiGetPlayersShipsModesData.RemoveAt(0);

                    //current ship pvp data from the all-ships pvp response
                    JToken? JTokenCurrentShip = null;
                    JArray? JArrayWgPublicApiPlayerShipsData = JObjectWgPublicApiPlayerShipsPvpData["data"]![p.ID] as JArray;
                    if (JObjectWgPublicApiPlayerShipsPvpData["status"]!.Value<string>() == "ok" && JArrayWgPublicApiPlayerShipsData != null && JArrayWgPublicApiPlayerShipsData.HasValues)
                    {
                        foreach (JToken JTokenShip in JArrayWgPublicApiPlayerShipsData)
                        {
                            if (JTokenShip["ship_id"]?.Value<string>() == p.ShipID)
                            {
                                JTokenCurrentShip = JTokenShip;
                                break;
                            }
                        }
                        if (JTokenCurrentShip != null)
                        {
                            p.ShipWins = JTokenCurrentShip!["pvp"]!["wins"]!.Value<double>();
                            p.ShipBattles = JTokenCurrentShip!["pvp"]!["battles"]!.Value<double>();
                            p.ShipTotalDmg = JTokenCurrentShip!["pvp"]!["damage_dealt"]!.Value<double>();
                            double currentShipFrags = JTokenCurrentShip!["pvp"]!["frags"]!.Value<double>();
                            p.ShipPR = PRUtils.CalculateShipPR(p.ShipID, p.ShipBattles, p.ShipTotalDmg, currentShipFrags, p.ShipWins);
                            if (p.ShipBattles == 0)
                            {
                                p.ShipWinrate = 0;
                                p.ShipAvgDmgPerBattle = 0;
                                p.WeightedWinrate = p.AccountWinrate;
                            }
                            else
                            {
                                p.ShipWinrate = p.ShipWins / p.ShipBattles;
                                p.ShipAvgDmgPerBattle = p.ShipTotalDmg / p.ShipBattles;
                                p.WeightedWinrate = WeightedWinrateCalculator.Calculate(statisticsOptions, p.AccountWinrate_Solo, p.Battles_Solo, p.AccountWinrate_Div2, p.Battles_Div2, p.AccountWinrate_Div3, p.Battles_Div3, p.ShipWinrate, p.ShipBattles);
                            }
                        }
                    }
                    else
                    {
                        if (p.IsHidden == false)
                        {
                            p.ShipWins = 0;
                            p.ShipBattles = 0;
                            p.ShipTotalDmg = 0;
                            p.ShipAvgDmgPerBattle = 0;
                            p.ShipWinrate = 0;
                            p.WeightedWinrate = p.AccountWinrate;
                        }
                    }

                    //calculate PR from all ships the player has played
                    if (JObjectWgPublicApiPlayerShipsPvpData["status"]!.Value<string>() == "ok" && JArrayWgPublicApiPlayerShipsData != null)
                    {
                        List<(string, double, double, double, double)> playerShipsForPR = new();
                        List<TierShipStatistics> playerShipsByTier = new();
                        foreach (JToken JTokenShip in JArrayWgPublicApiPlayerShipsData)
                        {
                            string shipId = JTokenShip["ship_id"]?.Value<string>() ?? "-1";
                            if (JTokenShip["pvp"] == null)
                            {
                                continue;
                            }
                            double battles = JTokenShip["pvp"]!["battles"]?.Value<double>() ?? 0;
                            double damageDealt = JTokenShip["pvp"]!["damage_dealt"]?.Value<double>() ?? 0;
                            double frags = JTokenShip["pvp"]!["frags"]?.Value<double>() ?? 0;
                            double wins = JTokenShip["pvp"]!["wins"]?.Value<double>() ?? 0;
                            playerShipsForPR.Add((shipId, battles, damageDealt, frags, wins));
                            playerShipsByTier.Add(new TierShipStatistics(shipId, ShipInfoUtils.GetShipTierByID(shipId), battles, wins, damageDealt, frags));
                        }
                        p.PR = PRUtils.CalculateAccountPR(playerShipsForPR);
                        TierPerformanceUtils.ApplyTo(p, playerShipsByTier);
                    }

                    //current ship solo/div2/div3 data from the modes response
                    JArray? JArrayWgPublicApiPlayerShipsModesData = JObjectWgPublicApiPlayerShipsModesData["data"]![p.ID] as JArray;
                    if (JObjectWgPublicApiPlayerShipsModesData["status"]!.Value<string>() == "ok" && JArrayWgPublicApiPlayerShipsModesData != null && JArrayWgPublicApiPlayerShipsModesData.HasValues)
                    {
                        JToken JTokenModes = JArrayWgPublicApiPlayerShipsModesData[0];

                        p.ShipWins_Solo = JTokenModes!["pvp_solo"]!["wins"]!.Value<double>();
                        p.ShipBattles_Solo = JTokenModes!["pvp_solo"]!["battles"]!.Value<double>();
                        p.ShipTotalDmg_Solo = JTokenModes!["pvp_solo"]!["damage_dealt"]!.Value<double>();
                        if (p.ShipBattles_Solo == 0)
                        {
                            p.ShipWinrate_Solo = 0;
                            p.ShipAvgDmgPerBattle_Solo = 0;
                        }
                        else
                        {
                            p.ShipWinrate_Solo = p.ShipWins_Solo / p.ShipBattles_Solo;
                            p.ShipAvgDmgPerBattle_Solo = p.ShipTotalDmg_Solo / p.ShipBattles_Solo;
                        }

                        p.ShipWins_Div2 = JTokenModes!["pvp_div2"]!["wins"]!.Value<double>();
                        p.ShipBattles_Div2 = JTokenModes!["pvp_div2"]!["battles"]!.Value<double>();
                        p.ShipTotalDmg_Div2 = JTokenModes!["pvp_div2"]!["damage_dealt"]!.Value<double>();
                        if (p.ShipBattles_Div2 == 0)
                        {
                            p.ShipWinrate_Div2 = 0;
                            p.ShipAvgDmgPerBattle_Div2 = 0;
                        }
                        else
                        {
                            p.ShipWinrate_Div2 = p.ShipWins_Div2 / p.ShipBattles_Div2;
                            p.ShipAvgDmgPerBattle_Div2 = p.ShipTotalDmg_Div2 / p.ShipBattles_Div2;
                        }

                        p.ShipWins_Div3 = JTokenModes!["pvp_div3"]!["wins"]!.Value<double>();
                        p.ShipBattles_Div3 = JTokenModes!["pvp_div3"]!["battles"]!.Value<double>();
                        p.ShipTotalDmg_Div3 = JTokenModes!["pvp_div3"]!["damage_dealt"]!.Value<double>();
                        if (p.ShipBattles_Div3 == 0)
                        {
                            p.ShipWinrate_Div3 = 0;
                            p.ShipAvgDmgPerBattle_Div3 = 0;
                        }
                        else
                        {
                            p.ShipWinrate_Div3 = p.ShipWins_Div3 / p.ShipBattles_Div3;
                            p.ShipAvgDmgPerBattle_Div3 = p.ShipTotalDmg_Div3 / p.ShipBattles_Div3;
                        }
                    }
                    else
                    {
                        p.ShipWins_Solo = 0;
                        p.ShipBattles_Solo = 0;
                        p.ShipTotalDmg_Solo = 0;
                        p.ShipAvgDmgPerBattle_Solo = 0;
                        p.ShipWinrate_Solo = 0;
                        p.ShipWins_Div2 = 0;
                        p.ShipBattles_Div2 = 0;
                        p.ShipTotalDmg_Div2 = 0;
                        p.ShipAvgDmgPerBattle_Div2 = 0;
                        p.ShipWinrate_Div2 = 0;
                        p.ShipWins_Div3 = 0;
                        p.ShipBattles_Div3 = 0;
                        p.ShipTotalDmg_Div3 = 0;
                        p.ShipAvgDmgPerBattle_Div3 = 0;
                        p.ShipWinrate_Div3 = 0;
                    }

                    cache.Set(server, p.ID, p.ShipID, PlayerDataSnapshot.FromPlayer(p));
                    LogUtils.WriteDebug($"player:{p}");
                }
            }
            return playerList;
        }

        public async static Task<List<Player>> VortexApiGetPlayersStatistics(List<Player> playerList, Server server, bool forceRefresh, CancellationToken cancellationToken, PlayerStatisticsOptions? statisticsOptions, IStatsCache cache)
        {
            statisticsOptions ??= PlayerStatisticsOptions.Capture();
            cancellationToken.ThrowIfCancellationRequested();
            LogUtils.WriteInfo("Vortex API");
            string serverUrlString = ServerExt.GetFullUrlStringByServer(server);
            await Task.WhenAll(playerList.Where(p => !p.Identity.HasAccountId).Select(async player =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (PlayerIDCache.TryGetID(server, player.Name, out string cachedId))
                {
                    player.ID = cachedId;
                    return;
                }
                string response = await VortexHttpGetAllowNotFoundAsync(
                    $"https://vortex.{serverUrlString}/api/accounts/search/{Uri.EscapeDataString(player.Name)}", cancellationToken);
                JObject search = JsonUtils.Parse(response);
                if (search.Value<string>("status") == "ok" && search["data"]?.First is JObject account &&
                    account.Value<string>("name") == player.Name && account.Value<string>("spa_id") is { Length: > 0 } id)
                {
                    player.ID = id;
                    PlayerIDCache.SetID(server, player.Name, id);
                }
            }));
            var playersToFetch = ApplyCachedStatistics(playerList, forceRefresh, cache);
            if (playersToFetch.Count == 0)
            {
                return playerList;
            }

            List<Task<string>> taskListVortexApiGetPlayersAccountData = new();
            List<Task<string>> taskListVortexApiGetPlayersClanData = new();
            List<Task<string>> taskListVortexApiGetPlayersShipsAllData = new();
            List<Task<string>> taskListVortexApiGetPlayersShipsSoloData = new();
            List<Task<string>> taskListVortexApiGetPlayersShipsDiv2Data = new();
            List<Task<string>> taskListVortexApiGetPlayersShipsDiv3Data = new();

            foreach (Player p in playerList)
            {
                if (playersToFetch.Contains(p.ID))
                {
                    taskListVortexApiGetPlayersAccountData.Add(VortexHttpGetAllowNotFoundAsync($"https://vortex.{serverUrlString}/api/accounts/{p.ID}/", cancellationToken));
                    taskListVortexApiGetPlayersClanData.Add(VortexHttpGetAllowNotFoundAsync($"https://vortex.{serverUrlString}/api/accounts/{p.ID}/clans/", cancellationToken));
                    taskListVortexApiGetPlayersShipsAllData.Add(VortexHttpGetAllowNotFoundAsync($"https://vortex.{serverUrlString}/api/accounts/{p.ID}/ships/pvp/", cancellationToken));
                    taskListVortexApiGetPlayersShipsSoloData.Add(VortexHttpGetAllowNotFoundAsync($"https://vortex.{serverUrlString}/api/accounts/{p.ID}/ships/{p.ShipID}/pvp_solo/", cancellationToken));
                    taskListVortexApiGetPlayersShipsDiv2Data.Add(VortexHttpGetAllowNotFoundAsync($"https://vortex.{serverUrlString}/api/accounts/{p.ID}/ships/{p.ShipID}/pvp_div2/", cancellationToken));
                    taskListVortexApiGetPlayersShipsDiv3Data.Add(VortexHttpGetAllowNotFoundAsync($"https://vortex.{serverUrlString}/api/accounts/{p.ID}/ships/{p.ShipID}/pvp_div3/", cancellationToken));
                }
            }

            await Task.WhenAll(taskListVortexApiGetPlayersAccountData.Concat(taskListVortexApiGetPlayersClanData.Concat(taskListVortexApiGetPlayersShipsAllData.Concat(taskListVortexApiGetPlayersShipsSoloData.Concat(taskListVortexApiGetPlayersShipsDiv2Data.Concat(taskListVortexApiGetPlayersShipsDiv3Data))))));

            foreach (Player p in playerList)
            {

                if (playersToFetch.Contains(p.ID))
                {
                    LogUtils.WriteDebug($"VortexApiGetPlayersAccountData Response:{taskListVortexApiGetPlayersAccountData[0].Result}");
                    JObject JObjectVortexApiPlayerAccountData = JsonUtils.Parse(taskListVortexApiGetPlayersAccountData[0].Result);
                    taskListVortexApiGetPlayersAccountData.RemoveAt(0);

                    LogUtils.WriteDebug($"VortexApiGetPlayersClanData Response:{taskListVortexApiGetPlayersClanData[0].Result}");
                    JObject JObjectVortexApiPlayerClanData = JsonUtils.Parse(taskListVortexApiGetPlayersClanData[0].Result);
                    taskListVortexApiGetPlayersClanData.RemoveAt(0);

                    LogUtils.WriteDebug($"VortexApiGetPlayersShipsAllData Response:{taskListVortexApiGetPlayersShipsAllData[0].Result}");
                    JObject JObjectVortexApiPlayerShipsAllData = JsonUtils.Parse(taskListVortexApiGetPlayersShipsAllData[0].Result);
                    taskListVortexApiGetPlayersShipsAllData.RemoveAt(0);

                    LogUtils.WriteDebug($"VortexApiGetPlayersShipsSoloData Response:{taskListVortexApiGetPlayersShipsSoloData[0].Result}");
                    JObject JObjectVortexApiPlayerShipsSoloData = JsonUtils.Parse(taskListVortexApiGetPlayersShipsSoloData[0].Result);
                    taskListVortexApiGetPlayersShipsSoloData.RemoveAt(0);

                    LogUtils.WriteDebug($"VortexApiGetPlayersShipsDiv2Data Response:{taskListVortexApiGetPlayersShipsDiv2Data[0].Result}");
                    JObject JObjectVortexApiPlayerShipsDiv2Data = JsonUtils.Parse(taskListVortexApiGetPlayersShipsDiv2Data[0].Result);
                    taskListVortexApiGetPlayersShipsDiv2Data.RemoveAt(0);

                    LogUtils.WriteDebug($"VortexApiGetPlayersShipsDiv3Data Response:{taskListVortexApiGetPlayersShipsDiv3Data[0].Result}");
                    JObject JObjectVortexApiPlayerShipsDiv3Data = JsonUtils.Parse(taskListVortexApiGetPlayersShipsDiv3Data[0].Result);
                    taskListVortexApiGetPlayersShipsDiv3Data.RemoveAt(0);

                    JToken? accountData = JObjectVortexApiPlayerAccountData["data"]?[p.ID];
                    JToken? accountStatistics = accountData?["statistics"];
                    bool accountRequestSucceeded = JObjectVortexApiPlayerAccountData["status"]?.Value<string>() == "ok";
                    if (accountRequestSucceeded && accountData?.HasValues == true && accountData?["hidden_profile"] == null && accountStatistics?.HasValues == true)
                    {
                        JToken? karma = accountStatistics["basic"]?["karma"];
                        p.Karma = karma?.Value<double>() ?? 0;
                        if (karma == null)
                        {
                            LogUtils.WriteInfo($"Vortex API response has no statistics.basic.karma; using 0. Name={p.Name}, ID={p.ID}, Server={ServerExt.GetNameByServer(server)}");
                        }

                        JToken? pvp = accountStatistics["pvp"];
                        if (pvp?.HasValues == true)
                        {
                            p.Wins = pvp["wins"]?.Value<double>() ?? 0;
                            p.Battles = pvp["battles_count"]?.Value<double>() ?? 0;
                            p.TotalExp = pvp["original_exp"]?.Value<double>() ?? 0;
                            if (p.Battles == 0)
                            {
                                p.AccountWinrate = 0;
                                p.AvgExpPerBattle = 0;
                            }
                            else
                            {
                                p.AccountWinrate = p.Wins / p.Battles;
                                p.AvgExpPerBattle = p.TotalExp / p.Battles;
                            }
                        }
                        else
                        {
                            p.Wins = 0;
                            p.Battles = 0;
                            p.AccountWinrate = 0;
                            p.TotalExp = 0;
                            p.AvgExpPerBattle = 0;
                        }
                        JToken? pvpSolo = accountStatistics["pvp_solo"];
                        if (pvpSolo?.HasValues == true)
                        {
                            p.Wins_Solo = pvpSolo["wins"]?.Value<double>() ?? 0;
                            p.Battles_Solo = pvpSolo["battles_count"]?.Value<double>() ?? 0;
                            p.TotalExp_Solo = pvpSolo["original_exp"]?.Value<double>() ?? 0;
                            if (p.Battles_Solo == 0)
                            {
                                p.AccountWinrate_Solo = 0;
                                p.AvgExpPerBattle_Solo = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Solo = p.Wins_Solo / p.Battles_Solo;
                                p.AvgExpPerBattle_Solo = p.TotalExp_Solo / p.Battles_Solo;
                            }
                        }
                        else
                        {
                            p.Wins_Solo = 0;
                            p.Battles_Solo = 0;
                            p.AccountWinrate_Solo = 0;
                            p.TotalExp_Solo = 0;
                            p.AvgExpPerBattle_Solo = 0;
                        }
                        JToken? pvpDiv2 = accountStatistics["pvp_div2"];
                        if (pvpDiv2?.HasValues == true)
                        {
                            p.Wins_Div2 = pvpDiv2["wins"]?.Value<double>() ?? 0;
                            p.Battles_Div2 = pvpDiv2["battles_count"]?.Value<double>() ?? 0;
                            p.TotalExp_Div2 = pvpDiv2["original_exp"]?.Value<double>() ?? 0;
                            if (p.Battles_Div2 == 0)
                            {
                                p.AccountWinrate_Div2 = 0;
                                p.AvgExpPerBattle_Div2 = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Div2 = p.Wins_Div2 / p.Battles_Div2;
                                p.AvgExpPerBattle_Div2 = p.TotalExp_Div2 / p.Battles_Div2;
                            }
                        }
                        else
                        {
                            p.Wins_Div2 = 0;
                            p.Battles_Div2 = 0;
                            p.AccountWinrate_Div2 = 0;
                            p.TotalExp_Div2 = 0;
                            p.AvgExpPerBattle_Div2 = 0;
                        }
                        JToken? pvpDiv3 = accountStatistics["pvp_div3"];
                        if (pvpDiv3?.HasValues == true)
                        {
                            p.Wins_Div3 = pvpDiv3["wins"]?.Value<double>() ?? 0;
                            p.Battles_Div3 = pvpDiv3["battles_count"]?.Value<double>() ?? 0;
                            p.TotalExp_Div3 = pvpDiv3["original_exp"]?.Value<double>() ?? 0;
                            if (p.Battles_Div3 == 0)
                            {
                                p.AccountWinrate_Div3 = 0;
                                p.AvgExpPerBattle_Div3 = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Div3 = p.Wins_Div3 / p.Battles_Div3;
                                p.AvgExpPerBattle_Div3 = p.TotalExp_Div3 / p.Battles_Div3;
                            }
                        }
                        else
                        {
                            p.Wins_Div3 = 0;
                            p.Battles_Div3 = 0;
                            p.AccountWinrate_Div3 = 0;
                            p.TotalExp_Div3 = 0;
                            p.AvgExpPerBattle_Div3 = 0;
                        }
                    }
                    else if (accountRequestSucceeded)
                    {
                        p.IsHidden = true;
                    }
                    else
                    {
                        p.IsDataFetchFailed = true;
                        LogUtils.WriteInfo($"Vortex account statistics unavailable; preserving the rest of the roster. Name={p.Name}, ID={p.ID}, Server={ServerExt.GetNameByServer(server)}");
                    }

                    if (JObjectVortexApiPlayerClanData["status"]?.Value<string>() == "ok" && JObjectVortexApiPlayerClanData["data"]?["clan"]?.HasValues == true)
                    {
                        p.ClanID = JObjectVortexApiPlayerClanData["data"]!["clan_id"]!.Value<string>()!;
                        p.ClanTag = $"[{JObjectVortexApiPlayerClanData["data"]!["clan"]!["tag"]!.Value<string>()}]";
                    }

                    if (p.IsHidden == false)
                    {
                        if (JObjectVortexApiPlayerShipsAllData["status"]!.Value<string>() == "ok" && JObjectVortexApiPlayerShipsAllData["data"]![p.ID]!["statistics"] is JObject JObjectVortexPlayerShipsStatisticsAll && JObjectVortexPlayerShipsStatisticsAll[p.ShipID]?["pvp"] is JToken JTokenCurrentShipPvp && JTokenCurrentShipPvp.HasValues)
                        {
                            p.ShipWins = JTokenCurrentShipPvp!["wins"]!.Value<double>();
                            p.ShipBattles = JTokenCurrentShipPvp!["battles_count"]!.Value<double>();
                            p.ShipTotalDmg = JTokenCurrentShipPvp!["damage_dealt"]!.Value<double>();
                            p.ShipTotalExp = JTokenCurrentShipPvp!["original_exp"]!.Value<double>();
                            double currentShipFrags = JTokenCurrentShipPvp!["frags"]!.Value<double>();
                            p.ShipPR = PRUtils.CalculateShipPR(p.ShipID, p.ShipBattles, p.ShipTotalDmg, currentShipFrags, p.ShipWins);
                            if (p.ShipBattles == 0)
                            {
                                p.ShipWinrate = 0;
                                p.ShipAvgDmgPerBattle = 0;
                                p.ShipAvgExpPerBattle = 0;
                                p.WeightedWinrate = p.AccountWinrate;
                            }
                            else
                            {
                                p.ShipWinrate = p.ShipWins / p.ShipBattles;
                                p.ShipAvgDmgPerBattle = p.ShipTotalDmg / p.ShipBattles;
                                p.ShipAvgExpPerBattle = p.ShipTotalExp / p.ShipBattles;
                                p.WeightedWinrate = WeightedWinrateCalculator.Calculate(statisticsOptions, p.AccountWinrate_Solo, p.Battles_Solo, p.AccountWinrate_Div2, p.Battles_Div2, p.AccountWinrate_Div3, p.Battles_Div3, p.ShipWinrate, p.ShipBattles);
                            }
                        }
                        else
                        {
                            p.ShipWins = 0;
                            p.ShipBattles = 0;
                            p.ShipTotalDmg = 0;
                            p.ShipAvgDmgPerBattle = 0;
                            p.ShipTotalExp = 0;
                            p.ShipAvgExpPerBattle = 0;
                            p.ShipWinrate = 0;
                            p.WeightedWinrate = p.AccountWinrate;
                        }
                        if (JObjectVortexApiPlayerShipsSoloData["status"]!.Value<string>() == "ok" && JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!.HasValues && JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!.SelectToken("hidden_profile") == null && JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!["statistics"]!.HasValues && JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_solo"]!.HasValues)
                        {
                            p.ShipWins_Solo = JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_solo"]!["wins"]!.Value<double>();
                            p.ShipBattles_Solo = JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_solo"]!["battles_count"]!.Value<double>();
                            p.ShipTotalDmg_Solo = JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_solo"]!["damage_dealt"]!.Value<double>();
                            p.ShipTotalExp_Solo = JObjectVortexApiPlayerShipsSoloData["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_solo"]!["original_exp"]!.Value<double>();
                            if (p.ShipBattles_Solo == 0)
                            {
                                p.ShipWinrate_Solo = 0;
                                p.ShipAvgDmgPerBattle_Solo = 0;
                                p.ShipAvgExpPerBattle_Solo = 0;
                            }
                            else
                            {
                                p.ShipWinrate_Solo = p.ShipWins_Solo / p.ShipBattles_Solo;
                                p.ShipAvgDmgPerBattle_Solo = p.ShipTotalDmg_Solo / p.ShipBattles_Solo;
                                p.ShipAvgExpPerBattle_Solo = p.ShipTotalExp_Solo / p.ShipBattles_Solo;
                            }
                        }
                        else
                        {
                            p.ShipWins_Solo = 0;
                            p.ShipBattles_Solo = 0;
                            p.ShipTotalDmg_Solo = 0;
                            p.ShipAvgDmgPerBattle_Solo = 0;
                            p.ShipTotalExp_Solo = 0;
                            p.ShipAvgExpPerBattle_Solo = 0;
                            p.ShipWinrate_Solo = 0;
                        }
                        if (JObjectVortexApiPlayerShipsDiv2Data["status"]!.Value<string>() == "ok" && JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!.HasValues && JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!.SelectToken("hidden_profile") == null && JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!["statistics"]!.HasValues && JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div2"]!.HasValues)
                        {
                            p.ShipWins_Div2 = JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div2"]!["wins"]!.Value<double>();
                            p.ShipBattles_Div2 = JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div2"]!["battles_count"]!.Value<double>();
                            p.ShipTotalDmg_Div2 = JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div2"]!["damage_dealt"]!.Value<double>();
                            p.ShipTotalExp_Div2 = JObjectVortexApiPlayerShipsDiv2Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div2"]!["original_exp"]!.Value<double>();
                            if (p.ShipBattles_Div2 == 0)
                            {
                                p.ShipWinrate_Div2 = 0;
                                p.ShipAvgDmgPerBattle_Div2 = 0;
                                p.ShipAvgExpPerBattle_Div2 = 0;
                            }
                            else
                            {
                                p.ShipWinrate_Div2 = p.ShipWins_Div2 / p.ShipBattles_Div2;
                                p.ShipAvgDmgPerBattle_Div2 = p.ShipTotalDmg_Div2 / p.ShipBattles_Div2;
                                p.ShipAvgExpPerBattle_Div2 = p.ShipTotalExp_Div2 / p.ShipBattles_Div2;
                            }
                        }
                        else
                        {
                            p.ShipWins_Div2 = 0;
                            p.ShipBattles_Div2 = 0;
                            p.ShipTotalDmg_Div2 = 0;
                            p.ShipAvgDmgPerBattle_Div2 = 0;
                            p.ShipTotalExp_Div2 = 0;
                            p.ShipAvgExpPerBattle_Div2 = 0;
                            p.ShipWinrate_Div2 = 0;
                        }
                        if (JObjectVortexApiPlayerShipsDiv3Data["status"]!.Value<string>() == "ok" && JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!.HasValues && JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!.SelectToken("hidden_profile") == null && JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!["statistics"]!.HasValues && JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div3"]!.HasValues)
                        {
                            p.ShipWins_Div3 = JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div3"]!["wins"]!.Value<double>();
                            p.ShipBattles_Div3 = JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div3"]!["battles_count"]!.Value<double>();
                            p.ShipTotalDmg_Div3 = JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div3"]!["damage_dealt"]!.Value<double>();
                            p.ShipTotalExp_Div3 = JObjectVortexApiPlayerShipsDiv3Data["data"]![p.ID]!["statistics"]![p.ShipID]!["pvp_div3"]!["original_exp"]!.Value<double>();
                            if (p.ShipBattles_Div3 == 0)
                            {
                                p.ShipWinrate_Div3 = 0;
                                p.ShipAvgDmgPerBattle_Div3 = 0;
                                p.ShipAvgExpPerBattle_Div3 = 0;
                            }
                            else
                            {
                                p.ShipWinrate_Div3 = p.ShipWins_Div3 / p.ShipBattles_Div3;
                                p.ShipAvgDmgPerBattle_Div3 = p.ShipTotalDmg_Div3 / p.ShipBattles_Div3;
                                p.ShipAvgExpPerBattle_Div3 = p.ShipTotalExp_Div3 / p.ShipBattles_Div3;
                            }
                        }
                        else
                        {
                            p.ShipWins_Div3 = 0;
                            p.ShipBattles_Div3 = 0;
                            p.ShipTotalDmg_Div3 = 0;
                            p.ShipAvgDmgPerBattle_Div3 = 0;
                            p.ShipTotalExp_Div3 = 0;
                            p.ShipAvgExpPerBattle_Div3 = 0;
                            p.ShipWinrate_Div3 = 0;
                        }
                    }

                    //calculate PR from all ships the player has played
                    if (JObjectVortexApiPlayerShipsAllData["status"]!.Value<string>() == "ok" && JObjectVortexApiPlayerShipsAllData["data"]![p.ID] != null && JObjectVortexApiPlayerShipsAllData["data"]![p.ID]!["statistics"] is JObject JObjectVortexPlayerShipsStatistics)
                    {
                        List<(string, double, double, double, double)> playerShipsForPR = new();
                        List<TierShipStatistics> playerShipsByTier = new();
                        foreach (JProperty JPropertyShip in JObjectVortexPlayerShipsStatistics.Children<JProperty>())
                        {
                            JToken? JTokenPvp = JPropertyShip.Value["pvp"];
                            if (JTokenPvp == null || !JTokenPvp.HasValues)
                            {
                                continue;
                            }
                            double battles = JTokenPvp["battles_count"]?.Value<double>() ?? 0;
                            double damageDealt = JTokenPvp["damage_dealt"]?.Value<double>() ?? 0;
                            double frags = JTokenPvp["frags"]?.Value<double>() ?? 0;
                            double wins = JTokenPvp["wins"]?.Value<double>() ?? 0;
                            playerShipsForPR.Add((JPropertyShip.Name, battles, damageDealt, frags, wins));
                            playerShipsByTier.Add(new TierShipStatistics(JPropertyShip.Name, ShipInfoUtils.GetShipTierByID(JPropertyShip.Name), battles, wins, damageDealt, frags));
                        }
                        p.PR = PRUtils.CalculateAccountPR(playerShipsForPR);
                        TierPerformanceUtils.ApplyTo(p, playerShipsByTier);
                    }

                    if (!p.IsDataFetchFailed)
                    {
                        cache.Set(server, p.ID, p.ShipID, PlayerDataSnapshot.FromPlayer(p));
                    }
                }
                LogUtils.WriteDebug($"player:{p}");
            }
            return playerList;
        }

        public async static void YuyukoApiPushBattlefieldInfo(Battlefield battlefield)
        {
            string pushStr = battlefield.GetBattlefieldInfoStrForYuyukoApiPush();
            try
            {
                await NetworkUtils.HttpPost("https://dev-proxy.wows.shinoaki.com:7700/upload/wows/game/player", pushStr, "application/json");
            }
            catch
            {

            }
        }
    }
}
