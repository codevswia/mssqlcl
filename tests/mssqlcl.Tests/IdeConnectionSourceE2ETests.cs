using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MssqlCl.Discovery;
using MssqlCl.Models;

namespace MssqlCl.Tests;

[Trait("Category", "Unit")]
public sealed class IdeConnectionSourceE2ETests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mssqlcl_src_e2e_{Guid.NewGuid():N}");

    [Fact]
    [Trait("Area", "SourceVsCode")]
    public void VsCode_DefaultPath_DiscoveryAndStateVscdbDpapi_EndToEnd()
    {
        VerifyDefaultIdePath("vscode", "Code");
        VerifyIdeSourceEndToEnd("vscode", "Code");
    }

    [Fact]
    [Trait("Area", "SourceAntigravity")]
    public void Antigravity_DefaultPath_DiscoveryAndStateVscdbDpapi_EndToEnd()
    {
        VerifyDefaultIdePath("antigravity", "Antigravity IDE");
        VerifyIdeSourceEndToEnd("antigravity", "Antigravity IDE");
    }

    [Fact]
    [Trait("Area", "SourceCursor")]
    public void Cursor_DefaultPath_DiscoveryAndStateVscdbDpapi_EndToEnd()
    {
        VerifyDefaultIdePath("cursor", "Cursor");
        VerifyIdeSourceEndToEnd("cursor", "Cursor");
    }

    [Fact]
    [Trait("Area", "SourceLocalVault")]
    public void LocalVault_DefaultPath_DiscoveryAndDpapiRoundTrip_EndToEnd()
    {
        var defaultLocator = new IdeSourceLocator();
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mssqlcl"),
            defaultLocator.LocalStoreDir);

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Simulate standalone Claude Desktop / Claude Code workflow (no IDE): local store + DPAPI vault.
        var localDir = Path.Combine(_tempRoot, ".mssqlcl");
        var locator = new IdeSourceLocator(new Dictionary<string, string>(), localDir);
        var vault = new LocalVaultStore(locator);
        var discovery = new ProfileDiscoveryService(locator, vault);
        var resolver = new CredentialResolver(new IdeSecretReader(), vault);

        var profile = new ConnectionProfile
        {
            Id = $"local-claude-{Guid.NewGuid():N}",
            ProfileName = "ClaudeStandaloneDb",
            Server = "localhost\\SQLEXPRESS",
            Database = "AppDb",
            User = "app_reader",
            AuthenticationType = "SqlLogin",
            SavePassword = true
        };

        vault.SaveProfile(profile);
        vault.SaveSecret(profile.Id, "ClaudeVault#2026!");

        Assert.True(File.Exists(Path.Combine(localDir, "connections.json")));
        Assert.True(File.Exists(Path.Combine(localDir, "vault.json")));

        var options = new McpOptions { SourceFilter = "local" };
        var discovered = discovery.ListProfiles(options);
        var match = Assert.Single(discovered);
        Assert.Equal("local", match.Source);
        Assert.Equal("ClaudeStandaloneDb", match.ProfileName);

        var resolution = resolver.Resolve(match);
        Assert.True(resolution.Success);
        Assert.Equal("ClaudeVault#2026!", resolution.Password);
        Assert.Equal("LocalDpapiVault", resolution.Source);

        Assert.True(vault.DeleteProfile("ClaudeStandaloneDb"));
        Assert.Empty(discovery.ListProfiles(options));
    }

    private static void VerifyDefaultIdePath(string sourceName, string expectedFolderName)
    {
        var locator = new IdeSourceLocator();
        var resolved = locator.GetIdeDirectory(sourceName);
        Assert.NotNull(resolved);
        Assert.Equal(expectedFolderName, Path.GetFileName(resolved!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
    }

    private void VerifyIdeSourceEndToEnd(string sourceName, string appFolderName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var ideDir = Path.Combine(_tempRoot, appFolderName);
        var userDir = Path.Combine(ideDir, "User");
        var globalStorageDir = Path.Combine(userDir, "globalStorage");
        Directory.CreateDirectory(globalStorageDir);

        // 1. Create realistic JSONC settings.json with two profiles (one by profile_id, one by server|db|user fallback).
        const string idPrimary = "A1B2C3D4-1111-2222-3333-444455556666";
        const string idFallback = "B2C3D4E5-2222-3333-4444-555566667777";
        const string idMissing = "C3D4E5F6-3333-4444-5555-666677778888";
        const string pwdPrimary = "IdePrimary!Pass#2026";
        const string pwdFallback = "IdeFallback!Pass#2026";

        var settingsJsonc = $$"""
            {
              // JSONC comment to verify lenient parsing
              "mssql.connectionGroups": [
                { "id": "grp-root", "name": "ROOT" },
                { "id": "grp-prod", "name": "Prod", "parentId": "grp-root" }
              ],
              "mssql.connections": [
                {
                  "id": "{{idPrimary}}",
                  "groupId": "grp-prod",
                  "profileName": "{{sourceName}}-primary",
                  "server": "sql-primary.local",
                  "database": "OrdersDb",
                  "user": "svc_orders",
                  "authenticationType": "SqlLogin",
                  "savePassword": true,
                },
                {
                  "id": "{{idFallback}}",
                  "profileName": "{{sourceName}}-fallback",
                  "server": "sql-fallback.local",
                  "database": "SalesDb",
                  "user": "svc_sales",
                  "authenticationType": "SqlLogin",
                  "savePassword": true,
                },
                {
                  "id": "{{idMissing}}",
                  "profileName": "{{sourceName}}-missing-secret",
                  "server": "sql-missing.local",
                  "database": "master",
                  "user": "svc_missing",
                  "authenticationType": "SqlLogin",
                  "savePassword": true,
                }
              ]
            }
            """;
        File.WriteAllText(Path.Combine(userDir, "settings.json"), settingsJsonc);

        // 2. Create real DPAPI-protected Electron Local State master key.
        var masterKey = RandomNumberGenerator.GetBytes(32);
        var protectedKey = ProtectedData.Protect(masterKey, null, DataProtectionScope.CurrentUser);
        var dpapiKey = "DPAPI"u8.ToArray().Concat(protectedKey).ToArray();
        var localStateJson = JsonSerializer.Serialize(new
        {
            os_crypt = new
            {
                encrypted_key = Convert.ToBase64String(dpapiKey)
            }
        });
        File.WriteAllText(Path.Combine(ideDir, "Local State"), localStateJson);

        // 3. Create real SQLite state.vscdb with ItemTable and v10 AES-256-GCM secrets.
        var stateDbPath = Path.Combine(globalStorageDir, "state.vscdb");
        using (var conn = new SqliteConnection($"Data Source={stateDbPath}"))
        {
            conn.Open();
            using var createCmd = conn.CreateCommand();
            createCmd.CommandText = "CREATE TABLE ItemTable (key TEXT UNIQUE ON CONFLICT REPLACE, value BLOB)";
            createCmd.ExecuteNonQuery();

            InsertSecret(
                conn,
                $"Microsoft.SqlTools|profile_id:{idPrimary}|itemtype:Profile",
                EncryptAsElectronBufferJson(masterKey, pwdPrimary));

            InsertSecret(
                conn,
                "Microsoft.SqlTools|itemtype:Profile|server:sql-fallback.local|db:SalesDb|user:svc_sales",
                EncryptAsElectronBufferJson(masterKey, pwdFallback));
        }

        // 4. Run full discovery + credential resolution pipeline.
        var locator = new IdeSourceLocator(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [sourceName] = ideDir },
            Path.Combine(_tempRoot, ".mssqlcl-empty"));
        var vault = new LocalVaultStore(locator);
        var discovery = new ProfileDiscoveryService(locator, vault);
        var secretReader = new IdeSecretReader();
        var resolver = new CredentialResolver(secretReader, vault);

        var profiles = discovery.ListProfiles(new McpOptions { SourceFilter = sourceName });
        Assert.Equal(3, profiles.Count);

        var primary = profiles.Single(p => p.Id == idPrimary);
        Assert.Equal(sourceName, primary.Source);
        Assert.Equal("ROOT/Prod", primary.GroupPath);
        var primaryCred = resolver.Resolve(primary);
        Assert.True(primaryCred.Success);
        Assert.Equal(pwdPrimary, primaryCred.Password);

        var fallback = profiles.Single(p => p.Id == idFallback);
        var fallbackCred = resolver.Resolve(fallback);
        Assert.True(fallbackCred.Success);
        Assert.Equal(pwdFallback, fallbackCred.Password);

        var missing = profiles.Single(p => p.Id == idMissing);
        Assert.Null(secretReader.TryReadSqlPassword(missing));
        var missingCred = resolver.Resolve(missing);
        Assert.False(missingCred.Success);

        SqliteConnection.ClearAllPools();
    }

    private static void InsertSecret(SqliteConnection conn, string innerKey, string bufferJson)
    {
        var fullKey = $"secret://{JsonSerializer.Serialize(new { extensionId = "ms-mssql.mssql", key = innerKey })}";
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO ItemTable (key, value) VALUES ($k, $v)";
        cmd.Parameters.AddWithValue("$k", fullKey);
        cmd.Parameters.AddWithValue("$v", bufferJson);
        cmd.ExecuteNonQuery();
    }

    private static string EncryptAsElectronBufferJson(byte[] masterKey, string plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];

        using (var aes = new AesGcm(masterKey, 16))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }

        var v10 = new byte[3 + nonce.Length + cipher.Length + tag.Length];
        Encoding.ASCII.GetBytes("v10").CopyTo(v10, 0);
        nonce.CopyTo(v10, 3);
        cipher.CopyTo(v10, 15);
        tag.CopyTo(v10, 15 + cipher.Length);

        return $$"""{"type":"Buffer","data":[{{string.Join(",", v10)}}]}""";
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { /* Best-effort temp cleanup */ }
        }
    }
}
