using System.Security.Cryptography;
using Filmodex.Api.Http;
using Filmodex.Data;
using Microsoft.Net.Http.Headers;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <summary>Logotypy serwisów VOD z bazy portalu. Domyślna polityka wymaga zalogowania.</summary>
public static class LogoEndpoints
{
    public static string Url(string path) => "/api/vod-logos" + path;

    public static void MapLogos(this IEndpointRouteBuilder app) => app.MapGet("/api/vod-logos/{file}", GetAsync).WithMetadata(new LoadAttribute(Load.Cover));

    private static async Task<IResult> GetAsync(HttpContext context, string file, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database)
    {
        var rows = await database.QueryAsync("SELECT data FROM catalog.vod_ready_logos WHERE path = $1",
            row => row.GetFieldValue<byte[]>(0), context.RequestAborted, "/" + file);
        if (rows.Count == 0) return new ApiError(404, "not_found", "Nie ma takiego logo.");
        // Tak jak przy okładkach: przeglądarka za każdym razem pyta portal, czy jej kopia jest aktualna.
        context.Response.Headers.CacheControl = "private, no-cache";
        return Results.Bytes(rows[0], "image/webp", entityTag: new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(rows[0]))}\""));
    }
}
