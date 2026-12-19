using ApeRadar.Models;
using LiveChartsCore.Defaults;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApeRadar.Utils
{
    internal sealed record WinratePoint(Player Player, double Winrate, double Position);

    internal sealed class WinratePlot
    {
        internal WinratePoint[] Allies { get; }
        internal WinratePoint[] Enemies { get; }
        internal bool IsLine { get; }
        internal List<(double Start, double End)> Sections { get; } = new();

        internal WinratePlot(Battlefield battle, int mode, bool weighted)
        {
            IsLine = mode is 4 or 5;
            var allies = PlayerOrder.Sort(battle.Allies, p => p, mode, weighted).ToArray();
            var enemies = PlayerOrder.Sort(battle.Enemies, p => p, mode, weighted).ToArray();
            int slots = Math.Max(allies.Length, enemies.Length);
            Allies = Points(allies);
            Enemies = Points(enemies);

            WinratePoint[] Points(Player[] team)
            {
                // Columns keep empty slots within a group. Lines align the two teams by rank.
                var points = new List<WinratePoint>();
                for (int i = 0; i < team.Length; i++)
                    if (team[i].VisibleWinrate(weighted) is double value)
                        points.Add(new(team[i], value, i));

                if (!IsLine) return points.ToArray();
                double span = slots - 1;
                return points.Select((p, rank) => p with
                {
                    Position = points.Count == 1 ? span / 2 : rank * span / (points.Count - 1)
                }).ToArray();
            }

            if (IsLine || Allies.Length + Enemies.Length == 0 ||
                allies.Length != 0 && enemies.Length != 0 && allies.Length != enemies.Length)
                return;

            bool Boundary(Player[] team, int i) => team.Length > 0 &&
                ((mode != 3 && team[i - 1].ShipType != team[i].ShipType) ||
                 (mode != 2 && team[i - 1].ShipTier != team[i].ShipTier));

            double start = -0.5;
            for (int i = 1; i < slots; i++)
            {
                if (!Boundary(allies, i) && !Boundary(enemies, i)) continue;
                Sections.Add((start, i - 0.5));
                start = i - 0.5;
            }
            if (Sections.Count > 0) Sections.Add((start, slots - 0.5));
        }

        internal (ObservablePoint[] Allies, ObservablePoint[] Enemies) Density()
        {
            const double sigma = 0.025;
            const int steps = 100;
            var values = Allies.Concat(Enemies).Select(p => p.Winrate).ToArray();
            if (values.Length == 0) return (Array.Empty<ObservablePoint>(), Array.Empty<ObservablePoint>());
            double low = values.Min(), high = values.Max();
            double padding = Math.Max(3 * sigma, (high - low) * 0.3);
            double start = Math.Max(0, low - padding), end = Math.Min(1, high + padding);
            return (Sample(Allies), Sample(Enemies));

            // Gaussian KDE, based on https://gist.github.com/ksandric/e91860143f1dd378645c01d518ddf013
            ObservablePoint[] Sample(WinratePoint[] team)
            {
                if (team.Length == 0) return Array.Empty<ObservablePoint>();
                double scale = 1 / (team.Length * sigma * Math.Sqrt(2 * Math.PI));
                var result = new ObservablePoint[steps];
                for (int i = 0; i < steps; i++)
                {
                    double x = start + (end - start) * i / (steps - 1);
                    double sum = 0;
                    foreach (var point in team)
                    {
                        double z = (point.Winrate - x) / sigma;
                        sum += Math.Exp(-0.5 * z * z);
                    }
                    result[i] = new ObservablePoint(x, sum * scale);
                }
                return result;
            }
        }
    }
}
