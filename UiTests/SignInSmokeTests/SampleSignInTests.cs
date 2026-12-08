using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;
using Xunit.Sdk;

namespace SignInSmokeTests;

public class SampleSignInTests
{
    private const string SampleUrl = "https://localhost:44321";
    private const string ApiUrl = "https://localhost:44351";

    internal static bool IsTrustedLoginOrigin(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.Host == "login.microsoftonline.com" &&
        uri.Port == 443 && uri.UserInfo.Length == 0;

    [Theory]
    [Trait("Category", "Offline")]
    [InlineData("https://login.microsoftonline.com/common/login", true)]
    [InlineData("http://login.microsoftonline.com/common/login", false)]
    [InlineData("https://login.microsoftonline.com.example.invalid/login", false)]
    [InlineData("https://login.microsoftonline.com@evil.example.invalid/login", false)]
    [InlineData("https://login.microsoftonline.com:8443/login", false)]
    [InlineData("https://localhost:44321/", false)]
    public void CredentialsAreRestrictedToTheExpectedHttpsOrigin(string url, bool expected) =>
        Assert.Equal(expected, IsTrustedLoginOrigin(url));

    internal static string DescribeAuthenticationFailure(string visibleText)
    {
        var code = Regex.Match(visibleText, @"\bAADSTS[0-9]{5,9}\b");
        if (code.Success)
            return $"Authentication failed with {code.Value}; page contents are withheld.";
        if (visibleText.Contains("More information required", StringComparison.OrdinalIgnoreCase) ||
            visibleText.Contains("Keep your account secure", StringComparison.OrdinalIgnoreCase) ||
            visibleText.Contains("Approve sign in request", StringComparison.OrdinalIgnoreCase) ||
            visibleText.Contains("Verify your identity", StringComparison.OrdinalIgnoreCase))
            return "Entra requires security-information registration or additional verification; it is not bypassed.";
        if (visibleText.Contains("password is incorrect", StringComparison.OrdinalIgnoreCase) ||
            visibleText.Contains("incorrect password", StringComparison.OrdinalIgnoreCase))
            return "Entra rejected the test-user password; page contents are withheld.";
        return "Authentication did not complete; check the dedicated user's approved sign-in policy and app configuration.";
    }

    [Theory]
    [Trait("Category", "Offline")]
    [InlineData("AADSTS50079: synthetic-user synthetic-password synthetic-token", "Authentication failed with AADSTS50079; page contents are withheld.")]
    [InlineData("More information required synthetic-user synthetic-password synthetic-token", "Entra requires security-information registration or additional verification; it is not bypassed.")]
    public void AuthenticationDiagnosticsDoNotEchoPageContents(string visibleText, string expected) =>
        Assert.Equal(expected, DescribeAuthenticationFailure(visibleText));

    [Theory]
    [Trait("Category", "Offline")]
    [InlineData("synthetic-user synthetic-password AADSTS65001 synthetic-token", "AADSTS65001")]
    [InlineData("Microsoft.Graph.Models.ODataErrors.ODataError: synthetic-user synthetic-password synthetic-token", "ODataError")]
    public void ApplicationDiagnosticsOnlyExposeAllowlistedClassifications(string line, string expected) =>
        Assert.Equal(expected, string.Join(", ", ClassifyApplicationOutput(line)));

    [Theory]
    [Trait("Category", "Live")]
    [InlineData("oidc", "WebApp-OpenIDConnect-DotNet.dll", "oidc", null)]
    [InlineData("graph", "CallMSGraph.dll", "graph", null)]
    [InlineData("todo-myorg", "TodoListClient.dll", "todo-myorg", "api-myorg")]
    [InlineData("todo-anyorg", "ToDoListClient.dll", "todo-anyorg", "api-anyorg")]
    [InlineData("roles", "WebApp-OpenIDConnect-DotNet.dll", "roles", null)]
    [InlineData("groups", "WebApp-OpenIDConnect-DotNet.dll", "groups-admin", null)]
    [InlineData("groups", "WebApp-OpenIDConnect-DotNet.dll", "groups-member", null)]
    [InlineData("multi-api", "WebApp-OpenIDConnect-DotNet.dll", "multi-api", null)]
    [InlineData("hybrid", "2-5-HybridFlow.dll", "hybrid", null)]
    [InlineData("bff", "CallGraphBFF.dll", "bff", null)]
    public async Task RealUser_CertificateBackedSignIn(string sampleDirectory, string assemblyName, string scenario, string? apiDirectory)
    {
        if (Environment.GetEnvironmentVariable("E2E_ALLOW_LIVE") != "true")
            throw new XunitException("Live tests require explicit pipeline opt-in; they are not skipped as success.");

        var userName = Required("E2E_USER_NAME");
        var password = Required("E2E_USER_PASSWORD");
        var stage = "starting the sample";
        using var api = apiDirectory is null ? null : StartSample(apiDirectory,
            apiDirectory == "api-myorg" ? "TodoListService.dll" : "ToDoListService.dll", scenario, isApi: true);
        using var sample = StartSample(sampleDirectory, assemblyName, scenario);
        try
        {
            stage = "waiting for sample readiness";
            using var readinessHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(2)
            };
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            if (api is not null)
            {
                await WaitForReadyAsync(api, readinessHttp, ApiUrl + "/api/TodoList", HttpStatusCode.Unauthorized);
                using var rejected = await http.GetAsync(ApiUrl + "/api/TodoList");
                Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            }
            await WaitForReadyAsync(sample, readinessHttp, SampleUrl +
                (scenario == "bff" ? "/api/auth/account" : "/Home/Error"), HttpStatusCode.OK);
            var entry = scenario switch
            {
                "bff" => "/api/auth/login",
                "hybrid" => "/Home/Profile",
                "todo-anyorg" => "/TodoList",
                _ => "/"
            };
            stage = "requesting the anonymous authentication challenge";
            using var anonymous = await http.GetAsync(SampleUrl + entry);
            Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
            Assert.True(IsTrustedLoginOrigin(anonymous.Headers.Location?.AbsoluteUri ?? ""),
                "The protected page must challenge to the expected Entra HTTPS origin.");

            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
            await using var context = await browser.NewContextAsync(new() { Locale = "en-US" });
            var page = await context.NewPageAsync();
            page.SetDefaultTimeout(30000);
            stage = "opening the Entra sign-in page";
            await page.GotoAsync(SampleUrl + entry);
            await page.WaitForURLAsync(IsTrustedLoginOrigin);

            stage = "submitting the test-user name";
            await page.Locator("input[name='loginfmt']").WaitForAsync();
            Assert.True(IsTrustedLoginOrigin(page.Url), "Refusing to submit credentials outside the expected Entra origin.");
            await page.Locator("input[name='loginfmt']").FillAsync(userName);
            await page.Locator("input[type='submit']").ClickAsync();

            stage = "submitting the test-user password";
            await page.Locator("input[name='passwd']").WaitForAsync();
            Assert.True(IsTrustedLoginOrigin(page.Url), "Refusing to submit credentials outside the expected Entra origin.");
            await page.Locator("input[name='passwd']").FillAsync(password);
            await page.Locator("input[type='submit']").ClickAsync();

            stage = "waiting for the authenticated callback; consent, MFA and federation prompts are not bypassed";
            var authenticated = false;
            for (var attempt = 0; attempt < 60; attempt++)
            {
                if (Uri.TryCreate(page.Url, UriKind.Absolute, out var uri) &&
                    uri.GetLeftPart(UriPartial.Authority) == SampleUrl)
                {
                    if (scenario == "bff")
                    {
                        await page.GotoAsync(SampleUrl + "/api/auth/account");
                        using var account = JsonDocument.Parse(await page.Locator("body").InnerTextAsync());
                        authenticated = account.RootElement.GetProperty("isAuthenticated").GetBoolean();
                    }
                    else
                        authenticated = await page.GetByRole(AriaRole.Link, new() { NameRegex = new(@"^Sign out$", RegexOptions.IgnoreCase) }).IsVisibleAsync();
                    if (authenticated) break;
                }
                if (IsTrustedLoginOrigin(page.Url))
                {
                    var no = page.GetByRole(AriaRole.Button, new() { Name = "No", Exact = true });
                    if (await no.IsVisibleAsync())
                        await no.ClickAsync();
                }
                await Task.Delay(1000);
            }
            if (!authenticated)
            {
                if (IsTrustedLoginOrigin(page.Url))
                    throw new XunitException("Entra sign-in page: " +
                        DescribeAuthenticationFailure(await page.Locator("body").InnerTextAsync()));
                if (Uri.TryCreate(page.Url, UriKind.Absolute, out var callback) &&
                    callback.GetLeftPart(UriPartial.Authority) == SampleUrl)
                    throw new XunitException("Sample callback did not establish the authenticated page: " +
                        DescribeAuthenticationFailure(await page.Locator("body").InnerTextAsync()));
                throw new XunitException("Sign-in left the expected Entra/sample origins; external prompts and policy requirements are not bypassed.");
            }
            if (scenario == "graph")
            {
                stage = "checking the real Microsoft Graph profile response";
                var response = await page.GotoAsync(SampleUrl + "/Home/Profile");
                Assert.True(response?.Status == 200, "The Graph profile endpoint did not return HTTP 200.");
                await Assertions.Expect(page.GetByRole(AriaRole.Heading, new()
                {
                    Name = "Signed-in user's Profile", Exact = true
                })).ToBeVisibleAsync();
                var upn = await page.GetByRole(AriaRole.Row)
                    .Filter(new() { HasText = "UserPrincipalName" }).Locator("th").Nth(1).InnerTextAsync();
                Assert.True(string.Equals(upn.Trim(), userName, StringComparison.OrdinalIgnoreCase),
                    "Microsoft Graph returned a profile for an unexpected user.");
                var id = await page.Locator("tr")
                    .Filter(new() { Has = page.Locator("th").Filter(new() { HasTextRegex = new(@"^\s*ID\s*$") }) })
                    .Locator("th").Nth(1).InnerTextAsync();
                Assert.True(Guid.TryParse(id.Trim(), out var objectId) && objectId != Guid.Empty,
                    "Microsoft Graph did not return a valid user object ID.");
            }
            else if (scenario == "oidc")
            {
                stage = "checking the protected sample content";
                await Assertions.Expect(page.GetByRole(AriaRole.Heading, new()
                {
                    Name = "ASP.NET Core web app signing-in users in your organization"
                })).ToBeVisibleAsync();
            }
            else if (scenario.StartsWith("todo-", StringComparison.Ordinal))
            {
                stage = "checking real delegated API CRUD" + (scenario == "todo-anyorg" ? " and Graph OBO" : "");
                await VerifyTodoAsync(page, scenario == "todo-anyorg", userName, api!);
            }
            else if (scenario == "roles")
            {
                stage = "checking the real app-role claim, allowed Graph directory read and denied DirectoryViewers policy";
                Assert.True(await page.Locator("tr").Filter(new() { HasTextRegex = new(@"roles\s+UserReaders") }).CountAsync() > 0,
                    "The real identity token did not contain the assigned UserReaders app role.");
                var response = await page.GotoAsync(SampleUrl + "/Home/Users");
                Assert.True(response?.Status == 200, "The app-role-protected Graph directory endpoint did not return HTTP 200.");
                await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Users in your tenant", Exact = true })).ToBeVisibleAsync();
                Assert.True(await page.Locator("table tr").CountAsync() > 1, "The live Graph directory result was empty.");
                await AssertAccessDeniedAsync(context, "/Account/Groups");
            }
            else if (scenario.StartsWith("groups-", StringComparison.Ordinal))
            {
                stage = "checking real security-group claims and authorization policy";
                Assert.True(await page.Locator("tr").Filter(new() { HasText = Required("E2E_ADMIN_GROUP_ID") }).CountAsync() > 0,
                    "The assigned isolated security group was absent from the real identity token.");
                if (scenario == "groups-admin")
                {
                    var response = await page.GotoAsync(SampleUrl + "/Admin");
                    Assert.True(response?.Status == 200, "The real admin-group member was denied access.");
                }
                else
                    await AssertAccessDeniedAsync(context, "/Admin");
            }
            else if (scenario == "bff")
            {
                stage = "checking BFF cookie validation and the real Graph profile";
                using var rejected = await http.GetAsync(SampleUrl + "/api/profile");
                Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
                var response = await page.GotoAsync(SampleUrl + "/api/profile");
                Assert.True(response?.Status == 200, "The authenticated BFF Graph endpoint did not return HTTP 200.");
                using var profile = JsonDocument.Parse(await page.Locator("body").InnerTextAsync());
                Assert.True(Guid.TryParse(profile.RootElement.GetProperty("id").GetString(), out var id) && id != Guid.Empty,
                    "The BFF Graph profile did not contain a valid object ID.");
                Assert.True(string.Equals(profile.RootElement.GetProperty("userPrincipalName").GetString(), userName, StringComparison.OrdinalIgnoreCase),
                    "The BFF Graph profile did not match the dedicated test user.");
            }
            else if (scenario == "multi-api")
            {
                stage = "checking the multi-API sample's real Graph REST profile";
                var response = await page.GotoAsync(SampleUrl + "/Home/Profile");
                Assert.True(response?.Status == 200, "The multi-API Graph profile endpoint did not return HTTP 200.");
                var upn = await page.Locator("tr")
                    .Filter(new() { Has = page.Locator("td").Filter(new() { HasTextRegex = new(@"^\s*userPrincipalName\s*$") }) })
                    .Locator("td").Nth(1).InnerTextAsync();
                Assert.True(string.Equals(upn.Trim(), userName, StringComparison.OrdinalIgnoreCase),
                    "The multi-API Graph profile did not match the dedicated test user.");
            }
            else
            {
                stage = "checking the authenticated server-rendered sample page";
                var response = await page.GotoAsync(SampleUrl + (scenario == "hybrid" ? "/Home/Profile" : "/"));
                Assert.True(response?.Status == 200, "The authenticated sample endpoint did not return HTTP 200.");
                await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { NameRegex = new(@"^Sign out$", RegexOptions.IgnoreCase) })).ToBeVisibleAsync();
            }
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            // Playwright action logs may include filled credentials; never attach the original exception.
            var classification = ex is TimeoutException ? "TimeoutException" : "PlaywrightException";
            throw new XunitException($"Browser failure ({classification}) while {stage}. Browser logs, pages, screenshots and traces are withheld to protect credentials and tokens.");
        }
    }

    private static string Required(string name) =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))
            ? Environment.GetEnvironmentVariable(name)!
            : throw new XunitException($"Required setting {name} is missing.");

    private static RunningSample StartSample(string directory, string assembly, string scenario, bool isApi = false)
    {
        var dll = Path.Combine(Required("E2E_SAMPLE_ROOT"), directory, assembly);
        Assert.True(File.Exists(dll), "A selected sample assembly is missing from the pipeline artifact.");
        var url = isApi ? ApiUrl : SampleUrl;
        var tenant = Required("E2E_TENANT_ID");
        var apiId = Required("E2E_API_CLIENT_ID");
        var groupAdmin = Required("E2E_ADMIN_GROUP_ID");
        var groupMember = Required("E2E_MEMBER_GROUP_ID");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(dll);
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("E2E_", StringComparison.Ordinal)).ToArray())
            start.Environment.Remove(key);
        var values = new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development", ["ASPNETCORE_URLS"] = url,
            [$"Kestrel__Endpoints__{(directory == "api-myorg" ? "Http" : "Https")}__Url"] = url,
            ["Kestrel__Certificates__Default__Path"] = Required("E2E_HTTPS_PFX_PATH"),
            ["Kestrel__Certificates__Default__Password"] = Required("E2E_HTTPS_PFX_PASSWORD"),
            ["AzureAd__Instance"] = "https://login.microsoftonline.com/", ["AzureAd__TenantId"] = tenant,
            ["AzureAd__ClientId"] = isApi ? apiId : Required("E2E_CLIENT_ID"),
            ["AzureAd__ClientSecret"] = "", ["AzureAd__CallbackPath"] = "/signin-oidc",
            ["AzureAd__AllowedTenants__0"] = tenant,
            ["AzureAd__ClientCredentials__0__SourceType"] = "StoreWithThumbprint",
            ["AzureAd__ClientCredentials__0__ClientSecret"] = "",
            ["AzureAd__ClientCredentials__0__CertificateStorePath"] = "CurrentUser/My",
            ["AzureAd__ClientCredentials__0__CertificateThumbprint"] = Required("E2E_CERTIFICATE_THUMBPRINT"),
            ["DownstreamApi__BaseUrl"] = "https://graph.microsoft.com/v1.0",
            ["DownstreamApi__GraphApiUrl"] = "https://graph.microsoft.com/v1.0",
            ["DownstreamApi__Scopes"] = isApi ? "User.Read.All" : scenario == "roles" ? "User.Read User.ReadBasic.All" : "User.Read",
            ["GraphAPI__BaseUrl"] = "https://graph.microsoft.com/v1.0", ["GraphAPI__Scopes"] = "User.Read",
            ["GraphApiUrl"] = "https://graph.microsoft.com",
            ["TodoList__Scopes__0"] = $"api://{apiId}/ToDoList.ReadWrite",
            ["TodoList__Scopes__1"] = $"api://{apiId}/ToDoList.Read",
            ["TodoList__BaseUrl"] = ApiUrl + "/", ["TodoList__RelativePath"] = "api/todolist",
            ["TodoList__TodoListServiceAppId"] = apiId,
            ["TodoList__TodoListServiceScope"] = $"api://{apiId}/ToDoList.ReadWrite",
            ["TodoList__TodoListBaseAddress"] = ApiUrl + "/",
            ["TodoList__AdminConsentRedirectApi"] = ApiUrl + "/api/Home",
            ["RedirectUri"] = SampleUrl + "/",
            ["Groups__GroupAdmin"] = scenario == "groups-member" ? groupMember : groupAdmin,
            ["Groups__GroupMember"] = scenario == "groups-member" ? groupAdmin : groupMember,
            ["AzureAd__Groups__GroupAdmin"] = groupAdmin, ["AzureAd__Groups__GroupMember"] = groupMember,
            ["Logging__LogLevel__Default"] = "Warning"
        };
        foreach (var value in values) start.Environment[value.Key] = value.Value;
        return new RunningSample(start);
    }

    private static async Task WaitForReadyAsync(RunningSample sample, HttpClient http, string url, HttpStatusCode expected)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (sample.Process.HasExited)
                throw new XunitException($"Sample exited during startup with code {sample.Process.ExitCode}; classified diagnostics: {sample.Diagnostics}. Raw application output is withheld.");
            try
            {
                using var response = await http.GetAsync(url);
                if (response.StatusCode == expected) return;
            }
            catch (HttpRequestException) when (!sample.Process.HasExited) { }
            catch (TaskCanceledException) when (!sample.Process.HasExited) { }
            await Task.Delay(1000);
        }
        throw new XunitException("Sample did not become ready within the bounded startup window.");
    }

    private static async Task AssertAccessDeniedAsync(IBrowserContext context, string path)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        try
        {
            foreach (var cookie in await context.CookiesAsync())
            {
                if (cookie.Domain == "localhost" && cookie.Secure)
                    handler.CookieContainer.Add(new Uri(SampleUrl), new System.Net.Cookie(cookie.Name, cookie.Value, cookie.Path)
                    {
                        Secure = true, HttpOnly = cookie.HttpOnly
                    });
            }
        }
        catch (CookieException) { throw new XunitException("The secure sample cookies could not be transferred; cookie contents are withheld."); }
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        using var response = await http.GetAsync(SampleUrl + path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var denied = response.Headers.Location;
        if (denied is not null && !denied.IsAbsoluteUri) denied = new Uri(new Uri(SampleUrl), denied);
        Assert.True(denied is not null && denied.GetLeftPart(UriPartial.Authority) == SampleUrl &&
            denied.AbsolutePath.Contains("AccessDenied", StringComparison.Ordinal),
            "The authenticated request did not reach the application's access-denied boundary.");
    }

    private static async Task VerifyTodoAsync(IPage page, bool anyOrg, string userName, RunningSample api)
    {
        var title = "live-e2e-" + Guid.NewGuid().ToString("N");
        var updated = title + "-updated";
        var listed = await page.GotoAsync(SampleUrl + "/TodoList");
        Assert.True(listed?.Status == 200, "The real delegated Todo API read did not return HTTP 200.");
        var response = await page.GotoAsync(SampleUrl + "/TodoList/Create");
        Assert.True(response?.Status == 200,
            $"The real Todo create flow did not return HTTP 200 (actual {response?.Status}); classified API diagnostics: {api.Diagnostics}.");
        await page.Locator("#Title").FillAsync(title);
        if (anyOrg)
            await page.Locator("#AssignedTo").SelectOptionAsync(new SelectOptionValue { Label = userName });
        await page.GetByRole(AriaRole.Button, new() { Name = "Create", Exact = true }).ClickAsync();
        var row = page.Locator("tr").Filter(new() { HasText = title })
            .Filter(new() { Has = page.GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true }) });
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await row.GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true }).ClickAsync();
        await page.Locator("#Title").FillAsync(updated);
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        row = page.Locator("tr").Filter(new() { HasText = updated })
            .Filter(new() { Has = page.GetByRole(AriaRole.Link, new() { Name = "Delete", Exact = true }) });
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await row.GetByRole(AriaRole.Link, new() { Name = "Delete", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("tr").Filter(new() { HasText = updated })).ToHaveCountAsync(0);
    }

    private static IEnumerable<string> ClassifyApplicationOutput(string line)
    {
        foreach (Match code in Regex.Matches(line, @"\b(?:AADSTS[0-9]{5,9}|ID[WX][0-9]{4,8})\b"))
            yield return code.Value;
        foreach (var classification in new[]
        {
            "ODataError", "MsalServiceException", "MsalUiRequiredException", "MicrosoftIdentityWebChallengeUserException",
            "HttpRequestException", "InvalidOperationException", "AddressInUseException",
            "Insufficient privileges", "Unsupported query", "Authorization_RequestDenied", "Forbidden", "Unauthorized"
        })
            if (line.Contains(classification, StringComparison.OrdinalIgnoreCase))
                yield return classification;
    }

    private sealed class RunningSample : IDisposable
    {
        public Process Process { get; }
        private readonly ConcurrentDictionary<string, byte> diagnostics = new();
        public string Diagnostics => diagnostics.IsEmpty ? "none" : string.Join(", ", diagnostics.Keys.Order(StringComparer.Ordinal));
        public RunningSample(ProcessStartInfo start)
        {
            Process = System.Diagnostics.Process.Start(start) ?? throw new XunitException("The sample process could not be started.");
            Process.OutputDataReceived += (_, args) => Record(args.Data);
            Process.ErrorDataReceived += (_, args) => Record(args.Data);
            Process.BeginOutputReadLine();
            Process.BeginErrorReadLine();
        }

        private void Record(string? line)
        {
            if (line is null) return;
            foreach (var classification in ClassifyApplicationOutput(line))
                diagnostics.TryAdd(classification, 0);
        }

        public void Dispose()
        {
            try
            {
                if (!Process.HasExited) Process.Kill(entireProcessTree: true);
                if (!Process.WaitForExit(10000)) throw new XunitException("The session-owned sample process did not exit after termination.");
            }
            finally { Process.Dispose(); }
        }
    }
}
