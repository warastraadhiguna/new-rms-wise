using System.Net;
using System.Text;
using Pos.Shared.Install;

namespace Pos.Tests.Install;

public class StoreInstallTests
{
    private static StoreServerInput Valid() =>
        new("localhost", 3306, "pos_app", "rahasia;\"'", "pos_tk01", "tk01", "https://pusat.contoh.com/", "pos_" + new string('a', 48));

    [Fact]
    public void A_complete_input_is_valid_and_normalized()
    {
        Assert.Empty(Valid().Problems());
        var n = Valid().Normalized();
        Assert.Equal(("TK01", "https://pusat.contoh.com", "rahasia;\"'"), (n.NodeCode, n.HqUrl, n.MysqlPassword));
    }

    [Fact]
    public void The_installer_json_is_snake_case()
    {
        var input = StoreServerInput.Parse("""
            {"mysql_host":"localhost","mysql_port":3307,"mysql_user":"pos_app","mysql_password":"p\"w","database":"pos_tk01",
             "node_code":"TK01","hq_url":"https://pusat.contoh.com","sync_token":"pos_xxxxxxxxxxxxxxxxxxxxxxxx","mysql_service":" MySQL84 "}
            """);
        Assert.Equal((3307, "p\"w", "TK01"), (input.MysqlPort, input.MysqlPassword, input.NodeCode));
        Assert.Equal("MySQL84", input.Normalized().MysqlService);
        Assert.Null((input with { MysqlService = " " }).Normalized().MysqlService);              // optional
        Assert.Contains((input with { MysqlService = "MySQL 84; x" }).Problems(), p => p.Contains("layanan MySQL", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("host", "Alamat MySQL")]
    [InlineData("port", "Port MySQL")]
    [InlineData("root", "root")]
    [InlineData("database", "Nama database")]
    [InlineData("node", "Kode node")]
    [InlineData("url", "URL pusat harus")]
    [InlineData("http", "wajib https")]
    [InlineData("token", "Token sinkron")]
    public void Each_problem_is_explained(string broken, string message)
    {
        var input = broken switch
        {
            "host" => Valid() with { MysqlHost = " " },
            "port" => Valid() with { MysqlPort = 0 },
            "root" => Valid() with { MysqlUser = "Root" },
            "database" => Valid() with { Database = "pos-tk01" },
            "node" => Valid() with { NodeCode = "TK-01" },
            "url" => Valid() with { HqUrl = "pusat.contoh.com" },
            "http" => Valid() with { HqUrl = "http://pusat.contoh.com" },
            _ => Valid() with { SyncToken = "abc" },
        };

        Assert.Contains(input.Problems(), p => p.Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://192.168.1.5:8000")]
    [InlineData("http://localhost:8000")]
    [InlineData("http://10.0.0.2")]
    public void Plain_http_is_allowed_inside_the_lan(string url) =>
        Assert.Empty((Valid() with { HqUrl = url }).Problems());

    [Fact]
    public void The_description_never_contains_the_secrets()
    {
        var text = Valid().ToString();
        Assert.DoesNotContain("rahasia", text);
        Assert.DoesNotContain("pos_aaaa", text);
    }

    [Fact]
    public void Discovery_request_and_reply_round_trip()
    {
        Assert.True(ServerDiscovery.IsRequest(ServerDiscovery.Request));
        Assert.False(ServerDiscovery.IsRequest("HELLO"u8));

        var reply = ServerDiscovery.Reply("TK01", "Toko Satu", 5080, "1.2.0");
        var found = ServerDiscovery.TryParseReply(reply, IPAddress.Parse("192.168.1.10"));

        Assert.Equal(new DiscoveredServer("TK01", "Toko Satu", "http://192.168.1.10:5080/", "1.2.0"), found);
        Assert.Equal("TK01 - Toko Satu (http://192.168.1.10:5080/)", found!.Text);
        Assert.Equal("http://192.168.1.10:5080/",
            ServerDiscovery.TryParseReply(reply, IPAddress.Parse("192.168.1.10").MapToIPv6())!.Url);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"kind":"other","node_code":"TK01","http_port":5080}""")]
    [InlineData("""{"kind":"pos-node","node_code":"","http_port":5080}""")]
    [InlineData("""{"kind":"pos-node","node_code":"TK01","http_port":0}""")]
    public void Other_answers_are_ignored(string text) =>
        Assert.Null(ServerDiscovery.TryParseReply(Encoding.UTF8.GetBytes(text), IPAddress.Loopback));

    [Theory]
    [InlineData("1.2.0", "1.2.0", null)]
    [InlineData("1.2.0.0", "1.2.0", null)]
    [InlineData("1.2", "1.2.0", null)]
    [InlineData("1.2.0", null, null)]
    [InlineData("1.2.0", "bukan versi", null)]
    [InlineData("1.2.0", "1.3.0", "Perbarui PC kasir ini")]
    [InlineData("1.3.0", "1.2.9", "Perbarui PC Server")]
    public void Versions_must_match(string client, string? server, string? expected)
    {
        var warning = AppVersions.MismatchWarning(client, server);
        if (expected is null)
            Assert.Null(warning);
        else
            Assert.Contains(expected, warning);
    }
}
