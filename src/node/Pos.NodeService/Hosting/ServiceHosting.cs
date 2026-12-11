using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using Serilog;

namespace Pos.NodeService.Hosting;

/// <summary>
/// Running the Node Service as the Windows service "PosNodeService" (automatic start, restart on failure: set by the
/// installer, <c>deploy/windows/install-service.ps1</c>). Data lives under <c>%ProgramData%\PosNodeService</c>:
/// keys (DPAPI LocalMachine files), logs (daily files, 30 days) and backups (daily mysqldump, 14 days). As a service the
/// keys and backups folders are restricted to SYSTEM and Administrators (<c>Security:RestrictDataFolders</c>).
/// </summary>
public static class ServiceHosting
{
    public const string ServiceName = "PosNodeService";

    /// <summary>Every interface, port 5080: other cashier PCs and tablets on the LAN connect to it (setting <c>Urls</c>).</summary>
    public const string DefaultUrls = "http://0.0.0.0:5080";

    public const int DefaultLogRetainDays = 30;

    public static bool IsWindowsService => WindowsServiceHelpers.IsWindowsService();

    public static string DataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ServiceName);

    public static string KeysFolder => Path.Combine(DataRoot, "keys");

    public static string LogsFolder => Path.Combine(DataRoot, "logs");

    public static string BackupsFolder => Path.Combine(DataRoot, "backups");

    /// <summary>Settings written by the installer (outside the program folder, kept on upgrade; SYSTEM and Administrators only).</summary>
    public static string ConfigFolder => Path.Combine(DataRoot, "config");

    public static string LocalSettingsPath => Path.Combine(ConfigFolder, "appsettings.Local.json");

    /// <summary>Running as administrator (or SYSTEM): allowed to restrict folders.</summary>
    public static bool IsElevated =>
        OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>
    /// Daily log files <c>node-yyyyMMdd.log</c> in <c>Logging:File:Path</c> (default <see cref="LogsFolder"/>), kept
    /// <c>Logging:File:RetainDays</c> (30). <c>Logging:File:Enabled</c> = false switches it off (tests). Levels follow the
    /// usual <c>Logging:LogLevel</c> filters. Read when the logger is created, so test settings apply.
    /// </summary>
    public static void AddFileLogging(this ILoggingBuilder logging) =>
        logging.Services.AddSingleton<ILoggerProvider>(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            if (!configuration.GetValue("Logging:File:Enabled", true))
                return new Serilog.Extensions.Logging.SerilogLoggerProvider(new LoggerConfiguration().CreateLogger(), dispose: true);
            var folder = configuration["Logging:File:Path"] is { Length: > 0 } p ? p : LogsFolder;
            Directory.CreateDirectory(folder);
            var logger = new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .WriteTo.File(Path.Combine(folder, "node-.log"), rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: configuration.GetValue("Logging:File:RetainDays", DefaultLogRetainDays),
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}",
                    shared: true)
                .CreateLogger();
            return new Serilog.Extensions.Logging.SerilogLoggerProvider(logger, dispose: true);
        });

    /// <summary>Creates the folder; with <paramref name="restrict"/> (Windows) only SYSTEM and Administrators may use it.</summary>
    public static void EnsureFolder(string path, bool restrict)
    {
        var info = Directory.CreateDirectory(path);
        if (restrict && OperatingSystem.IsWindows())
            info.SetAccessControl(RestrictedSecurity());
    }

    /// <summary>Full control for SYSTEM and Administrators only; inherited rules removed, children inherit these.</summary>
    [SupportedOSPlatform("windows")]
    public static DirectorySecurity RestrictedSecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        return security;
    }
}
