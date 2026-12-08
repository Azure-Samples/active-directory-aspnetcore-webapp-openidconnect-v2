#if FUNCTIONAL_API_MYORG || FUNCTIONAL_API_ANYORG
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
#if FUNCTIONAL_API_ANYORG
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;
#endif

namespace SampleFunctionalTests;

public class ApiFunctionalTests(SampleApplication application) : IClassFixture<SampleApplication>
{
    private const string Route = "/api/TodoList";

    private HttpClient Client(string scope = "ToDoList.ReadWrite", string user = SampleApplication.UserId, bool invalidSignature = false)
    {
        var client = application.AnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", application.Token(scope, user, invalidSignature));
        return client;
    }

    [Fact]
    public async Task AnonymousRequestsAreRejected()
    {
        using var client = application.AnonymousClient();
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

#if FUNCTIONAL_API_ANYORG
    [Fact]
    public void GraphOboUsesConfiguredScopesInsteadOfDefaultProfileScope()
    {
        var options = application.Services.GetRequiredService<IOptions<GraphServiceClientOptions>>().Value;
        Assert.Equal(new[] { "User.Read.All" }, options.Scopes);
    }
#endif

    [Fact]
    public async Task InvalidSignatureIsRejected()
    {
        using var client = Client(invalidSignature: true);
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task IncorrectScopeIsRejected()
    {
        using var client = Client("Unrelated.Read");
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ReadScopeCannotWrite()
    {
        using var client = Client("ToDoList.Read");
        using var response = await client.PostAsJsonAsync(Route, Item("read-only-write"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AuthorizedUserCanCreateReadUpdateAndDelete()
    {
        using var client = Client();
        using var created = await client.PostAsJsonAsync(Route, Item("functional-created"));
#if FUNCTIONAL_API_MYORG
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
#else
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
#endif
        var item = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = item.GetProperty("id").GetInt32();
        try
        {
            using var fetched = await client.GetAsync($"{Route}/{id}");
            Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
            Assert.Equal("functional-created", (await fetched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
            using var readOnly = Client("ToDoList.Read");
            using var listed = await readOnly.GetAsync(Route);
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            Assert.Contains(await listed.Content.ReadFromJsonAsync<JsonElement[]>(), value => value.GetProperty("id").GetInt32() == id);
            using var patched = await client.PatchAsJsonAsync($"{Route}/{id}", Item("functional-updated", id));
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
            Assert.Equal("functional-updated", (await patched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        }
        finally
        {
            using var deleted = await client.DeleteAsync($"{Route}/{id}");
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        }
        using var afterDelete = await client.GetAsync(Route);
        Assert.DoesNotContain(await afterDelete.Content.ReadFromJsonAsync<JsonElement[]>(), value => value.GetProperty("id").GetInt32() == id);
    }

    private static object Item(string title, int id = 0) => new
    {
        id, title, owner = SampleApplication.UserId,
        assignedTo = SampleApplication.DisplayName, assignedby = SampleApplication.DisplayName,
        tenantId = SampleApplication.Tenant
    };
}
#endif
