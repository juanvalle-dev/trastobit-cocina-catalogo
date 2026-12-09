using System.Net;
using Microsoft.Extensions.Logging;

namespace FoodScanner.Importer;

/// <summary>
/// Descarga el volcado de Open Food Facts a disco. Si ya hay una copia local,
/// pregunta al servidor si ha cambiado (If-Modified-Since) para no bajar 1 GB sin necesidad.
/// </summary>
public sealed class DumpDownloader(HttpClient http, ImportOptions options, ILogger<DumpDownloader> logger)
{
    public async Task<string> DownloadAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(options.DownloadDirectory);
        var fileName = Path.GetFileName(new Uri(options.DumpUrl).LocalPath);
        var target = Path.Combine(options.DownloadDirectory, fileName);
        var partial = target + ".part";

        using var request = new HttpRequestMessage(HttpMethod.Get, options.DumpUrl);
        request.Headers.UserAgent.ParseAdd(options.UserAgent);
        if (File.Exists(target))
            request.Headers.IfModifiedSince = File.GetLastWriteTimeUtc(target);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            logger.LogInformation("El volcado no ha cambiado; se usa la copia local {File}", target);
            return target;
        }

        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        logger.LogInformation("Descargando {Url} ({Size} MB)", options.DumpUrl, total is null ? "?" : (total / 1_048_576).ToString());

        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
        {
            var buffer = new byte[1 << 20];
            long done = 0, nextLog = 100L << 20;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (done >= nextLog)
                {
                    logger.LogInformation("  {Done} MB descargados", done >> 20);
                    nextLog += 100L << 20;
                }
            }

            if (total is not null && done != total)
                throw new IOException($"Descarga incompleta: {done} de {total} bytes.");
        }

        File.Move(partial, target, overwrite: true);
        if (response.Content.Headers.LastModified is { } lastModified)
            File.SetLastWriteTimeUtc(target, lastModified.UtcDateTime);

        logger.LogInformation("Volcado guardado en {File}", target);
        return target;
    }
}
