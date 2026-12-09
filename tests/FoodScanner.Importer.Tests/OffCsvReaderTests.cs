using FoodScanner.Importer;

namespace FoodScanner.Importer.Tests;

public class OffCsvReaderTests
{
    private const string Spain = "en:spain";

    // Construye un TSV con la cabecera y las filas dadas (cada fila, valores en el orden de la cabecera).
    private static StringReader Tsv(string[] header, params string[][] rows) =>
        new(string.Join('\n', new[] { string.Join('\t', header) }
            .Concat(rows.Select(r => string.Join('\t', r)))));

    private static readonly string[] Header =
    [
        "code", "product_name", "countries_tags", "nutriscore_grade", "nova_group",
        "salt_100g", "sugars_100g", "additives_tags", "last_modified_t",
    ];

    private static List<Product> Read(StringReader tsv, ReadStats? stats = null) =>
        OffCsvReader.Read(tsv, Spain, stats ?? new ReadStats()).ToList();

    [Fact]
    public void Solo_devuelve_productos_de_Espana()
    {
        var tsv = Tsv(Header,
            ["8410000000001", "Yogur", "en:spain,en:france", "b", "3", "0.1", "12", "", "1700000000"],
            ["3017620422003", "Crema", "en:france", "e", "4", "0.1", "56", "", "1700000000"],
            ["8410000000002", "Leche", "en:spain", "a", "1", "0.1", "4.8", "", "1700000000"]);

        var products = Read(tsv);

        Assert.Equal(new[] { "8410000000001", "8410000000002" }, products.Select(p => p.Code));
    }

    [Fact]
    public void Con_prefijo_84_entran_productos_espanoles_marcados_en_otro_pais()
    {
        var tsv = Tsv(Header,
            ["8410000000001", "Yogur", "en:spain", "b", "3", "0.1", "12", "", "1700000000"],
            ["8480000000002", "Aceitunas", "en:france", "c", "3", "2.5", "0", "", "1700000000"],
            ["8480000000003", "Sin país", "", "", "", "", "", "", "1700000000"],
            ["3017620422003", "Crema", "en:france", "e", "4", "0.1", "56", "", "1700000000"],
            ["84123", "Código corto", "en:france", "", "", "", "", "", "1700000000"]);
        var stats = new ReadStats();

        var products = OffCsvReader.Read(tsv, Spain, stats, ["84"]).ToList();

        Assert.Equal(new[] { "8410000000001", "8480000000002", "8480000000003" }, products.Select(p => p.Code));
        Assert.Equal(2, stats.RowsMatchedByCode);
    }

    [Fact]
    public void Sin_prefijos_solo_cuenta_el_pais()
    {
        var tsv = Tsv(Header, ["8480000000002", "Aceitunas", "en:france", "c", "3", "2.5", "0", "", "1700000000"]);
        Assert.Empty(Read(tsv));
    }

    [Fact]
    public void No_confunde_etiquetas_parecidas()
    {
        // "en:spain-islands" no es "en:spain"
        var tsv = Tsv(Header, ["8410000000003", "X", "en:spain-islands", "", "", "", "", "", ""]);
        Assert.Empty(Read(tsv));
    }

    [Fact]
    public void Convierte_numeros_notas_y_fechas()
    {
        var tsv = Tsv(Header, ["8410000000001", "Yogur", "en:spain", "B", "3", "0.125", "12.5", "en:e330,en:e250", "1700000000"]);

        var p = Assert.Single(Read(tsv));

        Assert.Equal('b', p.NutriscoreGrade);
        Assert.Equal((byte)3, p.NovaGroup);
        Assert.Equal(0.125m, p.Salt100g);
        Assert.Equal(12.5m, p.Sugars100g);
        Assert.Equal("en:e330,en:e250", p.Additives);
        Assert.Equal(new DateTime(2023, 11, 14, 22, 13, 20, DateTimeKind.Utc), p.SourceLastModifiedUtc);
    }

    [Fact]
    public void Valores_imposibles_o_desconocidos_quedan_vacios()
    {
        var tsv = Tsv(Header, ["8410000000001", "", "en:spain", "unknown", "7", "250", "-3", "", "abc"]);

        var p = Assert.Single(Read(tsv));

        Assert.Null(p.Name);
        Assert.Null(p.NutriscoreGrade);
        Assert.Null(p.NovaGroup);
        Assert.Null(p.Salt100g);
        Assert.Null(p.Sugars100g);
        Assert.Null(p.SourceLastModifiedUtc);
    }

    [Fact]
    public void Descarta_codigos_no_validos_y_filas_cortas()
    {
        var stats = new ReadStats();
        var tsv = Tsv(Header,
            ["ABC123", "Malo", "en:spain", "", "", "", "", "", ""],
            ["123", "Corto", "en:spain", "", "", "", "", "", ""],
            ["8410000000001", "Incompleta", "en:spain"]);

        Assert.Empty(Read(tsv, stats));
        Assert.Equal(3, stats.RowsRead);
        Assert.Equal(2, stats.InvalidCode);
        Assert.Equal(1, stats.RowsMalformed);
    }

    [Fact]
    public void Acepta_nombres_de_columna_antiguos()
    {
        string[] oldHeader = ["code", "countries_tags", "nutrition_grade_fr", "nutrition-score-fr_100g"];
        var tsv = Tsv(oldHeader, ["8410000000001", "en:spain", "c", "5"]);

        var p = Assert.Single(Read(tsv));

        Assert.Equal('c', p.NutriscoreGrade);
        Assert.Equal((short)5, p.NutriscoreScore);
    }

    [Fact]
    public void Prefiere_nombre_en_espanol_si_existe()
    {
        string[] header = ["code", "countries_tags", "product_name", "product_name_es"];
        var tsv = Tsv(header,
            ["8410000000001", "en:spain", "Natural yogurt", "Yogur natural"],
            ["8410000000002", "en:spain", "Whole milk", ""]);

        var products = Read(tsv);

        Assert.Equal("Yogur natural", products[0].Name);
        Assert.Equal("Whole milk", products[1].Name);
    }

    [Fact]
    public void Falla_si_faltan_columnas_obligatorias()
    {
        var tsv = Tsv(["code", "product_name"], ["8410000000001", "Yogur"]);
        Assert.Throws<InvalidDataException>(() => Read(tsv));
    }

    [Theory]
    [InlineData("en:spain", true)]
    [InlineData("en:france,en:spain", true)]
    [InlineData("en:spain,en:france", true)]
    [InlineData("en:spain-islands", false)]
    [InlineData("xen:spain", false)]
    [InlineData("", false)]
    public void HasTag_compara_etiquetas_completas(string list, bool expected) =>
        Assert.Equal(expected, OffCsvReader.HasTag(list, Spain));
}
