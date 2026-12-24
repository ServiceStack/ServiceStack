using System.Collections.Generic;
using System.Net;
using Funq;
using NUnit.Framework;
using ServiceStack.Auth;
using ServiceStack.Configuration;
using ServiceStack.Data;
using ServiceStack.OrmLite;

namespace ServiceStack.WebHost.Endpoints.Tests;

/// <summary>
/// Client supplied Register.Meta must not be able to change the identity, roles or permissions of a Session
/// </summary>
public class RegisterMetaTests
{
    public class AppHost() : AppSelfHostBase(nameof(RegisterMetaTests), typeof(RegisterMetaTests).Assembly)
    {
        public override void Configure(Container container)
        {
            container.Register<IDbConnectionFactory>(c =>
                new OrmLiteConnectionFactory(":memory:", SqliteDialect.Provider));
            container.Register<IAuthRepository>(c =>
                new OrmLiteAuthRepository(c.Resolve<IDbConnectionFactory>()));
            container.Resolve<IAuthRepository>().InitSchema();

            Plugins.Add(new AuthFeature(() => new AuthUserSession(), [
                new CredentialsAuthProvider(AppSettings),
            ]) {
                IncludeRegistrationService = true,
                IncludeAssignRoleServices = true,
            });
        }
    }

    private const string Password = "p@55wOrd";
    private readonly ServiceStackHost appHost;
    private readonly IUserAuth admin;
    private int counter;

    public RegisterMetaTests()
    {
        appHost = new AppHost()
            .Init()
            .Start(Config.ListeningOn);
        admin = CreateUser("admin", roles: [RoleNames.Admin]);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => appHost.Dispose();

    private IUserAuth CreateUser(string userName, List<string> roles = null, Dictionary<string, string> meta = null) =>
        ((IUserAuthRepository)appHost.Resolve<IAuthRepository>()).CreateUserAuth(new UserAuth {
            UserName = userName,
            Email = userName + "@email.com",
            DisplayName = userName,
            Roles = roles ?? [],
            Meta = meta,
        }, Password);

    private IUserAuth GetUser(string userName) =>
        appHost.Resolve<IAuthRepository>().GetUserAuthByUserName(userName);

    private string NextUserName() => "user" + ++counter;

    private Dictionary<string, string> CreateMeta(string key) => new() {
        // Older versions only save the Session when it's not populated from a Token
        ["FromToken"] = "false",
        [key] = key switch {
            "UserAuthId" or "sub" => admin.Id.ToString(),
            "Roles" or "roles" => "[\"Admin\"]",
            "Permissions" or "perms" => "[\"CanDoAnything\"]",
            "permission" => "CanDoAnything",
            _ => RoleNames.Admin,
        },
    };

    private static JsonServiceClient Login(string userName)
    {
        var client = new JsonServiceClient(Config.ListeningOn);
        client.Post(new Authenticate {
            provider = CredentialsAuthProvider.Name,
            UserName = userName,
            Password = Password,
        });
        return client;
    }

    private void AssertIsRegularUser(JsonServiceClient client, string userName)
    {
        var user = GetUser(userName);
        Assert.That(user.Id, Is.Not.EqualTo(admin.Id));

        var session = client.Get(new Authenticate());
        Assert.That(session.UserId, Is.EqualTo(user.Id.ToString()));
        Assert.That(session.UserName, Is.EqualTo(userName));
        Assert.That(session.Roles ?? [], Is.Empty);
        Assert.That(session.Permissions ?? [], Is.Empty);

        var ex = Assert.Throws<WebServiceException>(() => client.Post(new AssignRoles {
            UserName = userName,
            Roles = [RoleNames.Admin],
        }));
        Assert.That(ex.StatusCode, Is.EqualTo((int)HttpStatusCode.Forbidden));
        Assert.That(GetUser(userName).Roles ?? [], Is.Empty);
    }

    private static readonly string[] SessionKeys = [
        "UserAuthId", "sub", "Roles", "roles", "role", "Permissions", "perms",
    ];

    [Test]
    public void Admin_can_assign_roles()
    {
        var userName = NextUserName();
        CreateUser(userName);
        Login("admin").Post(new AssignRoles { UserName = userName, Roles = ["Employee"] });
        Assert.That(GetUser(userName).Roles, Is.EquivalentTo(new[] { "Employee" }));
    }

    [Test]
    public void Register_Meta_does_not_populate_Session([ValueSource(nameof(SessionKeys))] string key, [Values] bool autoLogin)
    {
        var userName = NextUserName();
        var client = new JsonServiceClient(Config.ListeningOn);
        client.Post(new Register {
            UserName = userName,
            Email = userName + "@email.com",
            DisplayName = userName,
            Password = Password,
            ConfirmPassword = Password,
            AutoLogin = autoLogin,
            Meta = CreateMeta(key),
        });

        Assert.That(GetUser(userName).Meta, Is.Null.Or.Empty);
        AssertIsRegularUser(autoLogin ? client : Login(userName), userName);
    }

    [Test]
    public void Existing_UserAuth_Meta_does_not_populate_Session([ValueSource(nameof(SessionKeys))] string key)
    {
        var userName = NextUserName();
        CreateUser(userName, meta: CreateMeta(key));
        Assert.That(GetUser(userName).Meta, Does.ContainKey(key));

        AssertIsRegularUser(Login(userName), userName);
    }

    [Test]
    public void Session_is_populated_with_ProfileUrl_in_UserAuth_Meta()
    {
        // Where AdminUsersFeature saves ProfileUrl when it's not a property on the UserAuth
        var userName = NextUserName();
        CreateUser(userName, meta: new() { [nameof(IAuthSession.ProfileUrl)] = "/img/avatar.png" });

        var response = Login(userName).Get(new Authenticate());
        Assert.That(response.ProfileUrl, Is.EqualTo("/img/avatar.png"));
    }
}
