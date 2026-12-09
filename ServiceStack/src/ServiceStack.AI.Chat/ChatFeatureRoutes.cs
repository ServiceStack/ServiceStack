using ServiceStack.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ServiceStack.Web;

namespace ServiceStack.AI;

public partial class ChatFeature
{
    /// <summary>
    /// Optional image resize hook used for upload downscaling and ?variant= thumbnails.
    /// (width, height) are the target bounds; returns webp bytes. When null, originals are served.
    /// </summary>
    public Func<byte[], int?, int?, byte[]>? ImageTransformer { get; set; }

    /// <summary>
    /// Core routes in llms-py registration order (main.py:4843-5265).
    /// Routes are authenticated by default; allowAnon marks the few the UI must reach before SignIn
    /// (static assets + the auth endpoints themselves). See ChatHttpHandler for the gate.
    /// </summary>
    void RegisterCoreRoutes()
    {
        // POST /v1/chat/completions is the typed ChatServices service (unprefixed, like ai.mjs expects)

        // ai.init() fetches /models + /prefs before it knows whether anyone is signed in, so these
        // answer anonymously with an empty payload rather than 401 - the UI only ever reads them as
        // an array/object and a 401's error body would break it before it could render SignIn
        Routes.AddGet("/models", async ctx =>
            IsAuthenticated(ctx) ? await GetActiveModelsAsync(ctx).ConfigureAwait(false) : new JsonArray(), allowAnon: true);
        Routes.AddGet("/providers", _ => Task.FromResult<object?>(ApiProviders()));
        Routes.AddGet("/status", _ =>
        {
            var (enabled, disabled) = ProviderStatus();
            return Task.FromResult<object?>(new JsonObject
            {
                ["all"] = new JsonArray(Config.GetObject("providers")?.Select(x => (JsonNode)x.Key).ToArray() ?? []),
                ["enabled"] = ToJsonArray(enabled),
                ["disabled"] = ToJsonArray(disabled),
            });
        });
        Routes.AddPost("/providers/{provider}", UpdateProviderHandlerAsync);
        Routes.AddPost("/upload", UploadHandlerAsync);
        // the UI dynamically imports each listed extension's index.mjs to render, including the
        // credentials extension that registers the SignIn component itself
        Routes.AddGet("/ext", _ =>
        {
            var arr = new JsonArray();
            foreach (var ext in UiExtensions)
            {
                arr.Add(new JsonObject
                {
                    ["id"] = ext.GetString("id"),
                    ["path"] = RoutePrefix + ext.GetString("path"),
                });
            }
            return Task.FromResult<object?>(arr);
        }, allowAnon: true);
        Routes.AddGet("/~cache/{tail:.*}", CacheHandlerAsync);
        Routes.AddGet("/ui/{path:.*}", ctx => ServeEmbeddedFileAsync(ctx, "chat/ui", ctx.GetPathParam("path")),
            allowAnon: true);
        // C#-only UI assets, served like an extension's own files. Nothing under chat/custom/ is
        // synced from llms-py, so it's the place to extend the UI without sync.sh overwriting it.
        Routes.AddGet("/custom/{path:.*}", ctx => ServeEmbeddedFileAsync(ctx, "chat/custom", ctx.GetPathParam("path")),
            allowAnon: true);
        // anonymous and unfiltered: the UI needs authType/signInUrl to pick a SignIn component, and
        // its chat modules read config.defaults/status/extensions at setup time even before SignIn.
        // Exposes provider ids + enabled/disabled + default model names to anonymous users.
        Routes.AddGet("/config", ConfigHandlerAsync, allowAnon: true);
        Routes.AddGet("/prefs", ctx => Task.FromResult<object?>(
            IsAuthenticated(ctx) ? AppData.GetUserPrefs(ctx.UserName) : new JsonObject()), allowAnon: true);
        Routes.AddGet("/favicon.ico", _ => Task.FromResult<object?>(ChatResult.NotFound()), allowAnon: true);

        // Identity Auth endpoints (Python: provided by credentials/github_auth extensions)
        Routes.AddGet("/auth", async ctx =>
        {
            var info = await ChatAuth.GetAuthInfoAsync(ctx.Request).ConfigAwait();
            return info == null
                ? ChatResult.Unauthorized(ErrorAuthRequired())
                : info;
        }, allowAnon: true);
        Routes.AddPost("/auth/logout", async ctx =>
        {
            await ChatAuth.SignOutAsync(ctx.Request).ConfigAwait();
            return new JsonObject { ["success"] = true };
        }, allowAnon: true);
    }

    /// <summary>Whether the request is authenticated, i.e. satisfies RequireAuth + RequiredRole</summary>
    bool IsAuthenticated(ChatRequestContext ctx) => ChatAuth.CheckAuth(ctx.Request).IsAuthenticated;

    static JsonArray ToJsonArray(IEnumerable<string> items) => new(items.Select(x => (JsonNode)x).ToArray());

    JsonArray ApiProviders()
    {
        var arr = new JsonArray();
        foreach (var entry in Providers)
        {
            var models = new JsonObject();
            foreach (var model in entry.Value.Models)
            {
                models[model.Key] = model.Value.Clone();
            }
            arr.Add(new JsonObject
            {
                ["id"] = entry.Key,
                ["name"] = entry.Value.Name,
                ["models"] = models,
                ["server_tools"] = ToJsonArray(entry.Value.ServerTools),
            });
        }
        return arr;
    }

    Task<object?> ConfigHandlerAsync(ChatRequestContext ctx)
    {
        var (enabled, disabled) = ProviderStatus();
        var providers = new JsonArray();
        if (Config.GetObject("providers") is { } configProviders)
        {
            foreach (var entry in configProviders)
            {
                if (entry.Value is not JsonObject provider)
                    continue;
                var dto = new JsonObject { ["id"] = entry.Key };
                if (provider.GetObject("modalities") is { } modalities)
                    dto["modalities"] = modalities.Clone();
                if (provider.GetArray("server_tools") is { Count: > 0 } serverTools)
                    dto["server_tools"] = serverTools.Clone();
                providers.Add(dto);
            }
        }
        // defaults is sent to the browser, so never expose a literal voice API key
        var defaults = Config.GetObject("defaults")?.Clone() ?? new JsonObject();
        defaults.GetObject("voice")?.Remove("api_key");

        var ret = new JsonObject
        {
            ["defaults"] = defaults,
            ["status"] = new JsonObject
            {
                ["enabled"] = ToJsonArray(enabled),
                ["disabled"] = ToJsonArray(disabled),
            },
            ["extensions"] = ToJsonArray(InstalledExtensionNames),
            ["requiresAuth"] = ChatAuth.IsEnabled,
            ["authType"] = AuthType switch
            {
                ChatAuthType.ApiKey => "apikey",
                ChatAuthType.Credentials => "credentials",
                _ => "oauth",
            },
            ["signInUrl"] = SignInUrl,
            ["providers"] = providers,
        };
        return Task.FromResult<object?>(ret);
    }

    async Task<object?> UpdateProviderHandlerAsync(ChatRequestContext ctx)
    {
        if (ChatAuth.IsEnabled && !ChatAuth.IsAdmin(ctx.Request))
            return ChatResult.Unauthorized(ErrorAuthRequired());

        var provider = ctx.GetPathParam("provider");
        var data = await ctx.GetJsonBodyAsync().ConfigAwait();
        string? msg = null;
        if (data.GetBool("enable"))
        {
            msg = await EnableProviderAsync(provider).ConfigAwait();
            Log.LogInformation("Enabled provider {Provider} {Msg}", provider, msg ?? "");
        }
        else if (data.GetBool("disable"))
        {
            await DisableProviderAsync(provider).ConfigAwait();
            Log.LogInformation("Disabled provider {Provider}", provider);
        }
        var (enabled, disabled) = ProviderStatus();
        return new JsonObject
        {
            ["enabled"] = ToJsonArray(enabled),
            ["disabled"] = ToJsonArray(disabled),
            ["feedback"] = msg ?? "",
        };
    }

    // ── Upload + content-addressed cache (port of upload_handler/cache_handler) ──

    async Task<object?> UploadHandlerAsync(ChatRequestContext ctx)
    {
        var (isAuthenticated, _) = ChatAuth.CheckAuth(ctx.Request);
        if (!isAuthenticated)
            return ChatResult.Unauthorized(ErrorAuthRequired());

        var user = ctx.UserName;
        var file = ctx.Request.Files.FirstOrDefault(x => x.Name == "file")
            ?? ctx.Request.Files.FirstOrDefault();
        if (file == null)
            return ChatResult.Json(ChatJson.CreateErrorResponse("No file provided"), 400);

        var filename = file.FileName ?? "file";
        using var ms = new MemoryStream();
        await file.InputStream.CopyToAsync(ms).ConfigAwait();
        var content = ms.ToArray();
        var mimetype = MimeTypes.GetMimeType(filename);

        return SaveToCache(content, filename, mimetype, user);
    }

    /// <summary>Write bytes to the SHA256 content-addressed cache + .info.json sidecar, firing cache_saved filters</summary>
    public JsonObject SaveToCache(byte[] content, string filename, string mimetype, string? user,
        JsonObject? extraInfo = null)
    {
        var sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        // Only safe extensions, so every cache entry can be served by /~cache/<2ch>/<file>
        var ext = ChatAppData.SafeCacheExtension(filename.IndexOf('.') >= 0 ? filename.LastRightPart('.') : null)
            ?? ChatAppData.SafeCacheExtension(MimeTypes.GetExtension(mimetype))
            ?? "bin";

        var relativePath = $"{sha256[..2]}/{sha256}.{ext}";
        var fullPath = AppData.GetCachePath(relativePath);
        var infoPath = Path.ChangeExtension(fullPath, null) + ".info.json";

        if (File.Exists(fullPath) && File.Exists(infoPath))
        {
            return ChatJson.ParseObject(File.ReadAllText(infoPath));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, content);

        var url = $"/~cache/{relativePath}";
        var info = new JsonObject
        {
            ["date"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["url"] = url,
            ["size"] = content.Length,
            ["type"] = mimetype,
            ["name"] = filename,
        };
        if (user != null)
            info["user"] = user;
        if (extraInfo != null)
        {
            foreach (var entry in extraInfo)
                info[entry.Key] = entry.Value?.DeepClone();
        }

        File.WriteAllText(infoPath, info.ToJsonString(ChatJson.Options));

        Filters.OnCacheSaved(new CacheSavedContext { Url = url, Info = info, User = user });
        return info;
    }

    Task<object?> CacheHandlerAsync(ChatRequestContext ctx)
    {
        var path = ctx.GetPathParam("tail");
        // Only <2ch>/<file> cache entries, never traversal (e.g. ..%2f) or other dirs under cache/ (GHSA-m228-3j37-cgf5)
        var fullPath = AppData.TryGetCacheUrlPath(path);
        if (fullPath == null)
            return Task.FromResult<object?>(ChatResult.Forbidden());
        var infoPath = Path.ChangeExtension(fullPath, null) + ".info.json";

        if (ctx.HasQueryParam("info"))
        {
            if (!File.Exists(infoPath))
                return Task.FromResult<object?>(ChatResult.NotFound());
            return Task.FromResult<object?>(new ChatResult
            {
                Text = File.ReadAllText(infoPath),
                ContentType = MimeTypes.Json,
                Headers = CacheResponseHeaders(),
            });
        }

        if (!File.Exists(fullPath))
            return Task.FromResult<object?>(ChatResult.NotFound());

        var mimetype = MimeTypes.GetMimeType(fullPath);
        var isRasterImage = mimetype is MimeTypes.ImagePng or MimeTypes.ImageJpg or MimeTypes.ImageGif
            or MimeTypes.ImageWebp or MimeTypes.ImageAvif or "image/bmp" or "image/tiff" or "image/x-icon";
        // A filename only selects a supported preview type. All other cached bytes are downloads.
        var canPreview = isRasterImage || mimetype is MimeTypes.PlainText
            or "audio/aac" or "audio/ac3" or "audio/aiff" or "audio/basic" or "audio/flac" or "audio/m4a"
            or "audio/mp4" or "audio/mpeg" or "audio/ogg" or "audio/wav" or "audio/webm" or "audio/x-wav"
            or "video/mp4" or "video/mpeg" or "video/ogg" or "video/quicktime" or "video/webm";
        if (!canPreview || ctx.HasQueryParam("download"))
        {
            var info = ChatJson.TryParseObject(File.Exists(infoPath) ? File.ReadAllText(infoPath) : null);
            var downloadName = Path.GetFileName(info.GetString("name")?.Replace('\\', '/'));
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(string.IsNullOrEmpty(downloadName) ? Path.GetFileName(fullPath) : downloadName);
            var result = CacheFileResult(fullPath, canPreview ? mimetype : MimeTypes.Binary);
            result.Headers![HttpHeaders.ContentDisposition] = disposition.ToString();
            return Task.FromResult<object?>(result);
        }

        if (isRasterImage && ctx.HasQueryParam("variant"))
        {
            var variant = ctx.QueryString("variant") ?? "";
            int? w = null, h = null;
            foreach (var part in variant.Split(','))
            {
                if (part.StartsWith("width=") && int.TryParse(part.RightPart('='), out var pw)) w = pw;
                else if (part.StartsWith("height=") && int.TryParse(part.RightPart('='), out var ph)) h = ph;
            }
            if ((w != null || h != null) && ImageTransformer != null)
            {
                var basePath = Path.ChangeExtension(fullPath, null);
                var previewPath = w != null && h != null
                    ? $"{basePath}_{w}w_{h}h.webp"
                    : w != null ? $"{basePath}_{w}w.webp" : $"{basePath}_{h}h.webp";
                if (File.Exists(previewPath))
                    return Task.FromResult<object?>(CacheFileResult(previewPath, MimeTypes.ImageWebp));
                try
                {
                    var webp = ImageTransformer(File.ReadAllBytes(fullPath), w, h);
                    File.WriteAllBytes(previewPath, webp);
                    return Task.FromResult<object?>(CacheFileResult(previewPath, MimeTypes.ImageWebp));
                }
                catch (Exception e)
                {
                    Log.LogError(e, "Failed to generate image preview for {Path}", fullPath);
                }
            }
        }

        return Task.FromResult<object?>(CacheFileResult(fullPath, mimetype));
    }

    static ChatFileResult CacheFileResult(string path, string contentType) => new(path)
    {
        ContentType = contentType,
        Headers = CacheResponseHeaders(),
    };

    static Dictionary<string, string> CacheResponseHeaders() => new()
    {
        ["Content-Security-Policy"] = "sandbox; default-src 'none'",
        ["X-Content-Type-Options"] = "nosniff",
    };

    // ── Static UI files + SPA index (port of ui_static/index_handler) ──

    public async Task<object?> ServeEmbeddedFileAsync(ChatRequestContext ctx, string baseDir, string path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains("..") || path.StartsWith('/') || path.Contains('\\') || path.Contains(':'))
            return ChatResult.NotFound();

        var file = HostContext.VirtualFileSources.GetFile($"{baseDir}/{path}");
        if (file == null)
            return ChatResult.NotFound();

        var body = baseDir == "chat/ui" && path == "ai.mjs"
            ? System.Text.Encoding.UTF8.GetBytes(TransformUiFile(path, await file.ReadAllTextAsync().ConfigAwait())!)
            : await file.ReadAllBytesAsync().ConfigAwait();
        return ChatWebAssets.AssetResult(ctx.Request, body, MimeTypes.GetMimeType(file.Name));
    }

    /// <summary>
    /// Adapt the shared ai.mjs API to the host: mount requests under RoutePrefix and resolve
    /// static publication links against the current origin when BaseUrl is omitted. Apply these
    /// differences at serve time so sync.sh keeps the UI sources identical.
    /// Returns null when a file needs no transform.
    /// </summary>
    string? TransformUiFile(string path, string contents) => path switch
    {
        "ai.mjs" => ReplaceUiSource(path,
            ReplaceUiSource(path, contents, "const base = ''", $"const base = '{RoutePrefix}'"),
            "const staticPublishUseCurrentOrigin = false", "const staticPublishUseCurrentOrigin = true"),

        _ => null,
    };

    string ReplaceUiSource(string path, string contents, string find, string replace)
    {
        if (!contents.Contains(find))
        {
            Log.LogWarning("chat/ui/{Path} no longer contains \"{Find}\", the host UI adaptation " +
                           "may not be applied correctly", path, find);
            return contents;
        }
        return contents.Replace(find, replace);
    }

    /// <summary>
    /// Prefix a root-relative app URL (e.g. the "/~cache/..." urls recorded with media) with
    /// RoutePrefix. URLs are persisted prefix-free so RoutePrefix stays a deployment concern, and
    /// the UI resolves them with ai.resolveUrl — but responses the UI binds straight into markup
    /// (&lt;img :src="item.url"&gt;) need the mounted path. Idempotent (ai.resolveUrl also no-ops on an
    /// already-prefixed URL), and leaves absolute, protocol-relative and data URLs alone.
    /// </summary>
    public string? ResolveClientUrl(string? url) =>
        url == null || RoutePrefix.Length == 0 || !url.StartsWith('/') || url.StartsWith("//")
        || url.StartsWith(RoutePrefix + "/", StringComparison.OrdinalIgnoreCase)
            ? url
            : RoutePrefix + url;

    public Task<object?> IndexHandlerAsync(IRequest req)
    {
        var file = HostContext.VirtualFileSources.GetFile("chat/index.html");
        if (file == null)
            return Task.FromResult<object?>(ChatResult.NotFound("chat/index.html not found"));

        var html = file.ReadAllText();

        if (IndexHeaders.Count > 0)
        {
            html = html.Replace("</head>", string.Join("", IndexHeaders) + "\n</head>");
        }
        if (IndexFooters.Count > 0)
        {
            html = html.Replace("</body>", string.Join("", IndexFooters) + "\n</body>");
        }

        if (RoutePrefix.Length > 0)
        {
            // root-relative asset refs in index.html + injected headers/footers
            // (href="/ui/...", import '/ui/index.mjs', extension-contributed /ext/ links)
            html = html.Replace("\"/ui/", $"\"{RoutePrefix}/ui/")
                       .Replace("'/ui/", $"'{RoutePrefix}/ui/")
                       .Replace("\"/ext/", $"\"{RoutePrefix}/ext/")
                       .Replace("'/ext/", $"'{RoutePrefix}/ext/");
        }

        // injected last: its keys are the *unprefixed* paths modules import by, which the rewrite
        // above would otherwise mangle into "{prefix}/ui/" mapping to itself
        var imports = new JsonObject();
        if (RoutePrefix.Length > 0)
        {
            // Synced modules can import shared UI by its site-root path (llms-py mounts the UI at "/").
            // An import specifier isn't resolved at runtime the way ai.resolveUrl handles fetches, so
            // remap the prefix here — a trailing-slash key maps every path under it.
            imports["/ui/"] = RoutePrefix + "/ui/";
            imports["/ext/"] = RoutePrefix + "/ext/";
        }
        foreach (var entry in ImportMaps)
        {
            imports[entry.Key] = entry.Value.StartsWith('/')
                ? RoutePrefix + entry.Value
                : entry.Value;
        }
        var importMaps = new JsonObject { ["imports"] = imports };
        html = html.Replace("<script type=\"importmap\"></script>",
            "<script type=\"importmap\">\n" + importMaps.ToJsonString(ChatJson.Indented) + "\n</script>");

        // Use the resolved import map, so debug Vue and prefixed deployments preload the right URLs.
        var preloads = string.Join("\n", new[] { "vue", "vue-router", "@servicestack/client", "@servicestack/vue" }
            .Where(name => imports.ContainsKey(name))
            .Select(name => $"<link rel=\"modulepreload\" href=\"{System.Net.WebUtility.HtmlEncode(imports[name]!.GetValue<string>())}\">"));
        html = html.Replace("<!-- modulepreloads -->", preloads);

        return Task.FromResult<object?>(ChatResult.Html(html));
    }
}
