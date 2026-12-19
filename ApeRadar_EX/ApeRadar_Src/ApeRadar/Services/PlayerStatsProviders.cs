using ApeRadar.Models;
using ApeRadar.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.Services
{
    internal interface IPlayerStatsProvider
    {
        APIType Type { get; }
        Task<ApiResult<List<Player>>> LoadAsync(
            BattleRosterRequest request,
            Server server,
            List<Player> players,
            CancellationToken cancellationToken);
    }

    internal interface IPlayerStatsProviderResolver
    {
        IPlayerStatsProvider Resolve(BattleRosterRequest request);
    }

    internal sealed class PlayerStatsProviderResolver : IPlayerStatsProviderResolver
    {
        private readonly IPlayerStatsProvider vortexProvider;
        private readonly IPlayerStatsProvider wgProvider;
        private readonly IPlayerStatsProvider wgProxyProvider;

        public PlayerStatsProviderResolver() : this(
            new VortexPlayerStatsProvider(),
            new WgPlayerStatsProvider(useProxy: false),
            new WgPlayerStatsProvider(useProxy: true))
        {
        }

        internal PlayerStatsProviderResolver(
            IPlayerStatsProvider vortexProvider,
            IPlayerStatsProvider wgProvider,
            IPlayerStatsProvider wgProxyProvider)
        {
            this.vortexProvider = vortexProvider ?? throw new ArgumentNullException(nameof(vortexProvider));
            this.wgProvider = wgProvider ?? throw new ArgumentNullException(nameof(wgProvider));
            this.wgProxyProvider = wgProxyProvider ?? throw new ArgumentNullException(nameof(wgProxyProvider));
        }

        public IPlayerStatsProvider Resolve(BattleRosterRequest request)
        {
            if (request.Entries.Any(entry => entry.Server is Server.RU or Server.CN)) return vortexProvider;

            return request.ApiType switch
            {
                APIType.WG_PUBLIC => wgProvider,
                APIType.WG_PUBLIC_WITH_YUYUKO_PROXY => wgProxyProvider,
                _ => vortexProvider
            };
        }
    }

    internal sealed class WgPlayerStatsProvider : IPlayerStatsProvider
    {
        private readonly bool useProxy;
        private readonly IStatsCache cache;
        private readonly Func<string, CancellationToken, Task<string>> get;

        public WgPlayerStatsProvider(bool useProxy, IStatsCache? cache = null, Func<string, CancellationToken, Task<string>>? get = null)
        {
            this.get = get ?? NetworkUtils.HttpGet;
            this.useProxy = useProxy;
            this.cache = cache ?? new PersistentStatsCache();
        }

        public APIType Type => useProxy ? APIType.WG_PUBLIC_WITH_YUYUKO_PROXY : APIType.WG_PUBLIC;

        public Task<ApiResult<List<Player>>> LoadAsync(
            BattleRosterRequest request,
            Server server,
            List<Player> players,
            CancellationToken cancellationToken) =>
            ApiUtils.WgPublicApiGetPlayersStatistics(players, server, useProxy, request.ForceRefresh,
                cancellationToken, request.StatisticsOptions, cache, get);
    }

    internal sealed class VortexPlayerStatsProvider : IPlayerStatsProvider
    {
        private readonly IStatsCache cache;
        private readonly PlayerIDCache identities;
        private readonly Func<string, CancellationToken, Task<string>> get;

        public VortexPlayerStatsProvider(IStatsCache? cache = null, Func<string, CancellationToken, Task<string>>? get = null,
            PlayerIDCache? identities = null)
        {
            this.cache = cache ?? new PersistentStatsCache();
            this.get = get ?? NetworkUtils.HttpGet;
            this.identities = identities ?? PlayerIDCache.Default;
        }

        public APIType Type => APIType.VORTEX;

        public Task<ApiResult<List<Player>>> LoadAsync(
            BattleRosterRequest request,
            Server server,
            List<Player> players,
            CancellationToken cancellationToken) =>
            ApiUtils.VortexApiGetPlayersStatistics(players, server, request.ForceRefresh,
                cancellationToken, request.StatisticsOptions, cache, get, identities);
    }

    internal static class PlayerStatsProviderResult
    {
        public static async Task<ApiResult<T>> CaptureAsync<T>(
            Func<Task<T>> loader,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                T value = await loader().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return ApiResult<T>.Success(value);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (NetworkRequestException ex)
            {
                return ApiResult<T>.Failed(ex.FailureKind, ex.InnerException?.Message, ex.RetryAfter);
            }
            catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or ArgumentException { Message: "JsonStringNotValid" }
                or FormatException or OverflowException or InvalidCastException)
            {
                return ApiResult<T>.Failed(ApiFailureKind.InvalidResponse, ex.Message);
            }
            catch (Exception ex)
            {
                return ApiResult<T>.Failed(ApiFailureKind.Unknown, ex.Message);
            }
        }
    }
}
