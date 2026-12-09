using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ServiceStack.AI;

/// <summary>
/// File storage under {ContentRoot}/App_Data/chat — the C# equivalent of llms-py's ~/.llms home dir:
///   llms.json, providers.json, providers-extra.json   config (seeded from embedded resources on first run)
///   cache/&lt;2ch&gt;/&lt;sha256&gt;.&lt;ext&gt; (+ .info.json sidecars)  content-addressed asset cache
///   user/&lt;username&gt;/...                                per-user files (prefs.json, projects/, profiles/, ...)
/// </summary>
public partial class ChatAppData(string basePath)
{
    public string BasePath { get; } = Path.GetFullPath(basePath);

    public string GetHomePath(string relativePath = "") =>
        string.IsNullOrEmpty(relativePath) ? BasePath : ResolveWithin(BasePath, relativePath);

    /// <summary>{BasePath}/cache: the shared, content-addressed asset cache</summary>
    public string CacheDir => Path.Combine(BasePath, "cache");

    /// <summary>Resolve a path within the cache dir (internal use). User supplied /~cache/ tails must use
    /// <see cref="TryGetCacheUrlPath"/> which also restricts them to the &lt;2ch&gt;/&lt;file&gt; layout.</summary>
    public string GetCachePath(string relativePath = "") =>
        string.IsNullOrEmpty(relativePath) ? CacheDir : ResolveWithin(CacheDir, relativePath);

    /// <summary>
    /// Resolve the tail of a user supplied /~cache/{tail} url to its file, or null if it's not a
    /// &lt;2ch&gt;/&lt;filename&gt; cache entry, e.g. "ab/ab12...ef.png". Rejects traversal and any other cache dirs.
    /// </summary>
    public string? TryGetCacheUrlPath(string? tail)
    {
        if (string.IsNullOrEmpty(tail) || !CacheUrlTailRegex().IsMatch(tail))
            return null;
        try { return GetCachePath(tail); }
        catch (UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"^[A-Za-z0-9]{2}/[A-Za-z0-9][A-Za-z0-9_.\-]*$")]
    private static partial Regex CacheUrlTailRegex();

    /// <summary>The extension (without '.') if it's safe to use in a cache filename, otherwise null</summary>
    public static string? SafeCacheExtension(string? ext)
    {
        ext = ext?.TrimStart('.');
        return !string.IsNullOrEmpty(ext) && SafeExtensionRegex().IsMatch(ext) ? ext : null;
    }

    [GeneratedRegex(@"^[A-Za-z0-9]{1,16}$")]
    private static partial Regex SafeExtensionRegex();

    static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Resolve relativePath against root, throwing if the result escapes root</summary>
    public static string ResolveWithin(string root, string relativePath)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!IsWithin(fullPath, root))
            throw new UnauthorizedAccessException($"Invalid path: {relativePath}");
        return fullPath;
    }

    /// <summary>Whether fullPath is root or inside it (separator-aware, so /chat-backup is not within /chat)</summary>
    public static bool IsWithin(string fullPath, string root)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        fullPath = Path.TrimEndingDirectorySeparator(fullPath);
        return string.Equals(fullPath, root, PathComparison)
            || fullPath.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <summary>user/&lt;username&gt;, or user/default when user is null (Python parity)</summary>
    public string GetUserPath(string? user = null)
    {
        var name = string.IsNullOrEmpty(user) ? "default" : user;
        if (name is "." or ".." || name.IndexOfAny(['/', '\\', '\0']) >= 0 || Path.IsPathRooted(name))
            throw new UnauthorizedAccessException($"Invalid user name: {user}");
        return ResolveWithin(Path.Combine(BasePath, "user"), name);
    }

    public string GetUserFilePath(string? user, string relativePath) =>
        Path.Combine(GetUserPath(user), relativePath);

    public string? TextFromFile(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    public JsonNode? JsonFromFile(string path)
    {
        var text = TextFromFile(path);
        return text == null ? null : ChatJson.Parse(text);
    }

    public void WriteTextFile(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    public JsonObject GetUserPrefs(string? user)
    {
        var prefsPath = GetUserFilePath(user, "prefs.json");
        return ChatJson.TryParseObject(TextFromFile(prefsPath)) ?? new JsonObject();
    }

    public void SetUserPref(string key, JsonNode? value, string? user)
    {
        var prefs = GetUserPrefs(user);
        prefs[key] = value?.DeepClone();
        WriteTextFile(GetUserFilePath(user, "prefs.json"), prefs.ToJsonString(ChatJson.Indented));
    }

    /// <summary>Seed a home file from an embedded resource if it doesn't exist yet. Returns its content.</summary>
    public string SeedFile(string fileName, Func<string> resolveDefaultContent)
    {
        var path = GetHomePath(fileName);
        var existing = TextFromFile(path);
        if (existing != null)
            return existing;
        var content = resolveDefaultContent();
        WriteTextFile(path, content);
        return content;
    }

    /// <summary>Seed a missing file, or replace it with the bundled version when auto-update is enabled.</summary>
    public string SeedOrUpdateFile(string fileName, string bundledContent, bool autoUpdate)
    {
        var path = GetHomePath(fileName);
        if (autoUpdate || !File.Exists(path))
            WriteTextFile(path, bundledContent);
        return TextFromFile(path)!;
    }
}
