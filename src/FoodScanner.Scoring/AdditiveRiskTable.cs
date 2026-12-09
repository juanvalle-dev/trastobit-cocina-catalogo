using System.Reflection;
using System.Text.Json;

namespace FoodScanner.Scoring;

/// <summary>
/// Riesgo de sobreexposición de cada aditivo (evaluaciones EFSA publicadas por Open Food Facts).
/// Un aditivo que no está en la tabla se considera sin riesgo conocido.
/// </summary>
public sealed class AdditiveRiskTable
{
    private readonly Dictionary<string, AdditiveRisk> _risks;

    public AdditiveRiskTable(IDictionary<string, AdditiveRisk> risks) =>
        _risks = new Dictionary<string, AdditiveRisk>(risks, StringComparer.OrdinalIgnoreCase);

    /// <summary>Tabla incluida en la librería (additive-risks.json).</summary>
    public static AdditiveRiskTable Default { get; } = LoadEmbedded();

    public AdditiveRisk? Get(string additiveTag) =>
        _risks.TryGetValue(Normalize(additiveTag), out var r) ? r : null;

    /// <summary>Acepta "en:e250", "E250", "e250" o "en:e250-sodium-nitrite".</summary>
    internal static string Normalize(string tag)
    {
        var t = tag.Trim().ToLowerInvariant();
        if (!t.StartsWith("en:", StringComparison.Ordinal)) t = "en:" + t;
        var dash = t.IndexOf('-');
        return dash > 0 ? t[..dash] : t;
    }

    public static AdditiveRiskTable FromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var risks = new Dictionary<string, AdditiveRisk>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (p.Name.StartsWith('_') || p.Value.ValueKind != JsonValueKind.String) continue;
            risks[Normalize(p.Name)] = p.Value.GetString() switch
            {
                "high" => AdditiveRisk.High,
                "moderate" => AdditiveRisk.Moderate,
                "low" => AdditiveRisk.Low,
                var other => throw new InvalidDataException($"Riesgo desconocido '{other}' para {p.Name}."),
            };
        }
        return new AdditiveRiskTable(risks);
    }

    private static AdditiveRiskTable LoadEmbedded()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().Single(n => n.EndsWith("additive-risks.json", StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return FromJson(reader.ReadToEnd());
    }
}
