using System.Text.Json;
using ModelContextProtocol.Protocol;
using MssqlCl.Database;
using MssqlCl.Discovery;
using MssqlCl.Mcp;
using MssqlCl.Models;
using MssqlCl.Security;

namespace MssqlCl.Tests;

/// <summary>
/// Live SQL Server integration tests. Activated when MSSQLCL_TEST_SQL_PASSWORD is set
/// (e.g. in the CI SQL Server Docker job); returns early locally when no SQL instance is configured.
/// </summary>
[Trait("Category", "SqlIntegration")]
public sealed class SqlServerIntegrationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mssqlcl_sql_int_{Guid.NewGuid():N}");

    private static bool TryGetSqlConfig(out string server, out string user, out string password)
    {
        server = Environment.GetEnvironmentVariable("MSSQLCL_TEST_SQL_SERVER") ?? "127.0.0.1,1433";
        user = Environment.GetEnvironmentVariable("MSSQLCL_TEST_SQL_USER") ?? "sa";
        password = Environment.GetEnvironmentVariable("MSSQLCL_TEST_SQL_PASSWORD") ?? string.Empty;
        return !string.IsNullOrWhiteSpace(password);
    }

    private MssqlTools CreateTools(bool readOnly, out LocalVaultStore vault, out SessionManager sessions)
    {
        var locator = new IdeSourceLocator(new Dictionary<string, string>(), _tempRoot);
        vault = new LocalVaultStore(locator);
        var discovery = new ProfileDiscoveryService(locator, vault);
        var creds = new CredentialResolver(new IdeSecretReader(), vault);
        sessions = new SessionManager(creds);
        var options = new McpOptions { ReadOnly = readOnly, SourceFilter = "local", AuditEnabled = false };
        return new MssqlTools(discovery, sessions, new AuditLogger(locator, options), options);
    }

    [Fact]
    [Trait("Area", "Connection")]
    public async Task Connect_QueryVersion_AndDisconnect_WorksAgainstLiveSqlServer()
    {
        if (!TryGetSqlConfig(out var server, out var user, out var password))
        {
            return;
        }

        var tools = CreateTools(readOnly: true, out var vault, out var sessions);
        await using var sessionScope = sessions;

        var profile = new ConnectionProfile
        {
            Id = "ci-sql-conn-1",
            ProfileName = "CiSqlTest",
            Server = server,
            Database = "master",
            User = user,
            AuthenticationType = "SqlLogin",
            Encrypt = "Optional",
            TrustServerCertificate = true
        };
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLTEST", password);

        try
        {
            var connectResult = await tools.ConnectAsync(profileId: profile.Id);
            Assert.NotEqual(true, connectResult.IsError);

            var connectJson = Assert.IsType<TextContentBlock>(connectResult.Content[0]).Text;
            using var doc = JsonDocument.Parse(connectJson);
            var connectionId = doc.RootElement.GetProperty("connectionId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(connectionId));

            var queryResult = await tools.RunQueryAsync(connectionId!, "SELECT @@VERSION AS version_info");
            Assert.NotEqual(true, queryResult.IsError);
            var csv = Assert.IsType<TextContentBlock>(queryResult.Content[0]).Text;
            Assert.Contains("version_info", csv);
            Assert.Contains("Microsoft SQL Server", csv);

            var disconnectResult = await tools.DisconnectAsync(connectionId!);
            Assert.NotEqual(true, disconnectResult.IsError);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLTEST", null);
        }
    }

    [Fact]
    [Trait("Area", "Connection")]
    public async Task Connect_WithInvalidPassword_ReturnsErrorResult()
    {
        if (!TryGetSqlConfig(out var server, out var user, out _))
        {
            return;
        }

        var tools = CreateTools(readOnly: true, out var vault, out var sessions);
        await using var sessionScope = sessions;

        var profile = new ConnectionProfile
        {
            Id = "ci-sql-bad-1",
            ProfileName = "CiSqlBadAuth",
            Server = server,
            Database = "master",
            User = user,
            AuthenticationType = "SqlLogin",
            Encrypt = "Optional",
            TrustServerCertificate = true
        };
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLBADAUTH", "Wrong!Password#999");

        try
        {
            var connectResult = await tools.ConnectAsync(profileId: profile.Id);
            Assert.True(connectResult.IsError);
            var errText = Assert.IsType<TextContentBlock>(connectResult.Content[0]).Text;
            Assert.Contains("Failed to connect", errText);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLBADAUTH", null);
        }
    }

    [Fact]
    [Trait("Area", "QueryExecution")]
    public async Task ReadWrite_CreateTempTableInsertSelect_AndReadOnlyBlocksWrite()
    {
        if (!TryGetSqlConfig(out var server, out var user, out var password))
        {
            return;
        }

        var locator = new IdeSourceLocator(new Dictionary<string, string>(), _tempRoot);
        var vault = new LocalVaultStore(locator);
        var discovery = new ProfileDiscoveryService(locator, vault);
        var creds = new CredentialResolver(new IdeSecretReader(), vault);
        await using var sessions = new SessionManager(creds);

        var rwOptions = new McpOptions { ReadOnly = false, SourceFilter = "local", AuditEnabled = false };
        var roOptions = new McpOptions { ReadOnly = true, SourceFilter = "local", AuditEnabled = false };
        var rwTools = new MssqlTools(discovery, sessions, new AuditLogger(locator, rwOptions), rwOptions);
        var roTools = new MssqlTools(discovery, sessions, new AuditLogger(locator, roOptions), roOptions);

        var profile = new ConnectionProfile
        {
            Id = "ci-sql-rw-1",
            ProfileName = "CiSqlRwTest",
            Server = server,
            Database = "master",
            User = user,
            AuthenticationType = "SqlLogin",
            Encrypt = "Optional",
            TrustServerCertificate = true
        };
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLRWTEST", password);

        try
        {
            var connectResult = await rwTools.ConnectAsync(profileId: profile.Id);
            Assert.NotEqual(true, connectResult.IsError);
            var connectJson = Assert.IsType<TextContentBlock>(connectResult.Content[0]).Text;
            using var doc = JsonDocument.Parse(connectJson);
            var connectionId = doc.RootElement.GetProperty("connectionId").GetString()!;

            var createRes = await rwTools.RunQueryAsync(
                connectionId,
                "CREATE TABLE #ci_items (id INT NOT NULL, name NVARCHAR(50) NOT NULL); " +
                "INSERT INTO #ci_items (id, name) VALUES (1, N'alpha'), (2, N'beta');");
            Assert.NotEqual(true, createRes.IsError);

            var csvRes = await rwTools.RunQueryAsync(connectionId, "SELECT id, name FROM #ci_items ORDER BY id", format: "csv");
            Assert.NotEqual(true, csvRes.IsError);
            var csv = Assert.IsType<TextContentBlock>(csvRes.Content[0]).Text;
            Assert.Contains("alpha", csv);
            Assert.Contains("beta", csv);

            var jsonRes = await rwTools.RunQueryAsync(connectionId, "SELECT id, name FROM #ci_items ORDER BY id", format: "json");
            Assert.NotEqual(true, jsonRes.IsError);
            var json = Assert.IsType<TextContentBlock>(jsonRes.Content[0]).Text;
            Assert.Contains("\"alpha\"", json);

            // Same active session, but invoked via readonly tools
            var roSelect = await roTools.RunQueryAsync(connectionId, "SELECT COUNT(*) AS total FROM #ci_items");
            Assert.NotEqual(true, roSelect.IsError);

            var roInsert = await roTools.RunQueryAsync(connectionId, "INSERT INTO #ci_items (id, name) VALUES (3, N'gamma')");
            Assert.True(roInsert.IsError);
            var errText = Assert.IsType<TextContentBlock>(roInsert.Content[0]).Text;
            Assert.Contains("--readonly", errText, StringComparison.OrdinalIgnoreCase);

            await rwTools.DisconnectAsync(connectionId);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLRWTEST", null);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
