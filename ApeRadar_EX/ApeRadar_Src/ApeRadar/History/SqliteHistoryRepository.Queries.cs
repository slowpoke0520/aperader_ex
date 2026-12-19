using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.History
{
    internal sealed partial class SqliteHistoryRepository
    {
        // Resolve missing IDs only for display and filtering. A later import can
        // reveal a second real account with this name, so keep the recorded IDs.
        private static string FilterAccountId(string table) => $"""
            (CASE WHEN {table}.AccountId NOT IN ('','-1') AND {table}.AccountId NOT LIKE 'name:%'
                THEN {table}.AccountId
                ELSE COALESCE((
                    SELECT MIN(known.AccountId) FROM Battles known
                    WHERE known.Server={table}.Server AND known.Server NOT IN ('','AUTO')
                      AND known.AccountName={table}.AccountName COLLATE NOCASE AND known.AccountName<>''
                      AND known.AccountId NOT IN ('','-1') AND known.AccountId NOT LIKE 'name:%'
                    HAVING MIN(known.AccountId)=MAX(known.AccountId)
                ), 'unresolved:' || {table}.Server || ':' || lower({table}.AccountName)) END)
            """;

        public async Task<int> CountBattlesAsync(HistoryQuery query, CancellationToken cancellationToken = default)
        {
            await EnsureInitialized(cancellationToken);
            await using SqliteConnection connection = new(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            StringBuilder sql = new("SELECT COUNT(*) FROM Battles");
            AppendBattleFilters(command, sql, query);
            command.CommandText = sql.ToString();
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        }

        public async Task<IReadOnlyList<BattleRecord>> GetBattlesAsync(HistoryQuery query, CancellationToken cancellationToken = default)
        {
            await EnsureInitialized(cancellationToken);
            List<BattleRecord> result = new();
            await using SqliteConnection connection = new(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            StringBuilder sql = new("SELECT * FROM Battles");
            AppendBattleFilters(command, sql, query);
            sql.Append(query.Descending ? " ORDER BY StartedAt DESC" : " ORDER BY StartedAt");
            if (query.Limit is > 0)
            {
                sql.Append(" LIMIT $limit OFFSET $offset");
                command.Parameters.AddWithValue("$limit", query.Limit.Value);
                command.Parameters.AddWithValue("$offset", Math.Max(0, query.Offset));
            }
            command.CommandText = sql.ToString();
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) result.Add(ReadBattle(reader));
            return result;
        }

        public async Task<IReadOnlyList<PlayerEncounter>> GetEncountersAsync(
            string server, string accountId, CancellationToken cancellationToken = default)
        {
            string self = $"{server}:{accountId}";
            if (!PlayerEncounter.ValidPlayer(self, accountId)) return Array.Empty<PlayerEncounter>();
            await EnsureInitialized(cancellationToken);
            await using SqliteConnection connection = new(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            // BattlePlayers is unique by (BattleId, PlayerKey). Joining replay files would
            // multiply reconnects. The other player's server may differ from the owner's.
            command.CommandText = $"""
                SELECT b.Id, p.PlayerKey, p.AccountId, p.AccountName, p.Relation, b.StartedAt,
                       p.ShipName, b.ShipName, b.MapName, b.Result, b.WinCount, b.Source, b.Completeness
                FROM Battles b JOIN BattlePlayers p ON p.BattleId=b.Id
                WHERE b.Server=$server AND {FilterAccountId("b")}=$account
                  AND b.BattleCount=1 AND b.Source<>$merged
                  AND p.Relation IN ('1','2') AND p.PlayerKey<>$self
                ORDER BY b.StartedAt DESC,b.Id DESC
                """;
            command.Parameters.AddWithValue("$server", server);
            command.Parameters.AddWithValue("$account", accountId);
            command.Parameters.AddWithValue("$self", self);
            command.Parameters.AddWithValue("$merged", (int)BattleMetricSource.ApiMerged);
            List<PlayerEncounter> encounters = new();
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                string key = reader.GetString(1);
                if (!PlayerEncounter.ValidPlayer(key, reader.GetString(2))) continue;
                var result = (BattleResult)reader.GetInt32(9);
                var source = (BattleMetricSource)reader.GetInt32(11);
                var completeness = (BattleCompleteness)reader.GetInt32(12);
                bool? won = null;
                if (source != BattleMetricSource.MetadataOnly &&
                    completeness is BattleCompleteness.Complete or BattleCompleteness.Partial &&
                    !reader.IsDBNull(10) && reader.GetDouble(10) is 0 or 1 && result != BattleResult.Unknown)
                    won = reader.GetDouble(10) == 1;
                encounters.Add(new(reader.GetInt64(0), key, reader.GetString(3), reader.GetString(4),
                    ParseDate(reader.GetString(5)), reader.GetString(6), reader.GetString(7), reader.GetString(8),
                    won.HasValue ? result : BattleResult.Unknown, won));
            }
            return encounters;
        }

        private static string ShipCategoryPredicate(SqliteCommand command, IReadOnlyList<string>? ids)
        {
            if (ids == null) return "1";
            command.Parameters.AddWithValue("$matchingShips", JsonSerializer.Serialize(ids));
            return "ShipId IN (SELECT value FROM json_each($matchingShips))";
        }

        private static readonly string SingleBattleFilter = $"Battles.BattleCount=1 AND Battles.Source<>{(int)BattleMetricSource.ApiMerged}";

        private static void AppendBattleFilters(SqliteCommand command, StringBuilder sql, HistoryQuery query)
        {
            List<string> predicates = new();
            if (query.MatchingShipIds != null) predicates.Add(ShipCategoryPredicate(command, query.MatchingShipIds));
            if (query.SingleBattlesOnly) predicates.Add(SingleBattleFilter);
            if (query.FavoritesOnly) predicates.Add("EXISTS(SELECT 1 FROM BattleReviews r WHERE r.BattleId=Battles.Id AND r.IsFavorite=1)");
            if (!string.IsNullOrWhiteSpace(query.Server))
            {
                predicates.Add("Server=$server");
                command.Parameters.AddWithValue("$server", query.Server);
            }
            if (!string.IsNullOrWhiteSpace(query.AccountId))
            {
                predicates.Add($"{FilterAccountId("Battles")}=$account");
                command.Parameters.AddWithValue("$account", query.AccountId);
            }
            if (!string.IsNullOrWhiteSpace(query.ShipId))
            {
                predicates.Add("ShipId=$ship");
                command.Parameters.AddWithValue("$ship", query.ShipId);
            }
            if (query.From.HasValue)
            {
                predicates.Add("StartedAt >= $from");
                command.Parameters.AddWithValue("$from", query.From.Value.UtcDateTime.ToString("O"));
            }
            if (query.To.HasValue)
            {
                predicates.Add("StartedAt < $to");
                command.Parameters.AddWithValue("$to", query.To.Value.UtcDateTime.ToString("O"));
            }
            if (predicates.Count > 0) sql.Append(" WHERE ").Append(string.Join(" AND ", predicates));
        }
    }
}
