namespace FoodScanner.Importer;

public sealed class ImportOptions
{
    /// <summary>URL del volcado CSV (tabuladores, gzip) de Open Food Facts.</summary>
    public string DumpUrl { get; set; } = "https://static.openfoodfacts.org/data/en.openfoodfacts.org.products.csv.gz";

    /// <summary>Carpeta donde se guarda el volcado descargado.</summary>
    public string DownloadDirectory { get; set; } = "data";

    /// <summary>Etiqueta de país de Open Food Facts por la que se filtra.</summary>
    public string CountryTag { get; set; } = "en:spain";

    /// <summary>
    /// Modo catálogo: prefijos de EAN-13 que entran aunque no estén marcados en el país (84 = GS1 España).
    /// Medido el 2026-12-09: unos 54 000 productos más (un 15 %), casi todos marcados solo en Francia.
    /// </summary>
    public string[] ExtraCodePrefixes { get; set; } = ["84"];

    /// <summary>Open Food Facts exige un User-Agent propio que identifique la app.</summary>
    public string UserAgent { get; set; } = "FoodScanner-Importer/0.1";

    /// <summary>Filas por lote en la carga masiva.</summary>
    public int BatchSize { get; set; } = 20_000;

    /// <summary>
    /// Seguridad: si el volcado trae menos de esta proporción de los productos activos actuales,
    /// se aborta para no desactivar productos por una descarga incompleta.
    /// </summary>
    public double MinRatioVsActive { get; set; } = 0.8;

    /// <summary>Mínimo de productos para dar por bueno un catálogo (modo --catalog).</summary>
    public int MinCatalogProducts { get; set; } = 50_000;
}
