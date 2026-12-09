using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging;

namespace FoodScanner.Importer;

/// <summary>Orquesta una importación completa: descarga, lectura, carga y MERGE.</summary>
public sealed class ImportJob(
    DumpDownloader downloader,
    SqlServerProductLoader loader,
    ScoreUpdater scorer,
    ImportOptions options,
    ILogger<ImportJob> logger)
{
    /// <returns>Código de salida: 0 bien, 2 abortada por seguridad.</returns>
    public async Task<int> RunAsync(string? localFile, bool dryRun, CancellationToken ct)
    {
        var path = localFile ?? await downloader.DownloadAsync(ct);
        var stats = new ReadStats();

        if (dryRun)
        {
            using var r = OpenText(path);
            int count = OffCsvReader.Read(r, options.CountryTag, stats).Count();
            logger.LogInformation(
                "Prueba sin base de datos: {Read} filas leídas, {Matched} de {Country}, {Malformed} mal formadas, {Invalid} con código no válido",
                stats.RowsRead, count, options.CountryTag, stats.RowsMalformed, stats.InvalidCode);
            return 0;
        }

        var runId = await loader.StartRunAsync(ct);
        try
        {
            await loader.ClearStagingAsync(ct);

            int staged;
            using (var reader = OpenText(path))
                staged = await loader.BulkLoadAsync(OffCsvReader.Read(reader, options.CountryTag, stats), ct);

            logger.LogInformation("Leídas {Read} filas; {Staged} productos de {Country} en la tabla de paso",
                stats.RowsRead, staged, options.CountryTag);

            var active = await loader.GetActiveCountAsync(ct);
            if (active > 0 && staged < active * options.MinRatioVsActive)
            {
                var msg = $"Abortada: el volcado trae {staged} productos y hay {active} activos (mínimo {options.MinRatioVsActive:P0}).";
                logger.LogError("{Message}", msg);
                await loader.FinishRunAsync(runId, "Aborted", stats, null, msg, ct);
                return 2;
            }

            var result = await loader.MergeAsync(ct);
            logger.LogInformation("Hecho: {Inserted} nuevos, {Updated} actualizados, {Deactivated} desactivados",
                result.Inserted, result.Updated, result.Deactivated);

            await loader.FinishRunAsync(runId, "Succeeded", stats, result, null, ct);

            var scored = await scorer.ScorePendingAsync(ct);
            logger.LogInformation("Notas calculadas: {Scored}", scored);
            return 0;
        }
        catch (Exception ex)
        {
            await loader.FinishRunAsync(runId, "Failed", stats, null, ex.ToString(), CancellationToken.None);
            throw;
        }
    }

    /// <summary>Solo puntuar, sin importar. Con rescoreAll recalcula todos los productos activos.</summary>
    public async Task<int> ScoreOnlyAsync(bool rescoreAll, CancellationToken ct)
    {
        if (rescoreAll)
            logger.LogInformation("Marcados para recalcular: {Count}", await scorer.MarkAllAsync(ct));

        var scored = await scorer.ScorePendingAsync(ct);
        logger.LogInformation("Notas calculadas: {Scored}", scored);
        return 0;
    }

    internal static StreamReader OpenTextFile(string path) => OpenText(path);

    private static StreamReader OpenText(string path)
    {
        Stream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            s = new GZipStream(s, CompressionMode.Decompress);
        return new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20);
    }
}
