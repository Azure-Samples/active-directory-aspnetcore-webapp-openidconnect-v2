using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;
using Xunit.Sdk;

namespace SignInSmokeTests;

public class SampleSignInTests
{
    private const string SampleUrl = "https://localhost:44321";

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
    [Trait("Category", "Live")]
    [InlineData("oidc", "WebApp-OpenIDConnect-DotNet.dll", false)]
    [InlineData("graph", "CallMSGraph.dll", true)]
    public async Task RealUser_CertificateBackedSignIn(string sampleDirectory, string assemblyName, bool verifyGraph)
    {
        if (Environment.GetEnvironmentVariable("E2E_ALLOW_LIVE") != "true")
            throw new XunitException("Live tests require explicit pipeline opt-in; they are not skipped as success.");

        static string Required(string name) =>
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))
                ? Environment.GetEnvironmentVariable(name)!
                : throw new XunitException($"Required setting {name} is missing.");

        var sampleDll = Path.Combine(Required("E2E_SAMPLE_ROOT"), sampleDirectory, assemblyName);
        Assert.True(File.Exists(sampleDll), "The selected sample assembly is missing from the pipeline artifact.");
        var tenantId = Required("E2E_TENANT_ID");
        var clientId = Required("E2E_CLIENT_ID");
        var thumbprint = Required("E2E_CERTIFICATE_THUMBPRINT");
        var userName = Required("E2E_USER_NAME");
        var password = Required("E2E_USER_PASSWORD");
        var httpsPath = Required("E2E_HTTPS_PFX_PATH");
        var httpsPassword = Required("E2E_HTTPS_PFX_PASSWORD");
        var stage = "starting the sample";

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(sampleDll)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(sampleDll);
        foreach (var key in startInfo.Environment.Keys.Where(key => key.StartsWith("E2E_", StringComparison.Ordinal)).ToArray())
            startInfo.Environment.Remove(key);
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["ASPNETCORE_URLS"] = SampleUrl;
        startInfo.Environment["Kestrel__Endpoints__Https__Url"] = SampleUrl;
        startInfo.Environment["Kestrel__Certificates__Default__Path"] = httpsPath;
        startInfo.Environment["Kestrel__Certificates__Default__Password"] = httpsPassword;
        startInfo.Environment["AzureAd__Instance"] = "https://login.microsoftonline.com/";
        startInfo.Environment["AzureAd__TenantId"] = tenantId;
        startInfo.Environment["AzureAd__ClientId"] = clientId;
        startInfo.Environment["AzureAd__ClientSecret"] = "";
        startInfo.Environment["AzureAd__CallbackPath"] = "/signin-oidc";
        startInfo.Environment["AzureAd__ClientCredentials__0__SourceType"] = "StoreWithThumbprint";
        startInfo.Environment["AzureAd__ClientCredentials__0__ClientSecret"] = "";
        startInfo.Environment["AzureAd__ClientCredentials__0__CertificateStorePath"] = "CurrentUser/My";
        startInfo.Environment["AzureAd__ClientCredentials__0__CertificateThumbprint"] = thumbprint;
        startInfo.Environment["Logging__LogLevel__Default"] = "Warning";
        if (verifyGraph)
        {
            startInfo.Environment["DownstreamApi__BaseUrl"] = "https://graph.microsoft.com/v1.0";
            startInfo.Environment["DownstreamApi__Scopes"] = "User.Read";
        }

        using var sample = Process.Start(startInfo)
            ?? throw new XunitException("The sample process could not be started.");
        sample.OutputDataReceived += (_, _) => { };
        sample.ErrorDataReceived += (_, _) => { };
        sample.BeginOutputReadLine();
        sample.BeginErrorReadLine();
        try
        {
            stage = "waiting for sample readiness";
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(2)
            };
            var ready = false;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                if (sample.HasExited)
                    throw new XunitException($"Sample exited during startup with code {sample.ExitCode}; application output is withheld to protect authentication data.");
                try
                {
                    using var response = await http.GetAsync(SampleUrl + "/Home/Error");
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        ready = true;
                        break;
                    }
                }
                catch (HttpRequestException) when (!sample.HasExited) { }
                catch (TaskCanceledException) when (!sample.HasExited) { }
                await Task.Delay(1000);
            }
            Assert.True(ready, "Sample did not become ready within the bounded startup window.");
            using var anonymous = await http.GetAsync(SampleUrl + "/");
            Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
            Assert.True(IsTrustedLoginOrigin(anonymous.Headers.Location?.AbsoluteUri ?? ""),
                "The protected page must challenge to the expected Entra HTTPS origin.");

            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
            await using var context = await browser.NewContextAsync(new() { Locale = "en-US" });
            var page = await context.NewPageAsync();
            page.SetDefaultTimeout(30000);
            stage = "opening the Entra sign-in page";
            await page.GotoAsync(SampleUrl);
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
                    uri.GetLeftPart(UriPartial.Authority) == SampleUrl &&
                    await page.GetByRole(AriaRole.Link, new() { Name = "Sign out", Exact = true }).IsVisibleAsync())
                {
                    authenticated = true;
                    break;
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
            if (verifyGraph)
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
            else
            {
                stage = "checking the protected sample content";
                await Assertions.Expect(page.GetByRole(AriaRole.Heading, new()
                {
                    Name = "ASP.NET Core web app signing-in users in your organization"
                })).ToBeVisibleAsync();
            }
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            // Playwright action logs may include filled credentials; never attach the original exception.
            throw new XunitException($"Browser failure while {stage}. Browser logs, pages, screenshots and traces are withheld to protect credentials and tokens.");
        }
        finally
        {
            if (!sample.HasExited)
                sample.Kill(entireProcessTree: true);
            await sample.WaitForExitAsync();
        }
    }
}
