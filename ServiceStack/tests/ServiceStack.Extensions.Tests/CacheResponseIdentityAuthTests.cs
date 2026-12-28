#nullable enable
#if NET8_0_OR_GREATER

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using ServiceStack.Auth;
using ServiceStack.Data;
using ServiceStack.OrmLite;

namespace ServiceStack.Extensions.Tests;

[Route("/cached/peruser/{Id}", "GET")]
public class CachedPerUser : IGet, IReturn<CachedPerUserResponse>
{
    public string Id { get; set; } = "";
}

public class CachedPerUserResponse
{
    public string? UserName { get; set; }
    public string? UserId { get; set; }
    public int Count { get; set; }
}

public class CachedPerUserServices : Service
{
    private static int count;

    [CacheResponse(Duration = 60, MaxAge = 0, VaryByUser = true)]
    public async Task<object> Any(CachedPerUser request) => new CachedPerUserResponse {
        UserName = (await GetSessionAsync()).UserAuthName,
        UserId = Request.GetUserId(),
        Count = Interlocked.Increment(ref count),
    };
}

/// <summary>
/// Identity Auth doesn't use ServiceStack Sessions, so there's no Session Id to vary the cache of each user by
/// </summary>
public class CacheResponseIdentityAuthTests
{
    private const string ListeningOn = "http://localhost:20052/";
    private const string ManagerKey = "ak-B1C9065463A4AEEAD4D33C0DCB1FCD01";
    private const string EmployeeKey = "ak-B1C9065463A4AEEAD4D33C0DCB1FCD02";
    private const string AnonKey = "ak-B1C9065463A4AEEAD4D33C0DCB1FCD03";
    private const string Manager = "manager@email.com";
    private const string Employee = "employee@email.com";

    private static readonly Dictionary<string, string> UserIds = new();

    class AppHost() : AppHostBase(nameof(CacheResponseIdentityAuthTests), typeof(CachedPerUserServices).Assembly)
    {
        public override void Configure()
        {
            IdentityJwtAuthProviderTests.CreateIdentityUsers(ApplicationServices);
            using (var scope = ApplicationServices.CreateScope())
            {
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                foreach (var email in new[] { Manager, Employee })
                    UserIds[email] = userManager.FindByEmailAsync(email).Result!.Id;
            }

            var feature = GetPlugin<ApiKeysFeature>();
            using var db = feature.OpenDb();
            feature.InitSchema(db);
            feature.InsertAll(db, [
                new() { Key = ManagerKey, UserId = UserIds[Manager], UserName = Manager, Name = "Manager" },
                new() { Key = EmployeeKey, UserId = UserIds[Employee], UserName = Employee, Name = "Employee" },
                new() { Key = AnonKey, Name = "No User" },
            ]);
        }
    }

    public CacheResponseIdentityAuthTests()
    {
        var contentRootPath = "~/../../../".MapServerPath();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = contentRootPath,
            WebRootPath = contentRootPath,
        });
        var services = builder.Services;

        services.AddAuthentication(options =>
            {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddIdentityCookies();
        services.AddAuthorization();

        var dbPath = Path.Combine(Path.GetTempPath(), $"cacheresponse-{Guid.NewGuid():N}.sqlite");
        services.AddSingleton<IDbConnectionFactory>(
            new OrmLiteConnectionFactory($"DataSource={dbPath};Cache=Shared", SqliteDialect.Provider));
        services.AddDbContext<ApplicationDbContext>();

        services.AddIdentityCore<ApplicationUser>(options => options.SignIn.RequireConfirmedAccount = true)
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();

        ServiceStackHost.InitOptions.ScriptContext.ScriptMethods.AddRange([
            new DbScriptsAsync(),
            new MyValidators(),
        ]);

        services.AddPlugin(new AuthFeature(IdentityAuth.For<ApplicationUser>(options =>
        {
            options.SessionFactory = () => new CustomUserSession();
            options.CredentialsAuth();
        })));
        services.AddPlugin(new ApiKeysFeature());
        services.AddServiceStack(typeof(CachedPerUserServices).Assembly);

        var app = builder.Build();
        app.UseAuthorization();
        app.UseServiceStack(new AppHost(), options => options.MapEndpoints());
        app.StartAsync(ListeningOn);
    }

    [OneTimeTearDown]
    public void TestFixtureTearDown() => AppHostBase.DisposeApp();

    private static HttpClient CreateClient(string? apiKey = null, string? sessionId = null)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) {
            BaseAddress = new Uri(ListeningOn)
        };
        client.DefaultRequestHeaders.Accept.ParseAdd(MimeTypes.Json);
        if (apiKey != null)
            client.DefaultRequestHeaders.Authorization = new("Bearer", apiKey);
        if (sessionId != null)
            client.DefaultRequestHeaders.Add("X-ss-id", sessionId);
        return client;
    }

    private static async Task<HttpClient> SignInAsync(string email)
    {
        var client = CreateClient();
        var response = await client.PostAsync("/auth/credentials", new FormUrlEncodedContent(new Dictionary<string, string> {
            ["UserName"] = email,
            ["Password"] = "p@55wOrd",
        }));
        response.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<CachedPerUserResponse> GetAsync(HttpClient client, string id) =>
        (await client.GetStringAsync($"/cached/peruser/{id}")).FromJson<CachedPerUserResponse>();

    [Test]
    public async Task Does_not_share_cached_response_between_signed_in_users()
    {
        var id = Guid.NewGuid().ToString("N");
        using var manager = await SignInAsync(Manager);
        using var employee = await SignInAsync(Employee);

        var first = await GetAsync(manager, id);
        Assert.That(first.UserName, Is.EqualTo(Manager));
        var other = await GetAsync(employee, id);
        Assert.That(other.UserName, Is.EqualTo(Employee));

        // Both are still cached
        Assert.That((await GetAsync(manager, id)).Count, Is.EqualTo(first.Count));
        Assert.That((await GetAsync(employee, id)).Count, Is.EqualTo(other.Count));
    }

    [Test]
    public async Task Does_not_share_cached_response_between_ApiKey_users()
    {
        var id = Guid.NewGuid().ToString("N");
        using var manager = CreateClient(ManagerKey);
        using var employee = CreateClient(EmployeeKey);

        var first = await GetAsync(manager, id);
        Assert.That(first.UserId, Is.EqualTo(UserIds[Manager]));
        Assert.That((await GetAsync(employee, id)).UserId, Is.EqualTo(UserIds[Employee]));
        Assert.That((await GetAsync(manager, id)).Count, Is.EqualTo(first.Count));
    }

    [TestCase(null)]
    [TestCase(AnonKey)]
    public async Task Does_not_cache_requests_without_a_user(string? apiKey)
    {
        var id = Guid.NewGuid().ToString("N");
        using var manager = await SignInAsync(Manager);
        using var noUser = CreateClient(apiKey);

        var first = await GetAsync(manager, id);
        var response = await GetAsync(noUser, id);
        Assert.That(response.UserId, Is.Null);
        Assert.That(response.UserName, Is.Not.EqualTo(Manager));
        Assert.That((await GetAsync(noUser, id)).Count, Is.GreaterThan(response.Count));
        Assert.That((await GetAsync(manager, id)).Count, Is.EqualTo(first.Count));
    }

    [Test]
    public async Task Does_not_share_cached_response_with_the_user_of_an_ApiKey_sent_by_another_user()
    {
        using var manager = await SignInAsync(Manager);
        using var employee = await SignInAsync(Employee);
        using var employeeWithKey = await SignInAsync(Employee);
        employeeWithKey.DefaultRequestHeaders.Add(HttpHeaders.XApiKey, ManagerKey);

        // Can't read the cached response of the API Key's user
        var id = Guid.NewGuid().ToString("N");
        var first = await GetAsync(manager, id);
        Assert.That(first.UserName, Is.EqualTo(Manager));
        var mixed = await GetAsync(employeeWithKey, id);
        Assert.That(mixed.UserName, Is.EqualTo(Employee));
        Assert.That(mixed.UserId, Is.EqualTo(UserIds[Manager]));
        Assert.That((await GetAsync(employeeWithKey, id)).Count, Is.EqualTo(mixed.Count));

        // Can't populate the cached response of either user
        id = Guid.NewGuid().ToString("N");
        await GetAsync(employeeWithKey, id);
        Assert.That((await GetAsync(manager, id)).UserName, Is.EqualTo(Manager));
        Assert.That((await GetAsync(employee, id)).UserId, Is.EqualTo(UserIds[Employee]));
    }

    [Test]
    public async Task Does_not_share_cached_response_of_a_signed_in_user_with_their_ApiKey()
    {
        // The API Key identifies its user, but doesn't sign them in without AddApiKeyAuth()
        using var manager = await SignInAsync(Manager);
        using var key = CreateClient(ManagerKey);

        var id = Guid.NewGuid().ToString("N");
        await GetAsync(manager, id);
        Assert.That((await GetAsync(key, id)).UserName, Is.Not.EqualTo(Manager));

        id = Guid.NewGuid().ToString("N");
        await GetAsync(key, id);
        Assert.That((await GetAsync(manager, id)).UserName, Is.EqualTo(Manager));
    }

    [Test]
    public async Task Cannot_use_Session_Id_header_to_access_cached_response_of_an_ApiKey_user()
    {
        var id = Guid.NewGuid().ToString("N");
        var sessionId = Guid.NewGuid().ToString("N");
        using var key = CreateClient(ManagerKey, sessionId);
        using var anon = CreateClient(sessionId: $"{sessionId}+apikey-user:{UserIds[Manager]}");

        var first = await GetAsync(key, id);
        Assert.That(first.UserId, Is.EqualTo(UserIds[Manager]));
        Assert.That((await GetAsync(key, id)).Count, Is.EqualTo(first.Count));
        var response = await GetAsync(anon, id);
        Assert.That(response.UserId, Is.Null);
        Assert.That(response.Count, Is.Not.EqualTo(first.Count));
    }

    [Test]
    public async Task Cannot_use_Session_Id_header_to_access_cached_response_of_a_user()
    {
        var id = Guid.NewGuid().ToString("N");
        using var manager = await SignInAsync(Manager);
        using var anon = CreateClient(sessionId: UserIds[Manager]);

        var first = await GetAsync(manager, id);
        Assert.That(first.UserName, Is.EqualTo(Manager));
        var response = await GetAsync(anon, id);
        Assert.That(response.UserId, Is.Null);
        Assert.That(response.Count, Is.Not.EqualTo(first.Count));
    }
}

#endif
