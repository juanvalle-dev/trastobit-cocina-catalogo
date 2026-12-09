using System.Globalization;

namespace FoodScanner.Scoring;

/// <summary>
/// Motor de puntuación v1. Nota de 0 a 100:
///   50 % calidad nutricional (Nutri-Score), 25 % procesamiento (NOVA), 25 % aditivos (riesgo EFSA).
/// Con un aditivo de riesgo alto la nota no pasa de 49. Sin Nutri-Score, NOVA o ingredientes no hay nota.
/// Es determinista y sin estado: misma entrada y versión, misma nota.
/// </summary>
public sealed class ScoringEngine(AdditiveRiskTable additiveRisks)
{
    public const string Version = "1.0.0";

    public const int CapWithHighRiskAdditive = 49;

    private const string EfsaUrl = "https://www.efsa.europa.eu/es/topics/topic/food-additives";

    public ScoringEngine() : this(AdditiveRiskTable.Default) { }

    public ScoreResult Score(ScoringInput p)
    {
        var reasons = new List<ScoreReason>();

        // 1. Categorías con nota directa (agua, café, té e infusiones sin azúcar; fruta y verdura frescas)
        if (DirectScore(p) is { } direct)
        {
            reasons.Add(new(ReasonKind.Category, ReasonEffect.Positive, direct.reason));
            return Result(p, direct.score, null, null, null, capped: false, reasons);
        }

        // 2. Datos mínimos
        var missing = new List<string>();
        if (p.NutriscoreGrade is null) missing.Add("tabla nutricional");
        if (!p.HasIngredients) missing.Add("ingredientes");
        if (p.NovaGroup is null && p.HasIngredients) missing.Add("grado de procesamiento");
        if (missing.Count > 0)
        {
            reasons.Add(new(ReasonKind.MissingData, ReasonEffect.Neutral, "Faltan datos: " + string.Join(", ", missing)));
            return Result(p, null, null, null, null, capped: false, reasons);
        }

        // 3. Nutrición (50)
        var grade = char.ToLowerInvariant(p.NutriscoreGrade!.Value);
        decimal nutrition = grade switch
        {
            'a' => 50m, 'b' => 37.5m, 'c' => 25m, 'd' => 12.5m, _ => 0m,
        };
        reasons.Add(new(ReasonKind.Nutrition,
            grade <= 'b' ? ReasonEffect.Positive : grade == 'c' ? ReasonEffect.Neutral : ReasonEffect.Negative,
            $"Nutri-Score {char.ToUpperInvariant(grade)}"));
        AddNutrientReasons(p, reasons);

        // 4. Procesamiento (25)
        var nova = p.NovaGroup!.Value;
        decimal processing = nova switch
        {
            1 => 25m, 2 => 20m, 3 => 15m, _ => 5m,
        };
        reasons.Add(new(ReasonKind.Processing,
            nova <= 2 ? ReasonEffect.Positive : nova == 3 ? ReasonEffect.Neutral : ReasonEffect.Negative,
            nova switch
            {
                1 => "Sin procesar o mínimamente procesado (NOVA 1)",
                2 => "Ingrediente culinario procesado (NOVA 2)",
                3 => "Procesado (NOVA 3)",
                _ => "Ultraprocesado (NOVA 4)",
            }));

        // 5. Aditivos (25)
        int high = 0, moderate = 0;
        foreach (var tag in p.Additives.Select(AdditiveRiskTable.Normalize).Distinct())
        {
            var risk = additiveRisks.Get(tag);
            if (risk == AdditiveRisk.High)
            {
                high++;
                reasons.Add(new(ReasonKind.Additive, ReasonEffect.Negative,
                    $"{DisplayCode(tag)}: riesgo alto de sobreexposición según la EFSA", EfsaUrl));
            }
            else if (risk == AdditiveRisk.Moderate)
            {
                moderate++;
                reasons.Add(new(ReasonKind.Additive, ReasonEffect.Negative,
                    $"{DisplayCode(tag)}: riesgo moderado de sobreexposición según la EFSA", EfsaUrl));
            }
        }
        if (high == 0 && moderate == 0)
            reasons.Add(new(ReasonKind.Additive, ReasonEffect.Positive,
                p.Additives.Count == 0 ? "Sin aditivos" : "Sin aditivos de riesgo"));

        var additivePct = Math.Max(0, 100 - 30 * high - 10 * moderate);
        decimal additives = additivePct * 0.25m;

        // 6. Total y tope
        var total = (int)Math.Round(nutrition + processing + additives, MidpointRounding.AwayFromZero);
        var capped = high > 0 && total > CapWithHighRiskAdditive;
        if (capped) total = CapWithHighRiskAdditive;

        return Result(p, total, nutrition, processing, additives, capped, reasons);
    }

    public static string LabelFor(int? score) => score switch
    {
        null => "Sin datos suficientes",
        >= 80 => "Excelente",
        >= 55 => "Bueno",
        >= 30 => "Mejorable",
        _ => "Malo",
    };

    private static ScoreResult Result(ScoringInput p, int? score, decimal? n, decimal? pr, decimal? a, bool capped, List<ScoreReason> reasons) => new()
    {
        Code = p.Code,
        Score = score,
        Label = LabelFor(score),
        NutritionPoints = n,
        ProcessingPoints = pr,
        AdditivePoints = a,
        CappedByHighRiskAdditive = capped,
        Reasons = reasons,
        EngineVersion = Version,
    };

    private static (int score, string reason)? DirectScore(ScoringInput p)
    {
        bool Has(string tag) => p.Categories.Any(c => string.Equals(c.Trim(), tag, StringComparison.OrdinalIgnoreCase));
        bool noSugar = p.Sugars100g is not null && p.Sugars100g <= 0.5m;
        bool noAdditives = p.Additives.Count == 0;

        if (Has("en:waters") && noSugar && noAdditives)
            return (100, "Agua sin azúcar ni aditivos");

        if ((Has("en:coffees") || Has("en:teas") || Has("en:herbal-teas")) && noSugar && noAdditives)
            return (90, "Café, té o infusión sin azúcar");

        if ((Has("en:fresh-fruits") || Has("en:fresh-vegetables")) && p.NovaGroup is null or 1 && noAdditives)
            return (100, "Fruta o verdura fresca");

        return null;
    }

    // Umbrales "alto" por 100 g del semáforo nutricional británico (FSA) y "alto en fibra" del Reglamento (CE) 1924/2006.
    private static void AddNutrientReasons(ScoringInput p, List<ScoreReason> reasons)
    {
        void High(decimal? value, decimal limit, string what)
        {
            if (value > limit)
                reasons.Add(new(ReasonKind.Nutrient, ReasonEffect.Negative, $"{what}: {Fmt(value!.Value)} g por 100 g"));
        }

        High(p.Sugars100g, 22.5m, "Mucho azúcar");
        High(p.SaturatedFat100g, 5m, "Mucha grasa saturada");
        High(p.Salt100g, 1.5m, "Mucha sal");
        High(p.Fat100g, 17.5m, "Mucha grasa");

        if (p.Fiber100g >= 6m)
            reasons.Add(new(ReasonKind.Nutrient, ReasonEffect.Positive, $"Rico en fibra: {Fmt(p.Fiber100g!.Value)} g por 100 g"));
    }

    private static string Fmt(decimal v) => v.ToString("0.#", CultureInfo.GetCultureInfo("es-ES"));

    private static string DisplayCode(string tag) => tag["en:".Length..].ToUpperInvariant();
}
