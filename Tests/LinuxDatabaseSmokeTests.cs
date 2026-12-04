using Navifox.Core;
using Navifox.Core.Models;
using Navifox.Dialects;
using Xunit;

namespace Navifox.Tests;

public sealed class LinuxDatabaseSmokeTests
{
    [Theory]
    [InlineData(DatabaseKind.PostgreSql)]
    [InlineData(DatabaseKind.MySql)]
    public async Task IProviderSiColleganoAiServerLinuxTemporanei(DatabaseKind kind)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("NAVIFOX_LINUX_DB_IT") != "1") return;
        IDialectProvider provider = kind == DatabaseKind.PostgreSql ? new PostgreSqlDialectProvider() : new MySqlDialectProvider();
        var profile = new ConnectionProfile
        {
            Kind = kind, Host = "127.0.0.1", DefaultDatabase = "navifox_smoke",
            UserName = kind == DatabaseKind.PostgreSql ? "postgres" : "root", Password = "navifox-ci-only",
            SslMode = kind == DatabaseKind.PostgreSql ? "Disable" : "None"
        };
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var connection = await provider.ConnectAsync(profile, budget.Token);
        await provider.ExecuteAsync(connection, "CREATE TEMPORARY TABLE navifox_native_test(id INTEGER, value TEXT)", 0, budget.Token);
        await provider.ExecuteAsync(connection, "INSERT INTO navifox_native_test VALUES (42, 'Linux')", 0, budget.Token);
        var row = Assert.Single((await provider.ExecuteAsync(connection, "SELECT id,value FROM navifox_native_test", 1, budget.Token)).Rows);
        Assert.Equal(42, row[0]);
        Assert.Equal("Linux", row[1]);
    }
}
