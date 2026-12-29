#if NET8_0_OR_GREATER
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Reflection.Metadata;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using ServiceStack.Logging;
using ServiceStack.Text;
using ServiceStack.Web;

[assembly: MetadataUpdateHandler(typeof(ServiceStack.DevFeature.HotReloadHandler))]

namespace ServiceStack;

/// <summary>
/// Tells AI Agents what they need to know about the running App, with all endpoints under a single base path.
/// Responses only include what an Agent would act on:
/// <para>/_dev - lists the available endpoints</para>
/// <para>/_dev/status - what needs attention and whether the latest change is running</para>
/// <para>/_dev/requests - the latest failed requests with their input and the SQL that failed</para>
/// It also adds the AppTask to call an API without starting the server:
/// <para>dotnet run --AppTasks="api:QueryBookings?Id=1" --as employee@email.com</para>
/// Enable it before UseServiceStack() with:
/// <para>if (app.Environment.IsDevelopment()) app.UseDevFeature();</para>
/// It does nothing in other environments, irrespective of DebugMode, and only answers local requests.
/// </summary>
public partial class DevFeature : IPlugin, Model.IHasStringId
{
    public string Id { get; set; } = Plugins.Dev;

    /// <summary>
    /// The base path of all development endpoints
    /// </summary>
    public string BasePath { get; set; } = "/_dev";

    /// <summary>
    /// Endpoints available under the BasePath, by name
    /// </summary>
    public Dictionary<string, DevEndpoint> Endpoints { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How many distinct request errors and warnings to remember
    /// </summary>
    public int MaxRequestAttention { get; set; } = 20;

    /// <summary>
    /// How many failed requests to remember, up to half can be for expected 4xx errors
    /// </summary>
    public int MaxRequests { get; set; } = 20;

    /// <summary>
    /// Hide the values of properties in failed requests whose names contain any of these, ignoring case, _ and -.
    /// Use RequestLogsFeature.HideRequestBodyForRequestDtoTypes to hide all properties of a Request DTO.
    /// </summary>
    public List<string> HidePropertiesContaining { get; set; } = [
        "password", "passwd", "secret", "token", "apikey", "privatekey", "accesscode", "authorization", "credential",
        "connectionstring", "cardnumber", "cvv",
    ];

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<DevAttention> requestAttention = [];
    private readonly DateTime processStartedAt = DateTime.UtcNow;
    private readonly DevRequests requests;

    public DevFeature()
    {
        Endpoints["status"] = new("What needs attention, and whether the latest change is running",
            _ => Task.FromResult<object>(GetStatus()));
        Endpoints["requests"] = new("The latest failed requests, including 4xx, with their input and the SQL that failed",
            context => Task.FromResult<object>(new { requests = GetRequests(context.Request.Query["id"]) }));
        requests = new(this);
    }

    /// <summary>
    /// The registered plugin, or null when it's not available, i.e. outside of Development
    /// </summary>
    public static DevFeature? Current { get; private set; }

    public void Register(IAppHost appHost)
    {
        if (!appHost.IsDevelopmentEnvironment())
        {
            LogManager.GetLogger(GetType()).Warn($"{nameof(DevFeature)} is only available in Development, {BasePath} is not enabled");
            return;
        }

        if (((IAppHostNetCore)appHost).App is not IEndpointRouteBuilder routeBuilder)
        {
            LogManager.GetLogger(GetType()).Warn($"{nameof(DevFeature)} requires a WebApplication, {BasePath} is not available");
            return;
        }

        Current = this;
        if (AppTasks.IsRunAsAppTask(ApiTaskName))
            AppTasks.RegisterAfterInit(ApiTaskName, RunApiTask);

        requests.Subscribe();
        appHost.OnDisposeCallbacks.Add(_ => {
            Current = null;
            requests.Dispose();
        });

        appHost.ServiceExceptionHandlers.Add((req, dto, ex) => {
            AddRequestError(req, dto, ex);
            return null;
        });
        appHost.UncaughtExceptionHandlers.Add((req, _, _, ex) => AddRequestError(req, req.Dto, ex));

        routeBuilder.MapGet(BasePath + "/{**path}", ProcessRequestAsync)
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    private async Task ProcessRequestAsync(HttpContext context)
    {
        var name = context.Request.RouteValues["path"]?.ToString()?.Trim('/') ?? "";
        if (!IsLocal(context))
        {
            await WriteAsync(context, 403, new { error = $"{BasePath} is only available to requests from the same machine" }).ConfigAwait();
            return;
        }

        if (name.Length == 0)
        {
            await WriteAsync(context, 200, GetIndex(context)).ConfigAwait();
        }
        else if (Endpoints.TryGetValue(name, out var endpoint))
        {
            object response;
            var statusCode = 200;
            try
            {
                response = await endpoint.Handler(context).ConfigAwait();
            }
            catch (Exception e)
            {
                statusCode = (e as HttpError)?.Status ?? 500;
                response = new { error = e is HttpError ? e.Message : $"{e.GetType().Name}: {e.Message}" };
            }
            await WriteAsync(context, statusCode, response).ConfigAwait();
        }
        else
        {
            await WriteAsync(context, 404, new {
                error = $"'{name}' does not exist",
                GetIndex(context).Endpoints,
            }).ConfigAwait();
        }
    }

    private DevIndex GetIndex(HttpContext context) => new(Endpoints.ToDictionary(
        x => $"{context.Request.PathBase}{BasePath}/{x.Key}", x => x.Value.Description));

    /// <summary>
    /// Both the connection and the Host need to be local. Checking the Host stops other websites from reading
    /// responses by pointing their own domain name at this machine, and requests that arrive through a tunnel.
    /// </summary>
    private static bool IsLocal(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        if (remoteIp != null && !IPAddress.IsLoopback(remoteIp))
            return false;

        var host = context.Request.Host.Host;
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host.Trim('[', ']'), out var hostIp) && IPAddress.IsLoopback(hostIp));
    }

    private static async Task WriteAsync(HttpContext context, int statusCode, object response)
    {
        context.Response.StatusCode = statusCode;
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsJsonAsync(response, response.GetType(), JsonOptions).ConfigAwait();
        // Send now, otherwise MapNotFoundToNode() replaces 404 responses with a page from the Node dev server
        await context.Response.CompleteAsync().ConfigAwait();
    }

    public DevStatus GetStatus()
    {
        var appHost = HostContext.AssertAppHost();
        var startupTasks = StartupTasks.Instance;
        var runsStartupTasks = appHost.Config.DebugMode && startupTasks?.Tasks.Count > 0;
        var attention = new List<DevAttention>();
        attention.AddRange(appHost.StartUpErrors.Map(AppCheck.ToAttention));
        attention.AddRange(appHost.AsyncErrors.Map(x => ToAttention("async", x)));

        if (startupTasks != null)
        {
            foreach (var entry in startupTasks.GetErrors())
            {
                attention.Add(new(DevAttention.Error, "startupTask", $"StartupTask '{entry.Key}' failed: {entry.Value.Message}") {
                    At = GetAppFrame(entry.Value),
                });
            }
        }

        var dtos = appHost.GetPlugin<NativeTypesFeature>()?.LastGenerateDtosResult;
        if (dtos != null)
        {
            attention.AddRange(dtos.Errors.Map(x =>
                new DevAttention(DevAttention.Error, "dtos", $"Could not update DTOs: {x.Value}") { At = x.Key }));
        }

        foreach (var assembly in GetAppAssemblies(appHost))
        {
            if (File.Exists(assembly.Location) && File.GetLastWriteTimeUtc(assembly.Location) > processStartedAt)
                attention.Add(new(DevAttention.Warning, "build", $"{assembly.GetName().Name} was rebuilt after the App started") {
                    Hint = "Restart the App to run the latest build",
                });
        }

        foreach (var check in appHost.Checks)
        {
            attention.AddRange(AppCheck.GetAttention(check.Key, check.Value));
        }

        lock (requestAttention)
        {
            attention.AddRange(requestAttention.OrderByDescending(x => x.LastSeen).Select(x => x.Clone()));
        }

        return new DevStatus {
            Ok = attention.All(x => x.Severity != DevAttention.Error),
            Ready = appHost.HasStarted && (!runsStartupTasks || startupTasks!.CompletedAt != null),
            StartedAt = appHost.StartedAt,
            HotReloadedAt = HotReloadHandler.UpdatedAt,
            ContentRoot = appHost.GetHostingEnvironment().ContentRootPath,
            Attention = attention,
        };
    }

    private static DevAttention ToAttention(string source, ResponseStatus status) =>
        new(DevAttention.Error, source, $"{status.ErrorCode}: {status.Message}");

    // The host project and the projects containing its Services and DTOs
    private static List<Assembly> GetAppAssemblies(ServiceStackHost appHost) =>
        new[] { appHost.GetType().Assembly }
            .Concat(appHost.ServiceAssemblies)
            .Concat(appHost.Metadata.RequestTypes.Select(x => x.Assembly))
            .Where(x => !x.IsDynamic && x.GetName().Name?.StartsWith("ServiceStack") != true
                || x == appHost.GetType().Assembly)
            .Distinct()
            .ToList();

    private List<DevRequest> GetRequests(string? id)
    {
        var all = requests.GetAll();
        if (string.IsNullOrEmpty(id))
            return all;
        var request = all.FirstOrDefault(x => x.Id.ToString() == id)
            ?? throw HttpError.NotFound($"Request '{id}' is no longer available, only the latest are kept until the App restarts");
        return [request];
    }

    private void AddRequestError(IRequest req, object? dto, Exception ex)
    {
        try
        {
            ex = ex.UnwrapIfSingleException();
            var at = GetAppFrame(ex);
            var request = requests.Add(req, dto, ex, at);
            if (ex.ToStatusCode() < 500)
                return; // e.g. validation and auth errors are expected responses

            var error = new DevAttention(DevAttention.Error, "request", $"{req.Verb} {req.PathInfo} failed with {request.Error}") {
                At = at,
                LastSeen = DateTime.UtcNow,
                Details = $"{HostContext.AppHost?.PathBase}{BasePath}/requests?id={request.Id}",
            };
            AddRequestAttention(error);
        }
        catch (Exception e)
        {
            LogManager.GetLogger(GetType()).Warn($"Could not record request error: {e.Message}", e);
        }
    }

    /// <summary>
    /// Report something about a request that needs attention, only the last of those with the same message is kept
    /// </summary>
    public void AddRequestAttention(DevAttention item)
    {
        item.Source ??= "request";
        item.LastSeen ??= DateTime.UtcNow;
        lock (requestAttention)
        {
            requestAttention.RemoveAll(x => x.Message == item.Message && x.At == item.At);
            requestAttention.Add(item);
            // Keep errors over warnings
            if (requestAttention.Count > MaxRequestAttention)
                requestAttention.Remove(requestAttention.OrderBy(x => x.Severity == DevAttention.Error).ThenBy(x => x.LastSeen).First());
        }
    }

    private List<DevAttention> GetRequestWarnings(DateTime since)
    {
        lock (requestAttention)
        {
            return requestAttention.Where(x => x.Severity == DevAttention.Warning && x.LastSeen >= since)
                .Select(x => x.Clone()).ToList();
        }
    }

    /// <summary>
    /// Deserialize a JSON Request Body as normal, then report any of its properties that were ignored
    /// </summary>
    internal async Task<object?> DeserializeJsonAsync(IRequest req, Type requestType)
    {
        var options = TextConfig.SystemJsonOptions;
        using var ms = new MemoryStream();
        await req.InputStream.CopyToAsync(ms).ConfigAwait();
        ms.Position = 0;
        var dto = await System.Text.Json.JsonSerializer.DeserializeAsync(ms, requestType, options).ConfigAwait();

        try
        {
            ms.Position = 0;
            using var doc = await JsonDocument.ParseAsync(ms, new JsonDocumentOptions {
                AllowTrailingCommas = options.AllowTrailingCommas,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = options.MaxDepth,
            }).ConfigAwait();

            var ignored = new Dictionary<string, Type>();
            FindIgnoredProperties(doc.RootElement, requestType, "", options, ignored);
            foreach (var entry in ignored)
            {
                AddRequestAttention(new(DevAttention.Warning, "request",
                    $"{req.Verb} {req.PathInfo} ignored '{entry.Key}': not a property of {entry.Value.Name}") {
                    Hint = "If that's intended, add its name to HostConfig.IgnoreWarningsOnPropertyNames",
                });
            }
        }
        catch (Exception e)
        {
            LogManager.GetLogger(GetType()).Warn($"Could not check for ignored properties: {e.Message}", e);
        }
        return dto;
    }

    private static void FindIgnoredProperties(JsonElement json, Type type, string path, JsonSerializerOptions options, Dictionary<string, Type> ignored)
    {
        if (json.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            return;

        // Types with custom converters have a Kind of None, their properties are unknown
        var typeInfo = options.GetTypeInfo(type);
        if (typeInfo.Kind == JsonTypeInfoKind.Object && json.ValueKind == JsonValueKind.Object)
        {
            if (typeInfo.PolymorphismOptions != null || typeInfo.Properties.Any(x => x.IsExtensionData))
                return;

            var comparison = options.PropertyNameCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var jsonProp in json.EnumerateObject())
            {
                var prop = typeInfo.Properties.FirstOrDefault(x => x.Name.Equals(jsonProp.Name, comparison));
                if (prop == null)
                {
                    if (HostContext.Config.IgnoreWarningsOnPropertyNames?.Contains(jsonProp.Name) != true)
                        ignored[path + jsonProp.Name] = type;
                }
                else if (prop.CustomConverter == null)
                {
                    FindIgnoredProperties(jsonProp.Value, prop.PropertyType, $"{path}{jsonProp.Name}.", options, ignored);
                }
            }
        }
        else if (typeInfo.Kind == JsonTypeInfoKind.Enumerable && json.ValueKind == JsonValueKind.Array)
        {
            var elementType = type.IsArray ? type.GetElementType() : GetGenericArgument(type, typeof(IEnumerable<>), 0);
            if (elementType == null)
                return;
            foreach (var item in json.EnumerateArray())
            {
                FindIgnoredProperties(item, elementType, path.Length > 0 ? path.TrimEnd('.') + "[]." : "[].", options, ignored);
            }
        }
        else if (typeInfo.Kind == JsonTypeInfoKind.Dictionary && json.ValueKind == JsonValueKind.Object)
        {
            var valueType = GetGenericArgument(type, typeof(IDictionary<,>), 1);
            if (valueType == null)
                return;
            foreach (var jsonProp in json.EnumerateObject())
            {
                FindIgnoredProperties(jsonProp.Value, valueType, $"{path}{jsonProp.Name}.", options, ignored);
            }
        }
    }

    internal static Type? GetGenericArgument(Type type, Type genericInterface, int index) => type.GetInterfaces().Append(type)
        .FirstOrDefault(x => x.IsGenericType && x.GetGenericTypeDefinition() == genericInterface)?.GetGenericArguments()[index];

    // The first frame in the App's own source code
    private static string? GetAppFrame(Exception ex)
    {
        var appHost = HostContext.AppHost;
        if (appHost == null)
            return null;
        var assemblies = GetAppAssemblies(appHost);
        var frame = new StackTrace(ex, fNeedFileInfo:true).GetFrames().FirstOrDefault(x => 
            x.GetFileName() != null && x.GetMethod()?.Module.Assembly is {} assembly && assemblies.Contains(assembly));
        return frame == null ? null : $"{frame.GetFileName()}:{frame.GetFileLineNumber()}";
    }

    /// <summary>
    /// Called by .NET after changes have been applied to the running App
    /// </summary>
    internal static class HotReloadHandler
    {
        public static DateTime? UpdatedAt { get; private set; }
        public static void UpdateApplication(Type[]? _) => UpdatedAt = DateTime.UtcNow;
    }

    private record DevIndex(Dictionary<string, string> Endpoints);
}

public static class DevFeatureExtensions
{
    /// <summary>
    /// Enable /_dev for AI Agents, call it in Development before UseServiceStack():
    /// <para>if (app.Environment.IsDevelopment()) app.UseDevFeature();</para>
    /// </summary>
    public static WebApplication UseDevFeature(this WebApplication app, Action<DevFeature>? configure = null)
    {
        if (ServiceStackHost.Instance != null)
            throw new InvalidOperationException($"{nameof(UseDevFeature)}() needs to be called before UseServiceStack()");

        if (app.Environment.IsDevelopment())
            DevFeature.QuietLogsForApiTask(app);

        var plugins = ServiceStackHost.InitOptions.Plugins;
        var feature = plugins.OfType<DevFeature>().FirstOrDefault();
        if (feature == null)
            plugins.Add(feature = new DevFeature());
        configure?.Invoke(feature);
        return app;
    }
}

/// <summary>
/// An endpoint under the DevFeature.BasePath, whose result is returned as JSON
/// </summary>
public record DevEndpoint(string Description, Func<HttpContext, Task<object>> Handler);

public class DevStatus
{
    /// <summary>
    /// Whether there are no errors, there may still be warnings
    /// </summary>
    public bool Ok { get; set; }
    /// <summary>
    /// Whether the App has started and its StartupTasks have finished
    /// </summary>
    public bool Ready { get; set; }
    public DateTime StartedAt { get; set; }
    /// <summary>
    /// When .NET Hot Reload last changed the running App
    /// </summary>
    public DateTime? HotReloadedAt { get; set; }
    /// <summary>
    /// Which copy of the App is running, e.g. when there are multiple worktrees
    /// </summary>
    public string? ContentRoot { get; set; }
    public List<DevAttention> Attention { get; set; } = [];
}
#endif
