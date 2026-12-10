using System.Net;
using System.Security.Claims;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;
using ServiceStack.AI;
using ServiceStack.Configuration;
using ServiceStack.Data;
using ServiceStack.OrmLite;

namespace ServiceStack.AiTests;

[NonParallelizable]
public class AiChatAvatarTests
{
    const string AgentAvatar = "/assist/agents/avatar";
    const string UserAvatar = "/assist/avatar/user";
    const string PersonalUpload = "/assist/user/avatar";
    const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="12" height="12"><circle cx="6" cy="6" r="5"/></svg>""";

    sealed class AppHost() : AppHostBase(nameof(AiChatAvatarTests), typeof(ChatFeature).Assembly)
    {
        public override void Configure() { }
    }

    [Test]
    public Task Shared_upload_requires_an_admin_and_preserves_existing_files_on_denial() =>
        WithHostAsync(requireAuth: true, async (client, feature) =>
        {
            var path = feature.AppData.GetUserFilePath(null, "agent.svg");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, Svg);

            using var anonymous = await UploadAsync(client, AgentAvatar, user: null);
            Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            using var member = await UploadAsync(client, AgentAvatar, "member");
            Assert.That(member.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo(Svg));

            using var admin = await UploadAsync(client, AgentAvatar, "admin");
            Assert.That(admin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var result = await SendAsync(client, HttpMethod.Get, AgentAvatar, "member");
            AssertAvatarHeaders(result);
            Assert.That(await result.Content.ReadAsStringAsync(), Is.EqualTo(UploadedSvg));
        });

    [Test]
    public Task Auth_disabled_hosts_allow_shared_uploads_and_sandbox_the_response() =>
        WithHostAsync(requireAuth: false, async (client, feature) =>
        {
            using var result = await UploadAsync(client, AgentAvatar, user: null);
            Assert.That(result.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await File.ReadAllTextAsync(feature.AppData.GetUserFilePath(null, "agent.svg")),
                Is.EqualTo(UploadedSvg));
            using var stored = await SendAsync(client, HttpMethod.Get, AgentAvatar, user: null);
            AssertAvatarHeaders(stored);
        });

    [Test]
    public Task Personal_avatars_are_isolated_and_stored_and_generated_responses_are_sandboxed() =>
        WithHostAsync(requireAuth: true, async (client, feature) =>
        {
            foreach (var path in new[] { AgentAvatar, UserAvatar })
            {
                using var fallback = await SendAsync(client, HttpMethod.Get, path + "?theme=dark", "member");
                AssertAvatarHeaders(fallback);
                var svg = XDocument.Parse(await fallback.Content.ReadAsStringAsync()).Root!;
                Assert.That(svg.Name.LocalName, Is.EqualTo("svg"));
                Assert.That((string?)svg.Attribute("color"), Is.EqualTo("#f1f5f9"));
            }

            using var upload = await UploadAsync(client, PersonalUpload, "member");
            Assert.That(upload.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await File.ReadAllTextAsync(feature.AppData.GetUserFilePath("member", "avatar.svg")),
                Is.EqualTo(UploadedSvg));

            using var stored = await SendAsync(client, HttpMethod.Get, UserAvatar, "member");
            AssertAvatarHeaders(stored);
            Assert.That(await stored.Content.ReadAsStringAsync(), Is.EqualTo(UploadedSvg));
            using var head = await SendAsync(client, HttpMethod.Head, UserAvatar, "member");
            AssertAvatarHeaders(head);
            Assert.That(await head.Content.ReadAsByteArrayAsync(), Is.Empty);

            using var reserved = await UploadAsync(client, PersonalUpload, "default");
            Assert.That(reserved.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(File.Exists(feature.AppData.GetUserFilePath(null, "avatar.svg")), Is.False);
            using var other = await SendAsync(client, HttpMethod.Get, UserAvatar, "other");
            AssertAvatarHeaders(other);
            Assert.That(await other.Content.ReadAsStringAsync(), Is.Not.EqualTo(UploadedSvg));
        });

    static string UploadedSvg => Svg.Replace("r=\"5\"", "r=\"4\"");

    static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string path, string? user)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(UploadedSvg), "file", "avatar.svg");
        return await SendAsync(client, HttpMethod.Post, path, user, content);
    }

    static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path,
        string? user, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (user != null)
            request.Headers.Add("X-Test-User", user);
        return await client.SendAsync(request);
    }

    static void AssertAvatarHeaders(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/svg+xml"));
        Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
        Assert.That(response.Headers.GetValues("Content-Security-Policy"), Is.EqualTo(new[] { "sandbox; default-src 'none'" }));
    }

    static async Task WithHostAsync(bool requireAuth, Func<HttpClient, ChatFeature, Task> run)
    {
        var dataPath = Directory.CreateTempSubdirectory("chat-avatars-").FullName;
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton<IDbConnectionFactory>(
                new OrmLiteConnectionFactory(Path.Combine(dataPath, "chat.sqlite"), SqliteDialect.Provider));
            var feature = new ChatFeature
            {
                AppDataPath = dataPath,
                RoutePrefix = "/assist",
                RequireAuth = requireAuth,
                DisableAdminUi = true,
                DisableExtensions = ["gemini", "gallery", "analytics", "voice"],
                EnableProviders = ["test-none"],
            };
            builder.Services.AddPlugin(feature);
            builder.Services.AddServiceStack(Array.Empty<System.Reflection.Assembly>());
            using var appHost = new AppHost();
            await using var app = builder.Build();
            app.Use(async (context, next) =>
            {
                var name = context.Request.Headers["X-Test-User"].ToString();
                if (name.Length > 0)
                {
                    var identity = new ClaimsIdentity(
                        [new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.NameIdentifier, name)], "test");
                    if (name == "admin")
                        identity.AddClaim(new Claim(ClaimTypes.Role, RoleNames.Admin));
                    context.User = new ClaimsPrincipal(identity);
                }
                await next(context);
            });
            app.UseServiceStack(appHost, options => options.MapEndpoints());
            await app.StartAsync();
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                await run(client, feature);
            }
            finally
            {
                await app.StopAsync();
            }
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }
}
