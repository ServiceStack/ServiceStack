#if NET8_0_OR_GREATER
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using ServiceStack.Auth;
using ServiceStack.Host;
using ServiceStack.Text;
using ServiceStack.Web;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace ServiceStack;

public partial class DevFeature
{
    /// <summary>
    /// AppTask to call an API without starting the server
    /// </summary>
    public const string ApiTaskName = "api";

    private void RunApiTask(string[] args)
    {
        var api = string.Join(",", args); // AppTasks splits its arguments
        if (api.Length == 0)
            throw new InfoException("Specify the API to call, e.g. --AppTasks=\"api:QueryBookings?Id=1\"");

        var user = GetApiTaskUser(Environment.GetCommandLineArgs());
        var result = CallApiAsync(api, user, ReadRedirectedInput).GetAwaiter().GetResult();
        Console.WriteLine(result.ToText());
        if (result.Status >= 400)
            throw new InfoException($"{result.Request} returned {result.Status}");
    }

    /// <summary>
    /// Only log warnings and errors, otherwise the API's response is hard to find in the logs from starting the App
    /// </summary>
    internal static void QuietLogsForApiTask(WebApplication app)
    {
        if (!AppTasks.IsRunAsAppTask(ApiTaskName))
            return;
        var levels = app.Configuration.AsEnumerable()
            .Where(x => x.Value != null && x.Key.StartsWith("Logging:", StringComparison.OrdinalIgnoreCase)
                && x.Key.Contains("LogLevel:", StringComparison.OrdinalIgnoreCase)
                && Enum.TryParse<LogLevel>(x.Value, ignoreCase: true, out var level) && level < LogLevel.Warning)
            .ToDictionary(x => x.Key, string? (_) => nameof(LogLevel.Warning));
        levels["Logging:LogLevel:Default"] = nameof(LogLevel.Warning);
        ((IConfigurationBuilder)app.Configuration).AddInMemoryCollection(levels); // also reloads the log levels
    }

    internal static string? GetApiTaskUser(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--as="))
                return args[i]["--as=".Length..];
            if (args[i] == "--as")
                return i + 1 < args.Length && !args[i + 1].StartsWith("--")
                    ? args[i + 1]
                    : throw new InfoException("Specify the user to call the API as, e.g. --as employee@email.com");
        }
        return null;
    }

    // AI Agents can run commands with an input that's never written to or closed, so only wait for it to start
    private static string? ReadRedirectedInput()
    {
        if (!Console.IsInputRedirected)
            return null;
        var stdin = Console.OpenStandardInput();
        var buffer = new byte[8192];
        var firstRead = Task.Run(() => stdin.Read(buffer, 0, buffer.Length));
        if (!firstRead.Wait(TimeSpan.FromSeconds(2)))
            return null;

        using var ms = new MemoryStream();
        for (var count = firstRead.Result; count > 0; count = stdin.Read(buffer, 0, buffer.Length))
            ms.Write(buffer, 0, count);
        var body = Encoding.UTF8.GetString(ms.ToArray()).TrimStart('\uFEFF');
        return string.IsNullOrWhiteSpace(body) ? null : body;
    }

    /// <summary>
    /// Call an API in-process as a user in the App's database. It's sent through ASP.NET Core's routing, authentication
    /// and authorization to the API's endpoint, but not the App's other middleware.
    /// </summary>
    /// <param name="api">Name of the API with an optional query string</param>
    /// <param name="userName">The UserName or Email of an Identity Auth user, or null to not sign in</param>
    /// <param name="readBody">Returns the JSON body, only called for APIs that have one</param>
    public async Task<DevApiResult> CallApiAsync(string api, string? userName = null, Func<string?>? readBody = null)
    {
        var appHost = (AppHostBase)HostContext.AssertAppHost();
        if (Current != this)
            throw new InfoException($"{nameof(DevFeature)} is only available in Development");
        if (!appHost.Options.MapEndpointRouting || appHost.App is not IEndpointRouteBuilder routes)
            throw new InfoException("The App needs to use Endpoint Routing, i.e. app.UseServiceStack(new AppHost(), options => options.MapEndpoints())");
        var apiRoute = appHost.GetPlugin<PredefinedRoutesFeature>()?.JsonApiRoute
            ?? throw new InfoException("The App has disabled its /api route");

        var name = api.LeftPart('?').Trim('/', ' ');
        var query = api.IndexOf('?') >= 0 ? "?" + api.RightPart('?') : "";
        var path = ApiHandlers.GetBaseApiPath(apiRoute).TrimEnd('/') + "/" + name;
        string[] methods = [HttpMethods.Get]; // Unknown APIs return a 404 with the names of similar ones
        if (appHost.Metadata.OperationNamesMap.TryGetValue(name.ToLowerInvariant(), out var op))
            methods = appHost.EndpointVerbs.TryGetValue(op.Method, out var verbs) && verbs.Length > 0 ? verbs : [op.Method];

        // Normally loaded when the server starts. Others can start background work, e.g. ChatFeature indexes documents.
        if (op != null && !ServiceStackHost.HasLoaded)
        {
            foreach (var plugin in appHost.Plugins.OfType<IRequireLoadAsync>().Where(x => x.GetType().Assembly == op.RequestType.Assembly).ToList())
                await plugin.LoadAsync(CancellationToken.None).ConfigAwait();
        }

        var hasBody = !methods.Contains(HttpMethods.Get) && !methods.Contains(HttpMethods.Delete);
        var body = hasBody ? readBody?.Invoke() : null;
        var method = methods[0];

        var services = appHost.App.ApplicationServices;
        var cookies = userName != null
            ? await SignInAsync(services, userName).ConfigAwait()
            : null;

        var startedAt = DateTime.UtcNow;
        using var response = new MemoryStream();
        var status = 0;
        string? contentType = null, location = null;
        await UseContextAsync(services, response, async context =>
        {
            var request = context.Request;
            request.Method = method;
            request.Path = path;
            request.QueryString = new QueryString(query);
            request.Headers.Accept = MimeTypes.Json;
            request.Headers.XRequestedWith = "XMLHttpRequest"; // return 401 and 403 instead of redirecting to a page
            if (cookies != null)
                request.Headers.Cookie = cookies;
            if (body != null)
            {
                var bytes = Encoding.UTF8.GetBytes(body);
                request.ContentType = MimeTypes.Json;
                request.ContentLength = bytes.Length;
                request.Body = new MemoryStream(bytes);
            }

            await CreatePipeline(services, routes)(context).ConfigAwait();
            await context.Response.CompleteAsync().ConfigAwait();
            status = context.Response.StatusCode;
            contentType = context.Response.ContentType;
            location = context.Response.Headers.Location;
        }).ConfigAwait();

        return new DevApiResult {
            Request = $"{method} {path}{query}",
            User = userName,
            Status = status,
            ContentType = contentType,
            Location = location,
            Body = response.ToArray(),
            // Where it failed and its SQL. Other failures are explained by their response.
            Warnings = [..GetUnknownParams(op, method, path, query), ..GetRequestWarnings(startedAt)],
            Failure = status >= 500 ? requests.GetAll().OrderByDescending(x => x.LastSeen).FirstOrDefault() : null,
        };
    }

    // AutoQuery reports its own, as it can also filter by names that aren't in the Request DTO
    private static IEnumerable<DevAttention> GetUnknownParams(Operation? op, string method, string path, string query)
    {
        if (op == null || op.RequestType.HasInterface(typeof(IQuery)))
            return [];
        var props = TypeProperties.Get(op.RequestType).PublicPropertyInfos;
        var known = props.Select(x => x.Name)
            .Concat(props.Select(x => x.FirstAttribute<DataMemberAttribute>()?.Name).OfType<string>())
            .Concat(HostContext.Config.IgnoreWarningsOnPropertyNames)
            .ToSet(StringComparer.OrdinalIgnoreCase);
        return QueryHelpers.ParseQuery(query).Keys
            .Where(x => !known.Contains(x.LeftPart('[').LeftPart('.')))
            .Select(x => new DevAttention(DevAttention.Warning, "request",
                $"{method} {path} ignored '{x}': not a property of {op.RequestType.Name}"));
    }

    private static RequestDelegate CreatePipeline(IServiceProvider services, IEndpointRouteBuilder routes)
    {
        var app = new ApplicationBuilder(services);
        app.UseRouting();
        if (services.GetService<IAuthenticationSchemeProvider>() != null)
            app.UseAuthentication();
        if (services.GetService<IAuthorizationPolicyProvider>() != null)
            app.UseAuthorization();
        app.UseEndpoints(endpoints => {
            foreach (var dataSource in routes.DataSources)
                endpoints.DataSources.Add(dataSource);
        });
        return app.Build();
    }

    private static async Task UseContextAsync(IServiceProvider services, Stream response, Func<HttpContext, Task> fn)
    {
        var features = new FeatureCollection();
        features.Set<IHttpRequestFeature>(new HttpRequestFeature());
        features.Set<IHttpResponseFeature>(new HttpResponseFeature());
        features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(response));

        var factory = services.GetRequiredService<IHttpContextFactory>();
        var context = factory.Create(features);
        try
        {
            context.Request.Protocol = "HTTP/1.1";
            context.Request.Scheme = "https";
            context.Request.Host = new HostString("localhost");
            context.Connection.RemoteIpAddress = context.Connection.LocalIpAddress = IPAddress.Loopback;
            await fn(context).ConfigAwait();
        }
        finally
        {
            factory.Dispose(context);
        }
    }

    /// <summary>
    /// Returns the cookies the user would have after signing in, so requests are authenticated as normal
    /// </summary>
    private static async Task<string> SignInAsync(IServiceProvider services, string userName)
    {
        const string requires = "--as requires Identity Auth with its Application Cookie";
        var schemes = services.GetService<IAuthenticationSchemeProvider>();
        if (schemes == null || await schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme).ConfigAwait() == null)
            throw new InfoException(requires);

        string? cookies = null;
        await UseContextAsync(services, Stream.Null, async context =>
        {
            var userType = context.RequestServices.GetService<IIdentityAuthContextManager>()?.GetType().GetGenericArguments().FirstOrDefault()
                ?? throw new InfoException(requires);
            var createPrincipal = typeof(DevFeature)
                .GetMethod(nameof(CreatePrincipalAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .MakeGenericMethod(userType);
            var principal = await ((Task<ClaimsPrincipal?>)createPrincipal.Invoke(null, [context.RequestServices, userName])!).ConfigAwait()
                ?? throw new InfoException($"User '{userName}' does not exist in the App's database");

            await context.SignInAsync(IdentityConstants.ApplicationScheme, principal).ConfigAwait();
            cookies = string.Join("; ", SetCookieHeaderValue.ParseList(context.Response.Headers.SetCookie!)
                .Select(x => $"{x.Name}={x.Value}"));
        }).ConfigAwait();
        return cookies!;
    }

    private static async Task<ClaimsPrincipal?> CreatePrincipalAsync<TUser>(IServiceProvider services, string userName) where TUser : class
    {
        var users = services.GetRequiredService<UserManager<TUser>>();
        var user = await users.FindByNameAsync(userName).ConfigAwait() ?? await users.FindByEmailAsync(userName).ConfigAwait();
        return user != null
            ? await services.GetRequiredService<IUserClaimsPrincipalFactory<TUser>>().CreateAsync(user).ConfigAwait()
            : null;
    }
}

/// <summary>
/// The response of an API called with DevFeature.CallApiAsync()
/// </summary>
public class DevApiResult
{
    public string Request { get; set; } = "";
    public string? User { get; set; }
    public int Status { get; set; }
    public string? ContentType { get; set; }
    public string? Location { get; set; }
    public byte[] Body { get; set; } = [];
    /// <summary>
    /// What the API ignored, e.g. names in the request that don't exist
    /// </summary>
    public List<DevAttention> Warnings { get; set; } = [];
    public DevRequest? Failure { get; set; }

    private static readonly JsonSerializerOptions IndentedOptions = new(DevFeature.JsonOptions) { WriteIndented = true };

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.Append($"{Request} {(User != null ? $"as {User}" : "(not signed in)")}\n");
        sb.Append($"{Status} {ReasonPhrases.GetReasonPhrase(Status)}\n");
        if (Location != null)
            sb.Append($"Location: {Location}\n");
        if (Body.Length > 0)
            sb.Append($"\n{GetBody()}\n");
        foreach (var warning in Warnings)
            sb.Append($"\nWARN  {warning.Message}\n{(warning.Hint != null ? $"      {warning.Hint}\n" : "")}");
        if (Failure != null)
            sb.Append($"\nFailed request:\n{JsonSerializer.Serialize(Failure, IndentedOptions)}\n");
        return sb.ToString();
    }

    private string GetBody()
    {
        var mediaType = ContentType?.LeftPart(';').Trim() ?? "";
        if (mediaType.EndsWith("json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(Body);
                return JsonSerializer.Serialize(doc.RootElement, IndentedOptions);
            }
            catch (JsonException) { /* show it as it is */ }
        }
        return mediaType.Length == 0 || mediaType.EndsWith("json") || mediaType.EndsWith("xml") || mediaType.StartsWith("text/")
            ? Encoding.UTF8.GetString(Body)
            : $"({Body.Length} bytes of {mediaType})";
    }
}
#endif
