#nullable enable
#if NET8_0_OR_GREATER

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ServiceStack.Extensions.Tests;

/// <summary>
/// Every route to an API needs to enforce the same authorization as its main endpoint
/// </summary>
public class EndpointAuthorizationTests
{
    class AppHost() : AppHostBase(nameof(EndpointAuthorizationTests), typeof(EndpointAuthorizationTests).Assembly)
    {
        // Open generic services are not discovered by other hosts scanning this test assembly
        public override void Configure() => RegisterService<EndpointAuthService<int>>();
    }

    private WebApplication app = null!;
    private static readonly string BaseUrl = TestsConfig.ListeningOn.TrimEnd('/');

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthentication("Cookies").AddCookie("Cookies", options =>
        {
            options.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddAuthorization(options =>
            options.AddPolicy("EndpointAuthPolicy", policy => policy.RequireRole("Admin")));
        builder.Services.AddServiceStack(typeof(EndpointAuthorizationTests).Assembly);

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/test-login/{role}", async (string role, HttpContext ctx) =>
        {
            Claim[] claims = [new(ClaimTypes.Name, "test"), new(ClaimTypes.Role, role)];
            await ctx.SignInAsync("Cookies", new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")));
        });
        app.UseServiceStack(new AppHost(), options =>
        {
            options.MapEndpoints();
            options.RouteHandlerBuilders.Add((endpoint, operation, method, route) =>
            {
                if (operation.RequestType == typeof(EndpointAuthConvention))
                {
                    endpoint.WithName(route);
                    endpoint.RequireAuthorization("EndpointAuthPolicy");
                }
                if (operation.RequestType == typeof(EndpointAuthFilter))
                    endpoint.AddEndpointFilter((_, _) => ValueTask.FromResult<object?>(Results.StatusCode(418)));
            });
        });
        await app.StartAsync(BaseUrl);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => AppHostBase.DisposeApp();

    static async Task<HttpClient> CreateClientAsync(string? role)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() });
        if (role != null)
            (await client.GetAsync($"{BaseUrl}/test-login/{role}")).EnsureSuccessStatusCode();
        return client;
    }

    static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), BaseUrl + path);
        if (method != "GET" && method != "DELETE")
            request.Content = new StringContent(path.Contains("[]") ? "[{}]" : "{}", Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private static readonly string[] SecuredApis = [
        nameof(EndpointAuthRole), nameof(EndpointAuthStacked), nameof(EndpointAuthPolicy), 
        nameof(EndpointAuthConvention), nameof(EndpointAuthValidated),
    ];
    private static readonly string[] Suffixes = [
        "", "[]", ".json", ".csv", ".jsv", ".html", ".JSON", "%2Ejson", ".json/", "[].json", "[].csv", ".csv.json", ".unknown", ".unknown.json",
    ];

    static async Task<List<string>> FindExecutedAsync(string? role)
    {
        using var client = await CreateClientAsync(role);
        var executed = new List<string>();
        foreach (var name in SecuredApis)
        foreach (var suffix in Suffixes)
        foreach (var method in new[] { "GET", "POST", "PUT", "PATCH", "DELETE" })
        foreach (var useName in new[] { name, name.ToLower() })
        {
            var before = EndpointAuthCalls.Count;
            var status = await SendAsync(client, method, $"/api/{useName}{suffix}");
            if (EndpointAuthCalls.Count != before || (int)status < 400)
                executed.Add($"{method} /api/{useName}{suffix} {(int)status}");
        }
        return executed;
    }

    [Test]
    public async Task Anonymous_users_cannot_execute_secured_APIs_from_any_route() =>
        Assert.That(await FindExecutedAsync(role: null), Is.Empty);

    [Test]
    public async Task Users_without_the_role_cannot_execute_secured_APIs_from_any_route() =>
        Assert.That(await FindExecutedAsync(role: "Guest"), Is.Empty);

    [Test]
    public async Task Authorized_users_can_execute_secured_APIs_with_a_format()
    {
        using var client = await CreateClientAsync("Admin");
        // [ValidateHasRole] needs a ServiceStack Auth Provider
        foreach (var name in SecuredApis.Where(x => x != nameof(EndpointAuthValidated)))
        foreach (var suffix in new[] { "", "[]", ".json", ".csv", ".jsv", "[].json" })
        {
            var before = EndpointAuthCalls.Count;
            Assert.That((int)await SendAsync(client, "POST", $"/api/{name}{suffix}"), Is.EqualTo(200), name + suffix);
            Assert.That(EndpointAuthCalls.Count, Is.EqualTo(before + 1), name + suffix);
        }
    }

    [Test]
    public async Task Public_APIs_can_be_executed_with_a_format_and_any_verb()
    {
        using var client = await CreateClientAsync(role: null);
        foreach (var method in new[] { "GET", "POST", "PUT", "PATCH", "DELETE" })
            Assert.That((int)await SendAsync(client, method, "/api/EndpointAuthPublic.json"), Is.EqualTo(200), method);

        Assert.That(await client.GetStringAsync(BaseUrl + "/api/EndpointAuthPublic.json"), Is.EqualTo("{\"result\":\"OK\"}"));
        using var csv = await client.GetAsync(BaseUrl + "/api/EndpointAuthPublic.csv");
        Assert.That(csv.Content.Headers.ContentType!.MediaType, Is.EqualTo(MimeTypes.Csv));
        using var batch = await client.PostAsync(BaseUrl + "/api/EndpointAuthPublic[].json", 
            new StringContent("[{},{}]", Encoding.UTF8, "application/json"));
        Assert.That(await batch.Content.ReadAsStringAsync(), Is.EqualTo("[{\"result\":\"OK\"},{\"result\":\"OK\"}]"));
        Assert.That((int)await SendAsync(client, "GET", "/api/UnknownApi.json"), Is.EqualTo(404));
    }

    [Test]
    public async Task User_defined_format_routes_use_all_authorization_attributes()
    {
        using var anon = await CreateClientAsync(role: null);
        using var guest = await CreateClientAsync("Guest");
        using var admin = await CreateClientAsync("Admin");
        foreach (var path in new[] { "/endpoint-auth-stacked", "/endpoint-auth-stacked.json" })
        {
            Assert.That((int)await SendAsync(anon, "GET", path), Is.EqualTo(401), path);
            Assert.That((int)await SendAsync(guest, "GET", path), Is.EqualTo(403), path);
            Assert.That((int)await SendAsync(admin, "GET", path), Is.EqualTo(200), path);
        }
    }

    [Test]
    public async Task Endpoint_filters_also_run_on_format_routes()
    {
        using var client = await CreateClientAsync(role: null);
        Assert.That((int)await SendAsync(client, "POST", "/api/EndpointAuthFilter"), Is.EqualTo(418));
        Assert.That((int)await SendAsync(client, "POST", "/api/EndpointAuthFilter.json"), Is.EqualTo(418));
    }

    [Test]
    public void There_are_no_generic_API_format_routes()
    {
        var generic = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(x => x.RoutePattern.RawText!).Where(x => x.TrimStart('/').StartsWith("api/{")).ToList();
        // Only the fallback for unknown APIs, which returns an error without executing an API
        Assert.That(generic, Is.EqualTo(new[] { "/api/{name}" }));
    }

    [Test]
    public void Format_routes_are_excluded_from_API_descriptions()
    {
        var included = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(x => x.RoutePattern.RawText!.EndsWith(".json") || x.RoutePattern.RawText!.EndsWith(".{format}"))
            .Where(x => x.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>()?.ExcludeFromDescription != true)
            .Select(x => x.RoutePattern.RawText).ToList();
        Assert.That(included, Is.Empty);
    }
}

public static class EndpointAuthCalls
{
    private static int count;
    public static int Count => Volatile.Read(ref count);
    public static object Add()
    {
        Interlocked.Increment(ref count);
        return new StringResponse { Result = "OK" };
    }
}

[Authorize(Roles = "Admin")]
public class EndpointAuthRole : IPost, IReturn<StringResponse> { }

[Authorize]
[Authorize(Roles = "Admin")]
[Route("/endpoint-auth-stacked", "GET")]
public class EndpointAuthStacked : IPost, IReturn<StringResponse> { }

[Authorize(Policy = "EndpointAuthPolicy")]
public class EndpointAuthPolicy : IPost, IReturn<StringResponse> { }

[Authorize]
public class EndpointAuthConvention : IPost, IReturn<StringResponse> { }

[ValidateHasRole("Admin")]
public class EndpointAuthValidated : IPost, IReturn<StringResponse> { }

public class EndpointAuthFilter : IPost, IReturn<StringResponse> { }

public class EndpointAuthPublic : IPost, IReturn<StringResponse> { }

public class EndpointAuthService<T> : Service
{
    public object Any(EndpointAuthRole request) => EndpointAuthCalls.Add();
    public object Any(EndpointAuthStacked request) => EndpointAuthCalls.Add();
    public object Any(EndpointAuthPolicy request) => EndpointAuthCalls.Add();
    public object Any(EndpointAuthConvention request) => EndpointAuthCalls.Add();
    public object Any(EndpointAuthValidated request) => EndpointAuthCalls.Add();
    public object Any(EndpointAuthFilter request) => EndpointAuthCalls.Add();
    public object Any(EndpointAuthPublic request) => new StringResponse { Result = "OK" };
}

#endif
