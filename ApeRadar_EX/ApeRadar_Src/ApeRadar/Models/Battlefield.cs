using ApeRadar.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApeRadar.Models
{
    internal class Battlefield
    {
        public string BattleType { get; set; }
        public DateTimeOffset BattleStartTime { get; set; }
        public double AllyAvgAccountWinrate { get; set; }
        public double EnemyAvgAccountWinrate { get; set; }
        public double AllyAvgWeightedWinrate { get; set; }
        public double EnemyAvgWeightedWinrate { get; set; }
        public double AllyAvgBattleCount { get; set; }
        public double EnemyAvgBattleCount { get; set; }
        public double AllyAvgPR { get; set; }
        public double EnemyAvgPR { get; set; }

        public List<Player> Allies { get; set; }
        public List<Player> Enemies { get; set; }

        public string GetBattlefieldInfoStrForYuyukoApiPush()
        {
            string playerList = "";
            foreach (Player p in Allies)
            {
                playerList = $"{playerList}{p.GetPlayerInfoStrForYuyukoApiPush()}, ";
            }
            foreach (Player p in Enemies)
            {
                playerList = $"{playerList}{p.GetPlayerInfoStrForYuyukoApiPush()}, ";
            }
            playerList = playerList.Remove(playerList.Length - 2, 2);
            return $@"{{""battleType"": ""{BattleType}"", ""time"": ""{BattleStartTime.ToUnixTimeMilliseconds()}"", ""infoList"": [{playerList}]}}";
        }

        public Battlefield(string battleType, DateTimeOffset battleStartTime, List<Player> playerList)
        {
            BattleType = battleType;
            BattleStartTime = battleStartTime;

            var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            foreach (Player player in playerList)
            {
                player.ShipName = ShipInfoUtils.GetShipNameByID(player.ShipID, language);
                player.ShipType = ShipInfoUtils.TryGetShipTypeByID(player.ShipID, "Unknown");
                player.ShipTier = ShipInfoUtils.GetShipTierByID(player.ShipID);
            }

            bool weighted = Properties.Settings.Default.WinrateTypeUsed != 0;
            var teams = playerList.ToLookup(p => p.Relation is "0" or "1");
            Allies = PlayerOrder.Sort(teams[true], p => p, 0, weighted).ToList();
            Enemies = PlayerOrder.Sort(teams[false], p => p, 0, weighted).ToList();
            CalculateAverages();
        }

        // The settings preview supplies named ships and teams without querying the ship catalog.
        internal Battlefield(List<Player> allies, List<Player> enemies)
        {
            BattleType = "";
            Allies = allies;
            Enemies = enemies;
            CalculateAverages();
        }

        private void CalculateAverages()
        {
            // Each metric has its own sample. Zero is a result, -1 denotes missing data.
            AllyAvgAccountWinrate = Allies.Average(p => p.VisibleWinrate(false)) ?? -1;
            EnemyAvgAccountWinrate = Enemies.Average(p => p.VisibleWinrate(false)) ?? -1;
            AllyAvgWeightedWinrate = Allies.Average(p => p.VisibleWinrate(true)) ?? -1;
            EnemyAvgWeightedWinrate = Enemies.Average(p => p.VisibleWinrate(true)) ?? -1;
            AllyAvgBattleCount = Allies.Average(p => p.VisibleValue(p.Battles)) ?? -1;
            EnemyAvgBattleCount = Enemies.Average(p => p.VisibleValue(p.Battles)) ?? -1;
            AllyAvgPR = Allies.Average(p => p.VisibleValue(p.PR)) ?? -1;
            EnemyAvgPR = Enemies.Average(p => p.VisibleValue(p.PR)) ?? -1;
        }
    }
}
