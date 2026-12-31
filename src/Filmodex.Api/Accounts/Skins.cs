using System.Security.Claims;
using System.Text.RegularExpressions;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record SkinRequest(string? Skin);

/// <summary>
/// Wybór skórki. Listę skórek zna tylko WWW (web/src/skins), a nieznaną zastępuje domyślną. API pilnuje samego zapisu nazwy.
/// </summary>
public sealed partial class Skins([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database)
{
    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,29}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Format();

    private static readonly ApiError Invalid = new(422, "invalid_data", "Nieznana skórka.", "skin");

    public static void Map(IEndpointRouteBuilder app)
    {
        // Strona wczytuje ten skrypt przed pierwszym rysowaniem, więc nigdy nie miga inną skórką.
        // Osobny plik z tego samego adresu nie wymaga osłabiania CSP. Nazwa ma tylko małe litery, cyfry i myślnik.
        app.MapGet("/api/skin.js", async (ClaimsPrincipal user, Skins skins, CancellationToken cancellationToken) =>
        {
            var (own, common) = await skins.FindAsync(user, cancellationToken);
            return Results.Text($"document.documentElement.dataset.skin='{own ?? common}'", "text/javascript");
        }).AllowAnonymous();
        app.MapPut("/api/account/skin", async Task<IResult> (
            SkinRequest request, ClaimsPrincipal user, Skins skins, CancellationToken cancellationToken) =>
        {
            if (request.Skin is not null && !Format().IsMatch(request.Skin)) return Invalid;
            await skins.SaveAsync(user.Id(), request.Skin, cancellationToken);
            return Results.NoContent();
        });
        app.MapPut("/api/admin/skin", async Task<IResult> (
            SkinRequest request, ClaimsPrincipal user, Skins skins, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (request.Skin is null || !Format().IsMatch(request.Skin)) return Invalid;
            await skins.SaveDefaultAsync(request.Skin, cancellationToken);
            await audit.WriteAsync(user.Id(), "default_skin_changed", cancellationToken, details: new { skin = request.Skin });
            return Results.NoContent();
        }).RequireAuthorization(SessionAuthentication.MainAdmin);
    }

    /// <summary>Własna skórka (null, gdy nie wybrano) i domyślna dla portalu.</summary>
    public async Task<(string? Own, string Default)> FindAsync(ClaimsPrincipal user, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT (SELECT skin FROM identity.users WHERE user_id = $1::uuid), default_skin FROM identity.settings",
        row => (row.Nullable<string>(0), row.GetString(1)), cancellationToken,
        user.Identity is { IsAuthenticated: true } ? user.Id() : Guid.Empty)).Single();

    private Task SaveAsync(Guid userId, string? skin, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE identity.users SET skin = $2::text WHERE user_id = $1", cancellationToken, userId, skin);

    private Task SaveDefaultAsync(string skin, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE identity.settings SET default_skin = $1", cancellationToken, skin);
}
