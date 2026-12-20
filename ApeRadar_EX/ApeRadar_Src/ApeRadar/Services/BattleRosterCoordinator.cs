using ApeRadar.Models;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.Services
{
    internal sealed record BattleRosterRequest(
        IReadOnlyList<PlayerIdentity> Entries,
        APIType ApiType,
        bool ForceRefresh,
        PlayerStatisticsOptions? StatisticsOptions = null)
    {
        public static BattleRosterRequest FromArena(JArray vehicles, Server primary, Server? secondary,
            APIType apiType, bool forceRefresh, PlayerStatisticsOptions? options = null)
        {
            List<PlayerIdentity> entries = new();
            foreach (var vehicle in vehicles)
            {
                string? name = vehicle["name"]?.Value<string>();
                if ((vehicle["id"]?.Value<int>() ?? 0) <= 30 || string.IsNullOrWhiteSpace(name) || name.StartsWith(':')) continue;
                string relation = vehicle["relation"]?.Value<string>() ?? "-1";
                Server server = secondary.HasValue && int.TryParse(relation, out int value) && value > 1 ? secondary.Value : primary;
                entries.Add(new PlayerIdentity(name, "-1", server, relation, vehicle["shipId"]?.Value<string>() ?? "-1"));
            }
            return new(entries, apiType, forceRefresh, options);
        }
    }

    internal sealed record BattleRosterLoadResult(
        IReadOnlyList<Player> Players,
        APIType Provider,
        int SuccessfulRequestCount,
        IReadOnlyList<ApiFailureKind> Failures)
    {
        public bool IsFailed => Players.Count == 0
            ? SuccessfulRequestCount == 0 && Failures.Count > 0
            : Players.All(player => player.Availability.IsUnavailable);
        public bool IsPartial => IsFailed || Failures.Count > 0 || Players.Count == 0 ||
            Players.Any(player => player.Availability.IsPartial);
    }

    internal interface IBattleRosterCoordinator
    {
        Task<BattleRosterLoadResult> LoadAsync(BattleRosterRequest request, CancellationToken cancellationToken);
    }

    internal sealed class BattleRosterCoordinator : IBattleRosterCoordinator
    {
        private readonly IPlayerStatsProviderResolver providerResolver;

        public BattleRosterCoordinator() : this(new PlayerStatsProviderResolver())
        {
        }

        internal BattleRosterCoordinator(IPlayerStatsProviderResolver providerResolver) =>
            this.providerResolver = providerResolver ?? throw new ArgumentNullException(nameof(providerResolver));

        public async Task<BattleRosterLoadResult> LoadAsync(BattleRosterRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            request = request with { StatisticsOptions = request.StatisticsOptions ?? PlayerStatisticsOptions.Capture() };
            Stopwatch stopwatch = Stopwatch.StartNew();
            (long _, long requestCountBefore, long retryCountBefore) = NetworkUtils.GetMetricsSnapshot();
            (long cacheLookupsBefore, long cacheHitsBefore, _) = PlayerDataCache.Default.GetMetricsSnapshot();
            IPlayerStatsProvider provider = providerResolver.Resolve(request);
            // Providers populate private copies. A failed or cancelled request must not change a displayed row.
            var tasks = request.Entries.GroupBy(entry => entry.Server)
                .Select(group => provider.LoadAsync(request, group.Key, group.Select(entry => entry.CreatePlayer()).ToList(), cancellationToken));

            ApiResult<List<Player>>[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // A server response can include complete rows alongside a failure for another account.
            List<Player> loaded = results.Where(result => result.Value != null)
                .SelectMany(result => result.Value!)
                .ToList();
            List<ApiFailureKind> failures = results.Where(result => !result.IsSuccess).Select(result => result.Failure).ToList();
            List<Player> players = request.Entries.Select(entry =>
            {
                var found = loaded.FirstOrDefault(player => entry.MatchesResult(player.Identity));
                if (found != null) return found;
                var missing = entry.CreatePlayer();
                missing.IsDataFetchFailed = true;
                return missing;
            }).ToList();
            (long _, long requestCountAfter, long retryCountAfter) = NetworkUtils.GetMetricsSnapshot();
            (long cacheLookupsAfter, long cacheHitsAfter, _) = PlayerDataCache.Default.GetMetricsSnapshot();
            long cacheLookups = cacheLookupsAfter - cacheLookupsBefore;
            long cacheHits = cacheHitsAfter - cacheHitsBefore;
            int successfulServers = results.Count(result => result.IsSuccess);
            int unavailable = players.Count(player => player.Availability.IsUnavailable);
            LogUtils.WriteInfo($"Roster load completed: provider={provider.Type}, players={players.Count}, unavailable={unavailable}, " +
                $"succeeded={successfulServers}/{results.Length}, failures={string.Join(',', failures)}, elapsedMs={stopwatch.ElapsedMilliseconds}, " +
                $"httpRequests={requestCountAfter - requestCountBefore}, retries={retryCountAfter - retryCountBefore}, cacheHits={cacheHits}/{cacheLookups}");
            return new BattleRosterLoadResult(players, provider.Type, successfulServers, failures);
        }

    }
}
