using ApeRadar.Models;
using System;
using System.Collections.Generic;

namespace ApeRadar.History
{
    internal enum BattleMetricSource { ReplayExact, ReplayDerived, ApiExact, ApiMerged, MetadataOnly }
    internal enum BattleResult { Win, Loss, Draw, UnknownNonWin, Unknown }
    internal enum BattleCompleteness { Complete, Partial, Pending, Unsupported, Failed }
    internal enum ReplayParseStatus { Parsed, Partial, Unsupported, Invalid, Pending }
    internal enum MetricAvailability { Unavailable, Stable, Experimental }
    internal enum ReplayTimingSource { Unknown = 0, BattleResults = 1, BattleClock = 2 }
    internal enum DamageDirection { Dealt = 0, Received = 1, Spotting = 2 }
    internal enum DamageCategory { Unknown, Artillery, Secondary, Torpedo, Fire, Flooding, Bomb, Aircraft, DepthCharge, Other }

    internal sealed class BattleRecord
    {
        public long Id { get; set; }
        public long? SessionId { get; set; }
        public string BattleKey { get; set; } = "";
        public DateTimeOffset StartedAt { get; set; }
        public string Server { get; set; } = "";
        public string Mode { get; set; } = "";
        public string MapName { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string AccountName { get; set; } = "";
        public string ShipId { get; set; } = "";
        public string ShipName { get; set; } = "";
        public string ShipType { get; set; } = "";
        public string RosterSignature { get; set; } = "";
        public BattleResult Result { get; set; } = BattleResult.Unknown;
        public double? WinCount { get; set; }
        public long? Damage { get; set; }
        public double? Frags { get; set; }
        public int BattleCount { get; set; } = 1;
        public BattleMetricSource Source { get; set; } = BattleMetricSource.MetadataOnly;
        public BattleCompleteness Completeness { get; set; } = BattleCompleteness.Pending;
        public string? ReplayHash { get; set; }
        public string? ReplayVersion { get; set; }
        public string? StatusMessage { get; set; }
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    }

    internal sealed class BattleSession
    {
        public long Id { get; set; }
        public string Server { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string AccountName { get; set; } = "";
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset EndedAt { get; set; }
        public bool IsManual { get; set; }
        public int BattleCount { get; set; }
    }

    internal sealed class BattleAdvancedMetrics
    {
        internal string TimingReplayHash { get; set; } = "";
        internal string SpottingReplayHash { get; set; } = "";
        internal string PotentialReplayHash { get; set; } = "";
        public long BattleId { get; set; }
        public double? BattleDurationSeconds { get; set; }
        public bool? Survived { get; set; }
        public double? SurvivalSeconds { get; set; }
        public ReplayTimingSource BattleDurationSource { get; set; }
        public ReplayTimingSource SurvivalTimeSource { get; set; }
        public long? PotentialDamage { get; set; }
        public long? SpottingDamage { get; set; }
        public long? DamageTaken { get; set; }
        public MetricAvailability SurvivalAvailability { get; set; }
        public MetricAvailability PotentialDamageAvailability { get; set; }
        public MetricAvailability SpottingDamageAvailability { get; set; }
        public MetricAvailability DamageTakenAvailability { get; set; }
        public string ParserSchemaVersion { get; set; } = "";
    }

    internal sealed class BattleDamageBreakdown
    {
        public long BattleId { get; set; }
        public DamageDirection Direction { get; set; }
        public int RawTypeCode { get; set; }
        public DamageCategory Category { get; set; }
        public long Damage { get; set; }
        public MetricAvailability Availability { get; set; }
    }

    internal sealed class BattleReview
    {
        public long BattleId { get; set; }
        public bool IsFavorite { get; set; }
        public List<string> Tags { get; set; } = new();
        public string Note { get; set; } = "";
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    }

    internal sealed record PlayerEncounter(long BattleId, string PlayerKey, string PlayerName, string Relation,
        DateTimeOffset StartedAt, string ShipName, string MyShipName, string MapName, BattleResult Result, bool? Won)
    {
        internal static bool ValidId(string? value) => long.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out long id) && id > 0;

        internal static bool ValidPlayer(string key, string id)
        {
            int split = key.IndexOf(':');
            return split > 0 && ValidId(id) && key[(split + 1)..] == id &&
                Enum.TryParse(key[..split], out Server server) && server != Server.AUTO &&
                Enum.IsDefined(server) && ServerExt.GetNameByServer(server) == key[..split];
        }
    }

    internal sealed class BattlePlayerRecord
    {
        public string PlayerKey { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string AccountName { get; set; } = "";
        public string Relation { get; set; } = "";
        public string ShipId { get; set; } = "";
        public string ShipName { get; set; } = "";
        public string ShipType { get; set; } = "";
        public int ShipTier { get; set; }
        public bool IsHidden { get; set; }
        public bool IsDataStale { get; set; }
        public double? AccountBattles { get; set; }
        public double? AccountWinrate { get; set; }
        public double? AccountPr { get; set; }
        public double? ShipBattles { get; set; }
        public double? ShipWinrate { get; set; }
        public double? ShipPr { get; set; }

        public static BattlePlayerRecord FromPlayer(Player player)
        {
            string server = ServerExt.GetNameByServer(player.Server);
            string identity = player.ID != "-1" ? player.ID : $"name:{player.Name.ToLowerInvariant()}";
            return new BattlePlayerRecord
            {
                PlayerKey = $"{server}:{identity}", AccountId = player.ID, AccountName = player.Name,
                Relation = player.Relation, ShipId = player.ShipID, ShipName = player.ShipName,
                ShipType = player.ShipType, ShipTier = player.ShipTier, IsHidden = player.IsHidden,
                IsDataStale = player.IsDataStale, AccountBattles = ValueOrNull(player.Battles),
                AccountWinrate = ValueOrNull(player.AccountWinrate), AccountPr = ValueOrNull(player.PR),
                ShipBattles = ValueOrNull(player.ShipBattles), ShipWinrate = ValueOrNull(player.ShipWinrate),
                ShipPr = ValueOrNull(player.ShipPR)
            };
        }

        private static double? ValueOrNull(double value) => value < 0 ? null : value;
    }

    internal sealed class ShipStatSnapshot
    {
        public long Id { get; set; }
        public long BattleId { get; set; }
        public DateTimeOffset CapturedAt { get; set; }
        public string Provider { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string ShipId { get; set; } = "";
        public double Battles { get; set; }
        public double Wins { get; set; }
        public double? Losses { get; set; }
        public double Damage { get; set; }
        public double Frags { get; set; }
    }

    internal readonly record struct PendingCheckSummary(
        int Updated = 0, int Waiting = 0, int Failed = 0, int MissingSnapshot = 0, bool Busy = false);

    internal sealed class PendingResultCheck
    {
        public long BattleId { get; set; }
        public int Attempt { get; set; }
        public DateTimeOffset NextAttemptAt { get; set; }
        public string LastError { get; set; } = "";
    }

    internal sealed class ReplayParseResult
    {
        public string Server { get; set; } = "";
        public string AccountId { get; set; } = "";
        public ReplayParseStatus Status { get; init; }
        public string FileHash { get; init; } = "";
        public string GameVersion { get; init; } = "";
        public string ParserVersion { get; init; } = "";
        public string BattleKey { get; init; } = "";
        public DateTimeOffset? StartedAt { get; init; }
        public string Mode { get; init; } = "";
        public string MapName { get; init; } = "";
        public string AccountName { get; init; } = "";
        public string ShipId { get; init; } = "";
        public string RosterSignature { get; init; } = "";
        public BattleResult Result { get; init; } = BattleResult.Unknown;
        public long? Damage { get; init; }
        public double? Frags { get; init; }
        public BattleMetricSource Source { get; init; } = BattleMetricSource.MetadataOnly;
        public string ErrorCode { get; init; } = "";
        public string ErrorMessage { get; init; } = "";
        public bool ExitedAfterDeath { get; init; }
        public BattleAdvancedMetrics AdvancedMetrics { get; init; } = new();
        public IReadOnlyList<BattleDamageBreakdown> DamageBreakdowns { get; init; } = Array.Empty<BattleDamageBreakdown>();
        public bool HasCompleteMetrics => Status == ReplayParseStatus.Parsed && Damage.HasValue && Frags.HasValue && Result != BattleResult.Unknown;
    }

    internal sealed record HistoryQuery
    {
        public string? Server { get; init; }
        public string? AccountId { get; init; }
        public string? ShipId { get; init; }
        public IReadOnlyList<string>? MatchingShipIds { get; init; }
        public DateTimeOffset? From { get; init; }
        public DateTimeOffset? To { get; init; }
        public int? Limit { get; init; }
        public int Offset { get; init; }
        public bool Descending { get; init; }
        public bool SingleBattlesOnly { get; init; }
        public bool FavoritesOnly { get; init; }
    }

    internal sealed class ApiBattleInterval
    {
        public string IntervalKey { get; init; } = "";
        public string Server { get; init; } = "";
        public string AccountId { get; init; } = "";
        public string AccountName { get; init; } = "";
        public string ShipId { get; init; } = "";
        public string ShipName { get; init; } = "";
        public DateTimeOffset From { get; init; }
        public DateTimeOffset To { get; init; }
        public int BattleCount { get; init; }
        public double? Wins { get; init; }
        public long? Damage { get; init; }
        public double? Frags { get; init; }
        public bool HasCounterBounds { get; init; }
    }

    internal sealed class HistoryFilterOption
    {
        public string Value { get; init; } = "";
        public string Display { get; init; } = "";
        public string ShipType { get; init; } = "";
    }

    internal sealed class HistorySummary
    {
        public int RecordedBattles { get; init; }
        public int EffectiveBattles { get; init; }
        public int ResultSampleCount { get; init; }
        public int DamageSampleCount { get; init; }
        public int PrSampleCount { get; init; }
        public double? Winrate { get; init; }
        public double? AverageDamage { get; init; }
        public double? AverageDamageRating { get; init; }
        public double? AverageFrags { get; init; }
        public double? AverageFragsRating { get; init; }
        public double? AveragePr { get; init; }
        public double CompletenessRate { get; init; }
        public double? SurvivalRate { get; init; }
        public double? AverageSurvivalSeconds { get; init; }
        public double? AveragePotentialDamage { get; init; }
        public double? AverageSpottingDamage { get; init; }
        public double? AverageDamageTaken { get; init; }
        public double? AverageDamagePerMinute { get; init; }
        public double? AverageTradeRatio { get; init; }
        public int SurvivalSampleCount { get; init; }
        public int PotentialDamageSampleCount { get; init; }
        public int SpottingDamageSampleCount { get; init; }
        public int DamageTakenSampleCount { get; init; }
    }

    internal sealed class SessionSummary
    {
        public BattleSession Session { get; init; } = new();
        public HistorySummary Metrics { get; init; } = new();
        public int PendingBattles { get; init; }
        public IReadOnlyList<BattleRecord> Battles { get; init; } = Array.Empty<BattleRecord>();
    }

    internal enum ImprovementInsightKind { Positive, Attention, Information }

    internal sealed class ImprovementInsight
    {
        public string ShipName { get; init; } = "";
        public string Metric { get; init; } = "";
        public double CurrentValue { get; init; }
        public double BaselineValue { get; init; }
        public int CurrentSampleCount { get; init; }
        public int BaselineSampleCount { get; init; }
        public double? Change => BaselineValue == 0 ? null : (CurrentValue - BaselineValue) / Math.Abs(BaselineValue);
        public ImprovementInsightKind Kind => Change switch
        {
            >= .05 => ImprovementInsightKind.Positive,
            <= -.05 => ImprovementInsightKind.Attention,
            _ => ImprovementInsightKind.Information
        };
    }

    internal sealed class HistoryTrendPoint
    {
        public int Index { get; init; }
        public long BattleId { get; init; }
        public DateTimeOffset StartedAt { get; init; }
        public string Label { get; init; } = "";
        public string ShipName { get; init; } = "";
        public string ShipType { get; init; } = "";
        public double Value { get; init; }
    }

    internal sealed class ReplayImportProgress
    {
        public int Total => Processed + Pending;
        public int Processed => Imported + Skipped + Failed;
        public int Pending { get; init; }
        public int Imported { get; init; }
        public int Skipped { get; init; }
        public int Failed { get; init; }
        public bool Paused { get; init; }
        public bool DirectoryMissing { get; init; }
        public string? ScanError { get; init; }
    }
}
