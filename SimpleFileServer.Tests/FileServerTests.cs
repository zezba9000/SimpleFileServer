using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace SimpleFileServer.Tests;

public class FileServerTests : IAsyncLifetime
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private readonly HttpClient _client = new();
    private FileServer _server = null!;

    public async Task InitializeAsync()
    {
        var docs = _temp.CreateSubdirectory("Docs");
        var subfolder = docs.CreateSubdirectory("C# & notes");
        docs.CreateSubdirectory("Empty");
        File.WriteAllText(Path.Combine(subfolder.FullName, "100% + café.txt"), "Hello world");
        var other = _temp.CreateSubdirectory("Other/Docs");
        File.WriteAllText(Path.Combine(other.FullName, "other.txt"), "Other root");

        var first = SharedRoot.Create(docs.FullName, [])!;
        Assert.Null(SharedRoot.Create(docs.FullName + Path.DirectorySeparatorChar, [first]));
        var second = SharedRoot.Create(other.FullName, [first])!;
        _server = await FileServer.StartAsync([first, second], IPAddress.Loopback, 0);
        _client.BaseAddress = new Uri(_server.Url);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _server.DisposeAsync();
        _temp.Delete(true);
    }

    [Fact]
    public async Task AllInterfacesBindsWildcardAndAcceptsHostnames()
    {
        await using var server = await FileServer.StartAsync([], address: null, port: 0);
        var binding = new Uri(server.Url);
        Assert.Contains(binding.Host, new[] { "[::]", "0.0.0.0" });

        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{binding.Port}/?format=json");
        request.Headers.Host = $"files.example:{binding.Port}";
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (binding.Host == "[::]")
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"http://[::1]:{binding.Port}/")).StatusCode);
    }

    [Fact]
    public async Task HomeListsOnlySharedRootsWithDistinctNames()
    {
        var home = await _client.GetStringAsync("/");
        Assert.Contains("href=\"/Docs\"", home);
        Assert.Contains("href=\"/Docs%20%282%29\"", home);
        Assert.DoesNotContain(_temp.FullName, home);

        var json = await _client.GetFromJsonAsync<JsonElement>("/?format=json");
        var entries = json.GetProperty("entries");
        Assert.Equal(2, entries.GetArrayLength());
        var second = entries[1];
        Assert.Equal("Docs (2)", second.GetProperty("name").GetString());
        Assert.Equal("Other root", await _client.GetStringAsync(second.GetProperty("url").GetString() + "/other.txt"));
    }

    [Fact]
    public async Task QueryAndBrowserLinksRoundTripSpecialCharacters()
    {
        var html = await _client.GetStringAsync("/Docs");
        Assert.Contains("C# &amp; notes", html);
        Assert.Contains("href=\"/Docs/C%23%20%26%20notes\"", html);
        var json = await _client.GetFromJsonAsync<JsonElement>("/?format=json&path=Docs%2FC%23%20%26%20notes");
        var file = json.GetProperty("entries")[0];
        Assert.Equal("100% + café.txt", file.GetProperty("name").GetString());
        Assert.False(file.GetProperty("isDirectory").GetBoolean());
        Assert.Equal(11, file.GetProperty("size").GetInt64());
        var download = file.GetProperty("downloadUrl").GetString();
        using var response = await _client.GetAsync(download);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("Hello world", await response.Content.ReadAsStringAsync());

        using var request = new HttpRequestMessage(HttpMethod.Get, download);
        request.Headers.Range = new RangeHeaderValue(6, 10);
        using var range = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal("world", await range.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FolderDownloadIncludesNestedFilesAndEmptyDirectories()
    {
        using var response = await _client.GetAsync("/?path=Docs&download=1");
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Docs.zip", response.Content.Headers.ContentDisposition?.ToString());
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        Assert.NotNull(zip.GetEntry("Docs/Empty/"));
        var file = zip.GetEntry("Docs/C# & notes/100% + café.txt");
        Assert.NotNull(file);
        using var reader = new StreamReader(file.Open());
        Assert.Equal("Hello world", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task AgentCanFollowJsonAndDownloadLinksWithoutConstructingPaths()
    {
        var home = await _client.GetFromJsonAsync<JsonElement>("/?format=json");
        var root = home.GetProperty("entries")[0];
        var listing = await _client.GetFromJsonAsync<JsonElement>(root.GetProperty("jsonUrl").GetString());
        var folder = listing.GetProperty("entries")[0];
        var link = folder.GetProperty("downloadUrl").GetString();
        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, link));
        Assert.Equal("application/zip", head.Content.Headers.ContentType?.MediaType);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        using var zip = new ZipArchive(new MemoryStream(await _client.GetByteArrayAsync(link)));
        Assert.NotNull(zip.GetEntry("C# & notes/100% + café.txt"));
        Assert.DoesNotContain(zip.Entries, entry => entry.FullName.Contains("Empty"));
    }

    [Fact]
    public async Task MissingPathsAndUnsupportedMethodsAreRejected()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/Unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/?path=Docs/../Other")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/Docs?path=Docs")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.PostAsync("/Docs", null)).StatusCode);
    }
}
