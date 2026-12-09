using System.Globalization;

namespace FoodScanner.Importer;

/// <summary>
/// Lee el volcado CSV de Open Food Facts (separado por tabuladores, sin comillas)
/// y devuelve solo los productos del país indicado, ya validados. Con prefijos de código (p. ej. "84", GS1 España)
/// también entran los EAN-13 de ese prefijo aunque Open Food Facts los tenga marcados solo en otros países:
/// son productos de fabricantes españoles que a menudo solo se etiquetaron donde se escanearon primero.
/// Las columnas se localizan por nombre, admitiendo nombres antiguos y nuevos.
/// </summary>
public static class OffCsvReader
{
    // Tamaños máximos de las columnas acotadas en dbo.Product
    private const int MaxName = 400, MaxBrands = 400, MaxQuantity = 100, MaxMainCategory = 200,
                      MaxAllergens = 1000, MaxTraces = 1000, MaxImageUrl = 500;

    public static IEnumerable<Product> Read(TextReader reader, string countryTag, ReadStats stats,
        IReadOnlyCollection<string>? codePrefixes = null)
    {
        var prefixes = codePrefixes ?? [];
        var headerLine = reader.ReadLine()
            ?? throw new InvalidDataException("El volcado está vacío: no hay cabecera.");

        var columns = Columns.FromHeader(headerLine.Split('\t'));

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            stats.RowsRead++;

            // Prefiltro barato antes de partir la línea: la mayoría de filas no son del país.
            var maybeCountry = line.Contains(countryTag, StringComparison.Ordinal);
            if (!maybeCountry && (prefixes.Count == 0 || (columns.Code == 0 && !prefixes.Any(px => line.StartsWith(px, StringComparison.Ordinal)))))
                continue;

            var f = line.Split('\t');
            if (f.Length < columns.Count)
            {
                stats.RowsMalformed++;
                continue;
            }

            var code = f[columns.Code].Trim();
            var byCountry = maybeCountry && HasTag(f[columns.Countries], countryTag);
            var byCode = !byCountry && code.Length == 13 && prefixes.Any(px => code.StartsWith(px, StringComparison.Ordinal));
            if (!byCountry && !byCode)
                continue;

            if (!IsValidBarcode(code))
            {
                stats.InvalidCode++;
                continue;
            }

            stats.RowsMatched++;
            if (byCode) stats.RowsMatchedByCode++;
            yield return Map(f, columns, code);
        }
    }

    private static Product Map(string[] f, Columns c, string code) => new()
    {
        Code = code,
        Name = Text(f, c.NameEs, MaxName) ?? Text(f, c.Name, MaxName),
        Brands = Text(f, c.Brands, MaxBrands),
        Quantity = Text(f, c.Quantity, MaxQuantity),
        MainCategory = Text(f, c.MainCategory, MaxMainCategory),
        Categories = Text(f, c.Categories),
        IngredientsText = Text(f, c.IngredientsEs) ?? Text(f, c.Ingredients),
        Allergens = Text(f, c.Allergens, MaxAllergens),
        Traces = Text(f, c.Traces, MaxTraces),
        Additives = Text(f, c.Additives),
        Labels = Text(f, c.Labels),
        NovaGroup = Nova(Text(f, c.Nova)),
        NutriscoreGrade = Grade(Text(f, c.NutriscoreGrade)),
        NutriscoreScore = Score(Text(f, c.NutriscoreScore)),
        EnergyKcal100g = Number(Text(f, c.EnergyKcal), max: 1000m),
        Fat100g = Number(Text(f, c.Fat), max: 100m),
        SaturatedFat100g = Number(Text(f, c.SaturatedFat), max: 100m),
        Carbohydrates100g = Number(Text(f, c.Carbohydrates), max: 100m),
        Sugars100g = Number(Text(f, c.Sugars), max: 100m),
        Fiber100g = Number(Text(f, c.Fiber), max: 100m),
        Proteins100g = Number(Text(f, c.Proteins), max: 100m),
        Salt100g = Number(Text(f, c.Salt), max: 100m),
        ImageUrl = Text(f, c.ImageUrl, MaxImageUrl),
        SourceLastModifiedUtc = UnixTime(Text(f, c.LastModified)),
    };

    internal static bool IsValidBarcode(string code)
    {
        if (code.Length < 8 || code.Length > 14) return false;
        foreach (var ch in code)
            if (ch is < '0' or > '9') return false;
        return true;
    }

    /// <summary>¿La lista separada por comas contiene exactamente esta etiqueta?</summary>
    internal static bool HasTag(string list, string tag)
    {
        int start = 0;
        while ((start = list.IndexOf(tag, start, StringComparison.Ordinal)) >= 0)
        {
            int end = start + tag.Length;
            bool leftOk = start == 0 || list[start - 1] == ',';
            bool rightOk = end == list.Length || list[end] == ',';
            if (leftOk && rightOk) return true;
            start = end;
        }
        return false;
    }

    private static string? Text(string[] f, int index, int maxLength = int.MaxValue)
    {
        if (index < 0) return null;
        var s = f[index].Trim();
        if (s.Length == 0) return null;
        return s.Length > maxLength ? s[..maxLength] : s;
    }

    internal static decimal? Number(string? s, decimal max)
    {
        if (s is null) return null;
        if (!decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        if (v < 0 || v > max) return null;          // valores imposibles = dato erróneo
        return Math.Round(v, 3);
    }

    private static byte? Nova(string? s) =>
        byte.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v is >= 1 and <= 4 ? v : null;

    private static char? Grade(string? s)
    {
        if (s is not { Length: 1 }) return null;      // "unknown", "not-applicable"... -> sin nota
        var ch = char.ToLowerInvariant(s[0]);
        return ch is >= 'a' and <= 'e' ? ch : null;
    }

    private static short? Score(string? s) =>
        short.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) && v is >= -20 and <= 60 ? v : null;

    private static DateTime? UnixTime(string? s) =>
        long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t > 0
            ? DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime
            : null;

    /// <summary>Posición de cada columna en la cabecera (-1 si no existe).</summary>
    private sealed class Columns
    {
        public int Count { get; private init; }
        public int Code, Countries, NameEs, Name, Brands, Quantity, MainCategory, Categories, IngredientsEs, Ingredients,
                   Allergens, Traces, Additives, Labels, Nova, NutriscoreGrade, NutriscoreScore,
                   EnergyKcal, Fat, SaturatedFat, Carbohydrates, Sugars, Fiber, Proteins, Salt,
                   ImageUrl, LastModified;

        public static Columns FromHeader(string[] header)
        {
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < header.Length; i++)
                index.TryAdd(header[i].Trim(), i);

            int Find(params string[] names)
            {
                foreach (var n in names)
                    if (index.TryGetValue(n, out var i)) return i;
                return -1;
            }

            var c = new Columns
            {
                Count = header.Length,
                Code = Find("code"),
                Countries = Find("countries_tags"),
                NameEs = Find("product_name_es"),
                Name = Find("product_name"),
                Brands = Find("brands"),
                Quantity = Find("quantity"),
                MainCategory = Find("main_category"),
                Categories = Find("categories_tags"),
                IngredientsEs = Find("ingredients_text_es"),
                Ingredients = Find("ingredients_text"),
                Allergens = Find("allergens_tags", "allergens"),
                Traces = Find("traces_tags", "traces"),
                Additives = Find("additives_tags"),
                Labels = Find("labels_tags"),
                Nova = Find("nova_group"),
                NutriscoreGrade = Find("nutriscore_grade", "nutrition_grade_fr"),
                NutriscoreScore = Find("nutriscore_score", "nutrition-score-fr_100g"),
                EnergyKcal = Find("energy-kcal_100g"),
                Fat = Find("fat_100g"),
                SaturatedFat = Find("saturated-fat_100g"),
                Carbohydrates = Find("carbohydrates_100g"),
                Sugars = Find("sugars_100g"),
                Fiber = Find("fiber_100g"),
                Proteins = Find("proteins_100g"),
                Salt = Find("salt_100g"),
                ImageUrl = Find("image_url"),
                LastModified = Find("last_modified_t"),
            };

            if (c.Code < 0 || c.Countries < 0)
                throw new InvalidDataException("La cabecera no tiene las columnas obligatorias 'code' y 'countries_tags'.");

            return c;
        }
    }
}
