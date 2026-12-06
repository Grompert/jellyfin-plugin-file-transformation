using System.IO.Compression;
using System.Net;
using System.Text;
using Jellyfin.Plugin.FileTransformation.Infrastructure;
using Jellyfin.Plugin.FileTransformation.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileTransformation.Tests;

public sealed class FileTransformationMiddlewareTests
{
    [Theory]
    [InlineData("/web", "", "", "index.html")]
    [InlineData("/web/", "", "", "index.html")]
    [InlineData("/web/index.html", "", "", "index.html")]
    [InlineData("/WEB/index.html", "", "", "index.html")]
    [InlineData("/web/main.jellyfin.bundle.js", "", "", "main.jellyfin.bundle.js")]
    [InlineData("/jellyfin/web", "", "/jellyfin", "index.html")]
    [InlineData("/jellyfin/web/", "", "/jellyfin", "index.html")]
    [InlineData("/JELLYFIN/WEB/index.html", "", "/jellyfin", "index.html")]
    [InlineData("/media/jellyfin/web/index.html", "", "/media/jellyfin", "index.html")]
    [InlineData("/web/index.html", "/jellyfin", "/jellyfin", "index.html")]
    public async Task TransformsRegisteredWebPaths(string path, string pathBase, string baseUrl, string asset)
    {
        using MemoryStream body = new();
        DefaultHttpContext context = CreateContext(body, path, pathBase);
        RegisteredTransformation transform = new(asset);

        await Invoke(context, baseUrl, transform, http =>
        {
            Assert.Equal(path, http.Request.Path.Value);
            Assert.Equal(pathBase, http.Request.PathBase.Value ?? "");
            Assert.Equal(0, http.Request.Headers.AcceptEncoding.Count);
            return http.Response.WriteAsync("original");
        });

        Assert.Equal(asset, Assert.Single(transform.Lookups));
        Assert.Equal(1, transform.Runs);
        Assert.Equal("original patched", Encoding.UTF8.GetString(body.ToArray()));
        Assert.Same(body, context.Response.Body);
    }

    [Theory]
    [InlineData("/Moonfin/Web/", "", "")]
    [InlineData("/Moonfin/Web/index.html", "", "")]
    [InlineData("/moonfin/web/", "", "")]
    [InlineData("/Moonfin/Web", "", "")]
    [InlineData("/Moonfin/EmulatorJS/player.html", "", "")]
    [InlineData("/OtherPlugin/Web/index.html", "", "")]
    [InlineData("/web-other/index.html", "", "")]
    [InlineData("/jellyfin/Moonfin/Web/", "", "/jellyfin")]
    [InlineData("/Moonfin/Web/", "/jellyfin", "/jellyfin")]
    [InlineData("/jellyfin-other/web/index.html", "", "/jellyfin")]
    [InlineData("/jellyfin/web-other/index.html", "", "/jellyfin")]
    [InlineData("/web/index.html", "", "/jellyfin")]
    public async Task BypassesExcludedRequests(string path, string pathBase, string baseUrl)
    {
        using MemoryStream body = new();
        DefaultHttpContext context = CreateContext(body, path, pathBase);
        RegisteredTransformation transform = new("index.html");

        await Invoke(context, baseUrl, transform, async http =>
        {
            Assert.Same(body, http.Response.Body);
            Assert.Equal("gzip", http.Request.Headers.AcceptEncoding.ToString());
            http.Response.StatusCode = 404;
            http.Response.Headers.ETag = "\"original\"";
            http.Response.Headers.CacheControl = "max-age=60";
            http.Response.ContentType = "text/plain";
            await http.Response.WriteAsync("original");
        });

        Assert.Empty(transform.Lookups);
        Assert.Equal(0, transform.Runs);
        Assert.Equal(404, context.Response.StatusCode);
        Assert.Equal("\"original\"", context.Response.Headers.ETag.ToString());
        Assert.Equal("max-age=60", context.Response.Headers.CacheControl.ToString());
        Assert.Equal("text/plain", context.Response.ContentType);
        Assert.Equal("original", Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task RunsTransformationsRegisteredWithTheRealService()
    {
        using MemoryStream body = new();
        DefaultHttpContext context = CreateContext(body, "/web/main.jellyfin.bundle.js");
        WebFileTransformationService service = new(new FileTransformationLogger(NullLogger<FileTransformationPlugin>.Instance));
        service.AddTransformation(Guid.NewGuid(), "^main\\.jellyfin\\.bundle\\.js$", async (_, stream) =>
        {
            stream.Seek(0, SeekOrigin.End);
            await stream.WriteAsync(" patched"u8.ToArray());
        });

        await Invoke(context, "", service, http => http.Response.WriteAsync("original"));

        Assert.Equal("original patched", Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task SynthesizesRegisteredPluginPagesFile()
    {
        using MemoryStream body = new();
        DefaultHttpContext context = CreateContext(body, "/jellyfin/web/userpluginsettings.html");
        RegisteredTransformation transform = new("userpluginsettings.html");

        await Invoke(context, "/jellyfin", transform, http =>
        {
            http.Response.StatusCode = 404;
            return http.Response.WriteAsync("discard this 404 body");
        });

        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal("text/html", context.Response.ContentType);
        Assert.Equal(" patched", Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task PassesThroughUnregisteredWebFile()
    {
        using MemoryStream body = new();
        DefaultHttpContext context = CreateContext(body, "/web/unregistered.js");
        RegisteredTransformation transform = new("index.html");

        await Invoke(context, "", transform, http =>
        {
            Assert.Same(body, http.Response.Body);
            Assert.Equal("gzip", http.Request.Headers.AcceptEncoding.ToString());
            return http.Response.WriteAsync("original");
        });

        Assert.Equal("unregistered.js", Assert.Single(transform.Lookups));
        Assert.Equal(0, transform.Runs);
        Assert.Equal("original", Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task PreservesCompressionAndConditionalCaching()
    {
        using MemoryStream body = new();
        DefaultHttpContext context = CreateContext(body, "/web/index.html");
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.1");
        RegisteredTransformation transform = new("index.html");

        await Invoke(context, "", transform, http => http.Response.WriteAsync("original"));

        Assert.Equal("gzip", context.Response.Headers.ContentEncoding.ToString());
        Assert.Equal("Accept-Encoding", context.Response.Headers.Vary.ToString());
        Assert.Equal("no-cache", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(body.Length, context.Response.ContentLength);
        body.Position = 0;
        using GZipStream decompressor = new(body, CompressionMode.Decompress);
        using StreamReader reader = new(decompressor);
        Assert.Equal("original patched", await reader.ReadToEndAsync());

        using MemoryStream conditionalBody = new();
        DefaultHttpContext conditional = CreateContext(conditionalBody, "/web/index.html");
        string etag = context.Response.Headers.ETag.ToString();
        Assert.NotEmpty(etag);
        conditional.Request.Headers.IfNoneMatch = etag;
        await Invoke(conditional, "", transform, http => http.Response.WriteAsync("original"));

        Assert.Equal(304, conditional.Response.StatusCode);
        Assert.Equal(etag, conditional.Response.Headers.ETag.ToString());
        Assert.Equal("no-cache", conditional.Response.Headers.CacheControl.ToString());
        Assert.Equal(0, conditionalBody.Length);
    }

    private static DefaultHttpContext CreateContext(Stream body, string path, string pathBase = "")
    {
        DefaultHttpContext context = new();
        context.Request.Path = path;
        context.Request.PathBase = pathBase;
        context.Request.Headers.AcceptEncoding = "gzip";
        context.Response.Body = body;
        return context;
    }

    private static Task Invoke(HttpContext context, string baseUrl, IWebFileTransformationReadService transform, RequestDelegate next)
    {
        return new FileTransformationMiddleware(next, baseUrl)
            .InvokeAsync(context, transform, NullLogger<FileTransformationMiddleware>.Instance);
    }

    private sealed class RegisteredTransformation(string asset) : IWebFileTransformationReadService
    {
        public List<string> Lookups { get; } = new();
        public int Runs { get; private set; }

        public bool NeedsTransformation(string path)
        {
            Lookups.Add(path);
            return path == asset;
        }

        public async Task RunTransformation(string path, Stream stream)
        {
            Assert.Equal(asset, path);
            Runs++;
            stream.Seek(0, SeekOrigin.End);
            await stream.WriteAsync(" patched"u8.ToArray());
        }
    }
}
