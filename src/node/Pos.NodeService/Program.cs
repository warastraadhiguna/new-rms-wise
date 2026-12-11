using Microsoft.Extensions.Configuration.Json;
using MySqlConnector;
using Pos.NodeService.Api;
using Pos.NodeService.Auth;
using Pos.NodeService.Data;
using Pos.NodeService.Sales;
using Pos.NodeService.Shifts;
using Pos.NodeService.Dev;
using Pos.NodeService.Devices;
using Pos.NodeService.Health;
using Pos.NodeService.Hosting;
using Pos.NodeService.Operations;
using Pos.NodeService.Nodes;
using Pos.NodeService.Stock;
using Pos.NodeService.Sync;
using Pos.Shared.Sync;

// As the Windows service "PosNodeService" the working folder is System32: settings and migrations are read next to the exe.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = ServiceHosting.IsWindowsService ? AppContext.BaseDirectory : null,
});
builder.Host.UseWindowsService(o => o.ServiceName = ServiceHosting.ServiceName);
builder.Logging.AddFileLogging();

// Optional, git-ignored: holds ConnectionStrings:Pos and Node:Code. Placed right after the other JSON
// files so environment variables and command-line arguments still override it.
// Installed stores (not Development): the installer writes %ProgramData%\PosNodeService\config\appsettings.Local.json
// (configure), so an upgrade that replaces the program folder keeps the settings; it wins over the program folder's.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
var localSources = 1;
if (!builder.Environment.IsDevelopment())
{
    builder.Configuration.AddJsonFile(ServiceHosting.LocalSettingsPath, optional: true, reloadOnChange: false);
    localSources = 2;
}
var sources = builder.Configuration.Sources;
var localSettings = sources.Skip(sources.Count - localSources).ToList();
for (var i = 0; i < localSources; i++)
    sources.RemoveAt(sources.Count - 1);
var insertAt = sources.ToList().FindLastIndex(s => s is JsonConfigurationSource) + 1;
foreach (var source in localSettings)
    sources.Insert(insertAt++, source);

builder.Services.ConfigureHttpJsonOptions(o => PosJson.Configure(o.SerializerOptions));
builder.Services.AddSingleton(TimeProvider.System);

// Read lazily (after Build) so test hosts and later configuration sources can override them.
builder.Services.AddSingleton(sp =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();
    return new DbConnectionFactory(
        PosConnectionString(configuration),
        configuration.GetValue<int?>("Database:LockWaitTimeoutSeconds"));
});
builder.Services.AddSingleton(sp =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();
    return new DatabaseMigrator(
        PosConnectionString(configuration),
        configuration["Database:MigrationsPath"] ?? Path.Combine(AppContext.BaseDirectory, "migrations"),
        sp.GetRequiredService<ILoggerFactory>().CreateLogger("Pos.Migrations"));
});
builder.Services.AddSingleton(sp => new NodeIdentity(
    sp.GetRequiredService<DbConnectionFactory>(),
    sp.GetRequiredService<IConfiguration>()["Node:Code"] ?? ""));
builder.Services.AddSingleton<TransactionRunner>();
builder.Services.AddSingleton(sp => new StockPostingService(sp.GetRequiredService<TransactionRunner>()));
builder.Services.AddSingleton<DeviceActivationService>();
builder.Services.AddSingleton<StockIntegrityStatus>();
builder.Services.AddSingleton<StockIntegrityService>();
builder.Services.AddSingleton<StockQueryService>();
builder.Services.AddSingleton<StockCardService>();
builder.Services.AddSingleton<LocationTransferService>();
builder.Services.AddSingleton<GoodsReceiptService>();
builder.Services.AddSingleton<StockCountService>();
builder.Services.AddSingleton<StockCountAdjuster>();
builder.Services.AddSingleton<StockAdjustmentService>();
builder.Services.AddHostedService<StockIntegrityWorker>();
builder.Services.AddPosAuth();
builder.Services.AddSingleton<ShiftService>();
builder.Services.AddSingleton(sp => new SaleService(
    sp.GetRequiredService<TransactionRunner>(), sp.GetRequiredService<NodeIdentity>(), sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<AuthService>()));
builder.Services.AddSingleton<Pos.NodeService.Catalog.ProductSearchService>();
builder.Services.AddSingleton<CartCancellationService>();
builder.Services.AddSingleton<SalesConfigService>();
builder.Services.AddSingleton<SaleDetailService>();
builder.Services.AddSingleton<SalesListService>();
builder.Services.AddSingleton<SaleVoidService>();
builder.Services.AddSingleton<SaleReturnService>();
builder.Services.AddSingleton<Pos.NodeService.Customers.CustomerSearchService>();
// Sync with HQ (docs/sync-contract.md): section Sync, token in a DPAPI file, background worker.
builder.Services.AddSingleton(sp => sp.GetRequiredService<IConfiguration>().GetSection("Sync").Get<SyncOptions>() ?? new SyncOptions());
builder.Services.AddSingleton(sp => new SyncTokenStore(sp.GetRequiredService<SyncOptions>().TokenFile));
builder.Services.AddHttpClient(HqSyncClient.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip });
builder.Services.AddSingleton(sp => new HqSyncClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(HqSyncClient.HttpClientName),
    sp.GetRequiredService<SyncOptions>(), sp.GetRequiredService<SyncTokenStore>()));
builder.Services.AddSingleton<SyncStatus>();
builder.Services.AddSingleton<MasterDataApplier>();
builder.Services.AddSingleton<OutboxPusher>();
builder.Services.AddSingleton<SyncAgent>();
builder.Services.AddSingleton<NodeInitialization>();
builder.Services.AddSingleton<NodeInitializer>();
builder.Services.AddSingleton<SyncStatusService>();
builder.Services.AddSingleton<SyncTrigger>();
builder.Services.AddSingleton<OutboxAdminService>();
builder.Services.AddHostedService<SyncWorker>();
// Daily mysqldump backup (section Backup), state in /health and the heartbeat.
builder.Services.AddSingleton(sp => sp.GetRequiredService<IConfiguration>().GetSection("Backup").Get<BackupOptions>() ?? new BackupOptions());
builder.Services.AddSingleton<BackupStatus>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddHostedService<BackupWorker>();
// "Where is the PC Server?" answers for cashier PCs on the LAN (UDP 5081, section Discovery).
builder.Services.AddSingleton<DiscoveryResponder>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DiscoveryResponder>());
builder.Services.AddSingleton<DevSeeder>(sp => new DevSeeder(
    sp.GetRequiredService<TransactionRunner>(), sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILoggerFactory>().CreateLogger("Pos.DevSeed")));

var app = builder.Build();
var startupLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Pos.Startup");

// As a service (SYSTEM) the keys folder is only for SYSTEM and Administrators; the backups folder is restricted when written.
var restrictFolders = app.Configuration.GetValue("Security:RestrictDataFolders", ServiceHosting.IsWindowsService);
if (restrictFolders)
{
    try
    {
        ServiceHosting.EnsureFolder(Path.GetDirectoryName(Path.GetFullPath(app.Configuration["Auth:KeyPath"] ?? SigningKeyStore.DefaultPath))!, restrict: true);
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
    {
        startupLog.LogCritical("Cannot secure the keys folder: {Error}. Run as the service (SYSTEM) or as administrator. Stopping.", ex.Message);
        return 1;
    }
}

// `Pos.NodeService configure --input <json> [--result <file>] [--test-only]` (installer, PC Server): check MySQL and HQ,
// then write the machine settings and store the sync token. Needs no configured database.
if (args.Length > 0 && args[0] == "configure")
{
    string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    var inputPath = Option("--input");
    var resultPath = Option("--result");
    ConfigureResult outcome;
    try
    {
        if (inputPath is null)
            throw new ArgumentException("Usage: Pos.NodeService configure --input <json> [--result <file>] [--test-only]");
        var input = Pos.Shared.Install.StoreServerInput.Parse(await File.ReadAllTextAsync(inputPath));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        outcome = await new StoreConfigurator(http).RunAsync(input, args.Contains("--test-only"),
            app.Configuration["Install:SettingsPath"] ?? ServiceHosting.LocalSettingsPath, app.Services.GetRequiredService<SyncTokenStore>(),
            CancellationToken.None);
        startupLog.LogInformation("configure {Input}: {Result}", input, outcome.Success ? "ok" : "refused");
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
    {
        outcome = new ConfigureResult([ex.Message], []);
    }
    if (resultPath is not null)
        await File.WriteAllTextAsync(resultPath, outcome.ToText());
    Console.WriteLine(outcome.ToText());
    return outcome.Success ? 0 : 1;
}

// `Pos.NodeService set-sync-token <token>`: store the token from HQ (DPAPI), then exit. Needs no database.
if (args.Length > 0 && args[0] == "set-sync-token")
{
    if (args.Length < 2)
    {
        startupLog.LogCritical("Usage: Pos.NodeService set-sync-token <token from HQ, Toko & Gudang>");
        return 1;
    }
    var store = app.Services.GetRequiredService<SyncTokenStore>();
    store.Save(args[1]);
    startupLog.LogInformation("Sync token saved (encrypted) in {Path}.", store.Path);
    return 0;
}

if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Pos")))
{
    startupLog.LogCritical("ConnectionStrings:Pos is not configured. Add it to appsettings.Local.json. Stopping.");
    return 1;
}
if (string.IsNullOrWhiteSpace(app.Configuration["Node:Code"]))
{
    startupLog.LogCritical("Node:Code is not configured (e.g. \"TK01\"). Add it to appsettings.Local.json. Stopping.");
    return 1;
}

// At boot MySQL may start after this service: as a service, wait for it (Database:StartupWaitSeconds, default 180).
ServerVersionCheckResult server;
var waitUntil = DateTime.UtcNow.AddSeconds(app.Configuration.GetValue("Database:StartupWaitSeconds", ServiceHosting.IsWindowsService ? 180 : 0));
while (true)
{
    try
    {
        server = await ServerVersionCheck.CheckAsync(app.Services.GetRequiredService<DbConnectionFactory>());
        break;
    }
    catch (MySqlException ex) when (DateTime.UtcNow < waitUntil)
    {
        startupLog.LogWarning("Database not reachable yet ({Error}); retrying in 5 s.", ex.Message);
        await Task.Delay(TimeSpan.FromSeconds(5));
    }
    catch (MySqlException ex)
    {
        startupLog.LogCritical("Cannot connect to the database: {Error}. Node Service stopped.", ex.Message);
        return 1;
    }
}
if (!server.Supported)
{
    startupLog.LogCritical("Unsupported database server: {Reason} Node Service stopped.", server.Reason);
    return 1;
}
startupLog.LogInformation("Database server: {Product} {Version}.", server.Product, server.Version);

var migration = app.Services.GetRequiredService<DatabaseMigrator>().Migrate();
if (!migration.Successful)
{
    if (migration.FailedScript is null)
        startupLog.LogCritical("Database migration could not start: {Error}. Node Service stopped.", migration.Error);
    else
        startupLog.LogCritical("Database migration failed in script {Script}: {Error}. Node Service stopped; no later script was applied.",
            migration.FailedScript, migration.Error);
    return 1;
}
startupLog.LogInformation("Database migrations applied: {Count} ({Scripts}).",
    migration.ScriptsApplied.Count, migration.ScriptsApplied.Count == 0 ? "up to date" : string.Join(", ", migration.ScriptsApplied));

var notInnoDb = await StorageEngineCheck.NonInnoDbTablesAsync(app.Services.GetRequiredService<DbConnectionFactory>());
if (notInnoDb.Count > 0)
{
    startupLog.LogCritical("Tables that are not InnoDB: {Tables}. Node Service stopped; convert them with ALTER TABLE ... ENGINE=InnoDB.",
        string.Join(", ", notInnoDb));
    return 1;
}

// The node's signing key is created on the first start (or loaded) before any request arrives.
try
{
    var tokens = app.Services.GetRequiredService<TokenService>();
    startupLog.LogInformation("Access tokens: issuer {Issuer}, lifetime {Hours} h, key {Path}.",
        tokens.Issuer, tokens.Lifetime.TotalHours, app.Configuration["Auth:KeyPath"] ?? SigningKeyStore.DefaultPath);
}
catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
{
    startupLog.LogCritical("Cannot load or create the JWT signing key: {Error}. Node Service stopped.", ex.Message);
    return 1;
}

// `dotnet run -- seed-dev`: development data only, then exit. Refuses databases not named *_dev.
if (args.Contains("seed-dev"))
{
    var database = new MySqlConnectionStringBuilder(PosConnectionString(app.Configuration)).Database;
    if (!database.EndsWith("_dev", StringComparison.OrdinalIgnoreCase))
    {
        startupLog.LogCritical("seed-dev refused: database '{Database}' does not end with '_dev'.", database);
        return 1;
    }
    var nodeCode = app.Services.GetRequiredService<NodeIdentity>().Code;
    await app.Services.GetRequiredService<DevSeeder>().SeedAsync(nodeCode);
    return 0;
}

// `init-from-hq`: an empty node database gets all master data from HQ, then the node may sell.
if (args.Contains("init-from-hq"))
{
    var result = await app.Services.GetRequiredService<NodeInitializer>().RunAsync(CancellationToken.None);
    if (result.Success)
        startupLog.LogInformation("{Message}", result.Message);
    else
        startupLog.LogCritical("init-from-hq failed: {Message}", result.Message);
    return result.Success ? 0 : 1;
}

// `add-device "<name>"` (DEVELOPMENT ONLY, databases *_dev): an active cashier PC without asking HQ; prints its credential
// (desktop: `Pos.Desktop --set-device-credential <credential>`). Real PCs are activated through HQ (Tugas 18b).
if (args.Length > 0 && args[0] == "add-device")
{
    var database = new MySqlConnectionStringBuilder(PosConnectionString(app.Configuration)).Database;
    if (!database.EndsWith("_dev", StringComparison.OrdinalIgnoreCase))
    {
        startupLog.LogCritical("add-device refused: database '{Database}' does not end with '_dev'. Activate the PC from the cashier app; HQ approves it.", database);
        return 1;
    }
    var name = args.Length > 1 ? string.Join(' ', args.Skip(1)) : "Kasir PC";
    var credential = await DevDevices.AddAsync(app.Services.GetRequiredService<DbConnectionFactory>(),
        await app.Services.GetRequiredService<NodeIdentity>().GetAsync(), name);
    startupLog.LogInformation("Device \"{Name}\" registered (development). Credential: {Credential}", name, credential);
    return 0;
}

// Before init-from-hq this node's row does not exist yet; anything that needs it (also the per-request user check in
// authentication) answers 503 node_not_configured instead of an error page.
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (NodeNotFoundException ex) when (!context.Response.HasStarted)
    {
        context.Response.Clear();
        await Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable, title: "node_not_configured",
            extensions: new Dictionary<string, object?> { ["code"] = "node_not_configured" }).ExecuteAsync(context);
    }
});
// Explicit, so authentication runs inside the handler above (otherwise it is added in front of it).
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthEndpoints(server);
app.MapApiV1();

app.Run();
return 0;

static string PosConnectionString(IConfiguration configuration) =>
    configuration.GetConnectionString("Pos")
    ?? throw new InvalidOperationException("ConnectionStrings:Pos is not configured. Add it to appsettings.Local.json.");

public partial class Program;
