using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MssqlCl.Tests;

[Trait("Category", "McpProtocol")]
public sealed class McpClientCompatibilityTests
{
    private const string PublishedExeEnvVar = "MSSQLCL_TEST_PUBLISHED_EXE";

    private static readonly string[] ExpectedTools =
    [
        "mssql_list_servers",
        "mssql_connect",
        "mssql_disconnect",
        "mssql_get_connection_details",
        "mssql_change_database",
        "mssql_list_databases",
        "mssql_list_schemas",
        "mssql_list_tables",
        "mssql_list_views",
        "mssql_list_functions",
        "mssql_run_query",
        "mssql_query_store_status",
        "mssql_query_store_top_queries",
        "mssql_query_store_query_details",
        "mssql_query_store_history",
        "mssql_query_store_wait_stats",
        "mssql_query_store_plans",
        "mssql_query_store_analyze_query",
        "mssql_query_store_verify_forced_plan",
        "mssql_query_store_force_plan"
    ];

    [Fact]
    [Trait("Area", "ClientVsCode")]
    public async Task VsCode_CurrentConfig_ValidatesSchemaAndStdioContract()
    {
        await ValidateClientFixtureAsync(
            fixtureFile: "vscode.json",
            expectedRootKey: "mcpServers",
            expectTypeStdio: true,
            clientName: "vscode",
            clientVersion: "1.100.0");
    }

    [Fact]
    [Trait("Area", "ClientVsCode")]
    public async Task VsCode_LegacyConfig_ValidatesSchemaAndStdioContract()
    {
        await ValidateClientFixtureAsync(
            fixtureFile: "vscode-legacy.json",
            expectedRootKey: "servers",
            expectTypeStdio: true,
            clientName: "vscode-legacy",
            clientVersion: "1.99.0");
    }

    [Fact]
    [Trait("Area", "ClientAntigravity")]
    public async Task Antigravity_Config_ValidatesSchemaAndStdioContract()
    {
        await ValidateClientFixtureAsync(
            fixtureFile: "antigravity.json",
            expectedRootKey: "mcpServers",
            expectTypeStdio: false,
            clientName: "antigravity",
            clientVersion: "1.0.0");
    }

    [Fact]
    [Trait("Area", "ClientClaude")]
    public async Task ClaudeDesktop_Config_ValidatesSchemaAndStdioContract()
    {
        await ValidateClientFixtureAsync(
            fixtureFile: "claude-desktop.json",
            expectedRootKey: "mcpServers",
            expectTypeStdio: false,
            clientName: "claude-desktop",
            clientVersion: "1.0.0");
    }

    [Fact]
    [Trait("Area", "ClientClaude")]
    public async Task ClaudeCode_Config_ValidatesSchemaAndStdioContract()
    {
        await ValidateClientFixtureAsync(
            fixtureFile: "claude-code.json",
            expectedRootKey: "mcpServers",
            expectTypeStdio: true,
            clientName: "claude-code",
            clientVersion: "1.0.0");
    }

    [Fact]
    [Trait("Area", "ClientCursor")]
    public async Task Cursor_Config_ValidatesSchemaAndStdioContract()
    {
        await ValidateClientFixtureAsync(
            fixtureFile: "cursor.json",
            expectedRootKey: "mcpServers",
            expectTypeStdio: false,
            clientName: "cursor",
            clientVersion: "1.0.0");
    }

    [Fact]
    [Trait("Area", "PublishedBinary")]
    public async Task PublishedBinary_StdioHandshakeAndShutdown_WorksDirectly()
    {
        var publishedExe = Environment.GetEnvironmentVariable(PublishedExeEnvVar);
        string command;
        string[] args;

        if (!string.IsNullOrWhiteSpace(publishedExe))
        {
            Assert.True(File.Exists(publishedExe), $"Published executable not found at: {publishedExe}");
            command = publishedExe;
            args = ["--mcp"];
        }
        else
        {
            // Fallback for local runs without a pre-published binary.
            command = "dotnet";
            args = ["exec", typeof(Program).Assembly.Location, "--mcp"];
        }

        // Verify --version exits cleanly with output when running direct binary.
        if (!string.IsNullOrWhiteSpace(publishedExe))
        {
            using var versionProc = Process.Start(new ProcessStartInfo
            {
                FileName = publishedExe,
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            Assert.NotNull(versionProc);
            var stdout = await versionProc.StandardOutput.ReadToEndAsync();
            var stderr = await versionProc.StandardError.ReadToEndAsync();
            await versionProc.WaitForExitAsync();

            Assert.Equal(0, versionProc.ExitCode);
            Assert.False(string.IsNullOrWhiteSpace(stdout), "Expected version output on stdout.");
            Assert.True(string.IsNullOrWhiteSpace(stderr), $"Unexpected stderr on --version: {stderr}");
        }

        await RunStdioContractAsync(command, args, "published-binary-smoke", "1.0.0");
    }

    private static async Task ValidateClientFixtureAsync(
        string fixtureFile,
        string expectedRootKey,
        bool expectTypeStdio,
        string clientName,
        string clientVersion)
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "McpClients", fixtureFile);
        Assert.True(File.Exists(fixturePath), $"Missing MCP client fixture: {fixturePath}");

        var json = await File.ReadAllTextAsync(fixturePath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty(expectedRootKey, out var serversObj),
            $"Fixture '{fixtureFile}' must contain root key '{expectedRootKey}'.");
        Assert.True(serversObj.TryGetProperty("mssqlcl", out var entry),
            $"Fixture '{fixtureFile}' must define server entry 'mssqlcl'.");

        if (expectTypeStdio)
        {
            Assert.True(entry.TryGetProperty("type", out var typeProp),
                $"Fixture '{fixtureFile}' must specify '\"type\": \"stdio\"'.");
            Assert.Equal("stdio", typeProp.GetString());
        }
        else
        {
            Assert.False(entry.TryGetProperty("type", out _),
                $"Fixture '{fixtureFile}' should not include 'type' property (matches README.md schema).");
        }

        Assert.True(entry.TryGetProperty("command", out var cmdProp));
        Assert.Equal("mssqlcl", cmdProp.GetString());

        Assert.True(entry.TryGetProperty("args", out var argsProp));
        var fixtureArgs = argsProp.EnumerateArray().Select(a => a.GetString() ?? string.Empty).ToArray();
        Assert.Equal(["--mcp"], fixtureArgs);

        var (command, launchArgs) = ResolveServerLaunch(fixtureArgs);
        await RunStdioContractAsync(command, launchArgs, clientName, clientVersion);
    }

    private static (string Command, string[] Args) ResolveServerLaunch(string[] mcpArgs)
    {
        var publishedExe = Environment.GetEnvironmentVariable(PublishedExeEnvVar);
        if (!string.IsNullOrWhiteSpace(publishedExe) && File.Exists(publishedExe))
        {
            return (publishedExe, mcpArgs);
        }

        return ("dotnet", ["exec", typeof(Program).Assembly.Location, .. mcpArgs]);
    }

    private static async Task RunStdioContractAsync(
        string command,
        string[] args,
        string clientName,
        string clientVersion)
    {
        var stderrLines = new List<string>();

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = $"mssqlcl-client-{clientName}",
            Command = command,
            Arguments = args,
            StandardErrorLines = line =>
            {
                lock (stderrLines)
                {
                    stderrLines.Add(line);
                }
            }
        });

        await using var client = await McpClient.CreateAsync(
            transport,
            new McpClientOptions
            {
                ClientInfo = new Implementation
                {
                    Name = clientName,
                    Version = clientVersion
                }
            });

        // 1. Handshake
        Assert.NotNull(client.ServerInfo);
        Assert.Equal("mssqlcl", client.ServerInfo.Name);

        // 2. Tools list & JSON Schema validation (20/20 tools)
        var tools = await client.ListToolsAsync();
        var byName = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        Assert.Equal(ExpectedTools.Length, byName.Count);

        foreach (var expected in ExpectedTools)
        {
            Assert.True(byName.TryGetValue(expected, out var tool), $"Missing MCP tool '{expected}'.");
            ValidateToolInputSchema(expected, tool.JsonSchema);
        }

        // 3. CallTool with empty args
        var emptyListResult = await client.CallToolAsync("mssql_list_servers", new Dictionary<string, object?>());
        Assert.NotEqual(true, emptyListResult.IsError);
        var emptyText = Assert.IsType<TextContentBlock>(emptyListResult.Content[0]);
        using (var listDoc = JsonDocument.Parse(emptyText.Text))
        {
            Assert.Equal(JsonValueKind.Array, listDoc.RootElement.ValueKind);
        }

        // 4. CallTool with explicit null optional arg
        var nullListResult = await client.CallToolAsync(
            "mssql_list_servers",
            new Dictionary<string, object?> { ["filter"] = null });
        Assert.NotEqual(true, nullListResult.IsError);

        // 5. Default --readonly enforcement when launched with only ["--mcp"]
        var blockedWriteResult = await client.CallToolAsync(
            "mssql_run_query",
            new Dictionary<string, object?>
            {
                ["connectionId"] = "non-existent",
                ["query"] = "DELETE FROM dbo.Users WHERE id = 1"
            });
        Assert.True(blockedWriteResult.IsError);
        var blockedText = Assert.IsType<TextContentBlock>(blockedWriteResult.Content[0]);
        Assert.Contains("--readonly", blockedText.Text, StringComparison.OrdinalIgnoreCase);

        // 6. Clean stderr (no unhandled exceptions or fatal errors)
        lock (stderrLines)
        {
            var joined = string.Join(Environment.NewLine, stderrLines);
            Assert.DoesNotContain("Unhandled exception", joined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("NullReferenceException", joined, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void ValidateToolInputSchema(string toolName, JsonElement schema)
    {
        Assert.True(schema.ValueKind == JsonValueKind.Object,
            $"Tool '{toolName}' inputSchema must be a JSON object.");

        Assert.True(schema.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "object",
            $"Tool '{toolName}' inputSchema must have type 'object'.");

        var propertyNames = new HashSet<string>(StringComparer.Ordinal);
        if (schema.TryGetProperty("properties", out var props))
        {
            Assert.Equal(JsonValueKind.Object, props.ValueKind);
            foreach (var prop in props.EnumerateObject())
            {
                propertyNames.Add(prop.Name);
                Assert.Equal(JsonValueKind.Object, prop.Value.ValueKind);
                var hasTypeOrCombinator =
                    prop.Value.TryGetProperty("type", out _) ||
                    prop.Value.TryGetProperty("anyOf", out _) ||
                    prop.Value.TryGetProperty("oneOf", out _) ||
                    prop.Value.TryGetProperty("enum", out _);
                Assert.True(hasTypeOrCombinator,
                    $"Tool '{toolName}' property '{prop.Name}' must define type/anyOf/oneOf/enum.");
            }
        }

        if (schema.TryGetProperty("required", out var req))
        {
            Assert.Equal(JsonValueKind.Array, req.ValueKind);
            foreach (var reqItem in req.EnumerateArray())
            {
                var name = reqItem.GetString();
                Assert.False(string.IsNullOrWhiteSpace(name),
                    $"Tool '{toolName}' has empty required property name.");
                Assert.Contains(name!, propertyNames);
            }
        }
    }
}
