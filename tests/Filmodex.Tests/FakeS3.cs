using System.Collections.Concurrent;
using System.Security;
using Filmodex.Pictures;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Filmodex.Tests;

/// <summary>Tyle z S3, ile używa portal. Listę oddaje po dwie pozycje, żeby sprawdzić kolejne strony.</summary>
public sealed class FakeS3 : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeS3(WebApplication app) => _app = app;

    public ConcurrentDictionary<string, byte[]> Files { get; } = new();

    /// <summary>Odpowiedź na wszystko zamiast plików.</summary>
    public (int Status, string Code)? Broken { get; set; }

    public S3Options Options => new(new Uri(_app.Urls.Single()), "us-east-1", "obrazki", "klucz-testowy", "sekret-testowy");

    public static async Task<FakeS3> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var server = new FakeS3(app);
        app.Run(server.AnswerAsync);
        await app.StartAsync();
        return server;
    }

    private async Task AnswerAsync(HttpContext context)
    {
        // Każde pytanie jest podpisane, a adres ma bucket w ścieżce.
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=klucz-testowy/", context.Request.Headers.Authorization.ToString());
        Assert.StartsWith("/obrazki", context.Request.Path.Value);
        Task ErrorAsync(int status, string code)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/xml";
            return context.Response.WriteAsync($"<?xml version=\"1.0\"?><Error><Code>{code}</Code><Message>{code}</Message></Error>");
        }

        if (Broken is { } broken)
        {
            await ErrorAsync(broken.Status, broken.Code);
            return;
        }

        var key = context.Request.Path.Value!["/obrazki".Length..].Trim('/');
        if (key == "")
        {
            var after = context.Request.Query["continuation-token"].ToString();
            var left = Files.Keys.Order(StringComparer.Ordinal).Where(name => string.CompareOrdinal(name, after) > 0).ToList();
            var page = left.Take(2).ToList();
            context.Response.ContentType = "application/xml";
            await context.Response.WriteAsync("<?xml version=\"1.0\"?><ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Name>obrazki</Name>"
                + $"<IsTruncated>{(left.Count > 2 ? "true" : "false")}</IsTruncated>" + (left.Count > 2 ? $"<NextContinuationToken>{SecurityElement.Escape(page[^1])}</NextContinuationToken>" : "")
                + string.Concat(page.Select(name => $"<Contents><Key>{SecurityElement.Escape(name)}</Key><Size>{Files[name].Length}</Size></Contents>")) + "</ListBucketResult>");
            return;
        }

        switch (context.Request.Method)
        {
            case "PUT":
                using (var memory = new MemoryStream())
                {
                    await context.Request.Body.CopyToAsync(memory);
                    Files[key] = memory.ToArray();
                }

                break;
            case "DELETE":
                Files.TryRemove(key, out _);
                context.Response.StatusCode = 204;
                break;
            default:
                if (Files.TryGetValue(key, out var data)) await context.Response.Body.WriteAsync(data);
                else await ErrorAsync(404, "NoSuchKey");
                break;
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
