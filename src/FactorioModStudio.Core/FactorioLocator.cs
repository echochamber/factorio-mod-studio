namespace FactorioModStudio.Core;

/// <summary>Finds the Factorio executable: explicit path, FACTORIO_PATH, config file, then well-known install locations.</summary>
public static class FactorioLocator
{
    public const string EnvironmentVariable = "FACTORIO_PATH";

    public static string Locate(string? explicitPath, string? configuredPath)
    {
        var candidates = new List<(string Source, string Path)>();
        if (!string.IsNullOrWhiteSpace(explicitPath)) candidates.Add(("--factorio", explicitPath));

        var env = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add((EnvironmentVariable, env));
        if (!string.IsNullOrWhiteSpace(configuredPath)) candidates.Add(("factorioPath", configuredPath));

        // An explicitly provided path must work; do not silently fall through to a different installation.
        foreach (var (source, path) in candidates)
        {
            var exe = ResolveExecutable(path);
            if (exe is not null) return exe;
            throw new FmsException($"Factorio executable not found at \"{path}\" (from {source}).");
        }

        foreach (var path in WellKnownLocations())
        {
            var exe = ResolveExecutable(path);
            if (exe is not null) return exe;
        }

        throw new FmsException(
            $"Could not find Factorio. Pass --factorio <path>, set {EnvironmentVariable}, or set \"factorioPath\" in {ProjectConfig.FileName}.");
    }

    /// <summary>Accepts either the executable itself or an installation directory.</summary>
    public static string? ResolveExecutable(string path)
    {
        if (File.Exists(path)) return Path.GetFullPath(path);
        if (!Directory.Exists(path)) return null;

        string[] relatives =
        {
            Path.Combine("bin", "x64", "factorio.exe"),
            Path.Combine("bin", "x64", "factorio"),
            Path.Combine("factorio.app", "Contents", "MacOS", "factorio"),
            Path.Combine("Contents", "MacOS", "factorio")
        };

        foreach (var relative in relatives)
        {
            var candidate = Path.Combine(path, relative);
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }

        return null;
    }

    /// <summary>Folders where Factorio is commonly installed (existing or not).</summary>
    public static IEnumerable<string> WellKnownLocations()
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var steamRoots = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[]
                     {
                         Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                         Environment.GetEnvironmentVariable("ProgramFiles")
                     })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var steam = Path.Combine(root, "Steam");
                steamRoots.Add(steam);
                if (seen.Add(Path.Combine(steam, "steamapps", "common", "Factorio")))
                    yield return Path.Combine(steam, "steamapps", "common", "Factorio");
                if (seen.Add(Path.Combine(root, "Factorio")))
                    yield return Path.Combine(root, "Factorio");
            }
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                foreach (var candidate in new[]
                         {
                             Path.Combine(home, ".factorio"),
                             Path.Combine(home, ".steam", "steam", "steamapps", "common", "Factorio"),
                             Path.Combine(home, ".local", "share", "Steam", "steamapps", "common", "Factorio"),
                             Path.Combine(home, "Library", "Application Support", "Steam", "steamapps", "common", "Factorio"),
                             Path.Combine(home, "Applications", "factorio.app", "Contents", "MacOS", "factorio")
                         })
                {
                    if (seen.Add(candidate)) yield return candidate;
                }
                steamRoots.Add(Path.Combine(home, "Library", "Application Support", "Steam"));
                steamRoots.Add(Path.Combine(home, ".steam", "steam"));
                steamRoots.Add(Path.Combine(home, ".local", "share", "Steam"));
            }

            foreach (var candidate in new[] { "/opt/factorio", "/Applications/factorio.app/Contents/MacOS/factorio" })
                if (seen.Add(candidate)) yield return candidate;
        }

        foreach (var library in SteamLibraryFolders(steamRoots))
        {
            var candidate = Path.Combine(library, "steamapps", "common", "Factorio");
            if (seen.Add(candidate)) yield return candidate;
        }
    }

    /// <summary>Extracts secondary Steam library root paths from <c>steamapps/libraryfolders.vdf</c>.</summary>
    internal static IEnumerable<string> SteamLibraryFolders(IEnumerable<string> steamRoots)
    {
        foreach (var root in steamRoots)
        {
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            string[] lines;
            try
            {
                if (new FileInfo(vdf).Length > 256 * 1024) continue;
                lines = File.ReadAllLines(vdf);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var line in lines)
            {
                var idx = line.IndexOf("\"path\"", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                var firstQuote = line.IndexOf('"', idx + 6);
                if (firstQuote < 0) continue;
                var secondQuote = line.IndexOf('"', firstQuote + 1);
                if (secondQuote <= firstQuote + 1) continue;
                var raw = line[(firstQuote + 1)..secondQuote].Replace("\\\\", "\\");
                if (Path.IsPathFullyQualified(raw)) yield return raw;
            }
        }
    }
}
