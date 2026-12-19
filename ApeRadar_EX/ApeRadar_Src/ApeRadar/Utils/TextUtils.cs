using ApeRadar.Models;
using ApeRadar.ViewModels;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;

namespace ApeRadar.Utils
{
    static internal class TextUtils
    {
        public static string GenerateGeneralStatisticsOutputText(Battlefield battlefield, bool watchListAvailable = true)
        {
            var settings = Properties.Settings.Default;
            string empty = (string)Application.Current.FindResource("StringNone");
            string delimiter = string.IsNullOrEmpty(settings.OutputTextDelimiter) ? " " : settings.OutputTextDelimiter;
            double low = settings.ApeWinrateThreshold / 100;
            double high = settings.UnicumWinrateThreshold / 100;
            string outputText = settings.OutputTextTemplateGeneralStatistics
                .Replace("{ApeWinrateThreshold}", low.ToString("p1"))
                .Replace("{UnicumWinrateThreshold}", high.ToString("p1"));

            void ApplyTeam(string side, List<Player> players, bool excludeSelf)
            {
                List<string> hidden = new(), below = new(), above = new();
                List<string> positive = new(), negative = new(), flagged = new();
                // Include the local ship in the duplicate check even when excluding its owner from the output.
                var ships = players.ToLookup(p => p.ShipName);
                foreach (Player player in players)
                {
                    if (excludeSelf && player.Relation == "0") continue;
                    bool showName = settings.PlayerNamesVisibility &&
                        (!settings.OutputTextShortMode || ships[player.ShipName].Count() > 1);
                    string entry = showName ? $"{player.ShipName}({player.Name})" : player.ShipName;
                    switch (player.WatchStatus)
                    {
                        case WatchStatus.POSITIVE: positive.Add(entry); break;
                        case WatchStatus.NEGTIVE: negative.Add(entry); break;
                        case WatchStatus.CHEATER: flagged.Add(entry); break;
                    }
                    if (player.IsHidden)
                    {
                        hidden.Add(entry);
                        continue;
                    }
                    if (player.VisibleWinrate(settings.WinrateTypeUsed != 0) is not double winrate) continue;
                    if (winrate <= low && player.Battles >= settings.ApeBattleCountThreshold)
                        below.Add(entry);
                    if (winrate > high && player.Battles >= settings.UnicumBattleCountThreshold)
                        above.Add(entry);
                }

                void ApplyList(string key, List<string> entries, bool available = true)
                {
                    string prefix = "{" + side + key;
                    outputText = outputText.Replace(prefix + "List}", !available ? "—" : entries.Count == 0 ? empty : string.Join(delimiter, entries))
                        .Replace(prefix + "Count}", available ? entries.Count.ToString() : "—");
                }

                ApplyList("Hidden", hidden);
                ApplyList("Ape", below);
                ApplyList("Unicum", above);
                ApplyList("PositiveWatch", positive, watchListAvailable);
                ApplyList("NegtiveWatch", negative, watchListAvailable); // Spelling in existing user templates.
                ApplyList("CheaterWatch", flagged, watchListAvailable);
            }

            ApplyTeam("Ally", battlefield.Allies, settings.OutputTextExcludeSelf);
            ApplyTeam("Enemy", battlefield.Enemies, false);
            outputText = outputText.Replace("{AllyAvgAccountWinrate}", RosterStatistic.Format(battlefield.AllyAvgAccountWinrate, "p2", RosterMetricKind.Winrate));
            outputText = outputText.Replace("{EnemyAvgAccountWinrate}", RosterStatistic.Format(battlefield.EnemyAvgAccountWinrate, "p2", RosterMetricKind.Winrate));
            outputText = outputText.Replace("{AllyAvgWeightedWinrate}", RosterStatistic.Format(battlefield.AllyAvgWeightedWinrate, "p2", RosterMetricKind.Winrate));
            outputText = outputText.Replace("{EnemyAvgWeightedWinrate}", RosterStatistic.Format(battlefield.EnemyAvgWeightedWinrate, "p2", RosterMetricKind.Winrate));
            outputText = outputText.Replace("{AllyAvgBattles}", RosterStatistic.Format(battlefield.AllyAvgBattleCount, "f1"));
            outputText = outputText.Replace("{EnemyAvgBattles}", RosterStatistic.Format(battlefield.EnemyAvgBattleCount, "f1"));
            outputText = outputText.Replace("{AllyAvgPR}", RosterStatistic.Format(battlefield.AllyAvgPR, "f0"));
            outputText = outputText.Replace("{EnemyAvgPR}", RosterStatistic.Format(battlefield.EnemyAvgPR, "f0"));

            return SplitOutputText(outputText);
        }

        internal static string SplitOutputText(string text)
        {
            const int limit = 140;
            if (text.Length <= limit) return text;
            StringBuilder result = new();
            int offset = 0;
            while (text.Length - offset > limit)
            {
                int take = char.IsSurrogatePair(text, offset + limit - 1) ? limit - 1 : limit;
                result.Append(text, offset, take).Append("\n\n");
                offset += take;
            }
            return result.Append(text, offset, text.Length - offset).ToString();
        }

        internal static string PlayerHeading(Player player) =>
            DisplayIdentity($"{player.ClanTag} {player.Name}".Trim(), Properties.Settings.Default.PlayerNamesVisibility);

        internal static string DisplayIdentity(string? value, bool visible) =>
            string.IsNullOrEmpty(value) ? "" : visible ? value : "******";

        public static string GenerateParticularPlayerStatisticsOutputText(Player p)
        {
            string OutputText = Properties.Settings.Default.OutputTextTemplateParticularPlayerStatistics;
            bool showNames = Properties.Settings.Default.PlayerNamesVisibility;
            OutputText = OutputText.Replace("{PlayerName}", DisplayIdentity(p.Name, showNames));
            OutputText = OutputText.Replace("{ShipName}", p.ShipName);
            OutputText = OutputText.Replace("{ClanTag}", DisplayIdentity(p.ClanTag, showNames));

            OutputText = OutputText.Replace("{AccountBattles}", p.VisibleValue(p.Battles)?.ToString() ?? "—");
            OutputText = OutputText.Replace("{ShipBattles}", p.VisibleValue(p.ShipBattles)?.ToString() ?? "—");
            OutputText = OutputText.Replace("{AccountWinrate}", p.VisibleWinrate(false)?.ToString("p2") ?? "—");
            OutputText = OutputText.Replace("{WeightedWinrate}", p.VisibleWinrate(true)?.ToString("p2") ?? "—");
            OutputText = OutputText.Replace("{ShipWinrate}", p.VisibleValue(p.ShipWinrate, winrate: true)?.ToString("p2") ?? "—");
            OutputText = OutputText.Replace("{ShipAvgDmg}", p.VisibleValue(p.ShipAvgDmgPerBattle)?.ToString("f0") ?? "—");
            OutputText = OutputText.Replace("{PR}", p.VisibleValue(p.PR)?.ToString("f0") ?? "—");
            OutputText = OutputText.Replace("{Note}", string.IsNullOrEmpty(p.Note) ? " - " : p.Note);
            return OutputText;
        }
    }
}
