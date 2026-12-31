using System.Text;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Integrations;

/// <summary>Test klucza usługi: wpisanego albo zapisanego. Sprawdza go worker, bo API nie umie odczytać zapisanego.</summary>
public static class KeyTests
{
    public static void Map(IEndpointRouteBuilder app, string service)
    {
        var tests = app.MapGroup($"/api/admin/integrations/{service}/tests").RequireAuthorization(SessionAuthentication.MainAdmin);
        tests.MapPost("", async Task<IResult> (
            KeyRequest request, MailQueue mail, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets, CancellationToken cancellationToken) =>
        {
            var isSaved = string.IsNullOrEmpty(request.Value);
            var id = Guid.CreateVersion7();
            byte[]? sealedKey = null;
            if (isSaved)
            {
                if ((await secrets.QueryAsync("SELECT 1 FROM integration.worker_secrets WHERE name = $1", row => true, cancellationToken, $"{service}_api_key")).Count == 0)
                    return new ApiError(409, $"no_{service}_key", $"Najpierw zapisz klucz {service.ToUpperInvariant()}.");
            }
            else
            {
                if (IntegrationEndpoints.CleanKey(request.Value) is not { } value) return new ApiError(422, "invalid_key", "To nie wygląda na klucz.", "value");
                if (await mail.WorkerKeyAsync(cancellationToken) is not { } key) return new ApiError(409, "worker_not_ready", "Worker jeszcze nie podał klucza.");
                sealedKey = WorkerSeal.Seal(Encoding.UTF8.GetBytes(value), key.PublicKey, id.ToString());
            }

            await secrets.ExecuteAsync("INSERT INTO integration.key_tests (test_id, is_saved, ciphertext, service) VALUES ($1, $2, $3, $4)", cancellationToken, id, isSaved, sealedKey, service);
            return Results.Ok(new { testId = id });
        });
        tests.MapGet("/{testId:guid}", async Task<IResult> (
            Guid testId, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets, CancellationToken cancellationToken) =>
        {
            // Kod wyniku: works, invalid_key, account_blocked, rate_limited albo unavailable. Null, dopóki worker nie skończy.
            var found = await secrets.QueryAsync("SELECT result FROM integration.key_tests WHERE test_id = $1 AND service = $2", row => row.Nullable<string>(0), cancellationToken, testId, service);
            return found.Count == 0 ? new ApiError(404, "not_found", "Nie ma takiego testu.") : Results.Ok(new { result = found[0] });
        });
    }
}
