using System.Security.Claims;
using System.Text;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Api.Ratings;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Integrations;

public sealed record KeyRequest(string? Value);

/// <summary>Jedno miejsce z informacją, które połączenia są ustawione. Samych sekretów nikt tu nie zobaczy.</summary>
public static class IntegrationEndpoints
{
    // Kody usług z adresu i nazwy sekretów w bazie.
    private static readonly Dictionary<string, string> Keys = new() { ["tmdb"] = "tmdb_api_key", ["tvdb"] = "tvdb_api_key", ["tvdb-pin"] = "tvdb_pin", ["mdblist"] = "mdblist_api_key" };

    public static void MapIntegrations(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/integrations").RequireAuthorization(SessionAuthentication.MainAdmin);
        group.MapGet("", async (
            MailQueue mail, GoogleLogin google, VodSettings vod, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, IConfiguration configuration, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
        {
            var saved = (await database.QueryAsync("SELECT name, hint, updated_at FROM integration.worker_secrets",
                row => (Name: row.GetString(0), Hint: row.Nullable<string>(1), UpdatedAt: row.GetDateTime(2)), cancellationToken)).ToDictionary(row => row.Name);
            var hasMail = await mail.IsConfiguredAsync(cancellationToken);
            var hasGoogle = await google.ClientIdAsync(cancellationToken) is not null;
            return new
            {
                mail = hasMail,
                google = hasGoogle,
                // Wszystkie miejsca w Internecie, z którymi portal może się łączyć. Nowe trzeba dopisać też w podręczniku administratora.
                traffic = new Dictionary<string, bool>
                {
                    ["tmdb"] = await vod.IsEnabledAsync(cancellationToken),
                    ["tvdb"] = saved.ContainsKey("tvdb_api_key"),
                    ["imdb"] = (await catalog.QueryAsync("SELECT enabled FROM catalog.imdb_file", row => row.GetBoolean(0), cancellationToken)).Single(),
                    ["mdblist"] = saved.ContainsKey("mdblist_api_key"),
                    ["wikidata"] = (await catalog.QueryAsync("SELECT enabled FROM catalog.wikidata_settings", row => row.GetBoolean(0), cancellationToken)).Single(),
                    ["mail"] = hasMail,
                    ["google"] = hasGoogle && google.IsAllowed,
                    ["googlePicture"] = hasGoogle && google.IsAllowed,
                    ["s3"] = Filmodex.Pictures.PictureSettings.Kind(configuration) == "s3",
                    ["cloudflare"] = (configuration["App:Profiles"] ?? "").Split(',').Contains("tunnel"),
                },
                keys = Keys.Select(key => new
                {
                    service = key.Key,
                    hint = saved.TryGetValue(key.Value, out var row) ? row.Hint : null,
                    updatedAt = saved.TryGetValue(key.Value, out row) ? row.UpdatedAt : (DateTime?)null,
                }),
            };
        });
        group.MapPut("/{service}", async Task<IResult> (
            string service, KeyRequest request, ClaimsPrincipal user, MailQueue mail, AuditLog audit, VodSettings vod, TvdbSettings tvdb, RatingSettings ratings,
            [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
        {
            if (!Keys.TryGetValue(service, out var name)) return NotFound;
            var isPin = service == "tvdb-pin";
            if ((isPin ? CleanPin(request.Value) : CleanKey(request.Value)) is not { } value)
                return new ApiError(422, "invalid_key", "To nie wygląda na klucz.", "value");
            if (await mail.WorkerKeyAsync(cancellationToken) is not { } key) return new ApiError(409, "worker_not_ready", "Worker jeszcze nie podał klucza.");
            // Bez "excluded", bo to wymagałoby prawa odczytu, którego API nie ma.
            await database.ExecuteAsync(
                """
                INSERT INTO integration.worker_secrets (name, ciphertext, key_version, hint) VALUES ($1, $2, $3, $4)
                ON CONFLICT (name) DO UPDATE SET ciphertext = $2, key_version = $3, hint = $4, updated_at = now()
                """, cancellationToken, name, WorkerSeal.Seal(Encoding.UTF8.GetBytes(value), key.PublicKey, name), key.Version, isPin ? null : value[^4..]);
            await (service switch { "tmdb" => vod.RetryAsync(cancellationToken), "mdblist" => ratings.RetryAsync(cancellationToken), _ => tvdb.RetryAsync(cancellationToken) });
            await audit.WriteAsync(user.Id(), "metadata_key_changed", cancellationToken, details: new { name = service.ToUpperInvariant() });
            return Results.NoContent();
        });
        group.MapDelete("/{service}", async Task<IResult> (
            string service, ClaimsPrincipal user, AuditLog audit, VodSettings vod, TvdbSettings tvdb, RatingSettings ratings,
            [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
        {
            if (!Keys.TryGetValue(service, out var name)) return NotFound;
            // Najpierw wyłączenie: bez klucza dane o VOD by się zestarzały.
            if (service == "tmdb") await vod.DisableAsync(cancellationToken);
            if (service == "tvdb") await tvdb.DisableAsync(cancellationToken);
            if (service == "mdblist") await ratings.DisableAsync(cancellationToken);
            await database.ExecuteAsync("DELETE FROM integration.worker_secrets WHERE name = $1", cancellationToken, name);
            if (service == "tvdb-pin") await tvdb.RetryAsync(cancellationToken);
            await audit.WriteAsync(user.Id(), "metadata_key_removed", cancellationToken, details: new { name = service.ToUpperInvariant() });
            return Results.NoContent();
        });
    }

    /// <summary>Klucze tych usług to zwykły tekst bez odstępów. Krótszy na pewno jest pomyłką, a jego końcówka zdradziłaby za dużo.</summary>
    public static string? CleanKey(string? value) =>
        value?.Trim() is { Length: >= 16 and <= 1000 } key && key.All(sign => char.IsAscii(sign) && !char.IsWhiteSpace(sign) && !char.IsControl(sign)) ? key : null;

    /// <summary>PIN jest krótki, więc portal nie pokazuje nawet jego końcówki.</summary>
    private static string? CleanPin(string? value) =>
        value?.Trim() is { Length: >= 1 and <= 100 } pin && pin.All(sign => char.IsAscii(sign) && !char.IsWhiteSpace(sign) && !char.IsControl(sign)) ? pin : null;

    private static ApiError NotFound => new(404, "not_found", "Nie ma takiej usługi.");
}
