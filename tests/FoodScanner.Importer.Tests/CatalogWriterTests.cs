using FoodScanner.Importer;
using FoodScanner.Scoring;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace FoodScanner.Importer.Tests;

public class CatalogWriterTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"catalog-test-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_path)) File.Delete(_path);
    }

    private static readonly Product[] Products =
    [
        new()
        {
            Code = "8410000000001", Name = "Galletas con pepitas de chocolate", Brands = "Marca A", MainCategory = "en:biscuits",
            Categories = "en:snacks,en:biscuits", Allergens = "en:milk,en:gluten", Additives = "en:e150c",
            NovaGroup = 4, NutriscoreGrade = 'e', Sugars100g = 32m, SaturatedFat100g = 11m, IngredientsText = "Harina, azúcar...",
        },
        new()
        {
            Code = "8410000000002", Name = "Tomate triturado", Brands = "Marca B", MainCategory = "en:canned-tomatoes",
            Categories = "en:canned-foods", NovaGroup = 3, NutriscoreGrade = 'a', IngredientsText = "Tomate",
        },
        new() { Code = "8410000000003", Name = "Producto sin datos" },
    ];

    private int Write() =>
        new CatalogWriter(new ScoringEngine(), NullLogger<CatalogWriter>.Instance).Write(_path, Products, "test");

    private SqliteConnection Open()
    {
        var cn = new SqliteConnection($"Data Source={_path};Mode=ReadOnly;Pooling=False");
        cn.Open();
        return cn;
    }

    private static object? Scalar(SqliteConnection cn, string sql)
    {
        using var c = cn.CreateCommand();
        c.CommandText = sql;
        return c.ExecuteScalar();
    }

    [Fact]
    public void Escribe_productos_con_su_nota()
    {
        Assert.Equal(3, Write());

        using var cn = Open();
        // E (0) + NOVA 4 (5) + un aditivo moderado (22,5) = 28, igual que en los mockups
        Assert.Equal(28L, Scalar(cn, "SELECT score FROM product WHERE code = '8410000000001'"));
        // A (50) + NOVA 3 (15) + sin aditivos (25) = 90
        Assert.Equal(90L, Scalar(cn, "SELECT score FROM product WHERE code = '8410000000002'"));
        // Sin datos suficientes: sin nota
        Assert.Equal(DBNull.Value, Scalar(cn, "SELECT score FROM product WHERE code = '8410000000003'"));
    }

    [Fact]
    public void Busca_sin_tildes_ni_mayusculas()
    {
        Write();
        using var cn = Open();
        var code = Scalar(cn, """
            SELECT p.code FROM product_fts f JOIN product p ON p.id = f.rowid
             WHERE product_fts MATCH 'tomáte TRITUR*'
            """);
        Assert.Equal("8410000000002", code);
    }

    [Fact]
    public void Guarda_metadatos_y_licencia()
    {
        Write();
        using var cn = Open();
        Assert.Equal(CatalogWriter.SchemaVersion.ToString(), Scalar(cn, "SELECT value FROM meta WHERE key = 'schema_version'"));
        Assert.Equal(ScoringEngine.Version, Scalar(cn, "SELECT value FROM meta WHERE key = 'engine_version'"));
        Assert.Equal("3", Scalar(cn, "SELECT value FROM meta WHERE key = 'product_count'"));
        Assert.Contains("ODbL", (string)Scalar(cn, "SELECT value FROM meta WHERE key = 'license'")!);
    }

    [Fact]
    public void Codigos_repetidos_se_escriben_una_vez()
    {
        var count = new CatalogWriter(new ScoringEngine(), NullLogger<CatalogWriter>.Instance)
            .Write(_path, [Products[0], Products[0]], "test");
        Assert.Equal(1, count);
    }
}
