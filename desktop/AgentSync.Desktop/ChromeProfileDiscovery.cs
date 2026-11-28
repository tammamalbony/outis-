using System.IO;
using System.Text.Json;

namespace AgentSync.Desktop;

internal sealed record ChromeProfile(string Name, string Directory, bool HasAgentSync, string? ExtensionId);

internal static class ChromeProfileDiscovery
{
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 64 };

    public static IReadOnlyList<ChromeProfile> FindProfiles()
    {
        var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Google", "Chrome", "User Data");
        if (!Directory.Exists(userData)) return [];

        var displayNames = ReadProfileNames(Path.Combine(userData, "Local State"));
        var profiles = new List<ChromeProfile>();
        IEnumerable<string> profilePaths;
        try { profilePaths = Directory.EnumerateDirectories(userData).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
        foreach (var profilePath in profilePaths)
        {
            var directory = Path.GetFileName(profilePath);
            if (directory is null || (!string.Equals(directory, "Default", StringComparison.OrdinalIgnoreCase) &&
                !directory.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))) continue;

            var preferences = Path.Combine(profilePath, "Preferences");
            if (!File.Exists(preferences)) continue;
            var (installed, extensionId) = FindAgentSync(profilePath, preferences);
            var name = displayNames.GetValueOrDefault(directory, directory == "Default" ? "Person 1" : directory);
            profiles.Add(new ChromeProfile(name, directory, installed, extensionId));
        }

        return profiles.OrderByDescending(profile => profile.HasAgentSync)
            .ThenBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static Dictionary<string, string> ReadProfileNames(string localState)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(localState), JsonOptions);
            if (!document.RootElement.TryGetProperty("profile", out var profile) ||
                !profile.TryGetProperty("info_cache", out var cache) || cache.ValueKind != JsonValueKind.Object)
                return [];

            return cache.EnumerateObject().ToDictionary(entry => entry.Name,
                entry => entry.Value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                    ? name.GetString() ?? entry.Name : entry.Name, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static (bool Installed, string? ExtensionId) FindAgentSync(string profilePath, string preferencesPath)
    {
        var candidates = new List<(string Id, string Manifest)>();
        var extensionRoot = Path.Combine(profilePath, "Extensions");
        if (Directory.Exists(extensionRoot))
        {
            foreach (var extensionDirectory in SafeDirectories(extensionRoot))
                foreach (var versionDirectory in SafeDirectories(extensionDirectory))
                {
                    var manifest = Path.Combine(versionDirectory, "manifest.json");
                    if (File.Exists(manifest)) candidates.Add((Path.GetFileName(extensionDirectory), manifest));
                }
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(preferencesPath), JsonOptions);
            if (document.RootElement.TryGetProperty("extensions", out var extensions) &&
                extensions.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
            {
                foreach (var setting in settings.EnumerateObject())
                {
                    if (!setting.Value.TryGetProperty("path", out var pathValue) || pathValue.ValueKind != JsonValueKind.String)
                        continue;
                    var path = pathValue.GetString();
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    var manifest = Path.Combine(path, "manifest.json");
                    if (File.Exists(manifest)) candidates.Add((setting.Name, manifest));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // Installed extensions are still discoverable from the profile's Extensions folder.
        }

        foreach (var (id, manifestPath) in candidates.Distinct())
        {
            try
            {
                using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath), JsonOptions);
                if (manifest.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                    string.Equals(name.GetString(), "AgentSync", StringComparison.OrdinalIgnoreCase))
                    return (true, id);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // A damaged or concurrently updated extension manifest is skipped.
            }
        }

        return (false, null);
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
