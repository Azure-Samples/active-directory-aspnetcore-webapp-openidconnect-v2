using Microsoft.Playwright;
using Xunit;
using Xunit.Sdk;

namespace SignInSmokeTests;

[Trait("Category", "BrowserRegression")]
public class SignInPageTests(SignInBrowser browser) : IClassFixture<SignInBrowser>
{
    private const string Login = "https://login.microsoftonline.com/test";
    private const string Sample = "https://localhost:44321";
    private const string Sensitive = "synthetic-password-and-token-must-not-be-logged";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedKmsiControlAndCallbackCompleteWithoutRepeatedSubmission(bool bff)
    {
        await using var context = await browser.Instance.NewContextAsync();
        var declines = 0;
        var callbackCompleted = false;
        var accountRequests = 0;
        await context.RouteAsync("**/*", async route =>
        {
            var url = route.Request.Url;
            var html = url switch
            {
                Login => """
                    <h1>Stay signed in?</h1>
                    <script>setTimeout(() => {
                        document.body.insertAdjacentHTML('beforeend',
                            `<input type="button" value="No" onclick="location.href='https://localhost:44321/signin-oidc'">`);
                    }, 200);</script>
                    """,
                Sample + "/signin-oidc" => """
                    <script>setTimeout(() => location.href = '/', 300);</script>
                    """,
                Sample + "/" => "<a href='/signout'>Sign out</a>",
                Sample + "/api/auth/account" => """{"isAuthenticated":true}""",
                _ => throw new XunitException("Unexpected synthetic request.")
            };
            if (url == Sample + "/signin-oidc") declines++;
            if (url == Sample + "/") callbackCompleted = true;
            if (url == Sample + "/api/auth/account")
            {
                Assert.True(callbackCompleted, "The account check interrupted the callback.");
                accountRequests++;
            }
            await route.FulfillAsync(new() { ContentType = "text/html", Body = html });
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync(Login);

        await SignInPage.CompleteAsync(page, bff, timeout: 5000);

        Assert.Equal(1, declines);
        Assert.True(callbackCompleted);
        Assert.Equal(bff ? 1 : 0, accountRequests);
    }

    [Theory]
    [InlineData("Permissions requested", "consent")]
    [InlineData("Verify your identity", "verification")]
    [InlineData("Your password is incorrect", "password")]
    [InlineData("AADSTS65001", "AADSTS65001")]
    public async Task BlockingPromptIsClassifiedWithoutClickingOrLeakingPageContents(string prompt, string classification)
    {
        await using var context = await browser.Instance.NewContextAsync();
        await context.RouteAsync("**/*", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = $"<h1>{prompt}</h1><p>{Sensitive}</p><button onclick=\"this.textContent='clicked'\">No</button>"
        }));
        var page = await context.NewPageAsync();
        await page.GotoAsync(Login);

        var failure = await Assert.ThrowsAsync<XunitException>(() => SignInPage.CompleteAsync(page, timeout: 3000));

        Assert.Contains(classification, failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Sensitive, failure.Message);
        Assert.Equal("No", await page.GetByRole(AriaRole.Button).InnerTextAsync());
    }

    [Fact]
    public async Task UnrelatedNoButtonIsNotClickedAndTimeoutDescribesThePasswordForm()
    {
        await using var context = await browser.Instance.NewContextAsync();
        await context.RouteAsync("**/*", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = $"<input name='passwd' value='{Sensitive}'><button onclick=\"this.textContent='clicked'\">No</button>"
        }));
        var page = await context.NewPageAsync();
        await page.GotoAsync(Login);

        var failure = await Assert.ThrowsAsync<XunitException>(() => SignInPage.CompleteAsync(page, timeout: 500));

        Assert.Contains("password form", failure.Message);
        Assert.DoesNotContain(Sensitive, failure.Message);
        Assert.Equal("No", await page.GetByRole(AriaRole.Button).InnerTextAsync());
    }

    [Fact]
    public async Task KmsiOnAnUntrustedOriginIsNeverClicked()
    {
        await using var context = await browser.Instance.NewContextAsync();
        await context.RouteAsync("**/*", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = "<h1>Stay signed in?</h1><button onclick=\"this.textContent='clicked'\">No</button>"
        }));
        var page = await context.NewPageAsync();
        await page.GotoAsync("https://login.microsoftonline.com.example.invalid/");

        var failure = await Assert.ThrowsAsync<XunitException>(() => SignInPage.CompleteAsync(page, timeout: 3000));

        Assert.Contains("origins", failure.Message);
        Assert.Equal("No", await page.GetByRole(AriaRole.Button).InnerTextAsync());
    }
}

public sealed class SignInBrowser : IAsyncLifetime
{
    private IPlaywright playwright = null!;
    public IBrowser Instance { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        playwright = await Playwright.CreateAsync();
        Instance = await playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    public async Task DisposeAsync()
    {
        if (Instance is not null) await Instance.DisposeAsync();
        playwright?.Dispose();
    }
}
