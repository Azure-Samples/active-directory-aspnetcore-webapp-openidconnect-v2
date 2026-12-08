extern alias Sample;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Identity.Client;

#if FUNCTIONAL_API_MYORG
using SampleEntry = Sample::TodoListService.Startup;
#elif FUNCTIONAL_API_ANYORG
using SampleEntry = Sample::ToDoListService.Startup;
#elif FUNCTIONAL_CLIENT_ANYORG
using SampleEntry = Sample::ToDoListClient.Startup;
#elif FUNCTIONAL_BFF
using SampleEntry = Sample::TodoListBFF.Controllers.ProfileController;
#elif FUNCTIONAL_HYBRID
using SampleEntry = Sample::WebApp_OpenIDConnect_DotNet.Controllers.HomeController;
#else
using SampleEntry = Sample::WebApp_OpenIDConnect_DotNet.Startup;
#endif

namespace SampleFunctionalTests;

public sealed class SampleApplication : WebApplicationFactory<SampleEntry>
{
    public const string Tenant = "11111111-1111-1111-1111-111111111111";
    public const string ClientId = "22222222-2222-2222-2222-222222222222";
    public const string UserId = "33333333-3333-3333-3333-333333333333";
    public const string AdminGroup = "44444444-4444-4444-4444-444444444444";
    public const string MemberGroup = "55555555-5555-5555-5555-555555555555";
    public const string DisplayName = "functional@example.invalid";
    public const string Issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0";
    private readonly RSA rsa = RSA.Create(2048);
    private readonly ExternalNetworkStub network = new();
    private HttpClient? externalHttp;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var project = typeof(SampleApplication).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "SampleProject").Value!;
        builder.UseContentRoot(Path.GetDirectoryName(project)!);
        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
            ["AzureAd:TenantId"] = Tenant,
            ["AzureAd:ClientId"] = ClientId,
            ["AzureAd:ClientSecret"] = "synthetic-functional-test-only",
            ["AzureAd:CallbackPath"] = "/signin-oidc",
            ["AzureAd:AllowedTenants:0"] = Tenant,
            ["DownstreamApi:BaseUrl"] = "https://graph.microsoft.com/v1.0",
            ["DownstreamApi:Scopes"] =
#if FUNCTIONAL_API_ANYORG
                "User.Read.All",
#else
                "User.Read",
#endif
            ["GraphAPI:BaseUrl"] = "https://graph.microsoft.com/v1.0",
            ["GraphAPI:Scopes"] = "User.Read",
            ["Groups:GroupAdmin"] = AdminGroup,
            ["Groups:GroupMember"] = MemberGroup,
            ["TodoList:BaseUrl"] = "https://api.example.invalid/",
            ["TodoList:Scopes:0"] = $"api://{ClientId}/ToDoList.ReadWrite",
            ["TodoList:TodoListServiceScope"] = $"api://{ClientId}/ToDoList.ReadWrite",
            ["TodoList:TodoListServiceBaseAddress"] = "https://api.example.invalid/",
            ["TodoList:TodoListServiceAppId"] = ClientId,
            ["RedirectUri"] = "https://localhost/",
            ["TodoList:AdminConsentRedirectApi"] = "https://localhost/"
        }));
        builder.ConfigureTestServices(services =>
        {
            externalHttp = new HttpClient(network);
            services.RemoveAll<IMsalHttpClientFactory>();
            services.AddSingleton<IMsalHttpClientFactory>(new FunctionalMsalHttpClientFactory(externalHttp));
            services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new RejectExternalNetworkFilter(network));
            services.PostConfigureAll<OpenIdConnectOptions>(options =>
            {
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(Metadata());
                options.Backchannel = externalHttp;
                options.MapInboundClaims = false;
                options.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                    issuer == Issuer ? issuer : throw new SecurityTokenInvalidIssuerException("Unexpected synthetic issuer.");
            });
            services.PostConfigureAll<JwtBearerOptions>(options =>
            {
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(Metadata());
                options.BackchannelHttpHandler = new ExternalNetworkStub();
                options.MapInboundClaims = false;
                options.TokenValidationParameters.ValidAudience = ClientId;
                options.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                    issuer == Issuer ? issuer : throw new SecurityTokenInvalidIssuerException("Unexpected synthetic issuer.");
            });
#if FUNCTIONAL_BFF || FUNCTIONAL_GROUPS
            services.RemoveAll<Microsoft.Graph.GraphServiceClient>();
            services.AddSingleton(new Microsoft.Graph.GraphServiceClient(
                externalHttp, new Microsoft.Kiota.Abstractions.Authentication.AnonymousAuthenticationProvider()));
#endif
        });
    }

    private OpenIdConnectConfiguration Metadata()
    {
        var metadata = new OpenIdConnectConfiguration
        {
            Issuer = Issuer,
            AuthorizationEndpoint = "https://identity.example.invalid/authorize",
            TokenEndpoint = "https://identity.example.invalid/token"
        };
        metadata.SigningKeys.Add(new RsaSecurityKey(rsa) { KeyId = "functional-key" });
        return metadata;
    }

    public HttpClient AnonymousClient() => CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = false
    });

    public async Task<HttpClient> CookieClientAsync(params Claim[] additionalClaims)
    {
        var client = CreateClient(new()
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true
        });
        using var challenge = await client.GetAsync(
#if FUNCTIONAL_BFF
            "/api/auth/login"
#else
            "/MicrosoftIdentity/Account/SignIn"
#endif
        );
        var location = challenge.Headers.Location;
        if (challenge.StatusCode != HttpStatusCode.Redirect || location?.Host != "identity.example.invalid")
            throw new InvalidOperationException("The functional sign-in challenge did not reach the synthetic identity boundary.");
        var query = QueryHelpers.ParseQuery(location.Query);
        var nonce = query["nonce"].ToString();
        if (string.IsNullOrEmpty(nonce))
            throw new InvalidOperationException("The functional sign-in challenge omitted its nonce.");
        var clientInfo = Base64UrlEncoder.Encode(JsonSerializer.Serialize(new { uid = UserId, utid = Tenant }));
        network.OAuthResponse = () =>
        {
            var key = new RsaSecurityKey(rsa) { KeyId = "functional-key" };
            var idToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                Issuer, ClientId, Claims().Concat(additionalClaims).Append(new Claim("nonce", nonce)),
                DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
                new SigningCredentials(key, SecurityAlgorithms.RsaSha256)));
            return JsonSerializer.Serialize(new
            {
                token_type = "Bearer", scope = "openid profile offline_access User.Read", expires_in = 300,
                access_token = Token(), id_token = idToken, refresh_token = "synthetic-refresh-token",
                client_info = clientInfo
            });
        };
        using var callback = await client.PostAsync("/signin-oidc", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = "synthetic-authorization-code", ["state"] = query["state"].ToString(),
            ["client_info"] = clientInfo
        }));
        if (callback.StatusCode != HttpStatusCode.Redirect)
            throw new InvalidOperationException($"Synthetic OIDC callback failed with HTTP {(int)callback.StatusCode}: {await callback.Content.ReadAsStringAsync()}");
        return client;
    }

    public string Token(string scope = "ToDoList.ReadWrite", string user = UserId, bool invalidSignature = false)
    {
        using var otherRsa = invalidSignature ? RSA.Create(2048) : null;
        var key = new RsaSecurityKey(otherRsa ?? rsa) { KeyId = "functional-key" };
        var claims = Claims(user).Append(new Claim("scp", scope));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            Issuer, ClientId, claims, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256)));
    }

    private static IEnumerable<Claim> Claims(string user = UserId) =>
    [
        new("sub", user), new("oid", user), new("tid", Tenant), new("name", DisplayName),
        new("preferred_username", "functional@example.invalid"), new("ver", "2.0")
    ];

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            externalHttp?.Dispose();
            rsa.Dispose();
        }
    }
}

internal sealed class ExternalNetworkStub : HttpMessageHandler
{
    public Func<string>? OAuthResponse { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("External request URI is missing.");
        if (request.Method == HttpMethod.Get && uri.Host == "login.microsoftonline.com" &&
            uri.AbsolutePath.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
            return Json(JsonSerializer.Serialize(new
            {
                issuer = SampleApplication.Issuer, authorization_endpoint = "https://identity.example.invalid/authorize",
                token_endpoint = "https://identity.example.invalid/token", jwks_uri = "https://identity.example.invalid/keys"
            }));
        if (request.Method == HttpMethod.Get && uri.Host == "login.microsoftonline.com" && uri.AbsolutePath == "/common/discovery/instance")
            return Json(JsonSerializer.Serialize(new
            {
                tenant_discovery_endpoint = $"{SampleApplication.Issuer}/.well-known/openid-configuration",
                metadata = new[] { new { preferred_network = "login.microsoftonline.com", preferred_cache = "login.microsoftonline.com",
                    aliases = new[] { "login.microsoftonline.com", "login.windows.net", "sts.windows.net" } } }
            }));
        if (request.Method == HttpMethod.Post &&
            (uri.AbsoluteUri == "https://identity.example.invalid/token" ||
             uri.AbsoluteUri == $"https://login.microsoftonline.com/{SampleApplication.Tenant}/oauth2/v2.0/token"))
            return Json(OAuthResponse?.Invoke() ?? throw new InvalidOperationException("No synthetic OAuth response was configured."));
        if (request.Method == HttpMethod.Get && request.RequestUri?.GetLeftPart(UriPartial.Path) == "https://graph.microsoft.com/v1.0/me")
            return Json($$"""{"@odata.context":"https://graph.microsoft.com/v1.0/$metadata#users/$entity","id":"{{SampleApplication.UserId}}","displayName":"{{SampleApplication.DisplayName}}","userPrincipalName":"functional@example.invalid"}""");
        throw new InvalidOperationException($"Unexpected external network request in functional test: {request.Method} {request.RequestUri?.GetLeftPart(UriPartial.Path)}.");
    }

    private static Task<HttpResponseMessage> Json(string json) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    });
}

internal sealed class FunctionalMsalHttpClientFactory(HttpClient client) : IMsalHttpClientFactory
{
    public HttpClient GetHttpClient() => client;
}

internal sealed class RejectExternalNetworkFilter(ExternalNetworkStub network) : IHttpMessageHandlerBuilderFilter
{
    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
    {
        next(builder);
        builder.PrimaryHandler.Dispose();
        builder.PrimaryHandler = new ExternalNetworkStub
        {
            OAuthResponse = () => network.OAuthResponse?.Invoke() ??
                throw new InvalidOperationException("No synthetic OAuth response was configured.")
        };
    };
}
