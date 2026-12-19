using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ApeRadar.History
{
    internal sealed class SessionAnalysisService : ISessionAnalysisService
    {
        private readonly IHistoryAnalysisService historyAnalysis;

        public SessionAnalysisService(IHistoryAnalysisService historyAnalysis) => this.historyAnalysis = historyAnalysis;

        public SessionSummary CalculateSession(BattleSession session, IReadOnlyList<BattleRecord> battles, IReadOnlyDictionary<long, BattleAdvancedMetrics> advancedMetrics, bool includeExperimental = false)
        {
            HistorySummary basic = historyAnalysis.CalculateSummary(battles);
            List<BattleAdvancedMetrics> metrics = battles.Where(x => advancedMetrics.ContainsKey(x.Id)).Select(x => advancedMetrics[x.Id]).ToList();
            List<BattleAdvancedMetrics> survival = metrics.Where(x => x.Survived.HasValue && Available(x.SurvivalAvailability, includeExperimental)).ToList();
            List<BattleAdvancedMetrics> potential = metrics.Where(x => x.PotentialDamage.HasValue && Available(x.PotentialDamageAvailability, includeExperimental)).ToList();
            List<BattleAdvancedMetrics> spotting = metrics.Where(x => x.SpottingDamage.HasValue && Available(x.SpottingDamageAvailability, includeExperimental)).ToList();
            List<BattleAdvancedMetrics> taken = metrics.Where(x => x.DamageTaken.HasValue && Available(x.DamageTakenAvailability, includeExperimental)).ToList();
            List<double> damagePerMinute = CalculatePerBattle(battles, advancedMetrics, DamagePerMinute, includeExperimental);
            List<double> tradeRatios = CalculatePerBattle(battles, advancedMetrics, TradeRatio, includeExperimental);

            HistorySummary combined = new()
            {
                RecordedBattles = basic.RecordedBattles,
                EffectiveBattles = basic.EffectiveBattles,
                ResultSampleCount = basic.ResultSampleCount,
                DamageSampleCount = basic.DamageSampleCount,
                PrSampleCount = basic.PrSampleCount,
                Winrate = basic.Winrate,
                AverageDamage = basic.AverageDamage,
                AverageDamageRating = basic.AverageDamageRating,
                AverageFrags = basic.AverageFrags,
                AverageFragsRating = basic.AverageFragsRating,
                AveragePr = basic.AveragePr,
                CompletenessRate = basic.CompletenessRate,
                SurvivalRate = survival.Count > 0 ? survival.Count(x => x.Survived == true) / (double)survival.Count : null,
                AverageSurvivalSeconds = Average(survival.Select(x => CalibratedSeconds(x.SurvivalSeconds, x.SurvivalTimeSource))),
                AveragePotentialDamage = Average(potential.Select(x => x.PotentialDamage.HasValue ? (double?)x.PotentialDamage.Value : null)),
                AverageSpottingDamage = Average(spotting.Select(x => (double?)x.SpottingDamage)),
                AverageDamageTaken = Average(taken.Select(x => x.DamageTaken.HasValue ? (double?)x.DamageTaken.Value : null)),
                AverageDamagePerMinute = damagePerMinute.Count > 0 ? damagePerMinute.Average() : null,
                AverageTradeRatio = tradeRatios.Count > 0 ? tradeRatios.Average() : null,
                SurvivalSampleCount = survival.Count,
                PotentialDamageSampleCount = potential.Count,
                SpottingDamageSampleCount = spotting.Count,
                DamageTakenSampleCount = taken.Count
            };
            return new SessionSummary
            {
                Session = session,
                Metrics = combined,
                PendingBattles = battles.Count(x => x.Completeness == BattleCompleteness.Pending),
                Battles = battles
            };
        }

        public IReadOnlyList<HistoryTrendPoint> CalculateAdvancedTrend(IReadOnlyList<BattleRecord> battles, IReadOnlyDictionary<long, BattleAdvancedMetrics> advancedMetrics, string metric, int rollingWindow, bool includeExperimental, CancellationToken cancellationToken = default)
        {
            List<BattleRecord> ordered = battles.OrderBy(x => x.StartedAt).Where(x => x.BattleCount == 1).ToList();
            List<HistoryTrendPoint> result = new();
            for (int i = 0; i < ordered.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!advancedMetrics.TryGetValue(ordered[i].Id,out BattleAdvancedMetrics? current) ||
                    !MetricValue(ordered[i],current,metric,includeExperimental).HasValue) continue;
                int first = rollingWindow <= 0 ? 0 : Math.Max(0, i - rollingWindow + 1);
                List<double> values = new();
                for (int j = first; j <= i; j++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    BattleRecord battle = ordered[j];
                    if (!advancedMetrics.TryGetValue(battle.Id, out BattleAdvancedMetrics? advanced)) continue;
                    double? value = MetricValue(battle, advanced, metric, includeExperimental);
                    if (value.HasValue) values.Add(value.Value);
                }
                if (values.Count == 0) continue;
                BattleRecord point = ordered[i];
                result.Add(new HistoryTrendPoint
                {
                    Index = result.Count,
                    BattleId = point.Id,
                    StartedAt = point.StartedAt,
                    Label = $"{point.StartedAt.ToLocalTime():MM-dd HH:mm} · {point.ShipName}",
                    ShipName = point.ShipName,
                    ShipType = point.ShipType,
                    Value = values.Average()
                });
            }
            return result;
        }

        internal static double? MetricValue(BattleRecord battle, BattleAdvancedMetrics advanced, string metric, bool includeExperimental) => metric switch
        {
            "Survival" when Available(advanced.SurvivalAvailability, includeExperimental) && advanced.Survived.HasValue => advanced.Survived.Value ? 1 : 0,
            "SurvivalTime" when Available(advanced.SurvivalAvailability, includeExperimental) && advanced.Survived.HasValue => CalibratedSeconds(advanced.SurvivalSeconds, advanced.SurvivalTimeSource),
            "PotentialDamage" when Available(advanced.PotentialDamageAvailability, includeExperimental) => advanced.PotentialDamage,
            "SpottingDamage" when Available(advanced.SpottingDamageAvailability, includeExperimental) => advanced.SpottingDamage,
            "DamageTaken" when Available(advanced.DamageTakenAvailability, includeExperimental) => advanced.DamageTaken,
            "DamagePerMinute" => DamagePerMinute(battle, advanced, includeExperimental),
            "TradeRatio" => TradeRatio(battle, advanced, includeExperimental),
            _ => null
        };

        private static bool Available(MetricAvailability availability, bool includeExperimental) =>
            availability == MetricAvailability.Stable || includeExperimental && availability == MetricAvailability.Experimental;

        private static double? DamagePerMinute(BattleRecord battle, BattleAdvancedMetrics advanced, bool includeExperimental = true)
        {
            // Partial damage and a full time window measure different portions of
            // a battle. Only combine a complete single-battle numerator with a
            // calibrated denominator and a known survival outcome.
            if (battle.Completeness != BattleCompleteness.Complete || battle.BattleCount != 1 ||
                !battle.Damage.HasValue || battle.Damage.Value < 0 || !advanced.Survived.HasValue ||
                !Available(advanced.SurvivalAvailability, includeExperimental)) return null;
            double? activeSeconds = advanced.Survived.Value
                ? CalibratedSeconds(advanced.BattleDurationSeconds, advanced.BattleDurationSource)
                : CalibratedSeconds(advanced.SurvivalSeconds, advanced.SurvivalTimeSource);
            if (!(activeSeconds > 0)) return null;
            double value = battle.Damage.Value / (activeSeconds.Value / 60d);
            return double.IsFinite(value) ? value : null;
        }

        private static double? CalibratedSeconds(double? seconds, ReplayTimingSource source) =>
            source is (ReplayTimingSource.BattleResults or ReplayTimingSource.BattleClock) &&
            seconds.HasValue && double.IsFinite(seconds.Value) && seconds.Value >= 0 && seconds.Value <= 3600
                ? seconds : null;

        private static double? TradeRatio(BattleRecord battle, BattleAdvancedMetrics advanced, bool includeExperimental = true)
        {
            if (!battle.Damage.HasValue || !Available(advanced.DamageTakenAvailability, includeExperimental) || !advanced.DamageTaken.HasValue || advanced.DamageTaken.Value <= 0) return null;
            return battle.Damage.Value / (double)advanced.DamageTaken.Value;
        }

        private static List<double> CalculatePerBattle(IReadOnlyList<BattleRecord> battles, IReadOnlyDictionary<long, BattleAdvancedMetrics> metrics, Func<BattleRecord, BattleAdvancedMetrics, bool, double?> selector, bool includeExperimental) =>
            battles.Where(x => x.BattleCount == 1 && metrics.ContainsKey(x.Id))
                .Select(x => selector(x, metrics[x.Id], includeExperimental)).Where(x => x.HasValue).Select(x => x!.Value).ToList();

        private static double? Average(IEnumerable<double?> values)
        {
            double[] known = values.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
            return known.Length == 0 ? null : known.Average();
        }
    }

    internal sealed class ImprovementInsightService : IImprovementInsightService
    {
        private const int CurrentMinimum = 5;
        private const int BaselineMinimum = 20;
        private readonly IHistoryAnalysisService historyAnalysis;

        public ImprovementInsightService(IHistoryAnalysisService historyAnalysis) => this.historyAnalysis = historyAnalysis;

        internal static string[] ComparisonShips(IEnumerable<BattleRecord> battles) =>
            battles.Where(IsSingleBattle).GroupBy(x => x.ShipId).Where(group => group.Count() >= CurrentMinimum)
                .Select(group => group.Key).ToArray();

        private static bool IsSingleBattle(BattleRecord row) => !string.IsNullOrWhiteSpace(row.ShipId)
            && row.BattleCount == 1 && row.Source != BattleMetricSource.ApiMerged;

        public IReadOnlyList<ImprovementInsight> CreateInsights(
            IReadOnlyList<BattleRecord> currentBattles,
            IReadOnlyDictionary<long, BattleAdvancedMetrics> currentAdvanced,
            IReadOnlyList<BattleRecord> baselineBattles,
            IReadOnlyDictionary<long, BattleAdvancedMetrics> baselineAdvanced,
            bool includeExperimental)
        {
            List<ImprovementInsight> result = new();
            var currentIds = currentBattles.Select(x => x.Id).ToHashSet();
            var previousShips = baselineBattles.Where(x => IsSingleBattle(x) && !currentIds.Contains(x.Id)).ToLookup(x => x.ShipId);
            foreach (var shipGroup in currentBattles.Where(IsSingleBattle).GroupBy(x => x.ShipId))
            {
                List<BattleRecord> current = shipGroup.ToList();
                List<BattleRecord> baseline = previousShips[shipGroup.Key].ToList();
                if (current.Count < CurrentMinimum || baseline.Count < BaselineMinimum) continue;

                HistorySummary now = historyAnalysis.CalculateSummary(current);
                HistorySummary earlier = historyAnalysis.CalculateSummary(baseline);
                Add(result, current[0].ShipName, "Damage", now.AverageDamage, earlier.AverageDamage, now.DamageSampleCount, earlier.DamageSampleCount);
                Add(result, current[0].ShipName, "PR", now.AveragePr, earlier.AveragePr, now.PrSampleCount, earlier.PrSampleCount);
                AddAdvanced(result, shipGroup.First().ShipName, "Survival", current, currentAdvanced, baseline, baselineAdvanced, includeExperimental);
                AddAdvanced(result, shipGroup.First().ShipName, "PotentialDamage", current, currentAdvanced, baseline, baselineAdvanced, includeExperimental);
                AddAdvanced(result, shipGroup.First().ShipName, "DamagePerMinute", current, currentAdvanced, baseline, baselineAdvanced, includeExperimental);
                AddAdvanced(result, shipGroup.First().ShipName, "TradeRatio", current, currentAdvanced, baseline, baselineAdvanced, includeExperimental);
            }
            return result;
        }

        private static void AddAdvanced(List<ImprovementInsight> target, string shipName, string metric, IReadOnlyList<BattleRecord> current,
            IReadOnlyDictionary<long, BattleAdvancedMetrics> currentAdvanced, IReadOnlyList<BattleRecord> baseline,
            IReadOnlyDictionary<long, BattleAdvancedMetrics> baselineAdvanced, bool includeExperimental)
        {
            double[] currentValues = Values(current, currentAdvanced, metric, includeExperimental);
            double[] baselineValues = Values(baseline, baselineAdvanced, metric, includeExperimental);
            if (currentValues.Length < CurrentMinimum || baselineValues.Length < BaselineMinimum) return;
            Add(target, shipName, metric, currentValues.Average(), baselineValues.Average(), currentValues.Length, baselineValues.Length);
        }

        private static double[] Values(IReadOnlyList<BattleRecord> battles, IReadOnlyDictionary<long, BattleAdvancedMetrics> metrics, string metric, bool includeExperimental) =>
            battles.Where(x => metrics.ContainsKey(x.Id)).Select(x => SessionAnalysisService.MetricValue(x, metrics[x.Id], metric, includeExperimental))
                .Where(x => x.HasValue).Select(x => x!.Value).ToArray();

        private static void Add(List<ImprovementInsight> target, string shipName, string metric, double? current, double? baseline, int currentCount, int baselineCount)
        {
            if (currentCount < CurrentMinimum || baselineCount < BaselineMinimum ||
                current is not double a || baseline is not double b || !double.IsFinite(a) || !double.IsFinite(b)) return;
            target.Add(new ImprovementInsight
            {
                ShipName = shipName, Metric = metric, CurrentValue = a, BaselineValue = b,
                CurrentSampleCount = currentCount, BaselineSampleCount = baselineCount
            });
        }
    }
}
