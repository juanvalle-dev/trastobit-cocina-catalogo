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
    public void Sin_nutriscore_ni_tabla_nutricional_no_hay_nota()
    {
        var r = _engine.Score(Product(grade: null, nova: null, ingredients: false));

        Assert.Null(r.Score);
        Assert.Equal("Sin datos suficientes", r.Label);
        Assert.Contains("tabla nutricional", r.Reasons.Single().Text);
        Assert.False(r.Provisional);
    }

    [Theory]
    [InlineData('a', 75)]   // 50 + 25
    [InlineData('b', 63)]   // 37,5 + 25 = 62,5 -> 63
    [InlineData('c', 50)]
    [InlineData('d', 38)]
    [InlineData('e', 25)]
    public void Sin_ingredientes_nota_provisional_con_el_nutriscore(char grade, int expected)
    {
        var r = _engine.Score(Product(grade, nova: null, ingredients: false));

        Assert.Equal(expected, r.Score);
        Assert.True(r.Provisional);
        Assert.Null(r.ProcessingPoints);
        Assert.Contains(r.Reasons, x => x.Kind == ReasonKind.MissingData && x.Text.StartsWith("Nota provisional"));
    }

    [Fact]
    public void Sin_nova_con_ingredientes_cuenta_la_mitad_del_procesado()
    {
        // B (37,5) + mitad del procesado (12,5) + sin aditivos (25) = 75
        var r = _engine.Score(Product('b', nova: null));

        Assert.Equal(75, r.Score);
        Assert.True(r.Provisional);
        Assert.Equal(12.5m, r.ProcessingPoints);
    }

    [Fact]
    public void Con_todos_los_datos_no_es_provisional_y_el_nova_estimado_se_dice()
    {
        var r = _engine.Score(Product('b', nova: 3) with { NovaEstimated = true });

        Assert.False(r.Provisional);
        Assert.Contains(r.Reasons, x => x.Text == "Procesado (NOVA 3, estimado por los ingredientes)");
    }

    [Fact]
    public void Sin_letra_se_calcula_el_nutriscore_con_la_tabla_nutricional()
    {
        // Galletas: 480 kcal, 30 g de azúcar, 10 g de saturadas, 0,8 g de sal -> E
        var cookies = Product(grade: null, nova: 4, sugars: 30m, satFat: 10m, salt: 0.8m, fat: 22m) with { EnergyKcal100g = 480m, Proteins100g = 6m };
        // Garbanzos cocidos: 120 kcal, 0,5 g de azúcar, 0,3 g de saturadas, 0,6 g de sal, 5 g de fibra, 7 g de proteína -> A
        var chickpeas = Product(grade: null, nova: 3, sugars: 0.5m, satFat: 0.3m, salt: 0.6m, fat: 2m, fiber: 5m) with { EnergyKcal100g = 120m, Proteins100g = 7m };

        Assert.Equal('E', ScoringEngine.ComputeGrade(cookies));
        Assert.Equal('A', ScoringEngine.ComputeGrade(chickpeas));
        var r = _engine.Score(chickpeas);
        Assert.Contains(r.Reasons, x => x.Text == "Nutri-Score A (calculado con la tabla nutricional)");
        Assert.False(r.Provisional);
    }

    [Fact]
    public void No_se_calcula_el_nutriscore_donde_no_se_aplica_ni_con_datos_a_medias()
    {
        var wine = Product(grade: null, categories: ["en:beverages", "en:alcoholic-beverages", "en:wines"], sugars: 1m, satFat: 0m, salt: 0m)
            with { EnergyKcal100g = 80m };
        var noSalt = Product(grade: null, sugars: 1m, satFat: 0m) with { EnergyKcal100g = 80m };

        Assert.Null(ScoringEngine.ComputeGrade(wine));
        Assert.Null(ScoringEngine.ComputeGrade(noSalt));
        Assert.Null(_engine.Score(wine).Score);
    }

    [Fact]
    public void Las_bebidas_usan_su_tabla()
    {
        // Refresco: 42 kcal y 10,6 g de azúcar por 100 ml -> E en bebidas (en comida saldría C)
        var soda = Product(grade: null, categories: ["en:beverages", "en:sodas"], sugars: 10.6m, satFat: 0m, salt: 0m) with { EnergyKcal100g = 42m };

        Assert.Equal(NutriScoreKind.Beverage, NutriScore.KindFor(soda.Categories));
        Assert.Equal('E', ScoringEngine.ComputeGrade(soda));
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
