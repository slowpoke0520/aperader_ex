using System;
using System.Collections.Generic;
using System.Linq;

namespace ApeRadar.Models
{
    // Saved modes 0–5 are shared by the roster and charts. The roster also supports 6–7.
    internal static class PlayerOrder
    {
        internal static IOrderedEnumerable<T> Sort<T>(IEnumerable<T> rows, Func<T, Player> player, int mode, bool weighted)
        {
            string Type(T row) => player(row).ShipType;
            int Tier(T row) => player(row).ShipTier;
            double? Rate(T row) => player(row).VisibleWinrate(weighted);
            double? Battles(T row)
            {
                Player p = player(row);
                return p.VisibleValue(p.Battles);
            }

            // OrderBy is stable on ties. Unknown values follow the valid ones in both directions.
            return mode switch
            {
                1 => rows.OrderByDescending(Tier).ThenBy(Type).ThenByDescending(Rate),
                2 => rows.OrderBy(Type).ThenByDescending(Rate),
                3 => rows.OrderByDescending(Tier).ThenByDescending(Rate),
                4 => rows.OrderByDescending(Rate),
                5 => rows.OrderBy(row => Rate(row) ?? double.PositiveInfinity),
                6 => rows.OrderByDescending(Battles),
                7 => rows.OrderBy(row => Battles(row) ?? double.PositiveInfinity),
                _ => rows.OrderBy(Type).ThenByDescending(Tier).ThenByDescending(Rate)
            };
        }
    }
}
