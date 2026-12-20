using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MssqlCl.Models;

namespace MssqlCl.Discovery;

/// <summary>
/// Reads and decrypts ms-mssql.mssql passwords stored in VS Code / Antigravity IDE / Cursor Electron SecretStorage.
/// </summary>
public sealed class IdeSecretReader
{
    private static readonly byte[] DpapiPrefix = "DPAPI"u8.ToArray();
    private static readonly byte[] V10Prefix = "v10"u8.ToArray();
    private static readonly byte[] V11Prefix = "v11"u8.ToArray();
    private static readonly byte[] LinuxSalt = "saltysalt"u8.ToArray();
    private static readonly byte[] LinuxIv = Enumerable.Repeat((byte)' ', 16).ToArray();
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>
    /// Attempts to read the saved SqlLogin password for <paramref name="profile"/> from its IDE state.vscdb.
    /// </summary>
    public string? TryReadSqlPassword(ConnectionProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.SourceDataDir))
        {
            return null;
        }

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return null;
        }

        var stateDbPath = Path.Combine(profile.SourceDataDir, "User", "globalStorage", "state.vscdb");
        if (!File.Exists(stateDbPath))
        {
            return null;
        }

        try
        {
            var candidateKeys = BuildCandidateSecretKeys(profile);
            if (candidateKeys.Count == 0)
            {
                return null;
            }

            var rawValue = QueryFirstMatchingSecret(stateDbPath, candidateKeys);
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return null;
            }

            var bufferBytes = ParseElectronBufferJson(rawValue);
            if (bufferBytes is null)
            {
                return null;
            }

            if (OperatingSystem.IsWindows())
            {
                var localStatePath = Path.Combine(profile.SourceDataDir, "Local State");
                if (!File.Exists(localStatePath))
                {
                    return null;
                }

                var masterKey = ReadWindowsMasterKey(localStatePath);
                return masterKey is null ? null : DecryptV10Buffer(masterKey, bufferBytes);
            }

            if (OperatingSystem.IsMacOS())
            {
                var macPassword = ReadMacOsKeychainPassword(profile.Source);
                return string.IsNullOrEmpty(macPassword) ? null : DecryptMacOsV10Buffer(macPassword, bufferBytes);
            }

            // Linux Electron safeStorage (v10 uses "peanuts"; v11 uses Secret Service keyring password).
            var password = bufferBytes.Length >= 3 && bufferBytes.AsSpan(0, 3).SequenceEqual(V11Prefix)
                ? ReadLinuxKeyringPassword(profile.Source)
                : "peanuts";

            return string.IsNullOrEmpty(password) ? null : DecryptLinuxV10OrV11Buffer(password, bufferBytes);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[mssqlcl] Warning: could not read IDE secret for '{profile.DisplayName}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Decrypts a Linux Electron safeStorage v10/v11 payload (PBKDF2 1 iter + AES-128-CBC).
    /// </summary>
    public static string DecryptLinuxV10OrV11Buffer(string keyringPassword, byte[] buffer) =>
        DecryptV10OrV11CbcBuffer(keyringPassword, buffer, iterations: 1);

    /// <summary>
    /// Decrypts a macOS Electron safeStorage v10 payload (PBKDF2 1003 iters + AES-128-CBC).
    /// </summary>
    public static string DecryptMacOsV10Buffer(string keyringPassword, byte[] buffer) =>
        DecryptV10OrV11CbcBuffer(keyringPassword, buffer, iterations: 1003);

    private static string DecryptV10OrV11CbcBuffer(string keyringPassword, byte[] buffer, int iterations)
    {
        if (buffer.Length <= 3 ||
            (!buffer.AsSpan(0, 3).SequenceEqual(V10Prefix) && !buffer.AsSpan(0, 3).SequenceEqual(V11Prefix)))
        {
            throw new CryptographicException("Unsupported Electron CBC secret buffer format (expected v10/v11 AES-128-CBC payload).");
        }

        var key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(keyringPassword),
            LinuxSalt,
            iterations: iterations,
            HashAlgorithmName.SHA1,
            outputLength: 16);

        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = LinuxIv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var decryptor = aes.CreateDecryptor();
        var ciphertext = buffer[3..];
        var plainBytes = decryptor.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
        return Encoding.UTF8.GetString(plainBytes);
    }

    private static string? ReadMacOsKeychainPassword(string source)
    {
        var serviceName = source.ToLowerInvariant() switch
        {
            "antigravity" => "Antigravity Safe Storage",
            "cursor" => "Cursor Safe Storage",
            _ => "Code Safe Storage"
        };

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "security",
                Arguments = $"find-generic-password -w -s \"{serviceName}\"",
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

    private static string? ReadLinuxKeyringPassword(string source)
    {
        var appName = source.ToLowerInvariant() switch
        {
            "antigravity" => "Antigravity",
            "cursor" => "Cursor",
            _ => "Code"
        };

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = $"lookup application \"{appName}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null)
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit(3000);
            return proc.ExitCode == 0 && !string.IsNullOrEmpty(output) ? output : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Decrypts an Electron safeStorage v10 payload (3-byte "v10" + 12-byte nonce + ciphertext + 16-byte tag).
    /// </summary>
    public static string DecryptV10Buffer(byte[] masterKey, byte[] buffer)
    {
        if (buffer.Length <= V10Prefix.Length + NonceSize + TagSize ||
            !buffer.AsSpan(0, V10Prefix.Length).SequenceEqual(V10Prefix))
        {
            throw new CryptographicException("Unsupported Electron secret buffer format (expected v10 AES-256-GCM payload).");
        }

        var nonce = buffer.AsSpan(V10Prefix.Length, NonceSize);
        var cipherLen = buffer.Length - V10Prefix.Length - NonceSize - TagSize;
        var ciphertext = buffer.AsSpan(V10Prefix.Length + NonceSize, cipherLen);
        var tag = buffer.AsSpan(V10Prefix.Length + NonceSize + cipherLen, TagSize);

        var plaintext = new byte[cipherLen];
        using var aes = new AesGcm(masterKey, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }

    /// <summary>
    /// Parses VS Code's serialized Node Buffer JSON (<c>{"type":"Buffer","data":[...]}</c>).
    /// </summary>
    public static byte[]? ParseElectronBufferJson(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("data", out var dataEl) ||
            dataEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var bytes = new byte[dataEl.GetArrayLength()];
        var idx = 0;
        foreach (var item in dataEl.EnumerateArray())
        {
            bytes[idx++] = item.GetByte();
        }
        return bytes;
    }

    private static byte[]? ReadWindowsMasterKey(string localStatePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(localStatePath));
        if (!doc.RootElement.TryGetProperty("os_crypt", out var osCrypt) ||
            !osCrypt.TryGetProperty("encrypted_key", out var keyEl) ||
            keyEl.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var raw = Convert.FromBase64String(keyEl.GetString()!);
        if (raw.Length <= DpapiPrefix.Length || !raw.AsSpan(0, DpapiPrefix.Length).SequenceEqual(DpapiPrefix))
        {
            return null;
        }

        return ProtectedData.Unprotect(raw[DpapiPrefix.Length..], null, DataProtectionScope.CurrentUser);
    }

    private static IReadOnlyList<string> BuildCandidateSecretKeys(ConnectionProfile profile)
    {
        var keys = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile.Id))
        {
            keys.Add(FormatSecretKey($"Microsoft.SqlTools|profile_id:{profile.Id}|itemtype:Profile"));
            var lower = profile.Id.ToLowerInvariant();
            if (lower != profile.Id)
            {
                keys.Add(FormatSecretKey($"Microsoft.SqlTools|profile_id:{lower}|itemtype:Profile"));
            }
            var upper = profile.Id.ToUpperInvariant();
            if (upper != profile.Id)
            {
                keys.Add(FormatSecretKey($"Microsoft.SqlTools|profile_id:{upper}|itemtype:Profile"));
            }
        }

        if (!string.IsNullOrWhiteSpace(profile.Server) && !string.IsNullOrWhiteSpace(profile.User))
        {
            var db = string.IsNullOrWhiteSpace(profile.Database) ? "master" : profile.Database;
            keys.Add(FormatSecretKey($"Microsoft.SqlTools|itemtype:Profile|server:{profile.Server}|db:{db}|user:{profile.User}"));
            if (!string.IsNullOrEmpty(profile.Database))
            {
                keys.Add(FormatSecretKey($"Microsoft.SqlTools|itemtype:Profile|server:{profile.Server}|db:|user:{profile.User}"));
            }
        }

        return keys;
    }

    private static string FormatSecretKey(string innerKey) =>
        $"secret://{JsonSerializer.Serialize(new { extensionId = "ms-mssql.mssql", key = innerKey })}";

    private static string? QueryFirstMatchingSecret(string stateDbPath, IReadOnlyList<string> candidateKeys)
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"mssqlcl_state_{Guid.NewGuid():N}.vscdb");
        try
        {
            // Copy to temp so we never contend with a running IDE's SQLite lock.
            File.Copy(stateDbPath, tempDb, overwrite: true);
            using var conn = new SqliteConnection($"Data Source={tempDb};Mode=ReadOnly");
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM ItemTable WHERE key = $key LIMIT 1";
            var param = cmd.Parameters.Add("$key", SqliteType.Text);

            foreach (var key in candidateKeys)
            {
                param.Value = key;
                var result = cmd.ExecuteScalar();
                if (result is string s && !string.IsNullOrWhiteSpace(s))
                {
                    return s;
                }
                if (result is byte[] b && b.Length > 0)
                {
                    return Encoding.UTF8.GetString(b);
                }
            }

            return null;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(tempDb); } catch { /* Best-effort temp cleanup */ }
        }
    }
}
