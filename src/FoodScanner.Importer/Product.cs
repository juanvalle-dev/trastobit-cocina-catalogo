namespace FoodScanner.Importer;

/// <summary>Producto tal como lo guardamos, ya limpio y validado.</summary>
public sealed record Product
{
    public required string Code { get; init; }
    public string? Name { get; init; }
    public string? Brands { get; init; }
    public string? Quantity { get; init; }
    public string? MainCategory { get; init; }
    public string? Categories { get; init; }
    public string? IngredientsText { get; init; }
    public string? Allergens { get; init; }
    public string? Traces { get; init; }
    public string? Additives { get; init; }
    public string? Labels { get; init; }
    public byte? NovaGroup { get; init; }
    public char? NutriscoreGrade { get; init; }
    public short? NutriscoreScore { get; init; }
    public decimal? EnergyKcal100g { get; init; }
    public decimal? Fat100g { get; init; }
    public decimal? SaturatedFat100g { get; init; }
    public decimal? Carbohydrates100g { get; init; }
    public decimal? Sugars100g { get; init; }
    public decimal? Fiber100g { get; init; }
    public decimal? Proteins100g { get; init; }
    public decimal? Salt100g { get; init; }
    public string? ImageUrl { get; init; }
    public DateTime? SourceLastModifiedUtc { get; init; }
}

/// <summary>Contadores de la lectura del volcado.</summary>
public sealed class ReadStats
{
    public long RowsRead { get; set; }
    public int RowsMatched { get; set; }
    /// <summary>De las anteriores, las que entran solo por el prefijo del código (no marcadas en el país).</summary>
    public int RowsMatchedByCode { get; set; }
    public int RowsMalformed { get; set; }
    public int InvalidCode { get; set; }
}
