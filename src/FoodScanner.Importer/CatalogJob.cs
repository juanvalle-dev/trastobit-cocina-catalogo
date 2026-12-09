using Microsoft.Extensions.Logging;

namespace FoodScanner.Importer;

/// <summary>Descarga el volcado (o usa uno local) y genera el catálogo SQLite para la app. No usa SQL Server.</summary>
public sealed class CatalogJob(DumpDownloader downloader, CatalogWriter writer, ImportOptions options, ILogger<CatalogJob> logger)
{
    public async Task<int> RunAsync(string? localFile, string outputPath, CancellationToken ct)
    {
        var path = localFile ?? await downloader.DownloadAsync(ct);
        var stats = new ReadStats();

        using var reader = ImportJob.OpenTextFile(path);
        var prefixes = options.ExtraCodePrefixes;
        var count = writer.Write(outputPath, OffCsvReader.Read(reader, options.CountryTag, stats, prefixes),
            $"Open Food Facts, volcado CSV, país {options.CountryTag}" +
            (prefixes.Length > 0 ? $" y códigos {string.Join(", ", prefixes)}" : ""));

        logger.LogInformation("Leídas {Read} filas; {Count} productos ({ByCode} solo por el código); {Malformed} mal formadas; {Invalid} con código no válido",
            stats.RowsRead, count, stats.RowsMatchedByCode, stats.RowsMalformed, stats.InvalidCode);

        // Seguridad: un catálogo casi vacío suele ser una descarga rota. Mejor fallar que publicarlo.
        if (count < options.MinCatalogProducts)
        {
            logger.LogError("Catálogo demasiado pequeño ({Count} < {Min}); no se debe publicar.", count, options.MinCatalogProducts);
            return 2;
        }
        return 0;
    }
}
