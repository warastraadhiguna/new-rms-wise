using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Pos.NodeService.Hosting;
using Pos.NodeService.Operations;

namespace Pos.IntegrationTests;

/// <summary>Windows service configuration (Tugas 18a): name, listen address, data folders, folder ACL, shipped defaults.</summary>
public class ServiceHostingTests
{
    private static JsonElement ShippedSettings()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement;
    }

    [Fact]
    public void The_service_listens_on_every_interface_port_5080_and_keeps_its_data_under_program_data()
    {
        Assert.Equal("PosNodeService", ServiceHosting.ServiceName);
        Assert.Equal("http://0.0.0.0:5080", ServiceHosting.DefaultUrls);
        Assert.Equal(ServiceHosting.DefaultUrls, ShippedSettings().GetProperty("Urls").GetString());
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.Equal(Path.Combine(programData, "PosNodeService", "logs"), ServiceHosting.LogsFolder);
        Assert.Equal(Path.Combine(programData, "PosNodeService", "backups"), ServiceHosting.BackupsFolder);
        Assert.Equal(Path.Combine(programData, "PosNodeService", "keys"), ServiceHosting.KeysFolder);
        Assert.Equal(ServiceHosting.KeysFolder, Path.GetDirectoryName(Pos.NodeService.Auth.SigningKeyStore.DefaultPath));
        Assert.Equal(ServiceHosting.KeysFolder, Path.GetDirectoryName(Pos.NodeService.Sync.SyncTokenStore.DefaultPath));
        Assert.False(ServiceHosting.IsWindowsService);                          // a test host is not a service
    }

    [Fact]
    public void Shipped_defaults_back_up_daily_for_14_days_and_keep_30_days_of_logs()
    {
        var settings = ShippedSettings();
        var backup = settings.GetProperty("Backup");
        Assert.True(backup.GetProperty("Enabled").GetBoolean());
        Assert.Equal(14, backup.GetProperty("KeepDays").GetInt32());
        Assert.Equal("01:00", backup.GetProperty("DailyAt").GetString());
        Assert.Equal(BackupOptions.DefaultMysqldump, backup.GetProperty("MysqldumpPath").GetString());
        Assert.Equal(30, settings.GetProperty("Logging").GetProperty("File").GetProperty("RetainDays").GetInt32());
        Assert.Equal(ServiceHosting.BackupsFolder, new BackupOptions().ResolvedFolder);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void The_keys_folder_is_for_system_and_administrators_only_without_inherited_rules()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var security = ServiceHosting.RestrictedSecurity();
        Assert.True(security.AreAccessRulesProtected);
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();
        Assert.Equal(
            new[] { new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) }
                .Select(s => s.Value).Order(),
            rules.Select(r => r.IdentityReference.Value).Order());
        Assert.All(rules, r =>
        {
            Assert.Equal(AccessControlType.Allow, r.AccessControlType);
            Assert.Equal(FileSystemRights.FullControl, r.FileSystemRights);
            Assert.Equal(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, r.InheritanceFlags);
        });
    }

    internal static string Script(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "deploy", "windows", name);
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        throw new FileNotFoundException(name);
    }

    [Fact]
    public void The_install_script_starts_automatically_restarts_on_failure_and_opens_the_port_for_the_private_lan_only()
    {
        var script = Script("install-service.ps1");
        Assert.Contains("$name = \"" + ServiceHosting.ServiceName + "\"", script);
        Assert.Contains("start= delayed-auto", script);
        Assert.Contains("sc.exe failure $name reset= 86400 actions= restart/5000/restart/10000/restart/60000", script);
        Assert.Contains("sc.exe failureflag $name 1", script);             // a failed start (exit code 1) restarts too
        Assert.Contains("[int]$Port = 5080", script);
        Assert.Contains("-Profile Private -RemoteAddress LocalSubnet", script);
        Assert.DoesNotContain("Public", script.Replace("(never Public)", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("icacls $path /inheritance:r /grant:r \"*S-1-5-18:(OI)(CI)F\" \"*S-1-5-32-544:(OI)(CI)F\"", script);
        Assert.Contains("-Protocol UDP -LocalPort $DiscoveryPort", script);              // LAN discovery, same limits
        Assert.Contains("[int]$DiscoveryPort = " + Pos.Shared.Install.ServerDiscovery.Port, script);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(script, "-Profile Private -RemoteAddress LocalSubnet").Count);
        Assert.Contains("@(\"keys\", \"config\", \"backups\", \"logs\")", script);
        Assert.Contains("POS Node Service discovery (LAN)", Script("uninstall-service.ps1"));
        Assert.Contains(".Install.MySqlService", script);                               // a reinstall depends on MySQL again
        Assert.Contains("config\\appsettings.Local.json", script);
        Assert.Contains("Remove-NetFirewallRule", Script("uninstall-service.ps1"));
    }
}
