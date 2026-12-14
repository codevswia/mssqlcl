using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MssqlCl.Database;
using MssqlCl.Discovery;
using MssqlCl.Mcp;
using MssqlCl.Models;
using MssqlCl.Security;

namespace MssqlCl.Tests;

[Trait("Category", "McpProtocol")]
public sealed class McpProtocolTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mssqlcl_mcp_proto_{Guid.NewGuid():N}");

    [Fact]
    [Trait("Area", "Handshake")]
    public async Task InitializeAndListTools_ExposesMssqlServerInfoAndTools()
    {
        await using var harness = await InMemoryMcpHarness.StartAsync(_tempRoot, new McpOptions { ReadOnly = true, SourceFilter = "local" });

        Assert.NotNull(harness.Client.ServerInfo);
        Assert.Equal("mssqlcl", harness.Client.ServerInfo.Name);

        var tools = await harness.Client.ListToolsAsync();
        var names = tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        string[] expectedTools =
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

        Assert.Equal(expectedTools.Length, names.Count);
        foreach (var expected in expectedTools)
        {
            Assert.Contains(expected, names);
        }
    }

    [Fact]
    [Trait("Area", "ToolCalls")]
    public async Task CallTool_ListServers_WithNullFilter_SerializesOverJsonRpc()
    {
        var locator = new IdeSourceLocator(new Dictionary<string, string>(), _tempRoot);
        var vault = new LocalVaultStore(locator);
        vault.SaveProfile(new ConnectionProfile
        {
            Id = "proto-id-1",
            ProfileName = "ProtoTestSql",
            Server = "localhost",
            Database = "TestDb",
            User = "reader",
            AuthenticationType = "Integrated"
        });

        await using var harness = await InMemoryMcpHarness.StartAsync(_tempRoot, new McpOptions { ReadOnly = true, SourceFilter = "local" });

        var result = await harness.Client.CallToolAsync(
            "mssql_list_servers",
            new Dictionary<string, object?> { ["filter"] = null });

        Assert.NotEqual(true, result.IsError);
        var textBlock = Assert.IsType<TextContentBlock>(result.Content[0]);
        using var doc = JsonDocument.Parse(textBlock.Text);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Contains("ProtoTestSql", textBlock.Text);
        Assert.Contains("proto-id-1", textBlock.Text);
    }

    [Fact]
    [Trait("Area", "ToolCalls")]
    public async Task CallTool_RunQuery_BlocksDmlInReadOnlyMode_OverJsonRpc()
    {
        await using var harness = await InMemoryMcpHarness.StartAsync(_tempRoot, new McpOptions { ReadOnly = true, SourceFilter = "local" });

        var result = await harness.Client.CallToolAsync(
            "mssql_run_query",
            new Dictionary<string, object?>
            {
                ["connectionId"] = "missing-conn",
                ["query"] = "DELETE FROM dbo.Users WHERE id = 1"
            });

        Assert.True(result.IsError);
        var textBlock = Assert.IsType<TextContentBlock>(result.Content[0]);
        Assert.Contains("--readonly", textBlock.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Area", "Stdio")]
    public async Task StdioTransport_SpawnsMcpProcess_WithCleanStdoutJsonRpc()
    {
        var assemblyPath = typeof(Program).Assembly.Location;
        Assert.True(File.Exists(assemblyPath), $"Expected mssqlcl assembly at {assemblyPath}");

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "mssqlcl-stdio-test",
            Command = "dotnet",
            Arguments = ["exec", assemblyPath, "--mcp", "--readonly", "--no-audit", "--source", "local"]
        });

        await using var client = await McpClient.CreateAsync(transport);

        Assert.NotNull(client.ServerInfo);
        Assert.Equal("mssqlcl", client.ServerInfo.Name);

        var tools = await client.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "mssql_list_servers");

        var listResult = await client.CallToolAsync("mssql_list_servers", new Dictionary<string, object?>());
        Assert.NotEqual(true, listResult.IsError);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class InMemoryMcpHarness : IAsyncDisposable
    {
        private readonly IHost _host;
        private readonly Pipe _clientToServer;
        private readonly Pipe _serverToClient;

        private InMemoryMcpHarness(IHost host, McpClient client, Pipe clientToServer, Pipe serverToClient)
        {
            _host = host;
            Client = client;
            _clientToServer = clientToServer;
            _serverToClient = serverToClient;
        }

        public McpClient Client { get; }

        public static async Task<InMemoryMcpHarness> StartAsync(string tempRoot, McpOptions options)
        {
            var clientToServer = new Pipe();
            var serverToClient = new Pipe();

            var builder = Host.CreateEmptyApplicationBuilder(settings: null);
            var locator = new IdeSourceLocator(new Dictionary<string, string>(), tempRoot);
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(locator);
            builder.Services.AddSingleton<LocalVaultStore>();
            builder.Services.AddSingleton<ProfileDiscoveryService>();
            builder.Services.AddSingleton<IdeSecretReader>();
            builder.Services.AddSingleton<CredentialResolver>();
            builder.Services.AddSingleton<AuditLogger>();
            builder.Services.AddSingleton<SessionManager>();

            builder.Services
                .AddMcpServer(serverOpts =>
                {
                    serverOpts.ServerInfo = new Implementation
                    {
                        Name = "mssqlcl",
                        Title = "SQL Server MCP Server (mssqlcl)",
                        Version = "1.0.0-test"
                    };
                })
                .WithStreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream())
                .WithTools<MssqlTools>();

            var host = builder.Build();
            await host.StartAsync();

            var client = await McpClient.CreateAsync(
                new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()));

            return new InMemoryMcpHarness(host, client, clientToServer, serverToClient);
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            await _clientToServer.Writer.CompleteAsync();
            await _serverToClient.Writer.CompleteAsync();
            await _host.StopAsync();
            _host.Dispose();
        }
    }
}
