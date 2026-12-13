namespace FoodScanner.Scoring;

/// <summary>Lo que el motor necesita saber de un producto.</summary>
public sealed record ScoringInput
{
    public required string Code { get; init; }
    public char? NutriscoreGrade { get; init; }          // a..e
    public byte? NovaGroup { get; init; }                // 1..4
    public IReadOnlyList<string> Additives { get; init; } = [];   // etiquetas OFF: en:e250...
    public IReadOnlyList<string> Categories { get; init; } = [];  // etiquetas OFF: en:waters...
    public bool HasIngredients { get; init; }
    public decimal? Fat100g { get; init; }
    public decimal? SaturatedFat100g { get; init; }
    public decimal? Sugars100g { get; init; }
    public decimal? Salt100g { get; init; }
    public decimal? Fiber100g { get; init; }
    public decimal? EnergyKcal100g { get; init; }
    public decimal? Proteins100g { get; init; }
    /// <summary>El NOVA no viene de Open Food Facts: se ha estimado con la lista de ingredientes.</summary>
    public bool NovaEstimated { get; init; }
}

public enum AdditiveRisk { Low, Moderate, High }

public enum ReasonKind { Nutrition, Processing, Additive, Nutrient, Category, MissingData }

public enum ReasonEffect { Positive, Negative, Neutral }

/// <summary>Un motivo de la nota, para mostrar en la ficha. Text va en español.</summary>
public sealed record ScoreReason(ReasonKind Kind, ReasonEffect Effect, string Text, string? SourceUrl = null);

public sealed record ScoreResult
{
    public required string Code { get; init; }

    /// <summary>0..100, o null si no hay datos suficientes.</summary>
    public int? Score { get; init; }

    /// <summary>Excelente | Bueno | Mejorable | Malo | Sin datos suficientes</summary>
    public required string Label { get; init; }

    public decimal? NutritionPoints { get; init; }   // sobre 50
    public decimal? ProcessingPoints { get; init; }  // sobre 25
    public decimal? AdditivePoints { get; init; }    // sobre 25
    public bool CappedByHighRiskAdditive { get; init; }
    /// <summary>
    /// Nota provisional: faltan los ingredientes o el grado de procesado y la parte que falta cuenta la mitad de sus
    /// puntos. No pasa de 75 sin ingredientes. Se enseña marcada y con la invitación a completar la ficha.
    /// </summary>
    public bool Provisional { get; init; }
    public required IReadOnlyList<ScoreReason> Reasons { get; init; }
    public required string EngineVersion { get; init; }
}
