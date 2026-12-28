using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ServiceStack.Host.Handlers;
using ServiceStack.NativeTypes.CSharp;
using ServiceStack.Web;
#if NETFX
using System.Web;
#else
using ServiceStack.Host;
#endif

#if NET8_0_OR_GREATER
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
#endif

namespace ServiceStack;

#if NET8_0_OR_GREATER
/// <summary>Identifies the fallback route for APIs that don't exist</summary>
internal sealed class UnknownApiMetadata;
#endif

public class PredefinedRoutesFeature : IPlugin, IAfterInitAppHost, Model.IHasStringId
{
    public string Id { get; set; } = Plugins.PredefinedRoutes;
    public Dictionary<string, Func<IHttpHandler>> HandlerMappings { get; } = new();

    public string JsonApiRoute { get; set; } = "/api/{Request}";

    public bool DisableApiRoute
    {
        get => JsonApiRoute == null;
        set => JsonApiRoute = value ? null : JsonApiRoute;
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Whether to Exclude pre-defined routes from ASP .NET Core Metadata / Swagger UI / etc
    /// </summary>
    public bool ExcludeFromDescription { get; set; }

    /// <summary>
    /// Whether to disable the fallback route that returns a 404 JSON Error Response for /api/{Request} requests to
    /// APIs that don't exist, so they're handled by the App's other fallback routes, e.g. /api routes in a Node.js App
    /// </summary>
    public bool DisableUnknownApiRoute { get; set; }
#endif    

    public Func<IRequest, Dictionary<string, List<ApiDescription>>> ApiIndex { get; set; } = DefaultApiIndex;

    public static Dictionary<string, List<ApiDescription>> DefaultApiIndex(IRequest req)
    {
        var opNames = HostContext.Metadata.GetOperationNamesForMetadata(req.RequestAttributes);
        var to = new Dictionary<string, List<ApiDescription>>();
        var other = "other";
        var defaultTags = new List<string> { other };
        var baseUrl = req.GetBaseUrl();
        var gen = new CSharpGenerator(new MetadataTypesConfig());

        foreach (var opName in opNames)
        {
            var opType = HostContext.Metadata.GetOperationType(opName);
            var op = HostContext.Metadata.GetOperation(opType);
            if (op == null) continue;
                
            var tags = op.Tags?.Count > 0 ? op.Tags : defaultTags;
            foreach (var tag in tags)
            {
                var tagOps = to.GetOrAdd(tag, _ => []);
                var resType = op.ResponseType;

                var apiDesc = new ApiDescription {
                    Name = op.Name,
                    Returns = resType != null 
                        ? gen.Type(resType.Name, resType.IsGenericType ? resType.GetGenericArguments().Select(x => x.Name).ToArray() : Array.Empty<string>()) 
                        : null,
                    Description = op.Description,
                    Notes = op.Notes,
                    Links = new() {
                        ["api"] = baseUrl.CombineWith("/api/" + op.Name),
                        ["ui"] = baseUrl.CombineWith("/ui/" + op.Name),
                    }
                };
                if (Crud.IsCrudQueryDb(op.RequestType))
                {
                    apiDesc.Links["locode"] = baseUrl.CombineWith("/locode/" + op.Name);
                }
                tagOps.Add(apiDesc);
            }
        }

        // Use 'apis' if not using any custom tags
        if (to.Keys.Any(x => x != TagNames.Auth && x != TagNames.Admin && x != other))
        {
            if (to.TryRemove(other, out var apis))
            {
                to["apis"] = apis;
            }
        }
            
        return to;
    }

    public void Register(IAppHost appHost)
    {
        if ((appHost.PathBase == null || !appHost.PathBase.Contains("api")) && JsonApiRoute != null)
        {
            appHost.RawHttpHandlers.Add(ApiHandlers.Json(JsonApiRoute));
            appHost.AddToAppMetadata(metadata => metadata.HttpHandlers["ApiHandlers.Json"] = JsonApiRoute);
        }
        else
        {
            JsonApiRoute = null;
        }
            
        appHost.CatchAllHandlers.Add(GetHandler);
    }

    public void AfterInit(IAppHost appHost)
    {
        if (JsonApiRoute != null)
        {
#if NET8_0_OR_GREATER
            var host = appHost as IAppHostNetCore; 
            host.MapEndpoints(routeBuilder =>
            {
                var apiPath = ApiHandlers.GetBaseApiPath(JsonApiRoute);
                if (ApiIndex != null)
                {
                    // Map /api index route
                    routeBuilder.MapGet(apiPath, (HttpResponse response, HttpContext httpContext) =>
                        {
                            var req = httpContext.ToRequest();
                            var result = ApiIndex(req);
                            return Results.Json(result);
                        })
                        .WithMetadata<Dictionary<string, List<ApiDescription>>>();
                }

                var options = host.CreateEndpointOptions();
                string[] autoBatchVerbs = [HttpMethods.Post];
                string[] formatVerbs = [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete];
                var formats = appHost.ContentTypes.ContentTypeFormats
                    .Where(x => appHost.ContentTypes.GetStreamSerializerAsync(x.Value) != ContentTypes.UnknownContentTypeSerializer)
                    .Select(x => x.Key)
                    .ToList();
                
                // Map /api/{Request} routes
                var apis = routeBuilder.MapGroup(apiPath);
                foreach (var entry in appHost.Metadata.OperationsMap)
                {
                    var requestType = entry.Key;
                    var operation = entry.Value;
                
                    if (!host.EndpointVerbs.TryGetValue(operation.Method, out var verb))
                        continue;

                    var builder = apis.MapMethods("/" + requestType.Name, verb, (HttpResponse response, HttpContext httpContext) => 
                        httpContext.ProcessRequestAsync(ApiHandlers.JsonEndpointHandler(apiPath, httpContext.Request.Path), apiName:requestType.Name));

                    if (ExcludeFromDescription)
                    {
                        builder.ExcludeFromDescription();
                    }
                    
                    host.ConfigureOperationEndpoint(builder, operation, options);
                    
                    foreach (var handler in host.Options.RouteHandlerBuilders)
                    {
                        handler(builder, operation, operation.Method, apiPath + "/" + requestType.Name);
                    }

                    // Map /api/{Request}.{Format} routes for each API, there's no generic {name}.{format} route
                    // as it can't have the authorization, rate limiting or custom conventions of the API it executes
                    var isNamedApi = appHost.Metadata.OperationNamesMap.TryGetValue(operation.Name.ToLowerInvariant(), out var namedOperation)
                        && namedOperation == operation;
                    if (isNamedApi)
                    {
                        apis.MapEndpointAliases(builder, formats.Select(x => "/" + requestType.Name + "." + x), formatVerbs);
                    }
                    
                    // Register implicit AutoBatch APIs for HTTP POST/PUT/PATCH requests
                    if (verb.Any(HttpUtils.HasRequestBody) && operation.ResponseType != null && operation.ResponseType != typeof(byte[]) && operation.ResponseType != typeof(System.IO.Stream))
                    {
                        var batchBuilder = apis.MapMethods("/" + requestType.Name + "[]", autoBatchVerbs, (HttpResponse response, HttpContext httpContext) => 
                            httpContext.ProcessRequestAsync(ApiHandlers.JsonEndpointHandler(apiPath, httpContext.Request.Path), apiName:requestType.Name + "[]"));
                        var responseType = typeof(List<>).MakeGenericType(operation.ResponseType);
                        host.ConfigureOperationEndpoint(batchBuilder, operation, options, responseType:responseType)
                            .ExcludeFromDescription();
                        foreach (var handler in host.Options.RouteHandlerBuilders)
                        {
                            handler(batchBuilder, operation, operation.Method, apiPath + "/" + requestType.Name + "[]");
                        }
                        if (isNamedApi)
                        {
                            apis.MapEndpointAliases(batchBuilder, formats.Select(x => "/" + requestType.Name + "[]." + x), formatVerbs);
                        }
                    }
                }

                // Otherwise unknown APIs are handled by the App's fallback route, which for SPAs returns a 200 HTML page.
                // OPTIONS isn't included so CORS requests are unchanged.
                if (!DisableUnknownApiRoute && apiPath.Length > 1 && host.Options is { UseEndpointRouting: true, DisableServiceStackRouting: true })
                {
                    apis.MapMethods("/{name}", [..formatVerbs, HttpMethods.Head], UnknownApiAsync)
                        .WithOrder(int.MaxValue) // same as MapFallback(), all other routes are matched first
                        .WithMetadata(new UnknownApiMetadata())
                        .AllowAnonymous()
                        .ExcludeFromDescription();
                }
            });
#endif
        }
    }

#if NET8_0_OR_GREATER
    private static Task UnknownApiAsync(HttpContext context)
    {
        var appHost = HostContext.AssertAppHost();
        var name = context.Request.RouteValues["name"]?.ToString() ?? "";
        var format = name.IndexOf('.') >= 0 ? name.RightPart('.') : null;
        var apiName = name.LeftPart('.');
        var isBatch = apiName.EndsWith("[]");
        if (isBatch)
            apiName = apiName.Substring(0, apiName.Length - 2);

        string message;
        if (appHost.Metadata.OperationNamesMap.TryGetValue(apiName.ToLowerInvariant(), out var operation))
        {
            if (format == null || appHost.ContentTypes.ContentTypeFormats.ContainsKey(format))
            {
                // The API exists but not for this HTTP Method
                context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                context.Response.Headers.Allow = isBatch ? HttpMethods.Post : operation.Method;
                return Task.CompletedTask;
            }
            message = $"API '{operation.Name}' does not support the '{format}' format";
        }
        else
        {
            message = $"API '{apiName}' does not exist";
            // Only list API names in Development
            if (context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true)
            {
                var similar = GetSimilarApi(apiName, context.ToRequest());
                message += (similar != null ? $". Did you mean '{similar}'?" : ".")
                    + " If it's new, restart the App.";
            }
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = MimeTypes.Json;
        return context.Response.WriteAsync(new ErrorResponse {
            ResponseStatus = new() { ErrorCode = nameof(HttpStatusCode.NotFound), Message = message }
        }.ToJson(), context.RequestAborted);
    }

    private static string GetSimilarApi(string apiName, IRequest req)
    {
        var maxDistance = Math.Min(2, apiName.Length / 3);
        return HostContext.Metadata.GetOperationNamesForMetadata(req.RequestAttributes)
            .Select(x => (Name:x, Distance:ApiToolRegistry.EditDistance(x, apiName)))
            .Where(x => x.Distance <= maxDistance)
            .OrderBy(x => x.Distance).ThenBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => x.Name)
            .FirstOrDefault();
    }
#endif

    public IHttpHandler GetHandler(IRequest req)
    {
        var pathParts = req.PathInfo.TrimStart('/').Split('/');
        if (pathParts.Length == 0) return null;
        return GetHandlerForPathParts(pathParts);
    }

    private IHttpHandler GetHandlerForPathParts(string[] pathParts)
    {
        var pathController = pathParts[0].ToLower();

        if (pathParts.Length == 1)
        {
            if (HandlerMappings.TryGetValue(pathController, out var handlerFn))
                return handlerFn();

            return null;
        }

        var pathAction = pathParts[1].ToLower();
        var requestName = pathParts.Length > 2 ? pathParts[2] : null;
        var isReply = pathAction == "reply";
        var isOneWay = pathAction == "oneway";
        switch (pathController)
        {
            case "json":
                if (isReply)
                    return new JsonReplyHandler { RequestName = requestName };
                if (isOneWay)
                    return new JsonOneWayHandler { RequestName = requestName };
                break;

            case "xml":
                if (isReply)
                    return new XmlReplyHandler { RequestName = requestName };
                if (isOneWay)
                    return new XmlOneWayHandler { RequestName = requestName };
                break;

            case "jsv":
                if (isReply)
                    return new JsvReplyHandler { RequestName = requestName };
                if (isOneWay)
                    return new JsvOneWayHandler { RequestName = requestName };
                break;

            default:
                if (HostContext.ContentTypes.ContentTypeFormats.TryGetValue(pathController, out var contentType))
                {
                    var feature = contentType.ToFeature();
                    if (feature == Feature.None) feature = Feature.CustomFormat;

                    if (isReply)
                        return new GenericHandler(contentType, RequestAttributes.Reply, feature) {
                            RequestName = requestName,
                        };
                    if (isOneWay)
                        return new GenericHandler(contentType, RequestAttributes.OneWay, feature) {
                            RequestName = requestName,
                        };
                }
                break;
        }

        return null;
    }
}