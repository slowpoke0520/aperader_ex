using ApeRadar.Models;
using ApeRadar.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace ApeRadar.Services
{
    internal static class DashboardPresentationService
    {
        internal static List<DashboardPlayerRowViewModel> CreateRows(
            IEnumerable<Player> players, RosterPresentationOptions options, DashboardRosterContext context, bool completed) =>
            players.Select(player => new DashboardPlayerRowViewModel(
                RosterPresentationService.CreateRow(player, options), context, completed)).ToList();

        internal static DashboardSummary BuildSummary(
            IReadOnlyList<DashboardPlayerRowViewModel> allies,
            IReadOnlyList<DashboardPlayerRowViewModel> enemies,
            DashboardRosterContext context)
        {
            DashboardTeamSummary ally = BuildTeamSummary(allies, context);
            DashboardTeamSummary enemy = BuildTeamSummary(enemies, context);
            return new(context, ally, enemy)
            {
                Carrier = BuildShipClass(Text("DashboardShipClassCarrier", "Carrier"), "AirCarrier", allies, enemies),
                Destroyer = BuildShipClass(Text("DashboardShipClassDestroyer", "Destroyer"), "Destroyer", allies, enemies)
            };
        }

        private static DashboardTeamSummary BuildTeamSummary(IReadOnlyList<DashboardPlayerRowViewModel> rows, DashboardRosterContext context)
        {
            DashboardPlayerRowViewModel[] contextValid = rows.Where(row => row.HasContextWinrate).ToArray();
            DashboardPlayerRowViewModel[] contextPrValid = rows.Where(row => row.HasContextPr).ToArray();
            DashboardPlayerRowViewModel[] shipValid = rows.Where(row => row.HasValidShip).ToArray();
            DashboardPlayerRowViewModel[] shipPrValid = rows.Where(row => row.HasShipPr).ToArray();
            return new()
            {
                TeamSize = rows.Count,
                HiddenPlayerCount = rows.Count(row => row.Player.IsHidden),
                ContextValidCount = contextValid.Length,
                ShipValidCount = shipValid.Length,
                ContextPrValidCount = contextPrValid.Length,
                ShipPrValidCount = shipPrValid.Length,
                ShipLowSampleCount = rows.Count(row => row.IsShipLowSample),
                ContextWinrate = Average(contextValid, row => context == DashboardRosterContext.Account ? row.Player.AccountWinrate : row.Player.TierWinrate),
                ContextPr = Average(contextPrValid, row => context == DashboardRosterContext.Account ? row.Player.PR : row.Player.TierPR),
                ShipWinrate = Average(shipValid, row => row.Player.ShipWinrate),
                ShipPr = Average(shipPrValid, row => row.Player.ShipPR)
            };
        }

        private static DashboardShipClassMatchup BuildShipClass(
            string name,
            string shipType,
            IReadOnlyList<DashboardPlayerRowViewModel> allies,
            IReadOnlyList<DashboardPlayerRowViewModel> enemies)
        {
            DashboardPlayerRowViewModel[] allyClass = allies.Where(row => string.Equals(row.Player.ShipType, shipType, StringComparison.OrdinalIgnoreCase)).ToArray();
            DashboardPlayerRowViewModel[] enemyClass = enemies.Where(row => string.Equals(row.Player.ShipType, shipType, StringComparison.OrdinalIgnoreCase)).ToArray();
            DashboardPlayerRowViewModel[] allyValid = allyClass.Where(row => row.HasValidShip).ToArray();
            DashboardPlayerRowViewModel[] enemyValid = enemyClass.Where(row => row.HasValidShip).ToArray();
            return new()
            {
                Name = name,
                AllyCount = allyClass.Length,
                EnemyCount = enemyClass.Length,
                Winrate = DashboardComparisonMetric.Percentage(
                    Average(allyValid, row => row.Player.ShipWinrate),
                    Average(enemyValid, row => row.Player.ShipWinrate),
                    Text("DashboardMetricShipWinrate", "Ship win rate")).WithCoverage(allyValid.Length, allyClass.Length, enemyValid.Length, enemyClass.Length),
                Pr = DashboardComparisonMetric.Integer(
                    Average(allyClass.Where(row => row.HasShipPr).ToArray(), row => row.Player.ShipPR),
                    Average(enemyClass.Where(row => row.HasShipPr).ToArray(), row => row.Player.ShipPR),
                    Text("DashboardMetricShipPr", "Ship PR")).WithCoverage(allyClass.Count(row => row.HasShipPr), allyClass.Length, enemyClass.Count(row => row.HasShipPr), enemyClass.Length)
            };
        }

        private static double? Average<T>(IReadOnlyCollection<T> values, Func<T, double> selector) =>
            values.Count == 0 ? null : values.Average(selector);

        private static string Text(string resourceKey, string fallback) =>
            Application.Current?.TryFindResource(resourceKey) as string ?? fallback;
    }
}
