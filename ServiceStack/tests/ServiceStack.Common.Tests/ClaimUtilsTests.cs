#nullable enable
using System.Linq;
using System.Security.Claims;
using NUnit.Framework;

namespace ServiceStack.Common.Tests;

public class ClaimUtilsTests
{
    private static ClaimsPrincipal CreateUser(string[] roles, string roleType = ClaimTypes.Role, string? authType = "Test") =>
        new(new ClaimsIdentity(roles.Select(x => new Claim(roleType, x)), authType, ClaimTypes.Name, roleType));

    [TestCase(new string[0], new[] { "Admin" }, false)]
    [TestCase(new[] { "Guest" }, new[] { "Admin" }, false)]
    [TestCase(new[] { "Manager" }, new[] { "Admin", "Manager" }, false)]
    [TestCase(new[] { "Admin" }, new[] { "Admin" }, true)]
    [TestCase(new[] { "Admin", "Guest" }, new[] { "Admin" }, true)]
    [TestCase(new[] { "Admin", "Manager" }, new[] { "Admin", "Manager" }, true)]
    [TestCase(new[] { "Guest", "Manager", "Admin" }, new[] { "Admin", "Manager" }, true)]
    public void HasAllRoles_requires_user_to_have_every_role(string[] userRoles, string[] requiredRoles, bool expected)
    {
        Assert.That(CreateUser(userRoles).HasAllRoles(requiredRoles), Is.EqualTo(expected));
        // Uses the role claim type of the identity, like HasRole()
        Assert.That(CreateUser(userRoles, roleType: "role").HasAllRoles(requiredRoles), Is.EqualTo(expected));
    }

    [Test]
    public void HasAllRoles_is_false_for_anonymous_users()
    {
        Assert.That(CreateUser([], authType: null).HasAllRoles("Admin"), Is.False);
        Assert.That(new ClaimsPrincipal().HasAllRoles("Admin"), Is.False);
        Assert.That(((ClaimsPrincipal?)null).HasAllRoles("Admin"), Is.False);
    }
}
