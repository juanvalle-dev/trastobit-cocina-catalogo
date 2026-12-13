using System.Globalization;

namespace FoodScanner.Scoring;

/// <summary>
/// Motor de puntuación v2. Nota de 0 a 100:
///   50 % calidad nutricional (Nutri-Score), 25 % procesamiento (NOVA), 25 % aditivos (riesgo EFSA).
/// Con un aditivo de riesgo alto la nota no pasa de 49.
/// v2 (2026-12-12): sin letra de Nutri-Score pero con tabla nutricional, se calcula; sin ingredientes o sin NOVA,
/// nota provisional (lo que falta cuenta la mitad de sus puntos). Sin Nutri-Score ni tabla nutricional, no hay nota.
/// Es determinista y sin estado: misma entrada y versión, misma nota.
/// </summary>
public sealed class ScoringEngine(AdditiveRiskTable additiveRisks)
{
    public const string Version = "2.0.0";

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

        // 2. Nutri-Score: el de Open Food Facts o, si no lo trae, calculado con la tabla nutricional. Sin él no hay nota.
        var computed = p.NutriscoreGrade is null ? ComputeGrade(p) : null;
        if ((p.NutriscoreGrade ?? computed) is not { } letter)
        {
            var missing = new List<string> { "tabla nutricional" };
            if (!p.HasIngredients) missing.Add("ingredientes");
            reasons.Add(new(ReasonKind.MissingData, ReasonEffect.Neutral, "Faltan datos: " + string.Join(", ", missing)));
            return Result(p, null, null, null, null, capped: false, reasons);
        }

        // 3. Nutrición (50)
        var grade = char.ToLowerInvariant(letter);
        decimal nutrition = grade switch
        {
            'a' => 50m, 'b' => 37.5m, 'c' => 25m, 'd' => 12.5m, _ => 0m,
        };
        reasons.Add(new(ReasonKind.Nutrition,
            grade <= 'b' ? ReasonEffect.Positive : grade == 'c' ? ReasonEffect.Neutral : ReasonEffect.Negative,
            computed is null ? $"Nutri-Score {char.ToUpperInvariant(grade)}" : $"Nutri-Score {char.ToUpperInvariant(grade)} (calculado con la tabla nutricional)"));
        AddNutrientReasons(p, reasons);

        // Sin ingredientes: nota provisional con la nutrición y la mitad de los otros 50 puntos (no pasa de 75).
        if (!p.HasIngredients)
        {
            reasons.Add(new(ReasonKind.MissingData, ReasonEffect.Neutral,
                "Nota provisional: faltan los ingredientes, así que no se han podido valorar los aditivos ni el procesado"));
            var provisional = (int)Math.Round(nutrition + 25m, MidpointRounding.AwayFromZero);
            return Result(p, provisional, nutrition, null, null, capped: false, reasons, isProvisional: true);
        }

        // 4. Procesamiento (25). Sin NOVA: la mitad (12,5) y nota provisional.
        decimal processing;
        if (p.NovaGroup is not { } nova)
        {
            processing = 12.5m;
            reasons.Add(new(ReasonKind.MissingData, ReasonEffect.Neutral, "Nota provisional: falta el grado de procesado (NOVA)"));
        }
        else
        {
            processing = nova switch
            {
                1 => 25m, 2 => 20m, 3 => 15m, _ => 5m,
            };
            var estimated = p.NovaEstimated ? ", estimado por los ingredientes" : "";
            reasons.Add(new(ReasonKind.Processing,
                nova <= 2 ? ReasonEffect.Positive : nova == 3 ? ReasonEffect.Neutral : ReasonEffect.Negative,
                nova switch
                {
                    1 => $"Sin procesar o mínimamente procesado (NOVA 1{estimated})",
                    2 => $"Ingrediente culinario procesado (NOVA 2{estimated})",
                    3 => $"Procesado (NOVA 3{estimated})",
                    _ => $"Ultraprocesado (NOVA 4{estimated})",
                }));
        }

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

        return Result(p, total, nutrition, processing, additives, capped, reasons, isProvisional: p.NovaGroup is null);
    }

    /// <summary>Letra del Nutri-Score con la tabla nutricional (energía, azúcares, saturadas y sal como mínimo).</summary>
    public static char? ComputeGrade(ScoringInput p)
    {
        if (p.EnergyKcal100g is not { } kcal || p.Sugars100g is not { } sugars || p.SaturatedFat100g is not { } sat || p.Salt100g is not { } salt)
            return null;
        if (NutriScore.NotApplicable(p.Categories)) return null;
        return char.ToUpperInvariant(NutriScore.Compute(new NutriScoreInput
        {
            Kind = NutriScore.KindFor(p.Categories),
            EnergyKj = kcal * 4.184m,
            Sugars = sugars,
            SaturatedFat = sat,
            Fat = p.Fat100g,
            Salt = salt,
            Fiber = p.Fiber100g ?? 0,
            Proteins = p.Proteins100g ?? 0,
            HasSweeteners = p.Additives.Any(a => Sweeteners.Contains(AdditiveRiskTable.Normalize(a))),
        }).Grade);
    }

    // Edulcorantes (solo cuentan en bebidas): acesulfamo K, aspartamo, ciclamato, sacarina, sucralosa, glucósidos de esteviol…
    private static readonly HashSet<string> Sweeteners =
        ["en:e950", "en:e951", "en:e952", "en:e954", "en:e955", "en:e960", "en:e960a", "en:e961", "en:e962", "en:e965", "en:e966", "en:e967", "en:e968"];

    public static string LabelFor(int? score) => score switch
    {
        null => "Sin datos suficientes",
        >= 80 => "Excelente",
        >= 55 => "Bueno",
        >= 30 => "Mejorable",
        _ => "Malo",
    };

    private static ScoreResult Result(ScoringInput p, int? score, decimal? n, decimal? pr, decimal? a, bool capped, List<ScoreReason> reasons,
        bool isProvisional = false) => new()
    {
        Provisional = isProvisional,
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
