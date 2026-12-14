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

    private MssqlTools CreateTools(
        bool readOnly,
        out LocalVaultStore vault,
        out SessionManager sessions,
        int maxRows = 500,
        int timeoutSeconds = 30)
    {
        var locator = new IdeSourceLocator(new Dictionary<string, string>(), _tempRoot);
        vault = new LocalVaultStore(locator);
        var discovery = new ProfileDiscoveryService(locator, vault);
        var creds = new CredentialResolver(new IdeSecretReader(), vault);
        sessions = new SessionManager(creds);
        var options = new McpOptions
        {
            ReadOnly = readOnly,
            SourceFilter = "local",
            AuditEnabled = false,
            MaxRows = maxRows,
            DefaultQueryTimeoutSeconds = timeoutSeconds
        };
        return new MssqlTools(discovery, sessions, new AuditLogger(locator, options), options);
    }

    private static ConnectionProfile BuildProfile(string id, string profileName, string server, string user) => new()
    {
        Id = id,
        ProfileName = profileName,
        Server = server,
        Database = "master",
        User = user,
        AuthenticationType = "SqlLogin",
        Encrypt = "Optional",
        TrustServerCertificate = true
    };

    private static string ExtractConnectionId(CallToolResult connectResult)
    {
        Assert.NotEqual(true, connectResult.IsError);
        var connectJson = Assert.IsType<TextContentBlock>(connectResult.Content[0]).Text;
        using var doc = JsonDocument.Parse(connectJson);
        var connectionId = doc.RootElement.GetProperty("connectionId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(connectionId));
        return connectionId!;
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

        var profile = BuildProfile("ci-sql-conn-1", "CiSqlTest", server, user);
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLTEST", password);

        try
        {
            var connectionId = ExtractConnectionId(await tools.ConnectAsync(profileId: profile.Id));

            var queryResult = await tools.RunQueryAsync(connectionId, "SELECT @@VERSION AS version_info");
            Assert.NotEqual(true, queryResult.IsError);
            var csv = Assert.IsType<TextContentBlock>(queryResult.Content[0]).Text;
            Assert.Contains("version_info", csv);
            Assert.Contains("Microsoft SQL Server", csv);

            var disconnectResult = await tools.DisconnectAsync(connectionId);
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

        var profile = BuildProfile("ci-sql-bad-1", "CiSqlBadAuth", server, user);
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

        var profile = BuildProfile("ci-sql-rw-1", "CiSqlRwTest", server, user);
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLRWTEST", password);

        try
        {
            var connectionId = ExtractConnectionId(await rwTools.ConnectAsync(profileId: profile.Id));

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

    [Fact]
    [Trait("Area", "QueryExecution")]
    public async Task MaxRowsAndTimeoutFlags_EnforceRowCapAndCommandTimeout()
    {
        if (!TryGetSqlConfig(out var server, out var user, out var password))
        {
            return;
        }

        var tools = CreateTools(readOnly: true, out var vault, out var sessions, maxRows: 3, timeoutSeconds: 1);
        await using var sessionScope = sessions;

        var profile = BuildProfile("ci-sql-flags-1", "CiSqlFlagsTest", server, user);
        profile.CommandTimeout = 0;
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLFLAGSTEST", password);

        try
        {
            var connectionId = ExtractConnectionId(await tools.ConnectAsync(profileId: profile.Id));

            var maxRowsRes = await tools.RunQueryAsync(
                connectionId,
                "SELECT value FROM STRING_SPLIT('a,b,c,d,e', ',')");
            Assert.NotEqual(true, maxRowsRes.IsError);
            var csv = Assert.IsType<TextContentBlock>(maxRowsRes.Content[0]).Text;
            Assert.Contains("truncated at 3 rows", csv);

            var timeoutRes = await tools.RunQueryAsync(
                connectionId,
                "WAITFOR DELAY '00:00:05'; SELECT 1 AS done;");
            Assert.True(timeoutRes.IsError);
            var errText = Assert.IsType<TextContentBlock>(timeoutRes.Content[0]).Text;
            Assert.Contains("Timeout", errText, StringComparison.OrdinalIgnoreCase);

            await tools.DisconnectAsync(connectionId);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLFLAGSTEST", null);
        }
    }

    [Fact]
    [Trait("Area", "Schema")]
    public async Task ConnectionDetails_ChangeDatabase_AndSchemaTools_WorkAgainstLiveSqlServer()
    {
        if (!TryGetSqlConfig(out var server, out var user, out var password))
        {
            return;
        }

        var tools = CreateTools(readOnly: false, out var vault, out var sessions);
        await using var sessionScope = sessions;

        var profile = BuildProfile("ci-sql-schema-1", "CiSqlSchemaTest", server, user);
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLSCHEMATEST", password);

        var dbName = $"mssqlcl_ci_schema_{Guid.NewGuid():N}"[..28];
        string? connectionId = null;

        try
        {
            connectionId = ExtractConnectionId(await tools.ConnectAsync(profileId: profile.Id));

            var detailsById = tools.GetConnectionDetails(connectionId);
            Assert.NotEqual(true, detailsById.IsError);
            Assert.Contains(connectionId, Assert.IsType<TextContentBlock>(detailsById.Content[0]).Text);

            var allDetails = tools.GetConnectionDetails();
            Assert.NotEqual(true, allDetails.IsError);
            Assert.Contains(connectionId, Assert.IsType<TextContentBlock>(allDetails.Content[0]).Text);

            var dbsRes = await tools.ListDatabasesAsync(connectionId);
            Assert.NotEqual(true, dbsRes.IsError);
            Assert.Contains("master", Assert.IsType<TextContentBlock>(dbsRes.Content[0]).Text);

            var createDb = await tools.RunQueryAsync(connectionId, $"CREATE DATABASE [{dbName}];");
            Assert.NotEqual(true, createDb.IsError);

            var changeRes = await tools.ChangeDatabaseAsync(connectionId, dbName);
            Assert.NotEqual(true, changeRes.IsError);
            Assert.Contains(dbName, Assert.IsType<TextContentBlock>(changeRes.Content[0]).Text);

            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, "CREATE SCHEMA ci_app;")).IsError);
            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, "CREATE TABLE ci_app.ci_orders (id INT PRIMARY KEY, total INT NOT NULL);")).IsError);
            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, "CREATE VIEW ci_app.v_ci_orders AS SELECT id, total FROM ci_app.ci_orders;")).IsError);
            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, "CREATE FUNCTION ci_app.fn_ci_double(@x INT) RETURNS INT AS BEGIN RETURN @x * 2; END;")).IsError);

            var schemasRes = await tools.ListSchemasAsync(connectionId);
            Assert.NotEqual(true, schemasRes.IsError);
            Assert.Contains("ci_app", Assert.IsType<TextContentBlock>(schemasRes.Content[0]).Text);

            var tablesRes = await tools.ListTablesAsync(connectionId, "ci_app");
            Assert.NotEqual(true, tablesRes.IsError);
            Assert.Contains("ci_orders", Assert.IsType<TextContentBlock>(tablesRes.Content[0]).Text);

            var viewsRes = await tools.ListViewsAsync(connectionId, "ci_app");
            Assert.NotEqual(true, viewsRes.IsError);
            Assert.Contains("v_ci_orders", Assert.IsType<TextContentBlock>(viewsRes.Content[0]).Text);

            var funcsRes = await tools.ListFunctionsAsync(connectionId, "ci_app");
            Assert.NotEqual(true, funcsRes.IsError);
            Assert.Contains("fn_ci_double", Assert.IsType<TextContentBlock>(funcsRes.Content[0]).Text);
        }
        finally
        {
            if (connectionId is not null)
            {
                await tools.ChangeDatabaseAsync(connectionId, "master");
                await tools.RunQueryAsync(connectionId, $"IF DB_ID('{dbName}') IS NOT NULL BEGIN ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{dbName}]; END;");
                await tools.DisconnectAsync(connectionId);
            }
            Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLSCHEMATEST", null);
        }
    }

    [Fact]
    [Trait("Area", "QueryStore")]
    public async Task QueryStore_AllNineTools_WorkEndToEndAgainstLiveSqlServer()
    {
        if (!TryGetSqlConfig(out var server, out var user, out var password))
        {
            return;
        }

        var tools = CreateTools(readOnly: false, out var vault, out var sessions);
        await using var sessionScope = sessions;

        var profile = BuildProfile("ci-sql-qs-1", "CiSqlQsTest", server, user);
        vault.SaveProfile(profile);
        Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLQSTEST", password);

        var dbName = $"mssqlcl_ci_qs_{Guid.NewGuid():N}"[..24];
        string? connectionId = null;

        try
        {
            connectionId = ExtractConnectionId(await tools.ConnectAsync(profileId: profile.Id));

            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, $"CREATE DATABASE [{dbName}];")).IsError);
            Assert.NotEqual(true, (await tools.RunQueryAsync(
                connectionId,
                $"ALTER DATABASE [{dbName}] SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL, INTERVAL_LENGTH_MINUTES = 1);")).IsError);
            Assert.NotEqual(true, (await tools.ChangeDatabaseAsync(connectionId, dbName)).IsError);

            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, "CREATE TABLE dbo.qs_probe (id INT PRIMARY KEY, payload NVARCHAR(50)); INSERT INTO dbo.qs_probe VALUES (1, N'ci');")).IsError);
            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, "SELECT COUNT(*) AS obj_count FROM sys.all_objects;")).IsError);
            Assert.NotEqual(true, (await tools.RunQueryAsync(connectionId, "SELECT id, payload FROM dbo.qs_probe WHERE id = 1;")).IsError);

            var startUtc = DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O");
            var endUtc = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O");

            var statusRes = await tools.QueryStoreStatusAsync(connectionId);
            Assert.NotEqual(true, statusRes.IsError);
            var statusJson = Assert.IsType<TextContentBlock>(statusRes.Content[0]).Text;
            Assert.Contains("READ_WRITE", statusJson, StringComparison.OrdinalIgnoreCase);

            long queryId = 0;
            for (var attempt = 0; attempt < 6; attempt++)
            {
                await tools.RunQueryAsync(connectionId, "EXEC sp_query_store_flush_db;");
                var topRes = await tools.QueryStoreTopQueriesAsync(connectionId, metric: "duration", top: 10, hours: null, startUtc: startUtc, endUtc: endUtc);
                Assert.NotEqual(true, topRes.IsError);
                var topJson = Assert.IsType<TextContentBlock>(topRes.Content[0]).Text;
                using var topDoc = JsonDocument.Parse(topJson);
                var queriesEl = topDoc.RootElement.GetProperty("queries");
                if (queriesEl.GetArrayLength() > 0)
                {
                    queryId = queriesEl[0].GetProperty("queryId").GetInt64();
                    break;
                }
                await Task.Delay(500);
            }
            Assert.True(queryId > 0, "Expected Query Store to capture at least 1 query.");

            var detailsRes = await tools.QueryStoreQueryDetailsAsync(connectionId, queryId, hours: null, startUtc: startUtc, endUtc: endUtc);
            Assert.NotEqual(true, detailsRes.IsError);

            var historyRes = await tools.QueryStoreHistoryAsync(connectionId, queryId, hours: null, startUtc: startUtc, endUtc: endUtc);
            Assert.NotEqual(true, historyRes.IsError);

            var waitsRes = await tools.QueryStoreWaitStatsAsync(connectionId, queryId, hours: null, startUtc: startUtc, endUtc: endUtc);
            Assert.NotEqual(true, waitsRes.IsError);

            var plansRes = await tools.QueryStorePlansAsync(connectionId, queryId, hours: null, startUtc: startUtc, endUtc: endUtc);
            Assert.NotEqual(true, plansRes.IsError);
            var plansJson = Assert.IsType<TextContentBlock>(plansRes.Content[0]).Text;
            using var plansDoc = JsonDocument.Parse(plansJson);
            var plansEl = plansDoc.RootElement.GetProperty("plans");
            Assert.True(plansEl.GetArrayLength() > 0, "Expected Query Store to capture at least 1 plan.");
            var planId = plansEl[0].GetProperty("PlanId").GetInt64();

            var analyzeRes = await tools.QueryStoreAnalyzeQueryAsync(connectionId, queryId, hours: null, startUtc: startUtc, endUtc: endUtc);
            Assert.NotEqual(true, analyzeRes.IsError);

            var forceRes = await tools.QueryStoreForcePlanAsync(connectionId, queryId, planId, "force");
            Assert.NotEqual(true, forceRes.IsError);

            var verifyRes = await tools.QueryStoreVerifyForcedPlanAsync(connectionId, queryId, planId);
            Assert.NotEqual(true, verifyRes.IsError);

            var unforceRes = await tools.QueryStoreForcePlanAsync(connectionId, queryId, planId, "unforce");
            Assert.NotEqual(true, unforceRes.IsError);
        }
        finally
        {
            if (connectionId is not null)
            {
                await tools.ChangeDatabaseAsync(connectionId, "master");
                await tools.RunQueryAsync(connectionId, $"IF DB_ID('{dbName}') IS NOT NULL BEGIN ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{dbName}]; END;");
                await tools.DisconnectAsync(connectionId);
            }
            Environment.SetEnvironmentVariable("MSSQLCL_PWD_CISQLQSTEST", null);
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
