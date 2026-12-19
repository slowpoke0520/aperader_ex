using ApeRadar.History;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApeRadar.ViewModels
{
    internal sealed class EncounterProfile
    {
        public string PlayerKey => Battles[0].PlayerKey;
        public string Name => names.FirstOrDefault() ?? PlayerKey;
        public string PreviousNames => string.Join(" · ", names.Skip(1));
        public int Total => Battles.Count;
        public int Allies { get; }
        public int Opponents => Total - Allies;
        public int KnownAllies { get; }
        public int AllyWins { get; }
        public int KnownOpponents { get; }
        public int OpponentWins { get; }
        public DateTimeOffset First => Battles[^1].StartedAt.ToLocalTime();
        public DateTimeOffset Last => Battles[0].StartedAt.ToLocalTime();
        public IReadOnlyList<PlayerEncounter> Battles { get; }
        private readonly string[] names;

        private EncounterProfile(IEnumerable<PlayerEncounter> encounters)
        {
            Battles = encounters.OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.BattleId)
                .DistinctBy(x => x.BattleId).ToArray();
            names = Battles.Select(x => x.PlayerName).Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (PlayerEncounter battle in Battles)
            {
                if (battle.Relation == "1")
                {
                    Allies++;
                    if (battle.Won.HasValue) KnownAllies++;
                    if (battle.Won == true) AllyWins++;
                }
                else
                {
                    if (battle.Won.HasValue) KnownOpponents++;
                    if (battle.Won == true) OpponentWins++;
                }
            }
        }

        public bool Matches(string text) => PlayerKey.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            names.Any(name => name.Contains(text, StringComparison.OrdinalIgnoreCase));

        public static IReadOnlyList<EncounterProfile> Build(IEnumerable<PlayerEncounter> rows) =>
            rows.Where(r => r.Relation is "1" or "2")
                .GroupBy(r => r.PlayerKey, StringComparer.Ordinal)
                .Select(group => new EncounterProfile(group))
                .OrderByDescending(p => p.Total).ThenByDescending(p => p.Last)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
