using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit.Sdk;

namespace SignInSmokeTests;

internal static class SignInPage
{
    private const string SampleUrl = "https://localhost:44321";
    private const string StateScript = """
        ({ bff, kmsiSubmitted, accountRequested, describeOnly }) => {
            const url = new URL(location.href);
            const visible = element => element && element.getClientRects().length > 0 &&
                getComputedStyle(element).visibility !== 'hidden';
            const text = document.body?.innerText || '';
            if (url.origin === 'https://localhost:44321' && !url.username && !url.password) {
                if (url.pathname.toLowerCase() === '/signin-oidc' || document.readyState !== 'complete')
                    return describeOnly ? 'callback' : false;
                if (bff) {
                    if (url.pathname === '/api/auth/account') {
                        try {
                            return JSON.parse(text).isAuthenticated === true ? 'authenticated' : 'sample-error';
                        } catch { return 'sample-error'; }
                    }
                    return accountRequested ? 'sample-error' : 'bff-account';
                }
                if ([...document.querySelectorAll('a[href]')].some(link =>
                    visible(link) && /^Sign out$/i.test((link.getAttribute('aria-label') || link.innerText).trim())))
                    return 'authenticated';
                return describeOnly ? 'sample' : false;
            }
            if (url.origin !== 'https://login.microsoftonline.com' || url.username || url.password)
                return 'external';
            const code = text.match(/\bAADSTS[0-9]{5,9}\b/);
            if (code) return code[0];
            if (/More information required|Keep your account secure|Approve sign.?in request|Verify your identity/i.test(text))
                return 'verification';
            if (/Permissions requested|Review permissions|Need admin approval|Approval required/i.test(text))
                return 'consent';
            if (/password is incorrect|incorrect password/i.test(text))
                return 'password-rejected';
            if (/(?:Stay|Keep me) signed in\s*\?/i.test(text)) {
                const no = [...document.querySelectorAll('button, input[type=button], input[type=submit]')]
                    .find(button => visible(button) && !button.disabled &&
                        (button.getAttribute('aria-label') || button.value || button.innerText).trim() === 'No');
                return describeOnly || (no && !kmsiSubmitted) ? 'kmsi' : false;
            }
            if (!describeOnly) return false;
            if (visible(document.querySelector("input[name='passwd']"))) return 'password-form';
            if (visible(document.querySelector("input[name='loginfmt']"))) return 'username-form';
            return 'entra';
        }
        """;

    internal static async Task CompleteAsync(IPage page, bool bff = false, float timeout = 60000)
    {
        var elapsed = Stopwatch.StartNew();
        var kmsiSubmitted = false;
        var accountRequested = false;
        float Remaining() => Math.Max(1, timeout - (float)elapsed.Elapsed.TotalMilliseconds);
        object Arguments(bool describeOnly) => new { bff, kmsiSubmitted, accountRequested, describeOnly };
        try
        {
            while (true)
            {
                await using var handle = await page.WaitForFunctionAsync(StateScript, Arguments(false),
                    new() { Timeout = Remaining(), PollingInterval = 100 });
                var state = await handle.JsonValueAsync<string>();
                if (state == "authenticated") return;
                if (state == "bff-account")
                {
                    accountRequested = true;
                    await page.GotoAsync(SampleUrl + "/api/auth/account", new() { Timeout = Remaining() });
                }
                else if (state == "kmsi")
                {
                    if (!SampleSignInTests.IsTrustedLoginOrigin(page.Url))
                        throw new XunitException(Describe("external"));
                    var no = page.Locator("body").Filter(new()
                    {
                        HasTextRegex = new(@"(?:Stay|Keep me) signed in\s*\?", RegexOptions.IgnoreCase)
                    }).GetByRole(AriaRole.Button, new() { Name = "No", Exact = true });
                    await no.ClickAsync(new() { Timeout = Remaining() });
                    kmsiSubmitted = true;
                }
                else
                    throw new XunitException(Describe(state));
            }
        }
        catch (TimeoutException)
        {
            await using var handle = await page.WaitForFunctionAsync(StateScript, Arguments(true),
                new() { Timeout = 1000 });
            throw new XunitException("Sign-in timed out. " + Describe(await handle.JsonValueAsync<string>()));
        }
    }

    private static string Describe(string state) => state switch
    {
        "kmsi" => "Entra remained at the recognized 'Stay signed in?' prompt.",
        "consent" => "Entra requires user or administrator consent; consent is not bypassed.",
        "verification" => "Entra requires security-information registration or additional verification; it is not bypassed.",
        "password-rejected" => "Entra rejected the test-user password; page contents are withheld.",
        "password-form" => "Entra remained at the password form after submission.",
        "username-form" => "Entra returned to the user-name form after submission.",
        "callback" => "The sample authentication callback did not finish.",
        "sample" or "sample-error" => "The sample did not establish the authenticated page or BFF account.",
        "external" => "Sign-in left the expected Entra/sample origins; external prompts are not bypassed.",
        _ when Regex.IsMatch(state, @"^AADSTS[0-9]{5,9}$") =>
            $"Authentication failed with {state}; page contents are withheld.",
        _ => "Entra sign-in did not reach a recognized authenticated state; page contents are withheld."
    };
}
