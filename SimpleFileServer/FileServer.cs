using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;

namespace SimpleFileServer;

internal sealed class FileServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly SharedRoot[] _roots;
    private readonly bool _allInterfaces;

    public string Url => _app.Urls.Single() + "/";
    public RouterPort? Forwarding { get; set; }

    private FileServer(SharedRoot[] roots, IPAddress? address, int port)
    {
        _roots = roots;
        _allInterfaces = address is null;
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrel(options =>
        {
            options.AddServerHeader = false;
            if (address is null)
                options.ListenAnyIP(port);
            else
                options.Listen(address, port);
        });
        builder.Services.AddRouting();
        _app = builder.Build();
        _app.Run(HandleAsync);
    }

    public static async Task<FileServer> StartAsync(IEnumerable<SharedRoot> roots, IPAddress? address, int port)
    {
        var snapshot = roots.ToArray();
        foreach (var root in snapshot)
            root.Open();

        var server = new FileServer(snapshot, address, port);
        try
        {
            await server._app.StartAsync();
            return server;
        }
        catch
        {
            await server._app.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            var stop = _app.StopAsync(TimeSpan.FromSeconds(2));
            if (Forwarding is { } router)
                await Task.WhenAll(stop, router.DisposeAsync().AsTask());
            else
                await stop;
        }
        finally
        {
            await _app.DisposeAsync();
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";

        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            response.Headers.Allow = "GET, HEAD";
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        // Wildcard listeners may be reached through hostnames or port forwarding.
        var local = context.Connection.LocalIpAddress;
        if (!_allInterfaces && request.Host.Host != local?.ToString() &&
            request.Host.Host != Forwarding?.ExternalAddress.ToString() &&
            !(request.Host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && local is not null && IPAddress.IsLoopback(local)))
        {
            response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        try
        {
            await ServeAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (response.HasStarted)
                context.Abort();
            else
            {
                response.Clear();
                response.StatusCode = ex is UnauthorizedAccessException ? 403 : 404;
            }
        }
    }

    private async Task ServeAsync(HttpContext context)
    {
        var request = context.Request;
        var query = request.Query;
        var path = request.Path.Value!.Trim('/');
        if (query.TryGetValue("path", out var value))
        {
            if (path.Length != 0 || value.Count != 1)
            {
                context.Response.StatusCode = 400;
                return;
            }
            path = value.ToString().Trim('/');
        }

        bool download = query["download"] == "1" || query["download"] == "true";
        IEnumerable<BrowserEntry> entries;
        if (path.Length == 0)
        {
            entries = _roots.Select(root => new BrowserEntry(root.Name, root.Name, true, null, null));
        }
        else
        {
            var segments = path.Split('/');
            var root = _roots.FirstOrDefault(item => item.Name == segments[0]);
            var target = root?.Resolve(segments.Skip(1));
            if (target is FileInfo file)
            {
                await Results.File(file.OpenRead(), "application/octet-stream", file.Name,
                    file.LastWriteTimeUtc, enableRangeProcessing: true).ExecuteAsync(context);
                return;
            }
            if (target is not DirectoryInfo directory)
            {
                context.Response.StatusCode = 404;
                return;
            }
            if (download)
            {
                await DownloadFolderAsync(context, directory, segments[^1]);
                return;
            }

            entries = SharedRoot.Children(directory).Select(item => new BrowserEntry(
                item.Name, $"{path}/{item.Name}", item is DirectoryInfo,
                item is FileInfo f ? f.Length : null, item.LastWriteTimeUtc));
        }

        var items = entries.OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (query["format"] == "json")
            await context.Response.WriteAsJsonAsync(new { path, entries = items });
        else
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(BrowserPage.Render(path, items));
        }
    }

    private static async Task DownloadFolderAsync(HttpContext context, DirectoryInfo folder, string name)
    {
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(name + ".zip");
        context.Response.Headers.ContentDisposition = disposition.ToString();
        context.Response.ContentType = "application/zip";
        if (HttpMethods.IsHead(context.Request.Method))
            return;

        // ZipArchive can write entry headers synchronously even with OpenAsync.
        // Adapt the response pipe so these writes work without enabling sync IO on Kestrel.
        var body = context.Response.BodyWriter.AsStream(leaveOpen: true);
        await using var archive = new ZipArchive(body, ZipArchiveMode.Create, leaveOpen: true);
        await AddFolderAsync(archive, folder, name + "/", context.RequestAborted);
    }

    private static async Task AddFolderAsync(ZipArchive archive, DirectoryInfo folder, string prefix, CancellationToken token)
    {
        archive.CreateEntry(prefix);
        foreach (var item in SharedRoot.Children(folder))
        {
            token.ThrowIfCancellationRequested();
            if (item is DirectoryInfo child)
            {
                await AddFolderAsync(archive, child, prefix + child.Name + "/", token);
                continue;
            }
            await using var input = ((FileInfo)item).OpenRead();
            var entry = archive.CreateEntry(prefix + item.Name, CompressionLevel.Fastest);
            await using var output = await entry.OpenAsync(token);
            await input.CopyToAsync(output, token);
        }
    }
}
