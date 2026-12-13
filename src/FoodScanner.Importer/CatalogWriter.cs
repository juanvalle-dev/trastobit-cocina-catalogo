using FoodScanner.Scoring;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace FoodScanner.Importer;

/// <summary>
/// Genera el catálogo que descarga la app: un archivo SQLite con los productos de España, su nota
/// y un índice de búsqueda de texto (FTS5, sin tildes) para alternativas y tickets.
/// Lleva solo lo necesario para listas, búsquedas y recalcular la nota en el móvil; los ingredientes
/// completos y la foto se piden a la API de Open Food Facts al abrir la ficha.
/// </summary>
public sealed class CatalogWriter(ScoringEngine engine, ILogger<CatalogWriter> logger)
{
    public const int SchemaVersion = 1;

    internal const string Schema = """
        CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);

        CREATE TABLE product (
            id              INTEGER PRIMARY KEY,
            code            TEXT NOT NULL UNIQUE,
            name            TEXT,
            brands          TEXT,
            quantity        TEXT,
            main_category   TEXT,
            categories      TEXT,
            allergens       TEXT,
            traces          TEXT,
            additives       TEXT,
            labels          TEXT,
            nova            INTEGER,
            nutriscore      TEXT,
            energy_kcal     REAL,
            fat             REAL,
            saturated_fat   REAL,
            carbohydrates   REAL,
            sugars          REAL,
            fiber           REAL,
            proteins        REAL,
            salt            REAL,
            has_ingredients INTEGER NOT NULL,
            score           INTEGER,
            last_modified   INTEGER
        );

        CREATE INDEX ix_product_category_score ON product (main_category, score DESC);

        CREATE VIRTUAL TABLE product_fts USING fts5 (
            name, brands,
            content = 'product', content_rowid = 'id',
            tokenize = 'unicode61 remove_diacritics 2'
        );
        """;

    private const string Insert = """
        INSERT INTO product (code, name, brands, quantity, main_category, categories, allergens, traces, additives, labels,
                             nova, nutriscore, energy_kcal, fat, saturated_fat, carbohydrates, sugars, fiber, proteins, salt,
                             has_ingredients, score, last_modified)
        VALUES ($code, $name, $brands, $quantity, $main_category, $categories, $allergens, $traces, $additives, $labels,
                $nova, $nutriscore, $energy_kcal, $fat, $saturated_fat, $carbohydrates, $sugars, $fiber, $proteins, $salt,
                $has_ingredients, $score, $last_modified)
        ON CONFLICT (code) DO NOTHING;
        """;

    private static readonly string[] Params =
    [
        "$code", "$name", "$brands", "$quantity", "$main_category", "$categories", "$allergens", "$traces", "$additives", "$labels",
        "$nova", "$nutriscore", "$energy_kcal", "$fat", "$saturated_fat", "$carbohydrates", "$sugars", "$fiber", "$proteins", "$salt",
        "$has_ingredients", "$score", "$last_modified",
    ];

    /// <returns>Productos escritos.</returns>
    public int Write(string path, IEnumerable<Product> products, string sourceDescription)
    {
        if (File.Exists(path)) File.Delete(path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        using var cn = new SqliteConnection($"Data Source={path};Pooling=False");
        cn.Open();
        Exec(cn, "PRAGMA journal_mode = OFF; PRAGMA synchronous = OFF; PRAGMA page_size = 4096;");
        Exec(cn, Schema);

        int count = 0, sinceCommit = 0;
        var tx = cn.BeginTransaction();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = Insert;
        foreach (var p in Params) cmd.Parameters.Add(new SqliteParameter(p, null));

        foreach (var product in products)
        {
            cmd.Transaction = tx;
            Bind(cmd, product, engine.Score(ToScoringInput(product)).Score);
            var written = cmd.ExecuteNonQuery();
            count += written;
            sinceCommit += written;

            if (sinceCommit >= 50_000)
            {
                sinceCommit = 0;
                tx.Commit();
                tx.Dispose();
                tx = cn.BeginTransaction();
                logger.LogInformation("  {Count} productos en el catálogo", count);
            }
        }
        tx.Commit();
        tx.Dispose();

        Exec(cn, "INSERT INTO product_fts (product_fts) VALUES ('rebuild');");

        using (var meta = cn.CreateCommand())
        {
            meta.CommandText = "INSERT INTO meta (key, value) VALUES ($k, $v);";
            var k = meta.Parameters.Add(new SqliteParameter("$k", ""));
            var v = meta.Parameters.Add(new SqliteParameter("$v", ""));
            foreach (var (key, value) in new[]
            {
                ("schema_version", SchemaVersion.ToString()),
                ("engine_version", ScoringEngine.Version),
                ("created_utc", DateTime.UtcNow.ToString("O")),
                ("product_count", count.ToString()),
                ("source", sourceDescription),
                ("license", "Datos de Open Food Facts bajo licencia ODbL: https://opendatacommons.org/licenses/odbl/1-0/"),
            })
            {
                k.Value = key;
                v.Value = value;
                meta.ExecuteNonQuery();
            }
        }

        Exec(cn, "PRAGMA optimize; VACUUM;");
        logger.LogInformation("Catálogo listo: {Count} productos en {Path} ({Size} MB)", count, path, new FileInfo(path).Length >> 20);
        return count;
    }

    internal static ScoringInput ToScoringInput(Product p) => new()
    {
        Code = p.Code,
        NutriscoreGrade = p.NutriscoreGrade,
        NovaGroup = p.NovaGroup,
        Additives = Split(p.Additives),
        Categories = Split(p.Categories),
        HasIngredients = p.IngredientsText is not null,
        Fat100g = p.Fat100g,
        SaturatedFat100g = p.SaturatedFat100g,
        Sugars100g = p.Sugars100g,
        Salt100g = p.Salt100g,
        Fiber100g = p.Fiber100g,
        EnergyKcal100g = p.EnergyKcal100g,
        Proteins100g = p.Proteins100g,
    };

    private static void Bind(SqliteCommand cmd, Product p, int? score)
    {
        object V(object? v) => v ?? DBNull.Value;
        object D(decimal? v) => v is null ? DBNull.Value : (double)v.Value;

        var values = new object[]
        {
            p.Code, V(p.Name), V(p.Brands), V(p.Quantity), V(p.MainCategory), V(p.Categories), V(p.Allergens), V(p.Traces),
            V(p.Additives), V(p.Labels), p.NovaGroup is null ? DBNull.Value : (int)p.NovaGroup.Value,
            p.NutriscoreGrade is null ? DBNull.Value : p.NutriscoreGrade.Value.ToString(),
            D(p.EnergyKcal100g), D(p.Fat100g), D(p.SaturatedFat100g), D(p.Carbohydrates100g), D(p.Sugars100g),
            D(p.Fiber100g), D(p.Proteins100g), D(p.Salt100g),
            p.IngredientsText is null ? 0 : 1,
            score is null ? DBNull.Value : score.Value,
            p.SourceLastModifiedUtc is null ? DBNull.Value : new DateTimeOffset(p.SourceLastModifiedUtc.Value, TimeSpan.Zero).ToUnixTimeSeconds(),
        };
        for (int i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i];
    }

    private static IReadOnlyList<string> Split(string? csv) =>
        string.IsNullOrWhiteSpace(csv) ? [] : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void Exec(SqliteConnection cn, string sql)
    {
        using var c = cn.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }
}
