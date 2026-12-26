using System.Net;

namespace FieldDesk.Tests;

/// <summary>The API serves the web app, but only at the app's own addresses. No request here needs the database.</summary>
public sealed class WebAppTests(PostgresFixture postgres) : IDisposable
{
    private const string Page = "<!doctype html><title>FieldDesk</title>";

    private readonly DirectoryInfo _webRoot = CreateWebRoot();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/")]
    [InlineData("/?status=NeedsYou&page=2")]
    [InlineData("/inbox/0196f0a0-0000-7000-8000-000000000001")]
    public async Task The_apps_own_pages_return_the_app(string url)
    {
        await using var api = CreateApi(_webRoot.FullName);
        using var response = await api.CreateClient().GetAsync(url, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Page, await response.Content.ReadAsStringAsync(Cancel));
        // Otherwise a browser could keep an old page after an update.
        Assert.True(response.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task The_apps_files_are_served()
    {
        await using var api = CreateApi(_webRoot.FullName);
        using var response = await api.CreateClient().GetAsync("/assets/index-1.js", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/unknown")]
    [InlineData("/tickets/not-a-guid")]
    [InlineData("/tickets/0196f0a0-0000-7000-8000-000000000001/unknown")]
    [InlineData("/inbox")]
    [InlineData("/inbox/1/more")]
    [InlineData("/assets/missing.js")]
    public async Task Any_other_unknown_path_returns_a_404_problem(string url)
    {
        await using var api = CreateApi(_webRoot.FullName);
        using var response = await api.CreateClient().GetAsync(url, Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Without_a_built_app_its_pages_are_a_404_problem()
    {
        await using var api = CreateApi(Path.Combine(_webRoot.FullName, "missing"));
        using var response = await api.CreateClient().GetAsync("/", Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    public void Dispose() => _webRoot.Delete(recursive: true);

    // The database is never created. The API starts without it and only logs that.
    private ApiFactory CreateApi(string webRoot) => new(postgres.NewDatabase(), webRoot: webRoot);

    private static DirectoryInfo CreateWebRoot()
    {
        var root = Directory.CreateTempSubdirectory("fielddesk-web-");
        File.WriteAllText(Path.Combine(root.FullName, "index.html"), Page);
        var assets = root.CreateSubdirectory("assets");
        File.WriteAllText(Path.Combine(assets.FullName, "index-1.js"), "1;");
        return root;
    }
}
