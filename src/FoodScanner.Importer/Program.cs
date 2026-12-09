// Importador de Open Food Facts (fases 1 y 2)
//
// Modo catálogo (el que usa la app, sin servidor ni SQL Server):
//   dotnet run -- --catalog out/catalog.db              descarga el volcado y genera el catálogo SQLite
//   dotnet run -- --catalog out/catalog.db --file x.gz  con un volcado ya descargado
//
// Modo SQL Server (aparcado; para cuando haya servidor propio):
//   dotnet run                         descarga el volcado e importa
//   dotnet run -- --file ruta.csv.gz   usa un volcado ya descargado
//   dotnet run -- --dry-run            solo lee y cuenta, sin tocar la base de datos
//   dotnet run -- --score-only         solo calcula las notas pendientes
//   dotnet run -- --rescore-all        recalcula todas las notas (tras cambiar el motor)
//
// Configuración en appsettings.json o variables de entorno
// (p. ej. ConnectionStrings__FoodScanner, Import__CountryTag).

using FoodScanner.Importer;
using FoodScanner.Scoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var file = ArgValue(args, "--file");
var catalog = ArgValue(args, "--catalog");
var dryRun = args.Contains("--dry-run");
var scoreOnly = args.Contains("--score-only");
var rescoreAll = args.Contains("--rescore-all");

// Los argumentos propios no se pasan a la configuración, y la raíz de contenido es la carpeta
// del ejecutable para encontrar appsettings.json aunque se lance desde un programador de tareas.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = Array.Empty<string>(),
    ContentRootPath = AppContext.BaseDirectory,
});

var options = builder.Configuration.GetSection("Import").Get<ImportOptions>() ?? new ImportOptions();
builder.Services.AddSingleton(options);
builder.Services.AddHttpClient<DumpDownloader>(c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddSingleton<ScoringEngine>(_ => new ScoringEngine());
builder.Services.AddSingleton<CatalogWriter>();
builder.Services.AddSingleton<CatalogJob>();

// Los servicios de SQL Server solo se registran si hacen falta: el modo catálogo no necesita base de datos.
if (catalog is null)
{
    var connectionString = builder.Configuration.GetConnectionString("FoodScanner")
        ?? throw new InvalidOperationException("Falta la cadena de conexión 'FoodScanner'.");

    builder.Services.AddSingleton(sp => new SqlServerProductLoader(
        connectionString, options, sp.GetRequiredService<ILogger<SqlServerProductLoader>>()));
    builder.Services.AddSingleton(sp => new ScoreUpdater(
        connectionString, sp.GetRequiredService<ScoringEngine>(), sp.GetRequiredService<ILogger<ScoreUpdater>>()));
    builder.Services.AddSingleton<ImportJob>();
}

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILogger<Program>>();

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

try
{
    if (catalog is not null)
        return await host.Services.GetRequiredService<CatalogJob>().RunAsync(file, catalog, cts.Token);

    var job = host.Services.GetRequiredService<ImportJob>();
    return scoreOnly || rescoreAll
        ? await job.ScoreOnlyAsync(rescoreAll, cts.Token)
        : await job.RunAsync(file, dryRun, cts.Token);
}
catch (OperationCanceledException)
{
    logger.LogWarning("Importación cancelada");
    return 130;
}
catch (Exception ex)
{
    logger.LogCritical(ex, "La importación ha fallado");
    return 1;
}

static string? ArgValue(string[] args, string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
