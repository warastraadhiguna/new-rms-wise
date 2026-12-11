using System.Text.RegularExpressions;
using Pos.NodeService.Hosting;
using Pos.Shared.Install;

namespace Pos.IntegrationTests;

/// <summary>
/// The store installer (Tugas 18c, deploy/windows/PosSetup.iss + build-installer.ps1): the parts that must not regress
/// (ISCC itself runs in the release build, not in the tests).
/// </summary>
public class InstallerScriptTests
{
    private static readonly string Iss = ServiceHostingTests.Script("PosSetup.iss");
    private static readonly string Build = ServiceHostingTests.Script("build-installer.ps1");

    [Fact]
    public void One_installer_two_setup_types()
    {
        Assert.Contains("Name: \"server\"; Description: \"PC Server (Node Service + aplikasi kasir)\"", Iss);
        Assert.Contains("Name: \"kasir\"; Description: \"PC Kasir (aplikasi kasir saja)\"", Iss);
        Assert.Contains("Name: \"node\"; Description: \"Node Service", Iss);
        Assert.Matches(new Regex("Name: \"node\";.*Types: server;"), Iss);
        Assert.Matches(new Regex("Name: \"desktop\";.*Types: server kasir;"), Iss);
        Assert.Contains("PrivilegesRequired=admin", Iss);
        Assert.Contains("ArchitecturesInstallIn64BitMode=x64compatible", Iss);
    }

    [Fact]
    public void The_build_publishes_self_contained_win_x64_and_never_ships_local_settings()
    {
        Assert.Contains("-c Release -r win-x64 --self-contained true", Build);
        Assert.Contains("Pos.NodeService", Build);
        Assert.Contains("Pos.Desktop", Build);
        Assert.Contains("Remove-Item -Force", Build);
        Assert.Contains("appsettings.Local.json", Build);
        Assert.Equal(2, Regex.Matches(Iss, "Excludes: \"appsettings.Local.json\"").Count);
    }

    [Fact]
    public void The_server_wizard_tests_the_connection_before_going_on_then_configures_initializes_and_installs_the_service()
    {
        foreach (var field in new[] { "Alamat MySQL:", "Port:", "User aplikasi:", "Password:", "Nama database:", "Kode node", "URL pusat", "Token sinkron" })
            Assert.Contains(field, Iss);
        // JSON keys = StoreServerInput (snake_case) read by "configure --input".
        foreach (var key in new[] { "mysql_host", "mysql_port", "mysql_user", "mysql_password", "database", "node_code", "hq_url", "sync_token", "mysql_service" })
            Assert.Contains($"'\"{key}\":'", Iss);
        Assert.Contains("ExtractTemporaryFiles('{tmp}\\nodecheck\\*')", Iss);
        Assert.Contains("Params := Params + ' --test-only'", Iss);
        Assert.Contains("Result := False;", Iss);                                    // errors keep the wizard on the page
        Assert.Contains("'init-from-hq'", Iss);
        Assert.Contains("install-service.ps1", Iss);
        Assert.Contains("DeleteFile(InputFile);", Iss);                              // password and token never stay on disk
    }

    [Fact]
    public void Upgrades_keep_configuration_keys_and_data()
    {
        Assert.Contains("AppId={{6C1E2B57-3F5D-4C2A-9A0E-7D4B1F8E2C11}", Iss);
        Assert.Contains("'\\PosNodeService\\config\\appsettings.Local.json'", Iss);
        Assert.EndsWith(Path.Combine("PosNodeService", "config", "appsettings.Local.json"), ServiceHosting.LocalSettingsPath);
        Assert.Contains("Result := (not WizardIsComponentSelected('node')) or ServerConfigured;", Iss);   // no questions on upgrade
        Assert.Contains("'stop ' + ServiceName", Iss);                               // files replaced while stopped
        Assert.Contains("if FileExists(DesktopSettingsFile()) then", Iss);           // cashier settings written once
        Assert.DoesNotContain("DelTree", Iss);
        Assert.DoesNotContain("[UninstallDelete]", Iss);
        Assert.Contains("uninstall-service.ps1", Iss);
    }

    [Fact]
    public void The_cashier_page_takes_the_server_address_or_leaves_it_to_the_lan_search()
    {
        Assert.Contains("Alamat PC Server:", Iss);
        Assert.Contains("kosongkan untuk mencari otomatis", Iss);
        Assert.Contains("Address := Address + ':5080';", Iss);
        Assert.Contains("Result := 'http://localhost:5080';", Iss);                 // the PC Server's own cashier app
        Assert.Contains("\"receipt_width\": 48", Iss);
        Assert.Equal(5081, ServerDiscovery.Port);
    }

    [Fact]
    public void The_sandbox_maps_the_installer_output_read_only_and_installs_mysql_like_a_store()
    {
        var wsb = System.Xml.Linq.XDocument.Parse(ServiceHostingTests.Script(Path.Combine("sandbox", "PosInstallTest.wsb")));
        var folders = wsb.Descendants("MappedFolder").ToList();
        Assert.Equal(2, folders.Count);
        Assert.All(folders, f => Assert.Equal("true", f.Element("ReadOnly")!.Value));
        Assert.EndsWith(@"artifacts\installer", folders[0].Element("HostFolder")!.Value);
        Assert.Equal(@"C:\Installer", folders[0].Element("SandboxFolder")!.Value);

        var mysql = ServiceHostingTests.Script(Path.Combine("sandbox", "setup-mysql.ps1"));
        foreach (var setting in new[] { "default-storage-engine=InnoDB", "character-set-server=utf8mb4", "default-time-zone='+00:00'", "--install MySQL84" })
            Assert.Contains(setting, mysql);
        Assert.Contains(@"C:\Program Files\MySQL\MySQL Server 8.4", mysql);      // where the backup looks for mysqldump
        Assert.Contains("[string]$Version = \"8.4.13\"", mysql);                                  // latest 8.4, like the HQ server
    }
}
