using System.Security;
using System.Text.Json.Nodes;
using ServiceStack.Text;

namespace ServiceStack.AI;

/// <summary>
/// Avatars and themes served at the site root (port of the app extension's /avatar/user,
/// /agents/avatar, /user/avatar, /agents/avatar and /themes routes).
/// Bundled themes are synced from llms-py into chat/themes/**; per-user overrides live under
/// App_Data/chat/user/&lt;user&gt;/themes/.
/// </summary>
public partial class AppExtension
{
    void RegisterAvatarRoutes(ExtensionContext ctx)
    {
        // leading '/' escapes the /ext/app prefix
        Ctx.AddGet("/avatar/user", req => Task.FromResult(GetAvatar(req, isAgent: false))!);
        Ctx.AddGet("/agents/avatar", req => Task.FromResult(GetAvatar(req, isAgent: true))!);
        Ctx.AddPost("/user/avatar", req => UploadAvatarAsync(req, "avatar"));
        Ctx.AddPost("/agents/avatar", UploadAgentAvatarAsync);

        Ctx.AddGet("/themes", req => Task.FromResult<object?>(GetThemes(req)));
        // static theme assets (css/images a theme's url(...) refs resolve to), so the SignIn screen
        // still renders themed. The /themes listing above stays protected - the UI falls back to its
        // bundled defaults when it 401s.
        Ctx.AddGet("/themes/{theme}/ui/{file_name}", req =>
        {
            var theme = req.GetPathParam("theme");
            var fileName = req.GetPathParam("file_name");
            if (fileName.Contains("..") || theme.Contains(".."))
                return Task.FromResult<object?>(ChatResult.NotFound());

            // user overrides first, then the bundled themes synced from llms-py
            foreach (var themesDir in ThemeRoots(req).AsEnumerable().Reverse())
            {
                var path = Path.Combine(themesDir, theme, "ui", fileName);
                if (File.Exists(path) && File.Exists(Path.Combine(themesDir, theme, "theme.json")))
                    return Task.FromResult<object?>(new ChatFileResult(path));
            }
            var bundled = HostContext.VirtualFileSources.GetFile($"chat/themes/{theme}/ui/{fileName}");
            return Task.FromResult<object?>(bundled != null
                ? new ChatResult { Body = bundled.ReadAllBytes(), ContentType = MimeTypes.GetMimeType(fileName) }
                : ChatResult.NotFound());
        }, allowAnon: true);
    }

    // ── Themes ──

    /// <summary>Filesystem theme dirs, lowest precedence first (bundled themes come from the VFS)</summary>
    List<string> ThemeRoots(ChatRequestContext req)
    {
        var roots = new List<string> { Path.Combine(Ctx.GetUserPath(), "themes") };
        var user = req.UserName;
        if (user != null)
            roots.Add(Path.Combine(Ctx.GetUserPath(user), "themes"));
        return roots;
    }

    /// <summary>
    /// Themes reference their assets with site-root urls, e.g. url(/themes/nord/ui/bg.webp), which
    /// only resolve when the UI is mounted at the root as llms-py does. Rebase them onto RoutePrefix
    /// as they're served, so the synced theme.json files stay identical to the Python originals
    /// (the same approach TransformUiFile takes for ai.mjs).
    /// </summary>
    JsonObject RebaseThemeUrls(JsonObject config)
    {
        var prefix = Ctx.Feature.RoutePrefix;
        if (prefix.Length == 0 || config.GetObject("vars") is not { } vars)
            return config;

        foreach (var entry in vars.ToList())
        {
            if (entry.Value is JsonValue v && v.TryGetValue<string>(out var value)
                && value.Contains("url(/themes/"))
            {
                vars[entry.Key] = value.Replace("url(/themes/", $"url({prefix}/themes/");
            }
        }
        return config;
    }

    /// <summary>
    /// A theme can be a &lt;name&gt;/theme.json directory or a flat &lt;name&gt;.json, and the bundled themes
    /// use both: dark.json carries the full definition while dark/theme.json only adds its
    /// colorScheme. Directories are merged first so the flat file supplies the base underneath.
    /// </summary>
    JsonObject GetThemes(ChatRequestContext req)
    {
        var themes = new JsonObject();

        // bundled themes (chat/themes/)
        var bundled = HostContext.VirtualFileSources.GetDirectory("chat/themes");
        foreach (var dir in bundled?.Directories ?? [])
        {
            var themeJson = HostContext.VirtualFileSources.GetFile($"chat/themes/{dir.Name}/theme.json");
            if (themeJson != null && ChatJson.TryParseObject(themeJson.ReadAllText()) is { } config)
                MergeDirTheme(themes, dir.Name, config);
        }
        foreach (var file in bundled?.Files ?? [])
        {
            if (IsThemeFile(file.Name) && ChatJson.TryParseObject(file.ReadAllText()) is { } config)
                MergeFileTheme(themes, Path.GetFileNameWithoutExtension(file.Name), config);
        }

        // user overrides
        foreach (var themesDir in ThemeRoots(req))
        {
            if (!Directory.Exists(themesDir))
                continue;
            foreach (var themeDir in Directory.GetDirectories(themesDir))
            {
                var configPath = Path.Combine(themeDir, "theme.json");
                if (File.Exists(configPath) && ChatJson.TryParseObject(File.ReadAllText(configPath)) is { } config)
                    MergeDirTheme(themes, Path.GetFileName(themeDir), config);
            }
            foreach (var path in Directory.GetFiles(themesDir, "*.json"))
            {
                if (IsThemeFile(Path.GetFileName(path))
                    && ChatJson.TryParseObject(File.ReadAllText(path)) is { } config)
                    MergeFileTheme(themes, Path.GetFileNameWithoutExtension(path), config);
            }
        }
        return themes;
    }

    /// <summary>shared.json holds the vars every theme inherits — it isn't a theme itself</summary>
    static bool IsThemeFile(string fileName) =>
        fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        && !fileName.Equals("shared.json", StringComparison.OrdinalIgnoreCase);

    /// <summary>A &lt;name&gt;/theme.json overrides only the keys it defines</summary>
    void MergeDirTheme(JsonObject themes, string name, JsonObject config)
    {
        config = RebaseThemeUrls(config);
        if (themes[name] is not JsonObject existing)
        {
            themes[name] = config;
            return;
        }
        foreach (var entry in config)
            existing[entry.Key] = entry.Value?.DeepClone();
    }

    /// <summary>
    /// A flat &lt;name&gt;.json is the complete definition, so it becomes the base and whatever was
    /// merged before it (a directory stub's vars) is layered back over the top.
    /// </summary>
    void MergeFileTheme(JsonObject themes, string name, JsonObject config)
    {
        config = RebaseThemeUrls(config);
        if (themes[name] is JsonObject existing)
        {
            if (existing["vars"] is JsonObject existingVars)
            {
                if (config["vars"] is not JsonObject vars)
                {
                    vars = new JsonObject();
                    config["vars"] = vars;
                }
                foreach (var entry in existingVars)
                    vars[entry.Key] = entry.Value?.DeepClone();
            }
        }
        themes[name] = config;
    }

    JsonObject? GetThemeConfig(string theme, ChatRequestContext req)
    {
        foreach (var themesDir in ThemeRoots(req).AsEnumerable().Reverse())
        {
            var configPath = Path.Combine(themesDir, theme, "theme.json");
            if (File.Exists(configPath) && ChatJson.TryParseObject(File.ReadAllText(configPath)) is { } config)
                return config;
        }
        var bundled = HostContext.VirtualFileSources.GetFile($"chat/themes/{theme}/theme.json");
        return bundled != null ? ChatJson.TryParseObject(bundled.ReadAllText()) : null;
    }

    // ── Avatars ──

    object GetAvatar(ChatRequestContext req, bool isAgent)
    {
        var theme = req.QueryString("theme");
        var mode = theme == "dark" ? "dark" : "light";
        var bgColor = isAgent
            ? (mode == "dark" ? "#1e293b" : "#f3f4f6")
            : (mode == "dark" ? "#1e3a8a" : "#dbeafe");
        var textColor = mode == "dark" ? "#f1f5f9" : "#111827";

        if (theme != null && GetThemeConfig(theme, req)?.GetObject("vars") is { } vars)
        {
            mode = vars.GetString("colorScheme") ?? mode;
            bgColor = vars.GetString(isAgent ? "--assistant-bg" : "--user-bg") ?? bgColor;
            textColor = vars.GetString(isAgent ? "--assistant-text" : "--user-text") ?? textColor;
        }

        var prefix = isAgent ? "agent" : "avatar";
        var user = isAgent ? null : req.UserName;
        string[] filenames =
        [
            $"{prefix}.{mode}.webp", $"{prefix}.{mode}.png", $"{prefix}.{mode}.jpg", $"{prefix}.{mode}.jpeg",
            $"{prefix}.{mode}.svg",
            $"{prefix}.webp", $"{prefix}.png", $"{prefix}.jpg", $"{prefix}.jpeg", $"{prefix}.svg",
        ];
        foreach (var candidate in AvatarCandidates(user, filenames))
        {
            if (File.Exists(candidate))
                return new ChatFileResult(candidate)
                {
                    ContentType = MimeTypes.GetMimeType(candidate),
                    Headers = ChatWebAssets.UntrustedContentHeaders(),
                };
        }

        return new ChatResult
        {
            Text = isAgent ? DefaultAgentAvatar(bgColor, textColor) : DefaultUserAvatar(bgColor, textColor),
            ContentType = "image/svg+xml",
            Headers = ChatWebAssets.UntrustedContentHeaders(),
        };
    }

    IEnumerable<string> AvatarCandidates(string? user, string[] filenames)
    {
        if (user != null)
        {
            foreach (var filename in filenames)
                yield return Path.Combine(Ctx.GetUserPath(user), filename);
        }
        foreach (var filename in filenames)
            yield return Path.Combine(Ctx.GetUserPath(), filename);
    }

    Task<object?> UploadAgentAvatarAsync(ChatRequestContext req)
    {
        if (Ctx.IsAuthEnabled && !Ctx.IsAdmin(req.Request))
            throw HttpError.Forbidden("Admin role required");

        return UploadAvatarAsync(req, "agent");
    }

    async Task<object?> UploadAvatarAsync(ChatRequestContext req, string prefix)
    {
        var userPath = Ctx.GetUserPath(prefix == "agent" ? null : req.UserName);
        // The shared directory also supplies the personal avatar fallback for other accounts.
        if (prefix == "avatar" && Ctx.IsAuthEnabled
            && string.Equals(userPath, Ctx.GetUserPath(), StringComparison.OrdinalIgnoreCase))
            throw HttpError.Forbidden("The shared avatar directory is reserved");

        Directory.CreateDirectory(userPath);

        var file = req.Request.Files.FirstOrDefault(x => x.Name == "file")
            ?? req.Request.Files.FirstOrDefault();
        if (file == null)
            throw new Exception("No file provided");

        var ext = (file.FileName ?? "").LastRightPart('.').ToLower();
        if (ext is not ("png" or "svg" or "webp" or "jpg" or "jpeg"))
            throw new Exception($"Unsupported avatar format: {ext}");

        var savePath = Path.Combine(userPath, $"{prefix}.{ext}");
        await using (var fs = File.Create(savePath))
        {
            await file.InputStream.CopyToAsync(fs).ConfigAwait();
        }

        // Keep one uploaded avatar regardless of its format. Otherwise an older file with a
        // higher lookup priority (for example agent.webp before agent.png) keeps being served.
        foreach (var oldExt in new[] { "webp", "png", "jpg", "jpeg", "svg" })
        {
            if (oldExt == ext)
                continue;

            var oldPath = Path.Combine(userPath, $"{prefix}.{oldExt}");
            if (File.Exists(oldPath))
                File.Delete(oldPath);
        }
        return new JsonObject { ["success"] = true };
    }

    static string DefaultUserAvatar(string bgColor, string textColor) =>
        $"""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32" color="{SecurityElement.Escape(textColor)}">
            <circle cx="16" cy="16" r="16" fill="{SecurityElement.Escape(bgColor)}"/>
            <g transform="translate(4, 4)" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                <path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>
            </g>
        </svg>
        """;

    static string DefaultAgentAvatar(string bgColor, string textColor) =>
        $"""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32" color="{SecurityElement.Escape(textColor)}">
            <circle cx="16" cy="16" r="16" fill="{SecurityElement.Escape(bgColor)}"/>
            <path fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round" stroke-width="2" d="M8 20v-8a2.667 2.667 0 1 1 5.333 0v8m-5.333-4h5.333m5.334-6.667v10.667" transform="translate(2.667, 1.5)"/>
        </svg>
        """;
}
