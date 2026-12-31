using Filmodex.Api.Http;
using Filmodex.Data;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <summary>Logotypy serwisów VOD z magazynu portalu. Domyślna polityka wymaga zalogowania.</summary>
public static class LogoEndpoints
{
    public static string Url(string path) => "/api/vod-logos" + path;

    public static void MapLogos(this IEndpointRouteBuilder app) => app.MapGet("/api/vod-logos/{file}", GetAsync).WithMetadata(new LoadAttribute(Load.Cover));

    private static async Task<IResult> GetAsync(HttpContext context, string file, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, PictureLibrary pictures)
    {
        var rows = await database.QueryAsync("SELECT picture FROM catalog.vod_ready_logos WHERE path = $1",
            row => row.GetString(0), context.RequestAborted, "/" + file);
        return await PictureReply.SendAsync(context, pictures, rows.FirstOrDefault(), "Nie ma takiego logo.");
    }
}
