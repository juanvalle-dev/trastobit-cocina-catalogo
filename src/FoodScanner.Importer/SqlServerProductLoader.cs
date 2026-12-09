using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace FoodScanner.Importer;

public sealed record MergeResult(int Inserted, int Updated, int Deactivated);

/// <summary>
/// Carga los productos en SQL Server: volcado masivo a dbo.ProductStaging y después
/// MERGE contra dbo.Product. Los productos que cambian quedan marcados con NeedsScoring = 1
/// para que la fase 2 (motor de puntuación) recalcule solo esos.
/// </summary>
public sealed class SqlServerProductLoader(string connectionString, ImportOptions options, ILogger<SqlServerProductLoader> logger)
{
    private static readonly string[] DataColumns =
    [
        "Code", "Name", "Brands", "Quantity", "MainCategory", "Categories", "IngredientsText",
        "Allergens", "Traces", "Additives", "Labels", "NovaGroup", "NutriscoreGrade", "NutriscoreScore",
        "EnergyKcal100g", "Fat100g", "SaturatedFat100g", "Carbohydrates100g", "Sugars100g",
        "Fiber100g", "Proteins100g", "Salt100g", "ImageUrl", "SourceLastModifiedUtc",
    ];

    public async Task<int> StartRunAsync(CancellationToken ct)
    {
        const string sql = "INSERT dbo.ImportRun (Status) OUTPUT INSERTED.Id VALUES ('Running');";
        return (int)(await ScalarAsync(sql, ct))!;
    }

    public async Task FinishRunAsync(int runId, string status, ReadStats stats, MergeResult? result, string? message, CancellationToken ct)
    {
        const string sql = """
            UPDATE dbo.ImportRun
               SET FinishedUtc = sysutcdatetime(), Status = @Status, RowsRead = @RowsRead, RowsMatched = @RowsMatched,
                   RowsMalformed = @RowsMalformed, Inserted = @Inserted, Updated = @Updated,
                   Deactivated = @Deactivated, Message = @Message
             WHERE Id = @Id;
            """;
        await using var cn = await OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, cn);
        cmd.Parameters.AddWithValue("@Id", runId);
        cmd.Parameters.AddWithValue("@Status", status);
        cmd.Parameters.AddWithValue("@RowsRead", stats.RowsRead);
        cmd.Parameters.AddWithValue("@RowsMatched", stats.RowsMatched);
        cmd.Parameters.AddWithValue("@RowsMalformed", stats.RowsMalformed);
        cmd.Parameters.AddWithValue("@Inserted", (object?)result?.Inserted ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Updated", (object?)result?.Updated ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Deactivated", (object?)result?.Deactivated ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Message", (object?)message ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> GetActiveCountAsync(CancellationToken ct) =>
        (int)(await ScalarAsync("SELECT COUNT(*) FROM dbo.Product WHERE IsActive = 1;", ct))!;

    public async Task ClearStagingAsync(CancellationToken ct) =>
        await ExecAsync("TRUNCATE TABLE dbo.ProductStaging;", ct);

    /// <summary>Vuelca los productos a la tabla de paso en lotes. Devuelve cuántos se cargaron.</summary>
    public async Task<int> BulkLoadAsync(IEnumerable<Product> products, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        using var bulk = new SqlBulkCopy(cn, SqlBulkCopyOptions.TableLock, null)
        {
            DestinationTableName = "dbo.ProductStaging",
            BatchSize = options.BatchSize,
            BulkCopyTimeout = 0,
        };
        foreach (var col in DataColumns)
            bulk.ColumnMappings.Add(col, col);

        var table = CreateTable();
        int total = 0;

        foreach (var p in products)
        {
            ct.ThrowIfCancellationRequested();
            AddRow(table, p);
            if (table.Rows.Count >= options.BatchSize)
            {
                await bulk.WriteToServerAsync(table, ct);
                total += table.Rows.Count;
                table.Clear();
                logger.LogInformation("  {Total} productos cargados en la tabla de paso", total);
            }
        }

        if (table.Rows.Count > 0)
        {
            await bulk.WriteToServerAsync(table, ct);
            total += table.Rows.Count;
        }

        return total;
    }

    /// <summary>Pasa la tabla de paso a dbo.Product y desactiva lo que ya no viene en el volcado.</summary>
    public async Task<MergeResult> MergeAsync(CancellationToken ct)
    {
        var cols = string.Join(", ", DataColumns);
        var srcCols = string.Join(", ", DataColumns.Select(c => "s." + c));
        var updates = string.Join(",\n        ", DataColumns.Skip(1).Select(c => $"t.{c} = s.{c}"));

        var sql = $"""
            SET NOCOUNT ON;
            SET XACT_ABORT ON;
            BEGIN TRAN;

            DECLARE @actions TABLE (Action nvarchar(10));

            WITH src AS (
                SELECT *, ROW_NUMBER() OVER (PARTITION BY Code ORDER BY SourceLastModifiedUtc DESC) AS rn
                FROM dbo.ProductStaging
            )
            MERGE dbo.Product WITH (HOLDLOCK) AS t
            USING (SELECT * FROM src WHERE rn = 1) AS s
               ON t.Code = s.Code
            WHEN MATCHED AND (t.IsActive = 0
                              OR t.SourceLastModifiedUtc IS NULL
                              OR s.SourceLastModifiedUtc > t.SourceLastModifiedUtc) THEN
                UPDATE SET
                    {updates},
                    t.IsActive = 1,
                    t.NeedsScoring = 1,
                    t.UpdatedUtc = sysutcdatetime()
            WHEN NOT MATCHED BY TARGET THEN
                INSERT ({cols}) VALUES ({srcCols})
            OUTPUT $action INTO @actions;

            UPDATE p
               SET p.IsActive = 0, p.UpdatedUtc = sysutcdatetime()
              FROM dbo.Product p
             WHERE p.IsActive = 1
               AND NOT EXISTS (SELECT 1 FROM dbo.ProductStaging s WHERE s.Code = p.Code);

            DECLARE @deactivated int = @@ROWCOUNT;

            COMMIT;

            SELECT (SELECT COUNT(*) FROM @actions WHERE Action = 'INSERT'),
                   (SELECT COUNT(*) FROM @actions WHERE Action = 'UPDATE'),
                   @deactivated;
            """;

        await using var cn = await OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 0 };
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        await rd.ReadAsync(ct);
        return new MergeResult(rd.GetInt32(0), rd.GetInt32(1), rd.GetInt32(2));
    }

    private static DataTable CreateTable()
    {
        var t = new DataTable();
        foreach (var name in DataColumns)
        {
            var type = name switch
            {
                "NovaGroup" => typeof(byte),
                "NutriscoreScore" => typeof(short),
                "SourceLastModifiedUtc" => typeof(DateTime),
                _ when name.EndsWith("100g", StringComparison.Ordinal) => typeof(decimal),
                _ => typeof(string),
            };
            t.Columns.Add(name, type);
        }
        return t;
    }

    private static void AddRow(DataTable t, Product p)
    {
        static object V(object? v) => v ?? DBNull.Value;

        t.Rows.Add(
            p.Code, V(p.Name), V(p.Brands), V(p.Quantity), V(p.MainCategory), V(p.Categories),
            V(p.IngredientsText), V(p.Allergens), V(p.Traces), V(p.Additives), V(p.Labels),
            V(p.NovaGroup), V(p.NutriscoreGrade?.ToString()), V(p.NutriscoreScore),
            V(p.EnergyKcal100g), V(p.Fat100g), V(p.SaturatedFat100g), V(p.Carbohydrates100g),
            V(p.Sugars100g), V(p.Fiber100g), V(p.Proteins100g), V(p.Salt100g),
            V(p.ImageUrl), V(p.SourceLastModifiedUtc));
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        return cn;
    }

    private async Task ExecAsync(string sql, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, cn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<object?> ScalarAsync(string sql, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, cn);
        return await cmd.ExecuteScalarAsync(ct);
    }
}
