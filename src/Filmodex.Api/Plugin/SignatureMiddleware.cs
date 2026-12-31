using System.Globalization;
using System.Security.Cryptography;
using Filmodex.Api.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Filmodex.Api.Plugin;

/// <summary>Oznacza endpoint, który wymaga podpisu instancji.</summary>
public sealed record RequiresSignature(bool AnyStatus = false, int MaxBody = 2 * 1024 * 1024);

/// <summary>Kto wysłał podpisane żądanie.</summary>
public sealed record SignedInstance(Guid InstanceId, string Status, InstanceSecret Secret, byte[] Body);

public sealed class SignatureMiddleware(RequestDelegate next, InstanceStore instances, TimeProvider clock)
{
    private const int MaxClockDifference = 300;

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<RequiresSignature>() is not { } requirement)
        {
            await next(context);
            return;
        }

        var (instance, error) = await AuthenticateAsync(context, requirement.MaxBody);
        if (instance is not null && !requirement.AnyStatus && instance.Status != "active")
            error = new ApiError(403, "instance_" + instance.Status, "Instancja nie jest aktywna.");
        if (error is not null)
        {
            await error.ExecuteAsync(context);
            return;
        }

        context.Features.Set(instance);
        await next(context);
    }

    // Kolejność od najtańszych sprawdzeń. Nonce zapisujemy dopiero po poprawnym podpisie.
    private async Task<(SignedInstance?, ApiError?)> AuthenticateAsync(HttpContext context, int maxBody)
    {
        if (Header(context, "X-Instance-Id") is not { Length: 36 } id || !Guid.TryParseExact(id, "D", out var instanceId)
            || Header(context, "X-Timestamp") is not { Length: <= 12 } timestamp
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || Header(context, "X-Nonce") is not { Length: 32 } nonce || !nonce.All(char.IsAsciiHexDigit)
            || Header(context, "X-Signature") is not { Length: 64 } signatureText
            || !signatureText.All(char.IsAsciiHexDigitLower))
            return (null, Unauthorized("invalid_headers", "Brak nagłówków podpisu albo mają zły format."));

        if (Math.Abs(clock.GetUtcNow().ToUnixTimeSeconds() - seconds) > MaxClockDifference)
            return (null, Unauthorized("invalid_timestamp", "Czas żądania różni się od czasu portalu o ponad 5 minut."));

        var secrets = await instances.GetSecretsAsync(instanceId, context.RequestAborted);
        if (secrets.Count == 0) return (null, InvalidSignature);

        var (body, tooLarge) = await RequestBody.ReadAsync(context, maxBody);
        if (tooLarge is not null) return (null, tooLarge);

        // RawTarget to ścieżka dokładnie taka, jaka przyszła, przed dekodowaniem.
        var target = context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget;
        var signature = Convert.FromHexString(signatureText);
        var used = secrets.FirstOrDefault(secret => CryptographicOperations.FixedTimeEquals(signature,
            RequestSignature.Compute(secret.Value, context.Request.Method, target, id, timestamp, nonce, body)));
        if (used is null) return (null, InvalidSignature);

        var (status, error) = await instances.AcceptAsync(instanceId, used, nonce, context.RequestAborted);
        if (error == "replayed_nonce") return (null, Unauthorized(error, "To żądanie zostało już przyjęte."));
        if (error is not null) return (null, InvalidSignature);

        return (new SignedInstance(instanceId, status!, used, body), null);
    }

    private static ApiError InvalidSignature => Unauthorized("invalid_signature", "Podpis jest nieprawidłowy.");

    private static ApiError Unauthorized(string code, string message) => new(401, code, message);

    private static string? Header(HttpContext context, string name) =>
        context.Request.Headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
}
