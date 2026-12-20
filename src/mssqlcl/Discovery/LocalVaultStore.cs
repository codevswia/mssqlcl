using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MssqlCl.Models;

namespace MssqlCl.Discovery;

/// <summary>
/// Manages local mssqlcl connection profiles and OS-backed secrets (Windows DPAPI / Linux Secret Service / macOS Keychain) under ~/.mssqlcl.
/// </summary>
public sealed class LocalVaultStore
{
    private const string SecretServiceName = "mssqlcl";
    private static readonly byte[] VaultEntropy = "mssqlcl-dpapi-vault-v1"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _storeDir;
    private string ConnectionsFilePath => Path.Combine(_storeDir, "connections.json");
    private string VaultFilePath => Path.Combine(_storeDir, "vault.json");

    public LocalVaultStore(IdeSourceLocator locator)
    {
        _storeDir = locator.LocalStoreDir;
    }

    public IReadOnlyList<ConnectionProfile> LoadConnections()
    {
        if (!File.Exists(ConnectionsFilePath))
        {
            return [];
        }

        try
        {
            var items = JsonSerializer.Deserialize<List<ConnectionProfile>>(File.ReadAllText(ConnectionsFilePath)) ?? [];
            foreach (var item in items)
            {
                item.Source = "local";
                item.SourceDataDir = null;
            }
            return items;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[mssqlcl] Warning: failed to read {ConnectionsFilePath}: {ex.Message}");
            return [];
        }
    }

    public void SaveProfile(ConnectionProfile profile)
    {
        Directory.CreateDirectory(_storeDir);
        var list = LoadConnections().ToList();
        if (string.IsNullOrWhiteSpace(profile.Id))
        {
            profile.Id = Guid.NewGuid().ToString();
        }
        profile.Password = null;
        profile.Source = "local";

        var existingIdx = list.FindIndex(p =>
            p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase) ||
            p.DisplayName.Equals(profile.DisplayName, StringComparison.OrdinalIgnoreCase));

        if (existingIdx >= 0)
        {
            list[existingIdx] = profile;
        }
        else
        {
            list.Add(profile);
        }

        File.WriteAllText(ConnectionsFilePath, JsonSerializer.Serialize(list, JsonOptions));
    }

    public bool DeleteProfile(string idOrName)
    {
        if (!File.Exists(ConnectionsFilePath))
        {
            return false;
        }

        var list = LoadConnections().ToList();
        var removed = list.RemoveAll(p =>
            p.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase) ||
            p.DisplayName.Equals(idOrName, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
        {
            File.WriteAllText(ConnectionsFilePath, JsonSerializer.Serialize(list, JsonOptions));
            DeleteSecret(idOrName);
        }
        return removed > 0;
    }

    public void SaveSecret(string key, string secret)
    {
        if (OperatingSystem.IsLinux())
        {
            SaveLinuxSecret(key, secret);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            SaveMacOsSecret(key, secret);
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Local encrypted vault is supported on Windows (DPAPI), Linux (secret-tool), and macOS (Keychain). Use MSSQLCL_PWD_* environment variables on other platforms.");
        }

        Directory.CreateDirectory(_storeDir);
        var map = LoadVaultMap();
        var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), VaultEntropy, DataProtectionScope.CurrentUser);
        map[key] = Convert.ToBase64String(protectedBytes);
        File.WriteAllText(VaultFilePath, JsonSerializer.Serialize(map, JsonOptions));
    }

    public string? TryGetSecret(params string[] candidateKeys)
    {
        if (OperatingSystem.IsLinux())
        {
            foreach (var key in candidateKeys)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }
                var secret = TryGetLinuxSecret(key);
                if (!string.IsNullOrEmpty(secret))
                {
                    return secret;
                }
            }
            return null;
        }

        if (OperatingSystem.IsMacOS())
        {
            foreach (var key in candidateKeys)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }
                var secret = TryGetMacOsSecret(key);
                if (!string.IsNullOrEmpty(secret))
                {
                    return secret;
                }
            }
            return null;
        }

        if (!OperatingSystem.IsWindows() || !File.Exists(VaultFilePath))
        {
            return null;
        }

        var map = LoadVaultMap();
        foreach (var key in candidateKeys)
        {
            if (string.IsNullOrWhiteSpace(key) || !map.TryGetValue(key, out var b64))
            {
                continue;
            }

            try
            {
                var raw = Convert.FromBase64String(b64);
                var plain = ProtectedData.Unprotect(raw, VaultEntropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    public void DeleteSecret(string key)
    {
        if (OperatingSystem.IsLinux())
        {
            DeleteLinuxSecret(key);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            DeleteMacOsSecret(key);
            return;
        }

        if (!File.Exists(VaultFilePath))
        {
            return;
        }

        var map = LoadVaultMap();
        if (map.Remove(key))
        {
            File.WriteAllText(VaultFilePath, JsonSerializer.Serialize(map, JsonOptions));
        }
    }

    private static void SaveMacOsSecret(string key, string secret)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "security",
                Arguments = $"add-generic-password -U -s \"{SecretServiceName}\" -a \"{EscapeArg(key)}\" -w \"{EscapeArg(secret)}\"",
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null)
            {
                throw new PlatformNotSupportedException("Failed to start macOS 'security' CLI. Use MSSQLCL_PWD_*.");
            }

            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            if (proc.ExitCode != 0)
            {
                throw new PlatformNotSupportedException($"macOS Keychain command failed ({proc.ExitCode}): {stderr.Trim()}. Use MSSQLCL_PWD_* when Keychain is locked or unavailable.");
            }
        }
        catch (Exception ex) when (ex is not PlatformNotSupportedException)
        {
            throw new PlatformNotSupportedException($"macOS Keychain ('security') is unavailable: {ex.Message}. Use MSSQLCL_PWD_*.", ex);
        }
    }

    private static string? TryGetMacOsSecret(string key)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "security",
                Arguments = $"find-generic-password -w -s \"{SecretServiceName}\" -a \"{EscapeArg(key)}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null)
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd().TrimEnd('\r', '\n');
            proc.WaitForExit(3000);
            return proc.ExitCode == 0 && !string.IsNullOrEmpty(output) ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private static void DeleteMacOsSecret(string key)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "security",
                Arguments = $"delete-generic-password -s \"{SecretServiceName}\" -a \"{EscapeArg(key)}\"",
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(3000);
        }
        catch
        {
            // Best-effort cleanup when Keychain is locked or entry does not exist.
        }
    }

    private static void SaveLinuxSecret(string key, string secret)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = $"store --label=\"mssqlcl: {EscapeArg(key)}\" service \"{SecretServiceName}\" key \"{EscapeArg(key)}\"",
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null)
            {
                throw new PlatformNotSupportedException("Failed to start 'secret-tool'. Install libsecret-tools or use MSSQLCL_PWD_*.");
            }

            proc.StandardInput.Write(secret);
            proc.StandardInput.Close();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            if (proc.ExitCode != 0)
            {
                throw new PlatformNotSupportedException($"secret-tool failed ({proc.ExitCode}): {stderr.Trim()}. Use MSSQLCL_PWD_* when no keyring session is active.");
            }
        }
        catch (Exception ex) when (ex is not PlatformNotSupportedException)
        {
            throw new PlatformNotSupportedException($"Linux Secret Service ('secret-tool') is unavailable: {ex.Message}. Install libsecret-tools or use MSSQLCL_PWD_*.", ex);
        }
    }

    private static string? TryGetLinuxSecret(string key)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = $"lookup service \"{SecretServiceName}\" key \"{EscapeArg(key)}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null)
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd().TrimEnd('\r', '\n');
            proc.WaitForExit(3000);
            return proc.ExitCode == 0 && !string.IsNullOrEmpty(output) ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private static void DeleteLinuxSecret(string key)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = $"clear service \"{SecretServiceName}\" key \"{EscapeArg(key)}\"",
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(3000);
        }
        catch
        {
            // Best-effort cleanup when secret-tool or keyring daemon is absent.
        }
    }

    private static string EscapeArg(string value) => value.Replace("\"", "\\\"");

    private Dictionary<string, string> LoadVaultMap()
    {
        if (!File.Exists(VaultFilePath))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(VaultFilePath));
            return loaded is not null
                ? new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
