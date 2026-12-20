namespace MssqlCl.Discovery;

/// <summary>
/// Resolves standard user data directories for supported IDEs and local mssqlcl storage.
/// </summary>
public sealed class IdeSourceLocator
{
    private readonly IReadOnlyDictionary<string, string> _ideDirectories;
    private readonly string _localStoreDir;

    public IdeSourceLocator()
        : this(GetDefaultIdeDirectories(), GetDefaultLocalStoreDir())
    {
    }

    public IdeSourceLocator(IReadOnlyDictionary<string, string> ideDirectories, string localStoreDir)
    {
        _ideDirectories = ideDirectories;
        _localStoreDir = localStoreDir;
    }

    public string LocalStoreDir => _localStoreDir;

    public string? GetIdeDirectory(string sourceName) =>
        _ideDirectories.TryGetValue(sourceName, out var dir) ? dir : null;

    private static IReadOnlyDictionary<string, string> GetDefaultIdeDirectories()
    {
        var configRoot = ResolveDefaultConfigRoot();
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["antigravity"] = Path.Combine(configRoot, "Antigravity IDE"),
            ["vscode"] = Path.Combine(configRoot, "Code"),
            ["cursor"] = Path.Combine(configRoot, "Cursor")
        };
    }

    public static string ResolveDefaultConfigRoot()
    {
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
            {
                return xdg;
            }
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".config");
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support");
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    }

    private static string GetDefaultLocalStoreDir()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, ".mssqlcl");
    }
}
