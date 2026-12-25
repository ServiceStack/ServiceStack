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
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ServiceStack.Logging;
using ServiceStack.Text;
using ServiceStack.Web;

[assembly: MetadataUpdateHandler(typeof(ServiceStack.DevFeature.HotReloadHandler))]

namespace ServiceStack;

/// <summary>
/// Info about the running App for developers and AI Agents, with all endpoints under a single base path:
/// <para>/_dev - lists the available endpoints</para>
/// <para>/_dev/status - what needs attention and which build is running</para>
/// Only registered in the Development environment, irrespective of DebugMode, and only answers local requests.
/// </summary>
public class DevFeature : IPlugin, Model.IHasStringId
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
    /// Additional checks to run each time the status is requested, by name. Return what needs attention, if anything.
    /// </summary>
    public Dictionary<string, Func<IEnumerable<DevAttention>>> Checks { get; } = new();

    /// <summary>
    /// How many distinct request errors to remember
    /// </summary>
    public int MaxRequestErrors { get; set; } = 20;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<DevAttention> requestErrors = [];
    private readonly DateTime processStartedAt = DateTime.UtcNow;

    public DevFeature()
    {
        Endpoints["status"] = new("What needs attention, and which build of the App is running",
            _ => Task.FromResult<object>(GetStatus()));
    }

    public void Register(IAppHost appHost)
    {
        if (!appHost.IsDevelopmentEnvironment())
            return;

        if (((IAppHostNetCore)appHost).App is not IEndpointRouteBuilder routeBuilder)
        {
            LogManager.GetLogger(GetType()).Warn($"{nameof(DevFeature)} requires a WebApplication, {BasePath} is not available");
            return;
        }

        appHost.ServiceExceptionHandlers.Add((req, _, ex) => {
            AddRequestError(req, ex);
            return null;
        });
        appHost.UncaughtExceptionHandlers.Add((req, _, _, ex) => AddRequestError(req, ex));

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
                statusCode = 500;
                response = new { error = $"{e.GetType().Name}: {e.Message}" };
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
        var assemblies = GetAppAssemblies(appHost).Map(x => {
            var path = x.Location;
            return new DevAssembly(x.GetName().Name!, x.ManifestModule.ModuleVersionId,
                File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null);
        });

        var attention = new List<DevAttention>();
        attention.AddRange(appHost.StartUpErrors.Map(x => ToAttention("startup", x)));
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

        foreach (var assembly in assemblies.Where(x => x.BuiltAt > processStartedAt))
        {
            attention.Add(new(DevAttention.Warning, "build", $"{assembly.Name} was rebuilt after the App started") {
                Hint = "Restart the App to run the latest build",
                LastSeen = assembly.BuiltAt,
            });
        }

        foreach (var check in Checks)
        {
            try
            {
                foreach (var item in check.Value())
                {
                    item.Source ??= check.Key;
                    attention.Add(item);
                }
            }
            catch (Exception e)
            {
                attention.Add(new(DevAttention.Error, check.Key, $"Check failed: {e.Message}"));
            }
        }

        lock (requestErrors)
        {
            attention.AddRange(requestErrors.OrderByDescending(x => x.LastSeen).Select(x => x.Clone()));
        }

        return new DevStatus {
            Ok = attention.All(x => x.Severity != DevAttention.Error),
            Ready = appHost.HasStarted && (!runsStartupTasks || startupTasks!.CompletedAt != null),
            Attention = attention,
            App = new() {
                Name = appHost.ServiceName,
                Environment = appHost.GetHostingEnvironment().EnvironmentName,
                StartedAt = appHost.StartedAt,
                HotReloadedAt = HotReloadHandler.UpdatedAt,
                ProcessId = Environment.ProcessId,
                ContentRoot = appHost.GetHostingEnvironment().ContentRootPath,
                Assemblies = assemblies,
            },
            Dtos = dtos == null ? null : new() {
                Updated = dtos.Updated,
                Unchanged = dtos.Unchanged,
                Skipped = dtos.Skipped,
            },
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

    private void AddRequestError(IRequest req, Exception ex)
    {
        try
        {
            ex = ex.UnwrapIfSingleException();
            if (ex.ToStatusCode() < 500)
                return; // e.g. validation and auth errors are expected responses

            var error = new DevAttention(DevAttention.Error, "request", $"{req.Verb} {req.PathInfo} failed with {ex.GetType().Name}: {ex.Message}") {
                At = GetAppFrame(ex),
                TraceId = req.GetTraceId(),
                LastSeen = DateTime.UtcNow,
                Count = 1,
            };
            lock (requestErrors)
            {
                var existing = requestErrors.FirstOrDefault(x => x.Message == error.Message && x.At == error.At);
                if (existing != null)
                {
                    existing.Count++;
                    existing.TraceId = error.TraceId;
                    existing.LastSeen = error.LastSeen;
                    return;
                }
                requestErrors.Add(error);
                if (requestErrors.Count > MaxRequestErrors)
                    requestErrors.Remove(requestErrors.MinBy(x => x.LastSeen)!);
            }
        }
        catch (Exception e)
        {
            LogManager.GetLogger(GetType()).Warn($"Could not record request error: {e.Message}", e);
        }
    }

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

/// <summary>
/// An endpoint under the DevFeature.BasePath, whose result is returned as JSON
/// </summary>
public record DevEndpoint(string Description, Func<HttpContext, Task<object>> Handler);

/// <summary>
/// Something in the App a developer or AI Agent should look at
/// </summary>
public class DevAttention(string severity, string? source, string message)
{
    public const string Error = "error";
    public const string Warning = "warning";

    public string Severity { get; set; } = severity;
    /// <summary>
    /// What reported it, defaults to the name of the check
    /// </summary>
    public string? Source { get; set; } = source;
    public string Message { get; set; } = message;
    /// <summary>
    /// How to resolve it
    /// </summary>
    public string? Hint { get; set; }
    /// <summary>
    /// The file it's in, with its line number if known
    /// </summary>
    public string? At { get; set; }
    public string? TraceId { get; set; }
    public DateTime? LastSeen { get; set; }
    public int? Count { get; set; }

    internal DevAttention Clone() => (DevAttention)MemberwiseClone();
}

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
    public List<DevAttention> Attention { get; set; } = [];
    public DevApp App { get; set; } = null!;
    public DevDtos? Dtos { get; set; }
}

public class DevApp
{
    public string? Name { get; set; }
    public string? Environment { get; set; }
    public DateTime StartedAt { get; set; }
    /// <summary>
    /// When .NET Hot Reload last changed the running App, which doesn't change its assemblies
    /// </summary>
    public DateTime? HotReloadedAt { get; set; }
    public int ProcessId { get; set; }
    public string? ContentRoot { get; set; }
    public List<DevAssembly> Assemblies { get; set; } = [];
}

/// <summary>
/// A loaded assembly, its BuildId changes when it's compiled from different source code
/// </summary>
public record DevAssembly(string Name, Guid BuildId, DateTime? BuiltAt);

/// <summary>
/// The result of the last time the App updated its generated DTOs
/// </summary>
public class DevDtos
{
    public List<string> Updated { get; set; } = [];
    public List<string> Unchanged { get; set; } = [];
    public Dictionary<string, string> Skipped { get; set; } = [];
}
#endif
