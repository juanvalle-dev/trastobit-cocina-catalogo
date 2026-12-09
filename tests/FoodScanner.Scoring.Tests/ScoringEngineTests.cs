using FoodScanner.Scoring;

namespace FoodScanner.Scoring.Tests;

public class ScoringEngineTests
{
    private readonly ScoringEngine _engine = new();

    private static ScoringInput Product(char? grade = 'c', byte? nova = 3, string[]? additives = null, string[]? categories = null,
        bool ingredients = true, decimal? sugars = null, decimal? satFat = null, decimal? salt = null, decimal? fat = null, decimal? fiber = null) => new()
    {
        Code = "8410000000001",
        NutriscoreGrade = grade,
        NovaGroup = nova,
        Additives = additives ?? [],
        Categories = categories ?? [],
        HasIngredients = ingredients,
        Sugars100g = sugars,
        SaturatedFat100g = satFat,
        Salt100g = salt,
        Fat100g = fat,
        Fiber100g = fiber,
    };

    [Fact]
    public void Ejemplo_de_los_mockups_galletas_da_28()
    {
        // Nutri-Score E (0) + NOVA 4 (5) + un aditivo moderado (22,5) = 27,5 -> 28
        var r = _engine.Score(Product('e', 4, ["en:e150c"], sugars: 32m, satFat: 11m));

        Assert.Equal(28, r.Score);
        Assert.Equal("Malo", r.Label);
        Assert.Equal(0m, r.NutritionPoints);
        Assert.Equal(5m, r.ProcessingPoints);
        Assert.Equal(22.5m, r.AdditivePoints);
        Assert.Contains(r.Reasons, x => x.Text == "Mucho azúcar: 32 g por 100 g");
        Assert.Contains(r.Reasons, x => x.Text == "Mucha grasa saturada: 11 g por 100 g");
        Assert.Contains(r.Reasons, x => x.Text.StartsWith("E150C: riesgo moderado", StringComparison.Ordinal));
    }

    [Fact]
    public void Producto_perfecto_da_100()
    {
        var r = _engine.Score(Product('a', 1));
        Assert.Equal(100, r.Score);
        Assert.Equal("Excelente", r.Label);
    }

    [Theory]
    [InlineData('a', 50.0)]
    [InlineData('b', 37.5)]
    [InlineData('c', 25.0)]
    [InlineData('d', 12.5)]
    [InlineData('e', 0.0)]
    [InlineData('B', 37.5)]
    public void Puntos_de_nutricion_por_letra(char grade, double expected) =>
        Assert.Equal((decimal)expected, _engine.Score(Product(grade, 1)).NutritionPoints);

    [Theory]
    [InlineData(1, 25)]
    [InlineData(2, 20)]
    [InlineData(3, 15)]
    [InlineData(4, 5)]
    public void Puntos_de_procesamiento_por_NOVA(int nova, int expected) =>
        Assert.Equal((decimal)expected, _engine.Score(Product('a', (byte)nova)).ProcessingPoints);

    [Fact]
    public void Aditivo_de_riesgo_alto_limita_la_nota_a_49()
    {
        // A (50) + NOVA 3 (15) + un aditivo alto (17,5) = 82,5 -> tope 49
        var r = _engine.Score(Product('a', 3, ["en:e250"]));

        Assert.Equal(49, r.Score);
        Assert.True(r.CappedByHighRiskAdditive);
        Assert.Contains(r.Reasons, x => x.Kind == ReasonKind.Additive && x.SourceUrl is not null);
    }

    [Fact]
    public void Los_aditivos_no_bajan_de_cero_ni_cuentan_dos_veces()
    {
        var r = _engine.Score(Product('e', 4, ["en:e250", "en:e250-sodium-nitrite", "E451", "en:e452", "en:e621"]));
        // 4 distintos de riesgo alto: 100 - 120 -> 0
        Assert.Equal(0m, r.AdditivePoints);
        Assert.Equal(5, r.Score);
    }

    [Fact]
    public void Aditivos_sin_riesgo_conocido_no_restan()
    {
        var r = _engine.Score(Product('a', 1, ["en:e330", "en:e951"]));
        Assert.Equal(25m, r.AdditivePoints);
        Assert.Contains(r.Reasons, x => x.Text == "Sin aditivos de riesgo");
    }

    [Fact]
    public void Sin_datos_suficientes_no_hay_nota()
    {
        var sinNutri = _engine.Score(Product(grade: null));
        var sinIngredientes = _engine.Score(Product(nova: null, ingredients: false));

        Assert.Null(sinNutri.Score);
        Assert.Equal("Sin datos suficientes", sinNutri.Label);
        Assert.Contains("tabla nutricional", sinNutri.Reasons.Single().Text);
        Assert.Null(sinIngredientes.Score);
        Assert.Contains("ingredientes", sinIngredientes.Reasons.Single().Text);
    }

    [Fact]
    public void Agua_sin_azucar_tiene_nota_directa()
    {
        var r = _engine.Score(Product(grade: null, nova: null, categories: ["en:beverages", "en:waters"], sugars: 0m));
        Assert.Equal(100, r.Score);
    }

    [Fact]
    public void Agua_con_azucar_no_tiene_nota_directa()
    {
        var r = _engine.Score(Product('e', 4, categories: ["en:waters"], sugars: 5m));
        Assert.NotEqual(100, r.Score);
    }

    [Fact]
    public void Fibra_alta_es_un_motivo_positivo()
    {
        var r = _engine.Score(Product('a', 1, fiber: 8.5m));
        Assert.Contains(r.Reasons, x => x.Effect == ReasonEffect.Positive && x.Text == "Rico en fibra: 8,5 g por 100 g");
    }

    [Theory]
    [InlineData(100, "Excelente")]
    [InlineData(80, "Excelente")]
    [InlineData(79, "Bueno")]
    [InlineData(55, "Bueno")]
    [InlineData(54, "Mejorable")]
    [InlineData(30, "Mejorable")]
    [InlineData(29, "Malo")]
    [InlineData(0, "Malo")]
    public void Etiquetas_por_tramo(int score, string label) =>
        Assert.Equal(label, ScoringEngine.LabelFor(score));

    [Fact]
    public void Lleva_la_version_del_motor()
    {
        Assert.Equal(ScoringEngine.Version, _engine.Score(Product()).EngineVersion);
    }

    [Theory]
    [InlineData("E250", "en:e250")]
    [InlineData("en:e250-sodium-nitrite", "en:e250")]
    [InlineData(" en:E150c ", "en:e150c")]
    public void Normaliza_codigos_de_aditivos(string input, string expected) =>
        Assert.Equal(expected, AdditiveRiskTable.Normalize(input));

    [Fact]
    public void La_tabla_incluida_se_carga()
    {
        Assert.Equal(AdditiveRisk.High, AdditiveRiskTable.Default.Get("en:e250"));
        Assert.Equal(AdditiveRisk.Moderate, AdditiveRiskTable.Default.Get("E150c"));
        Assert.Null(AdditiveRiskTable.Default.Get("en:e330"));
    }
}
