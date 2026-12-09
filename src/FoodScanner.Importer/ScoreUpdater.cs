using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoodScanner.Scoring;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace FoodScanner.Importer;

/// <summary>
/// Calcula la nota de los productos con NeedsScoring = 1, por lotes,
/// la guarda en dbo.ProductScore y pone NeedsScoring = 0.
/// </summary>
public sealed class ScoreUpdater(string connectionString, ScoringEngine engine, ILogger<ScoreUpdater> logger)
{
    private const int BatchSize = 5_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Marca todos los productos activos para recalcular (p. ej. tras cambiar la versión del motor).</summary>
    public async Task<int> MarkAllAsync(CancellationToken ct)
    {
        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        await using var cmd = new SqlCommand("UPDATE dbo.Product SET NeedsScoring = 1 WHERE IsActive = 1;", cn) { CommandTimeout = 0 };
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> ScorePendingAsync(CancellationToken ct)
    {
        int total = 0;
        while (true)
        {
            List<ScoringInput> batch;
            await using (var cn = new SqlConnection(connectionString))
            {
                await cn.OpenAsync(ct);
                batch = await LoadPendingAsync(cn, ct);
            }
            if (batch.Count == 0) break;

            var results = batch.Select(engine.Score).ToList();
            await SaveAsync(results, ct);

            total += results.Count;
            logger.LogInformation("  {Total} productos puntuados", total);
        }
        return total;
    }

    private static async Task<List<ScoringInput>> LoadPendingAsync(SqlConnection cn, CancellationToken ct)
    {
        var sql = $"""
            SELECT TOP ({BatchSize}) Code, NutriscoreGrade, NovaGroup, Additives, Categories,
                   CASE WHEN IngredientsText IS NULL THEN 0 ELSE 1 END AS HasIngredients,
                   Fat100g, SaturatedFat100g, Sugars100g, Salt100g, Fiber100g
              FROM dbo.Product
             WHERE NeedsScoring = 1 AND IsActive = 1
             ORDER BY Code;
            """;
        await using var cmd = new SqlCommand(sql, cn);
        await using var rd = await cmd.ExecuteReaderAsync(ct);

        var list = new List<ScoringInput>(BatchSize);
        while (await rd.ReadAsync(ct))
        {
            list.Add(new ScoringInput
            {
                Code = rd.GetString(0),
                NutriscoreGrade = rd.IsDBNull(1) ? null : rd.GetString(1)[0],
                NovaGroup = rd.IsDBNull(2) ? null : rd.GetByte(2),
                Additives = Tags(rd, 3),
                Categories = Tags(rd, 4),
                HasIngredients = rd.GetInt32(5) == 1,
                Fat100g = Dec(rd, 6),
                SaturatedFat100g = Dec(rd, 7),
                Sugars100g = Dec(rd, 8),
                Salt100g = Dec(rd, 9),
                Fiber100g = Dec(rd, 10),
            });
        }
        return list;
    }

    private async Task SaveAsync(List<ScoreResult> results, CancellationToken ct)
    {
        var table = new DataTable();
        table.Columns.Add("Code", typeof(string));
        table.Columns.Add("Score", typeof(byte));
        table.Columns.Add("Label", typeof(string));
        table.Columns.Add("NutritionPoints", typeof(decimal));
        table.Columns.Add("ProcessingPoints", typeof(decimal));
        table.Columns.Add("AdditivePoints", typeof(decimal));
        table.Columns.Add("CappedByHighRiskAdditive", typeof(bool));
        table.Columns.Add("ReasonsJson", typeof(string));
        table.Columns.Add("EngineVersion", typeof(string));

        foreach (var r in results)
        {
            table.Rows.Add(
                r.Code,
                r.Score is null ? DBNull.Value : (object)(byte)r.Score.Value,
                r.Label,
                (object?)r.NutritionPoints ?? DBNull.Value,
                (object?)r.ProcessingPoints ?? DBNull.Value,
                (object?)r.AdditivePoints ?? DBNull.Value,
                r.CappedByHighRiskAdditive,
                JsonSerializer.Serialize(r.Reasons, Json),
                r.EngineVersion);
        }

        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);

        await using (var create = new SqlCommand("""
            CREATE TABLE #Scores (
                Code varchar(14) NOT NULL PRIMARY KEY, Score tinyint NULL, Label nvarchar(30) NOT NULL,
                NutritionPoints decimal(5,2) NULL, ProcessingPoints decimal(5,2) NULL, AdditivePoints decimal(5,2) NULL,
                CappedByHighRiskAdditive bit NOT NULL, ReasonsJson nvarchar(max) NOT NULL, EngineVersion varchar(20) NOT NULL);
            """, cn, tx))
        {
            await create.ExecuteNonQueryAsync(ct);
        }

        using (var bulk = new SqlBulkCopy(cn, SqlBulkCopyOptions.Default, tx) { DestinationTableName = "#Scores", BulkCopyTimeout = 0 })
        {
            foreach (DataColumn c in table.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
            await bulk.WriteToServerAsync(table, ct);
        }

        await using (var merge = new SqlCommand("""
            SET NOCOUNT ON;

            MERGE dbo.ProductScore AS t
            USING #Scores AS s ON t.Code = s.Code
            WHEN MATCHED THEN UPDATE SET
                t.Score = s.Score, t.Label = s.Label, t.NutritionPoints = s.NutritionPoints,
                t.ProcessingPoints = s.ProcessingPoints, t.AdditivePoints = s.AdditivePoints,
                t.CappedByHighRiskAdditive = s.CappedByHighRiskAdditive, t.ReasonsJson = s.ReasonsJson,
                t.EngineVersion = s.EngineVersion, t.ScoredUtc = sysutcdatetime()
            WHEN NOT MATCHED THEN INSERT
                (Code, Score, Label, NutritionPoints, ProcessingPoints, AdditivePoints, CappedByHighRiskAdditive, ReasonsJson, EngineVersion)
                VALUES (s.Code, s.Score, s.Label, s.NutritionPoints, s.ProcessingPoints, s.AdditivePoints, s.CappedByHighRiskAdditive, s.ReasonsJson, s.EngineVersion);

            UPDATE p SET p.NeedsScoring = 0
              FROM dbo.Product p JOIN #Scores s ON s.Code = p.Code;

            DROP TABLE #Scores;
            """, cn, tx) { CommandTimeout = 0 })
        {
            await merge.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private static IReadOnlyList<string> Tags(SqlDataReader rd, int i) =>
        rd.IsDBNull(i) ? [] : rd.GetString(i).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static decimal? Dec(SqlDataReader rd, int i) => rd.IsDBNull(i) ? null : rd.GetDecimal(i);
}
