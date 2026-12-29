#nullable enable
#if NETCORE


using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Funq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServiceStack.Caching;
using ServiceStack.Configuration;
using ServiceStack.DataAnnotations;
using ServiceStack.Host;
using ServiceStack.Host.Handlers;
using ServiceStack.Host.NetCore;
using ServiceStack.IO;
using ServiceStack.Logging;
using ServiceStack.Messaging;
using ServiceStack.NetCore;
using ServiceStack.Platforms;
using ServiceStack.Redis;
using ServiceStack.Text;
using ServiceStack.Web;
using ActionContext = ServiceStack.Host.ActionContext;
#if NETSTANDARD2_0
using IHostApplicationLifetime = Microsoft.AspNetCore.Hosting.IApplicationLifetime;
using IWebHostEnvironment = Microsoft.AspNetCore.Hosting.IHostingEnvironment;
#else
using Microsoft.Extensions.Hosting;
using IWebHostEnvironment = Microsoft.AspNetCore.Hosting.IWebHostEnvironment;
using IHostApplicationLifetime = Microsoft.Extensions.Hosting.IHostApplicationLifetime;
#endif

namespace ServiceStack;

public abstract class AppHostBase : ServiceStackHost, IAppHostNetCore, IConfigureServices, IRequireConfiguration
{
    protected AppHostBase(string serviceName, params Assembly[] assembliesWithServices)
        : base(serviceName, assembliesWithServices)
    {
        PlatformNetCore.HostInstance = this;

        //IIS Mapping / sometimes UPPER CASE https://serverfault.com/q/292335
        var iisPathBase = Environment.GetEnvironmentVariable("ASPNETCORE_APPL_PATH");
        if (!string.IsNullOrEmpty(iisPathBase) && !iisPathBase.Any(char.IsLower))
            iisPathBase = iisPathBase.ToLower();
        PathBase = iisPathBase;
    }

    private string? pathBase;

    public override string? PathBase
    {
        get => pathBase ?? Config?.HandlerFactoryPath;
        set
        {
            if (!string.IsNullOrEmpty(value))
            {
                if (value[0] != '/')
                    throw new Exception("PathBase must start with '/'");

                pathBase = value.TrimEnd('/');
            }
            else
            {
                pathBase = null;
            }
        }
    }

    IApplicationBuilder? app;

    public IApplicationBuilder App => app ?? throw new ArgumentNullException(nameof(app));
    public IServiceProvider ApplicationServices => App.ApplicationServices;

    public Func<NetCoreRequest, Task>? BeforeNextMiddleware { get; set; }

    /// <summary>
    /// Register dependencies in ServiceStack IOC, to register dependencies in ASP .NET Core IOC implement IHostingStartup
    /// and register services in ConfigureServices(IServiceCollection)
    /// </summary>
    /// <param name="container"></param>
    public override void Configure(Container container) => Configure();

    public virtual void Configure() {}

    public virtual void Bind(IApplicationBuilder app)
    {
        this.app = app;

        if (!string.IsNullOrEmpty(PathBase))
        {
            this.app.UsePathBase(PathBase);
        }

        BindHost(this, app);
        app.Use(ProcessRequest);
    }

    public override void ConfigureLogging()
    {
        var logFactory = app?.ApplicationServices.GetService<ILoggerFactory>();
        if (logFactory != null)
        {
            NetCoreLogFactory.FallbackLoggerFactory = logFactory;
            if (LogManager.LogFactory.IsNullOrNullLogFactory())
                LogManager.LogFactory = new NetCoreLogFactory(logFactory);
        }
        base.ConfigureLogging();
    }

    public static void BindHost(ServiceStackHost appHost, IApplicationBuilder app)
    {
        appHost.ConfigureLogging();

        appHost.Container.Adapter = new NetCoreContainerAdapter(app.ApplicationServices);

        // Auto populate AppSettings with NetCoreAppSettings(IConfiguration)
        var configuration = app.ApplicationServices.GetService<IConfiguration>();
        if (configuration != null)
        {
            // Can be registered in services.AddServiceStack()
            var appSettings = app.ApplicationServices.GetService<IAppSettings>()
                ?? new NetCoreAppSettings(configuration);
            if (appHost.AppSettings is AppSettings) // override if default
                appHost.AppSettings = appSettings;
        }
        else
        {
            configuration = (appHost.AppSettings as NetCoreAppSettings)?.Configuration;
            if (appHost is IRequireConfiguration requiresConfig && configuration != null)
                requiresConfig.Configuration = configuration;
        }

        var appLifetime = app.ApplicationServices.GetService<IHostApplicationLifetime>();
        appLifetime?.ApplicationStarted.Register(appHost.OnApplicationStarted);
        appLifetime?.ApplicationStopping.Register(appHost.OnApplicationStopping);
    }

    public override void OnApplicationStarted()
    {
        AppTasks.Run(onExit: () => {
            var appLifetime = ApplicationServices.GetService<IHostApplicationLifetime>();
            appLifetime?.StopApplication();
        });

        if (Config.DebugMode)
            StartupTasks.Run();
    }

    /// <summary>
    /// The FilePath used in Virtual File Sources
    /// </summary>
    public override string GetWebRootPath()
    {
        if (app == null)
            return base.GetWebRootPath();

        return HostingEnvironment.WebRootPath 
               ?? base.GetWebRootPath();
    }

    private IWebHostEnvironment? env;

    public IWebHostEnvironment HostingEnvironment =>
        (env ??= ApplicationServices.GetService<IWebHostEnvironment>()) ?? throw new ArgumentNullException(nameof(env));

    public override void OnConfigLoad()
    {
        base.OnConfigLoad();
        if (app != null)
        {
            Config.DebugMode = HostingEnvironment.IsDevelopment();
            Config.HandlerFactoryPath = PathBase?.TrimStart('/');

            //Initialize VFS
            Config.WebHostPhysicalPath = HostingEnvironment.ContentRootPath;

            //Set VirtualFiles to point to ContentRootPath (Project Folder)
            VirtualFiles ??= ApplicationServices.GetService<IVirtualFiles>()
                         ?? new FileSystemVirtualFiles(HostingEnvironment.ContentRootPath);

#if NET8_0_OR_GREATER
            if (Options.UseSystemJson != UseSystemJson.Never)
            {
                ServiceStack.Text.Config.UnsafeInit(x => x.SystemJsonCompatible = true);
                ClientConfig.UseSystemJson = Options.UseSystemJson;
            }
#endif
            
            RegisterLicenseFromAppSettings(AppSettings);
        }
    }

    public static void RegisterLicenseFromAppSettings(IAppSettings appSettings)
    {
        //Automatically register license key stored in <appSettings/>
        var licenceKeyText = appSettings.GetString(NetStandardPclExport.AppSettingsKey);
        if (!string.IsNullOrEmpty(licenceKeyText))
        {
            LicenseUtils.RegisterLicense(licenceKeyText);
        }
    }

    public Func<HttpContext, Task<bool>>? NetCoreHandler { get; set; }

    public bool InjectRequestContext { get; set; } = true;
    
    /// <summary>
    /// Whether ServiceStack should ignore handling request
    /// </summary>
    public Func<HttpContext, bool>? IgnoreRequestHandler { get; set; }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Options for app.UseServiceStack(new AppHost(), options => { ... })
    /// </summary>
    public ServiceStackOptions Options { get; set; } = new();
    
    public Dictionary<string, string[]> EndpointVerbs { get; } = new()
    {
        [HttpMethods.Get] = [HttpMethods.Get],
        [HttpMethods.Post] = [HttpMethods.Post],
        [HttpMethods.Put] = [HttpMethods.Put],
        [HttpMethods.Delete] = [HttpMethods.Delete],
        [HttpMethods.Patch] = [HttpMethods.Patch],
    };
    
    /// <summary>
    /// Whether to use ASP.NET Core Endpoint Route to invoke ServiceStack APIs
    /// </summary>
    public virtual bool ShouldUseEndpointRoute(HttpContext httpContext)
    {
        var endpoint = httpContext.GetEndpoint();
        // Let any ServiceStack handlers for the path run before the unknown API fallback
        if (endpoint?.Metadata.GetMetadata<UnknownApiMetadata>() != null)
            return false;
        var wildcardEndpoint = endpoint is Microsoft.AspNetCore.Routing.RouteEndpoint routeEndpoint && 
                               routeEndpoint.RoutePattern.RawText?.StartsWith("/{") == true &&
                               routeEndpoint.RoutePattern.RawText?.EndsWith('}') == true;
        var useExistingNonWildcardEndpoint = endpoint != null && !wildcardEndpoint;
        return useExistingNonWildcardEndpoint;
    }
    
    public virtual RouteHandlerBuilder ConfigureOperationEndpoint(RouteHandlerBuilder builder, 
        Operation operation, EndpointOptions options=default, Type? responseType = null)
    {
        responseType ??= operation.ResponseType;
        if (responseType != null)
        {
            if (responseType == typeof(byte[]) || responseType == typeof(Stream))
            {
                builder.Produces(200, responseType:responseType, contentType:MimeTypes.Binary);
            }
            else
            {
                builder.Produces(200, responseType:responseType, contentType:MimeTypes.Json);
            }
        }
        else
        {
            builder.Produces(Config.Return204NoContentForEmptyResponse ? 204 : 200, responseType:null);
        }
        if (options.RequireAuth && operation.RequiresAuthentication)
        {
            var authAttr = operation.Authorize ?? new Microsoft.AspNetCore.Authorization.AuthorizeAttribute();
            authAttr.AuthenticationSchemes ??= Options.AuthenticationSchemes;
            builder.RequireAuthorization(authAttr);
        }
        else
        {
            builder.AllowAnonymous();
        }
            
        if (operation.RequestType.ExcludesFeature(Feature.Metadata) || 
            operation.RequestType.ExcludesFeature(Feature.ApiExplorer) || 
            operation.RequestType.HasAttribute<ExcludeFromDescriptionAttribute>())
            builder.ExcludeFromDescription();
        
        this.ConfigureRateLimiting(builder, operation);
        return builder;
    }
    
    public virtual void RegisterEndpoints(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routeBuilder)
    {
        if (Options.UseEndpointRouting)
        {
            IgnoreRequestHandler = ShouldUseEndpointRoute;
        }

        MapUserDefinedRoutes(routeBuilder);
    }

    private static readonly Regex RegexWildcardParam = new(@"\{([a-zA-Z0-9_]+)\*\}", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    public static string ToEndpointRoutePath(string routePath) =>
        !string.IsNullOrEmpty(routePath) && routePath.Contains("*}")
            ? RegexWildcardParam.Replace(routePath, "{*$1}")
            : routePath;

    public virtual void MapUserDefinedRoutes(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routeBuilder)
    {
        Task HandleRequestAsync(Type requestType, HttpContext httpContext)
        {
            var req = httpContext.ToRequest().AddTimingsIfNeeded(this);
            var restPath = RestHandler.FindMatchingRestPath(req, out var contentType);
            var handler = restPath != null
                ? (HttpAsyncTaskHandler)new RestHandler {
                    RestPath = restPath, 
                    RequestName = restPath.RequestType.GetOperationName(), 
                    ResponseContentType = contentType
                }
                : new NotFoundHttpHandler();
            Instance.InitRequest(handler, req);
            return handler.ProcessRequestAsync(req, req.Response, requestType.Name);
        }

        var existingRoutes = new Dictionary<string, RestPath>();
        var options = CreateEndpointOptions();

        foreach (var entry in Metadata.OperationsMap)
        {
            var requestType = entry.Key;
            var operation = entry.Value;

            if (!EndpointVerbs.TryGetValue(operation.Method, out var verbs))
                continue;

            foreach (var route in operation.Routes.Safe())
            {
                var routeVerbs = route.Verbs == null || (route.Verbs.Length == 1 && route.Verbs[0] == ActionContext.AnyAction) 
                    ? [operation.Method]
                    : route.Verbs;

                string? routeRule = null;
                try
                {
                    foreach (var routeVerb in routeVerbs)
                    {
                        if (!EndpointVerbs.TryGetValue(routeVerb, out verbs))
                            continue;
                        if (verbs.IsEmpty())
                            continue;

                        var verbStr = string.Join(",", verbs);
                        routeRule = $"[{verbStr}] {route.Path}";
                        existingRoutes[routeRule] = route;
                        var endpointPath = ToEndpointRoutePath(route.Path);
                        var pathBuilder = routeBuilder.MapMethods(endpointPath, verbs, (HttpResponse response, HttpContext httpContext) =>
                            HandleRequestAsync(requestType, httpContext));
                        
                        ConfigureOperationEndpoint(pathBuilder, operation, options);

                        foreach (var handler in Options.RouteHandlerBuilders)
                        {
                            handler(pathBuilder, operation, routeVerb, route.Path);
                        }
                        
                        // Add GET /custom/path.{format} routes
                        if (!route.Path.Contains('.') && !route.Path.Contains('*'))
                        {
                            foreach (var verb in verbs)
                            {
                                if (verb != "GET") continue;
                                var routePath = route.Path + ".{format}";
                                routeRule = $"[{verb}] {routePath}";
                                if (existingRoutes.TryGetValue(routeRule, out var prevRoute))
                                {
                                    LogManager.GetLogger(GetType()).WarnFormat("Ignoring registering duplicate route: {0} for {1} and {2}", 
                                        routeRule,
                                        route.RequestType.FullName,
                                        prevRoute.RequestType.FullName);
                                }
                                else
                                {
                                    existingRoutes[routeRule] = route;
                                    routeBuilder.MapEndpointAliases(pathBuilder, [routePath], [verb]);
                                }
                            }
                        }

                    }
                }
                catch (Exception e)
                {
                    LogManager.GetLogger(GetType()).Error($"Error mapping route '{routeRule}' for {requestType.Name}: {e.Message}", e);
                    throw;
                }
            }
        }
    }

    public EndpointOptions CreateEndpointOptions()
    {
        var requireAuth = ApplicationServices.GetService<Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider>() != null
            || HasPlugin<AuthFeature>();
        var options = new EndpointOptions(RequireAuth: requireAuth);
        return options;
    }
#endif

    public virtual async Task ProcessRequest(HttpContext context, Func<Task> next)
    {
        if (IgnoreRequestHandler != null && IgnoreRequestHandler(context))
        {
            await next().ConfigAwait();
            return;
        }
        
        if (NetCoreHandler != null)
        {
            var handled = await NetCoreHandler(context).ConfigAwait();
            if (handled)
                return;
        }

        //Keep in sync with Kestrel/AppSelfHostBase.cs
        var operationName = context.Request.GetOperationName() ?? "Home"; //already decoded
        var pathInfo = context.Request.Path.HasValue
            ? context.Request.Path.Value!
            : "/";

        var mode = Config.HandlerFactoryPath;
        if (!string.IsNullOrEmpty(mode))
        {
            //IIS Reports "ASPNETCORE_APPL_PATH" in UPPER CASE
            var includedInPathInfo = pathInfo.IndexOf(mode, StringComparison.OrdinalIgnoreCase) == 1;
            var includedInPathBase = context.Request.PathBase.HasValue &&
                                     context.Request.PathBase.Value!.IndexOf(mode,
                                         StringComparison.OrdinalIgnoreCase) == 1;
            if (!includedInPathInfo && !includedInPathBase)
            {
                await next().ConfigAwait();
                return;
            }

            if (includedInPathInfo)
                pathInfo = pathInfo.Substring(mode.Length + 1);
        }

        RequestContext.Instance.StartRequestContext();

        NetCoreRequest httpReq;
        IResponse httpRes;
        IHttpHandler handler;

        try
        {
            httpReq = new NetCoreRequest(context, operationName, RequestAttributes.None, pathInfo);
            httpReq.RequestAttributes = httpReq.GetAttributes() | RequestAttributes.Http;

#if NET8_0_OR_GREATER
            // Only use fallback handlers when ServiceStack Routing is disabled
            if (Options.DisableServiceStackRouting)
            {
                if (GetCatchAllHandler(httpReq) is HttpAsyncTaskHandler catchAllHandler)
                {
                    await context.ProcessRequestAsync(catchAllHandler).ConfigAwait();
                    return;
                }

                if (GetFallbackHandler(httpReq) is HttpAsyncTaskHandler fallbackHandler)
                {
                    await context.ProcessRequestAsync(fallbackHandler).ConfigAwait();
                    return;
                }
            }
#endif

            httpRes = httpReq.Response;
            handler = HttpHandlerFactory.GetHandler(httpReq);

            if (InjectRequestContext)
                context.Items[Keywords.IRequest] = httpReq;

            if (BeforeNextMiddleware != null)
            {
                var holdNext = next;
                next = async () => {
                    await BeforeNextMiddleware(httpReq).ConfigAwait();
                    await holdNext().ConfigAwait();
                };
            }
        }
        catch (Exception ex) //Request Initialization error
        {
            var logFactory = context.Features.Get<ILoggerFactory>();
            if (logFactory != null)
            {
                var log = logFactory.CreateLogger(GetType());
                log.LogError(default, ex, ex.Message);
            }

            context.Response.ContentType = MimeTypes.PlainText;
            await context.Response.WriteAsync($"{ex.GetType().Name}: {ex.Message}").ConfigAwait();
            if (Config.DebugMode)
                await context.Response.WriteAsync($"\nStackTrace:\n{ex.StackTrace}").ConfigAwait();
            return;
        }

        if (handler is IServiceStackHandler serviceStackHandler)
        {
            if (serviceStackHandler is NotFoundHttpHandler)
            {
                await next().ConfigAwait();
                return;
            }

#if NET8_0_OR_GREATER            
            if (Options.DisableServiceStackRouting)
            {
                Log.WarnFormat("ServiceStack Routing is disabled, request to {0} by {1} is ignored", httpReq.PathInfo, handler.GetType().Name);
                await next().ConfigAwait();
                return;
            }
#endif

            try
            {
                await serviceStackHandler.ProcessRequestAsync(httpReq, httpRes, httpReq.OperationName).ConfigAwait();
            }
            catch (Exception ex)
            {
                var logFactory = context.Features.Get<ILoggerFactory>();
                if (logFactory != null)
                {
                    var log = logFactory.CreateLogger(GetType());
                    log.LogError(default, ex, ex.Message);
                }
            }
            finally
            {
                await httpRes.CloseAsync().ConfigAwait();
            }
            //Matches Exceptions handled in HttpListenerBase.InitTask()

            return;
        }

        await next().ConfigAwait();
    }

    public override string MapProjectPath(string relativePath)
    {
        if (relativePath.StartsWith("~"))
            return Path.GetFullPath(HostingEnvironment.ContentRootPath.CombineWith(relativePath.Substring(1)));

        return relativePath.MapHostAbsolutePath();
    }

    public override IRequest? TryGetCurrentRequest()
    {
        return GetOrCreateRequest(ApplicationServices.GetRequiredService<IHttpContextAccessor>());
    }

    /// <summary>
    /// Creates an IRequest from IHttpContextAccessor if it's been registered as a singleton
    /// </summary>
    public static IRequest? GetOrCreateRequest(IHttpContextAccessor httpContextAccessor) => httpContextAccessor.GetOrCreateRequest();

    public static IRequest? GetOrCreateRequest(HttpContext? httpContext) => httpContext.GetOrCreateRequest();

    public static void DisposeApp()
    {
        var appHost = (AppHostBase)Instance;
        if (appHost.app is Microsoft.Extensions.Hosting.IHost webApp)
        {
            webApp.Dispose();
            appHost.app = null;
        }
        appHost.Dispose();
        ClientConfig.Reset();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) LogManager.LogFactory = null;
    }

    /// <summary>
    /// Requires using ModularStartup
    /// </summary>
    /// <param name="services"></param>
    public virtual void Configure(IServiceCollection services) { }

    public IConfiguration Configuration { get; set; }
}

public interface IAppHostNetCore : IAppHost, IRequireConfiguration
{
    IApplicationBuilder App { get; }
#if NETSTANDARD2_0
    IWebHostEnvironment HostingEnvironment { get; }
#else
    IWebHostEnvironment HostingEnvironment { get; }
#endif
    
#if NET8_0_OR_GREATER
    ServiceStackOptions Options { get; }
    Dictionary<string, string[]> EndpointVerbs { get; }
    EndpointOptions CreateEndpointOptions();
    RouteHandlerBuilder ConfigureOperationEndpoint(RouteHandlerBuilder builder, Operation operation, EndpointOptions options=default, Type? responseType=null);
#endif
}

#if NET8_0_OR_GREATER

public delegate void RouteHandlerBuilderDelegate(RouteHandlerBuilder builder, Operation operation, string verb, string route);

#endif

public static class NetCoreAppHostExtensions
{
    /// <summary>
    /// Register static callbacks fired just after AppHost.Configure()
    /// <param name="builder"></param>
    /// <param name="beforeConfigure">Register static callbacks fired just before AppHost.Configure()</param> 
    /// <param name="afterConfigure">Register static callbacks fired just after AppHost.Configure()</param> 
    /// <param name="afterPluginsLoaded">Register static callbacks fired just after plugins are loaded</param> 
    /// <param name="afterAppHostInit">Register static callbacks fired after the AppHost is initialized</param> 
    /// </summary>
    public static IWebHostBuilder ConfigureAppHost(this IWebHostBuilder builder,
        Action<ServiceStackHost>? beforeConfigure = null,
        Action<ServiceStackHost>? afterConfigure = null,
        Action<ServiceStackHost>? afterPluginsLoaded = null,
        Action<ServiceStackHost>? afterAppHostInit = null)
    {
        HostContext.ConfigureAppHost(
            beforeConfigure:beforeConfigure,
            afterConfigure:afterConfigure,
            afterPluginsLoaded:afterPluginsLoaded,
            afterAppHostInit:afterAppHostInit);
        return builder;
    }

#if NET8_0_OR_GREATER
    public static void AddServiceStack(this IServiceCollection services, Assembly serviceAssembly, Action<ServiceStackServicesOptions>? configure = null)
    {
        ServiceStackHost.InitOptions.HostType ??= new System.Diagnostics.StackFrame(1).GetMethod()?.DeclaringType;
        services.AddServiceStack([serviceAssembly], configure);
    }

    public static void AddServiceStack(this IServiceCollection services, IEnumerable<Assembly>? serviceAssemblies, Action<ServiceStackServicesOptions>? configure = null)
    {
        ServiceStackHost.InitOptions.HostType ??= new System.Diagnostics.StackFrame(1).GetMethod()?.DeclaringType;
        var options = ServiceStackHost.InitOptions;
        
        options.UseServices(services);
        if (serviceAssemblies != null)
            options.ServiceAssemblies.AddRange(serviceAssemblies);
        configure?.Invoke(options);

        if (options.AutoRegister.Contains(typeof(JS)))
        {
            // Ensure JS is configured for AppTasks
            JS.Configure();
        }

        options.ConfigurePlugins(services);
        
        var allServiceTypes = options.GetAllServiceTypes();
        foreach (var type in allServiceTypes)
        {
            services.AddTransient(type);
        }
        
        ServiceStackHost.GlobalAfterConfigureServices.ForEach(fn => fn(services));
        ServiceStackHost.GlobalAfterConfigureServices.Clear();

        var pluginsRequireLoadAsync = options.AutoRegister.Contains(typeof(AppHostStartup))
            ? options.Plugins.OfType<IRequireLoadAsync>().ToList()
            : [];
        if (pluginsRequireLoadAsync.Count > 0)
        {
            services.AddHostedService<AppHostStartup>();
        }
        else
        {
            ServiceStackHost.HasLoaded = true;
        }
        
        if (options.AutoRegister.Contains(typeof(HttpUtils)))
        {
            services.AddHttpClient(nameof(HttpUtils))
                .ConfigurePrimaryHttpMessageHandler(() => HttpUtils.HttpClientHandlerFactory());
        }
        if (options.ShouldAutoRegister<IAppSettings>() && !services.Exists<IAppSettings>())
        {
            services.AddSingleton<IAppSettings, NetCoreAppSettings>();
        }
        if (options.ShouldAutoRegister<IVirtualFiles>() && !services.Exists<IVirtualFiles>())
        {
            services.AddSingleton<IVirtualFiles>(c =>
                new FileSystemVirtualFiles(c.GetRequiredService<IWebHostEnvironment>().ContentRootPath));
        }
        if (options.ShouldAutoRegister<IVirtualPathProvider>() && !services.Exists<IVirtualPathProvider>())
        {
            services.AddSingleton<IVirtualPathProvider>(c => ServiceStackHost.Instance.VirtualFileSources);
        }
        if (options.ShouldAutoRegister<ICacheClient>() && !services.Exists<ICacheClient>())
        {
            if (services.Exists<IRedisClientsManager>())
                services.AddSingleton<ICacheClient>(c => c.GetRequiredService<IRedisClientsManager>().GetCacheClient());
            else
                services.AddSingleton<ICacheClient>(ServiceStackHost.DefaultCache);
        }
        if (options.ShouldAutoRegister<ICacheClientAsync>() && !services.Exists<ICacheClientAsync>())
        {
            services.AddSingleton<ICacheClientAsync>(c => c.GetRequiredService<ICacheClient>().AsAsync());
        }
        if (options.ShouldAutoRegister<MemoryCacheClient>() && !services.Exists<MemoryCacheClient>())
        {
            services.AddSingleton(ServiceStackHost.DefaultCache);
        }
        if (options.ShouldAutoRegister<IMessageFactory>() && !services.Exists<IMessageFactory>() && !services.Exists<IMessageService>())
        {
            services.AddSingleton<IMessageFactory>(c => c.GetRequiredService<IMessageService>().MessageFactory);
        }
        //required when services.AddMvc().AddControllersAsServices(); https://github.com/ServiceStack/Discuss/discussions/126
        if (options.ShouldAutoRegister<ServiceController>())
        {
            services.AddSingleton<ServiceController>(c => HostContext.ServiceController);
        }
        if (options.ShouldAutoRegister<Auth.IPasswordHasher>() && !services.Exists<Auth.IPasswordHasher>())
        {
            services.AddSingleton<Auth.IPasswordHasher, Auth.PasswordHasher>();
        }
    }
#endif

    public static IConfiguration GetConfiguration(this IAppHost appHost) =>
        ((IAppHostNetCore)appHost).Configuration;

    public static IApplicationBuilder GetApp(this IAppHost appHost) => ((IAppHostNetCore)appHost).App;

    public static IServiceProvider GetApplicationServices(this IAppHost appHost) =>
        ((IAppHostNetCore)appHost).App.ApplicationServices;

    public static IWebHostEnvironment GetHostingEnvironment(this IAppHost appHost) =>
        ((IAppHostNetCore)appHost).HostingEnvironment;

    public static bool IsDevelopmentEnvironment(this IAppHost appHost) =>
        appHost.GetHostingEnvironment().EnvironmentName == "Development";

    public static bool IsStagingEnvironment(this IAppHost appHost) =>
        appHost.GetHostingEnvironment().EnvironmentName == "Staging";

    public static bool IsProductionEnvironment(this IAppHost appHost) =>
        appHost.GetHostingEnvironment().EnvironmentName == "Production";

#if NET8_0_OR_GREATER
    public static void ConfigureRateLimiting(this IAppHostNetCore host, RouteHandlerBuilder builder, Operation operation)
    {
        var (policy, disabled) = host.Options.ResolveRateLimiting(operation);
        if (disabled)
            builder.DisableRateLimiting();
        else if (policy != null)
            builder.RequireRateLimiting(policy);
    }

    /// <summary>
    /// Map additional routes which execute an existing endpoint, with all its metadata (e.g. authorization and
    /// rate limiting policies), conventions and filters, so they can't be used to avoid what's configured on it.
    /// </summary>
    public static void MapEndpointAliases(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routeBuilder,
        RouteHandlerBuilder endpoint, IEnumerable<string> patterns, string[] verbs)
    {
        // Endpoints are built in the order they're mapped, so the existing endpoint is always built before its aliases
        EndpointBuilder? source = null;
        endpoint.Finally(x => source = x);

        foreach (var pattern in patterns)
        {
            RequestDelegate notConfigured = _ =>
                throw new InvalidOperationException($"'{pattern}' was not configured from its endpoint");
            var alias = routeBuilder.MapMethods(pattern, verbs, notConfigured);
            alias.Finally(x =>
            {
                if (source?.RequestDelegate == null)
                    throw new InvalidOperationException($"The endpoint for '{pattern}' has not been built");

                x.RequestDelegate = source.RequestDelegate;
                var httpMethods = x.Metadata.OfType<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>().ToList();
                x.Metadata.Clear();
                foreach (var metadata in source.Metadata)
                {
                    // Endpoint names must be unique
                    if (metadata is Microsoft.AspNetCore.Routing.IHttpMethodMetadata
                        or Microsoft.AspNetCore.Routing.IEndpointNameMetadata
                        or Microsoft.AspNetCore.Routing.IRouteNameMetadata)
                        continue;
                    x.Metadata.Add(metadata);
                }
                foreach (var metadata in httpMethods)
                {
                    x.Metadata.Add(metadata);
                }
                x.Metadata.Add(new Microsoft.AspNetCore.Routing.ExcludeFromDescriptionAttribute());
            });
        }
    }

    public static void AddRequestDtoAttributes(RouteHandlerBuilder builder, Operation operation, string verb, string route)
    {
        var attrs = operation.RequestType.GetCustomAttributes(true);
        builder.WithMetadata(new CommandAttribute(operation.RequestType));
        foreach (var attr in attrs)
        {
            if (attr is Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute ||
                attr is Microsoft.AspNetCore.RateLimiting.DisableRateLimitingAttribute ||
                attr is RateLimitingAttribute) continue;
            builder.WithMetadata(attr);
        }
    }
#endif

    public static IApplicationBuilder UseServiceStack(this IApplicationBuilder app, AppHostBase appHost
#if NET8_0_OR_GREATER
        , Action<ServiceStackOptions>? configure = null
#endif
    )
    {
#if NET8_0_OR_GREATER
        AppCheck.QuietLogs(app);
#endif
        // Manually simulating Modular Startup when using .NET 6+ top-level statements app builder
        if (TopLevelAppModularStartup.Instance != null)
        {
            TopLevelAppModularStartup.Instance.Configure(app);
        }

#if NET8_0_OR_GREATER
        if (appHost.Options.AuthenticationSchemes == null)
        {
            var authOptions = app.ApplicationServices.GetService<IOptions<Microsoft.AspNetCore.Authentication.AuthenticationOptions>>();
            if (authOptions?.Value != null)
            {
                appHost.Options.AuthenticationSchemes = authOptions.Value.SchemeMap.Keys
                    .Where(x => ServiceStackHost.InitOptions.AllowedAuthenticationSchemes.Contains(x)).Join(",");
            }
        }
        appHost.Options.AuthenticationSchemes ??= Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme;
        
        appHost.Options.RouteHandlerBuilders.Add(AddRequestDtoAttributes);
        
        configure?.Invoke(appHost.Options);

        var appOptions = app.ApplicationServices.GetServices<IConfigureOptions<ServiceStackOptions>>();
        foreach (var appOption in appOptions)
        {
            appOption.Configure(appHost.Options);
        }
#endif
        appHost.Bind(app);
        appHost.Init();

#if NET8_0_OR_GREATER
        appHost.Options.ValidateRateLimiting(appHost.Metadata.OperationsMap.Values);
        if (ServiceStackHost.InitOptions.RegisterServicesInServiceCollection)
        {
            appHost.Container.CheckAdapterFirst = true;
        }
        
        if (appHost.Options.MapEndpointRouting)
        {
            if (app is Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routeBuilder)
            {
                appHost.RegisterEndpoints(routeBuilder);
            }
        }
#endif

        AppTasks.RunAfterInit();

        return app;
    }
    
#if NET8_0_OR_GREATER
    public static void MapEndpoints(this IAppHostNetCore? appHost, Action<Microsoft.AspNetCore.Routing.IEndpointRouteBuilder> configure)
    {
        if (appHost == null || !appHost.Options.MapEndpointRouting)
            return;
        
        configure((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)appHost.App);
    }
    
    public static Task ProcessRequestAsync(this HttpContext httpContext, Func<IRequest,HttpAsyncTaskHandler?>? handlerFactory, string? apiName=null, Action<IRequest>? configure = null)
    {
        if (handlerFactory == null)
            return Task.CompletedTask;
        var req = httpContext.ToRequest().AddTimingsIfNeeded();
        var handler = handlerFactory(req);
        if (handler == null)
            return Task.CompletedTask;
        ServiceStackHost.Instance.InitRequest(handler, req);
        var res = (NetCoreResponse)req.Response;
        //res.KeepOpen = true; // Let ASP.NET Core close request
        configure?.Invoke(req);
        return handler.ProcessRequestAsync(req, req.Response, apiName ?? httpContext.Request.Path);
    }

    public static Task ProcessRequestAsync(this HttpContext httpContext, HttpAsyncTaskHandler? handler, string? apiName=null, Action<IRequest>? configure = null)
    {
        if (handler == null)
            return Task.CompletedTask;
        var req = httpContext.ToRequest().AddTimingsIfNeeded();
        ServiceStackHost.Instance.InitRequest(handler, req);
        var res = (NetCoreResponse)req.Response;
        //res.KeepOpen = true; // Let ASP.NET Core close request
        configure?.Invoke(req);
        return handler.ProcessRequestAsync(req, req.Response, apiName ?? httpContext.Request.Path);
    }

    public static IEndpointConventionBuilder WithMetadata<TResponse>(this IEndpointConventionBuilder builder,
        string? name=null,
        string? tag=null,
        string? description=null,
        string? contentType=null,
        string[]? additionalContentTypes=null,
        bool exclude=true) =>
        builder.WithMetadata(name:name,
            tag:tag,
            description:description,
            responseType:typeof(TResponse),
            contentType:contentType,
            additionalContentTypes:additionalContentTypes,
            exclude:true);
    
    public static IEndpointConventionBuilder WithMetadata(this IEndpointConventionBuilder builder,
        string? name=null,
        string? tag=null,
        string? description=null,
        Type? responseType=null,
        string? contentType=null,
        string[]? additionalContentTypes=null,
        bool exclude=true)
    {
        if (name != null)
            builder.WithName(name);
        if (tag != null)
            builder.WithTags(tag);
        if (description != null)
            builder.WithDescription(description);
        if (responseType != null)
        {
            var routeBuilder = (RouteHandlerBuilder)builder;
            routeBuilder.Produces(200, responseType, contentType: contentType, additionalContentTypes: additionalContentTypes ?? Array.Empty<string>());
        }
        if (exclude)
            builder.ExcludeFromDescription();
        return builder;
    }

    public static Task StartAsync(this WebApplication app, string url, CancellationToken token=default)
    {
        var addresses = ((IApplicationBuilder)app).ServerFeatures.Get<IServerAddressesFeature>()!.Addresses;
        addresses.Clear();
        addresses.Add(url);
        return app.StartAsync(token);
    }
#endif

    public static IApplicationBuilder Use(this IApplicationBuilder app, IHttpAsyncHandler httpHandler)
    {
        return app.Use(httpHandler.Middleware);
    }

    public static IHttpRequest ToRequest(this HttpContext httpContext, string? operationName = null)
    {
        var req = new NetCoreRequest(httpContext, operationName);
        req.RequestAttributes = req.GetAttributes() | RequestAttributes.Http;
        return req;
    }

    public static IHttpRequest ToRequest(this HttpRequest request, string? operationName = null) =>
        request.HttpContext.ToRequest();

    [Obsolete("Use GetService")]
    public static T? TryResolveScoped<T>(this IRequest req) => req.GetService<T>();
    [Obsolete("Use GetService")]
    public static object? TryResolveScoped(this IRequest req, Type type) => req.GetService(type);
    [Obsolete("Use GetRequiredService")]
    public static T ResolveScoped<T>(this IRequest req) where T : notnull => req.GetRequiredService<T>();
    [Obsolete("Use GetRequiredService")]
    public static object ResolveScoped(this IRequest req, Type type) => req.GetRequiredService(type);

    /// <summary>
    /// Creates an IRequest from IHttpContextAccessor if it's been registered as a singleton
    /// </summary>
    public static IRequest? GetOrCreateRequest(this IHttpContextAccessor httpContextAccessor)
    {
        return GetOrCreateRequest(httpContextAccessor?.HttpContext);
    }

    public static IRequest? GetOrCreateRequest(this HttpContext? httpContext)
    {
        if (httpContext != null)
        {
            if (httpContext.Items.TryGetValue(Keywords.IRequest, out var oRequest))
                return oRequest as IRequest;

            var req = httpContext.ToRequest();
            httpContext.Items[Keywords.IRequest] = req;

            return req;
        }
        return null;
    }

    public static IServiceProvider GetServiceProvider(this IRequest? request) => 
        request as IServiceProvider ?? ServiceStackHost.Instance.GetApplicationServices()
        ?? throw new NotSupportedException("No IServiceProvider found");
    
    public static string? GetRemoteIp(this HttpContext? ctx)
    {
        var headers = ctx?.Request.Headers;
        if (headers == null)
            return null;
        return !string.IsNullOrEmpty(headers[HttpHeaders.XForwardedFor])
            ? headers[HttpHeaders.XForwardedFor].ToString()
            : !string.IsNullOrEmpty(headers[HttpHeaders.XRealIp])
                ? headers[HttpHeaders.XForwardedFor].ToString()
                : ctx?.Connection.RemoteIpAddress?.ToString();
    }

#if NET6_0_OR_GREATER
    public static T ConfigureAndResolve<T>(this IHostingStartup config, string? hostDir = null, bool setHostDir = true)
    {
        var holdCurrentDir = Environment.CurrentDirectory;
        var host = new HostBuilder()
            .ConfigureHostConfiguration(hostConfig => {
                if (hostDir == null)
                {
                    // Allow local appsettings.json to override HostDir 
                    var localConfigPath = Path.GetFullPath("appsettings.json");
                    if (File.Exists(localConfigPath))
                    {
                        var appSettings = JSON.parse(File.ReadAllText(localConfigPath));
                        if (appSettings is Dictionary<string, object> map &&
                            map.TryGetValue("HostDir", out var oHostDir) && oHostDir is string s)
                        {
                            hostDir = Path.GetFullPath(s);
                            // File based connection to relative App_Data/db.sqlite requires cd
                            if (setHostDir)
                                Directory.SetCurrentDirectory(hostDir);
                        }
                    }
                }
                
                hostDir ??= Path.GetDirectoryName(config.GetType().Assembly.Location);
                if (!Directory.Exists(hostDir)) return;
                hostConfig.SetBasePath(hostDir);
                var devAppSettingsPath = Path.Combine(hostDir, "appsettings.Development.json");
                hostConfig.AddJsonFile(devAppSettingsPath, optional:true, reloadOnChange:false);
                var appSettingsPath = Path.Combine(hostDir, "appsettings.json");
                hostConfig.AddJsonFile(appSettingsPath, optional:true, reloadOnChange:false);
            })
            .ConfigureWebHost(builder => {
                config.Configure(builder);
            }).Build();

        var service = host.Services.GetRequiredService<T>();
        return service;
    }
#endif
    
}

#endif
