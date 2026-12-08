#if !FUNCTIONAL_API_MYORG && !FUNCTIONAL_API_ANYORG
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace SampleFunctionalTests;

public class WebFunctionalTests(SampleApplication application) : IClassFixture<SampleApplication>
{
    [Fact]
    public async Task SignInUsesTheConfiguredExternalIdentityBoundary()
    {
        using var client = application.AnonymousClient();
        using var response = await client.GetAsync(
#if FUNCTIONAL_BFF
            "/api/auth/login"
#elif FUNCTIONAL_HYBRID
            "/Home/Profile"
#elif FUNCTIONAL_CLIENT_ANYORG
            "/TodoList"
#else
            "/"
#endif
        );
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("identity.example.invalid", response.Headers.Location?.Host);
    }

    [Fact]
    public async Task AuthenticatedCookieReachesTheSampleApplication()
    {
        using var client = await application.CookieClientAsync();
        using var response = await client.GetAsync(
#if FUNCTIONAL_BFF
            "/api/auth/account"
#elif FUNCTIONAL_HYBRID
            "/Home/Profile"
#else
            "/"
#endif
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
#if FUNCTIONAL_BFF
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isAuthenticated").GetBoolean());
#elif FUNCTIONAL_HYBRID
        Assert.Contains("User Details", await response.Content.ReadAsStringAsync());
#else
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
#endif
    }

#if FUNCTIONAL_ROLES
    [Fact]
    public async Task SignedInUserWithoutRequiredRoleCannotReadDirectoryUsers()
    {
        using var client = await application.CookieClientAsync();
        using var response = await client.GetAsync("/Home/Users");
        AssertAccessDenied(response);
    }
#endif

#if FUNCTIONAL_GROUPS
    [Fact]
    public async Task OrdinaryMemberCannotEnterAdminArea()
    {
        using var client = await application.CookieClientAsync(new Claim("groups", SampleApplication.MemberGroup));
        using var response = await client.GetAsync("/Admin");
        AssertAccessDenied(response);
    }

    [Fact]
    public async Task AdminGroupCanEnterAdminArea()
    {
        using var client = await application.CookieClientAsync(new Claim("groups", SampleApplication.AdminGroup));
        using var response = await client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }
#endif

#if FUNCTIONAL_BFF
    [Fact]
    public async Task AnonymousProfileRequestIsRejected()
    {
        using var client = application.AnonymousClient();
        using var response = await client.GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AuthenticatedProfileUsesMockedGraphNetworkResponse()
    {
        using var client = await application.CookieClientAsync();
        using var response = await client.GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var profile = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(SampleApplication.UserId, profile.GetProperty("id").GetString());
        Assert.Equal("functional@example.invalid", profile.GetProperty("userPrincipalName").GetString());
    }
#endif

    private static void AssertAccessDenied(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("AccessDenied", response.Headers.Location?.AbsolutePath ?? "");
    }
}
#endif
