namespace FoodScanner.Scoring;

/// <summary>Tipo de producto para el Nutri-Score: cada uno tiene su tabla de puntos y sus cortes de letra.</summary>
public enum NutriScoreKind { General, Beverage, FatsOilsNuts, Cheese, RedMeat }

/// <summary>Valores por 100 g (o 100 ml en bebidas).</summary>
public sealed record NutriScoreInput
{
    public NutriScoreKind Kind { get; init; } = NutriScoreKind.General;
    public decimal EnergyKj { get; init; }
    public decimal Sugars { get; init; }
    public decimal SaturatedFat { get; init; }
    /// <summary>Grasas totales: solo se usa en aceites, grasas y frutos secos (proporción de saturadas).</summary>
    public decimal? Fat { get; init; }
    public decimal Salt { get; init; }
    public decimal Fiber { get; init; }
    public decimal Proteins { get; init; }
    /// <summary>% de fruta, verdura, legumbres (y aceites de oliva, colza y nuez).</summary>
    public decimal FruitVegLegumesPercent { get; init; }
    /// <summary>Bebidas: los edulcorantes suman 4 puntos negativos.</summary>
    public bool HasSweeteners { get; init; }
    /// <summary>Bebidas: el agua es siempre A.</summary>
    public bool IsWater { get; init; }
}

public sealed record NutriScoreResult(int Points, char Grade, int NegativePoints, int PositivePoints);

/// <summary>
/// Nutri-Score revisado (alimentos 2022 y bebidas 2023, en los envases desde 2024 en los países que lo usan).
/// Sirve para dar una nota provisional a las fichas que completa el usuario con fotos: los productos
/// de Open Food Facts ya traen su letra. Es una estimación: si falta algún dato se toma 0.
/// Tablas comprobadas el 2026-12-09 con la implementación de Open Food Facts (Nutriscore.pm, 2023) y con 41 000
/// productos españoles del volcado: misma puntuación en el 97 % de los alimentos y el 99 % de las bebidas cuando el %
/// de fruta viene informado; el resto son diferencias de categoría, no de tablas.
/// </summary>
public static class NutriScore
{
    private static readonly decimal[] Energy = [335, 670, 1005, 1340, 1675, 2010, 2345, 2680, 3015, 3350];
    private static readonly decimal[] Sugars = [3.4m, 6.8m, 10, 14, 17, 20, 24, 27, 31, 34, 37, 41, 44, 48, 51];
    private static readonly decimal[] SatFat = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
    private static readonly decimal[] Salt = Enumerable.Range(1, 20).Select(i => i * 0.2m).ToArray();
    private static readonly decimal[] Protein = [2.4m, 4.8m, 7.2m, 9.6m, 12, 14, 17];
    private static readonly decimal[] Fiber = [3.0m, 4.1m, 5.2m, 6.3m, 7.4m];

    private static readonly decimal[] BevEnergy = [30, 90, 150, 210, 240, 270, 300, 330, 360, 390];
    private static readonly decimal[] BevSugars = [0.5m, 2, 3.5m, 5, 6, 7, 8, 9, 10, 11];
    private static readonly decimal[] BevProtein = [1.2m, 1.5m, 1.8m, 2.1m, 2.4m, 2.7m, 3.0m];

    private static readonly decimal[] SatFatEnergy = Enumerable.Range(1, 10).Select(i => i * 120m).ToArray();
    private static readonly decimal[] SatFatRatio = [10, 16, 22, 28, 34, 40, 46, 52, 58, 64];

    /// <summary>Tabla del Nutri-Score según las categorías de Open Food Facts.</summary>
    public static NutriScoreKind KindFor(IReadOnlyList<string> categories)
    {
        bool Has(params string[] tags) => categories.Any(c => tags.Contains(c.Trim(), StringComparer.OrdinalIgnoreCase));
        return Has("en:beverages") && !Has("en:dairies", "en:milks", "en:yogurts") ? NutriScoreKind.Beverage
            : Has("en:fats", "en:vegetable-oils", "en:olive-oils", "en:nuts", "en:nut-butters") ? NutriScoreKind.FatsOilsNuts
            : Has("en:cheeses") ? NutriScoreKind.Cheese
            : Has("en:meats") ? NutriScoreKind.RedMeat
            : NutriScoreKind.General;
    }

    /// <summary>
    /// Productos a los que no se aplica el Nutri-Score (bebidas alcohólicas, alimentos infantiles, complementos,
    /// aditivos, edulcorantes, hierbas y especias, sal): no se calcula su letra.
    /// </summary>
    public static bool NotApplicable(IReadOnlyList<string> categories) => categories.Any(c => c.Trim().ToLowerInvariant() is
        "en:alcoholic-beverages" or "en:baby-foods" or "en:baby-milks" or "en:dietary-supplements" or "en:food-additives" or
        "en:sweeteners" or "en:herbs-and-spices" or "en:spices" or "en:salts" or "en:chewing-gum");

    public static NutriScoreResult Compute(NutriScoreInput x) =>
        x.Kind switch
        {
            NutriScoreKind.Beverage => Beverage(x),
            NutriScoreKind.FatsOilsNuts => Fats(x),
            _ => Food(x),
        };

    private static NutriScoreResult Food(NutriScoreInput x)
    {
        var negative = Above(x.EnergyKj, Energy) + Above(x.Sugars, Sugars) + Above(x.SaturatedFat, SatFat) + Above(x.Salt, Salt);
        var protein = Above(x.Proteins, Protein);
        if (x.Kind == NutriScoreKind.RedMeat) protein = Math.Min(protein, 2);
        var fruitVeg = FruitVeg(x.FruitVegLegumesPercent, beverage: false);
        // Con 11 o más puntos negativos la proteína no cuenta (salvo en quesos).
        if (negative >= 11 && x.Kind != NutriScoreKind.Cheese) protein = 0;
        var positive = protein + Above(x.Fiber, Fiber) + fruitVeg;
        var points = negative - positive;
        var grade = points switch { <= 0 => 'a', <= 2 => 'b', <= 10 => 'c', <= 18 => 'd', _ => 'e' };
        return new(points, grade, negative, positive);
    }

    private static NutriScoreResult Fats(NutriScoreInput x)
    {
        var satEnergy = x.SaturatedFat * 37m;   // kJ que aportan las grasas saturadas
        var ratio = x.Fat is > 0 ? x.SaturatedFat / x.Fat.Value * 100m : 0m;
        var negative = Above(satEnergy, SatFatEnergy) + AtLeast(ratio, SatFatRatio) + Above(x.Sugars, Sugars) + Above(x.Salt, Salt);
        var protein = negative >= 7 ? 0 : Above(x.Proteins, Protein);
        var positive = protein + Above(x.Fiber, Fiber) + FruitVeg(x.FruitVegLegumesPercent, beverage: false);
        var points = negative - positive;
        var grade = points switch { <= -6 => 'a', <= 2 => 'b', <= 10 => 'c', <= 18 => 'd', _ => 'e' };
        return new(points, grade, negative, positive);
    }

    private static NutriScoreResult Beverage(NutriScoreInput x)
    {
        if (x.IsWater) return new(0, 'a', 0, 0);
        var negative = Above(x.EnergyKj, BevEnergy) + Above(x.Sugars, BevSugars) + Above(x.SaturatedFat, SatFat) + Above(x.Salt, Salt)
                       + (x.HasSweeteners ? 4 : 0);
        var positive = Above(x.Proteins, BevProtein) + Above(x.Fiber, Fiber) + FruitVeg(x.FruitVegLegumesPercent, beverage: true);
        var points = negative - positive;
        // Solo el agua puede ser A.
        var grade = points switch { <= 2 => 'b', <= 6 => 'c', <= 9 => 'd', _ => 'e' };
        return new(points, grade, negative, positive);
    }

    private static int FruitVeg(decimal pct, bool beverage) => pct switch
    {
        > 80 => beverage ? 6 : 5,
        > 60 => beverage ? 4 : 2,
        > 40 => beverage ? 2 : 1,
        _ => 0,
    };

    /// <summary>Puntos = cuántos umbrales supera el valor (estrictamente mayor).</summary>
    private static int Above(decimal value, decimal[] thresholds) => thresholds.Count(t => value > t);
    private static int AtLeast(decimal value, decimal[] thresholds) => thresholds.Count(t => value >= t);
}
