using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Plugin;

public sealed record ImportSettingsRequest(string[]? Fields, bool? AutoAdd);

/// <summary>Zakres importu dla całego portalu. Pluginy dostają go w /status, a worker pomija pola spoza listy.</summary>
public sealed class ImportSettings([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    /// <summary>Wartości z API pluginu.</summary>
    public static readonly string[] AllFields =
        ["descriptions", "genres", "countries", "people", "runtime", "ageRating", "ratings"];

    public async Task<string[]> FieldsAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT fields FROM catalog.import_settings",
            row => row.GetFieldValue<string[]>(0), cancellationToken)).Single();

    public async Task<bool> AutoAddAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT auto_add FROM catalog.import_settings", row => row.GetBoolean(0), cancellationToken)).Single();

    /// <summary>Null oznacza: bez zmian.</summary>
    public Task SaveAsync(string[]? fields, bool? autoAdd, Guid userId, CancellationToken cancellationToken) => database.ExecuteAsync(
        "UPDATE catalog.import_settings SET fields = coalesce($1::text[], fields), auto_add = coalesce($2::boolean, auto_add), updated_at = now(), updated_by = $3",
        cancellationToken, fields, autoAdd, userId);
}

public static class ImportSettingsEndpoints
{
    public static void MapImportSettings(this IEndpointRouteBuilder app)
    {
        var settings = app.MapGroup("/api/admin/import-settings").RequireAuthorization(SessionAuthentication.MainAdmin);
        settings.MapGet("", async (ImportSettings store, CancellationToken cancellationToken) =>
            new { fields = await store.FieldsAsync(cancellationToken), autoAdd = await store.AutoAddAsync(cancellationToken), available = ImportSettings.AllFields });
        settings.MapPut("", async Task<IResult> (
            ImportSettingsRequest request, ClaimsPrincipal user, ImportSettings store, RefreshService refresh, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if ((request.Fields is null && request.AutoAdd is null) || request.Fields?.Except(ImportSettings.AllFields).Any() == true)
                return new ApiError(422, "invalid_data", "Nieznane pole importu.", "fields");
            await store.SaveAsync(request.Fields is null ? null : [.. ImportSettings.AllFields.Intersect(request.Fields)], request.AutoAdd,
                user.Id(), cancellationToken);
            if (request.AutoAdd == true) await refresh.RereadNewAsync(user.Id(), cancellationToken);
            await audit.WriteAsync(user.Id(), "import_settings_changed", cancellationToken, details: new { fields = request.Fields, autoAdd = request.AutoAdd });
            return Results.NoContent();
        });
    }
}
