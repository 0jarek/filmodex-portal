using Fido2NetLib;
using Fido2NetLib.Objects;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <summary>
/// Passkeys przez bibliotekę Fido2. Zawsze wymagamy sprawdzenia użytkownika (PIN, odcisk), więc passkey zastępuje
/// i hasło, i drugi krok.
/// </summary>
public sealed class Passkeys(
    [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, LoginFlows flows, MfaStore mfa, PublicUrl url, IConfiguration configuration, ILogger<Passkeys> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly Fido2 _fido = new(new Fido2Configuration
    {
        RPID = url.Host, RPName = configuration["App:Name"] ?? "", Origins = new HashSet<string> { url.Value }, TimestampDriftTolerance = 0,
    });

    public async Task<string> CreateOptionsAsync(HttpContext context, Guid userId, string email, string name)
    {
        var existing = await database.QueryAsync("SELECT credential_id FROM identity.passkeys WHERE user_id = $1",
            row => new PublicKeyCredentialDescriptor(row.GetFieldValue<byte[]>(0)), context.RequestAborted, userId);
        var options = _fido.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = userId.ToByteArray(), Name = email, DisplayName = name },
            ExcludeCredentials = existing,
            AuthenticatorSelection = new AuthenticatorSelection
            {
                ResidentKey = ResidentKeyRequirement.Required, UserVerification = UserVerificationRequirement.Required,
            },
            AttestationPreference = AttestationConveyancePreference.None,
        }).ToJson();
        await flows.StartAsync(context, LoginFlows.Passkey, userId, null, options, Lifetime);
        return options;
    }

    public async Task<(bool Ok, string[]? RecoveryCodes)> AddAsync(
        HttpContext context, Guid userId, string name, AuthenticatorAttestationRawResponse response, string session)
    {
        if (await flows.TakeAsync(context, LoginFlows.Passkey) is not { } flow || flow.UserId != userId) return (false, null);
        RegisteredPublicKeyCredential credential;
        try
        {
            credential = await _fido.MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = response, OriginalOptions = CredentialCreateOptions.FromJson(flow.Data),
                IsCredentialIdUniqueToUserCallback = (_, _) => Task.FromResult(true), // Rozstrzyga klucz główny tabeli.
            }, context.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogInformation("Odrzucono nowy passkey: {Reason}", exception.Message);
            return (false, null);
        }

        return await mfa.ChangeAsync(userId, userId, "passkey_added", session, context.RequestAborted, transaction => transaction.ExecuteAsync(
            """
            INSERT INTO identity.passkeys (credential_id, passkey_id, user_id, public_key, sign_count, name)
            VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT DO NOTHING
            """, context.RequestAborted, credential.Id, Guid.CreateVersion7(), userId, credential.PublicKey, (long)credential.SignCount, name));
    }

    public async Task<string> LoginOptionsAsync(HttpContext context)
    {
        // Pusta lista kluczy: przeglądarka pokaże zapisane, a portal nie zdradzi, kto je ma.
        var options = _fido.GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [], UserVerification = UserVerificationRequirement.Required,
        }).ToJson();
        await flows.StartAsync(context, LoginFlows.Passkey, null, null, options, Lifetime);
        return options;
    }

    /// <summary>Konto, do którego należy passkey, albo null, gdy podpis lub stan się nie zgadza.</summary>
    public async Task<(Guid UserId, Guid Stamp)?> VerifyAsync(HttpContext context, AuthenticatorAssertionRawResponse response)
    {
        if (await flows.TakeAsync(context, LoginFlows.Passkey) is not { UserId: null } flow || response.RawId is null) return null;
        var keys = await database.QueryAsync(
            """
            SELECT p.user_id, p.public_key, p.sign_count, u.security_stamp FROM identity.passkeys p JOIN identity.users u USING (user_id)
            WHERE p.credential_id = $1 AND u.blocked_at IS NULL
            """,
            row => (UserId: row.GetGuid(0), PublicKey: row.GetFieldValue<byte[]>(1), Count: row.GetInt64(2), Stamp: row.GetGuid(3)),
            context.RequestAborted, response.RawId);
        if (keys.Count == 0) return null;
        try
        {
            var result = await _fido.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = response, OriginalOptions = AssertionOptions.FromJson(flow.Data), StoredPublicKey = keys[0].PublicKey,
                StoredSignatureCounter = (uint)keys[0].Count,
                IsUserHandleOwnerOfCredentialIdCallback = (owner, _) => Task.FromResult(owner.UserHandle.AsSpan().SequenceEqual(keys[0].UserId.ToByteArray())),
            }, context.RequestAborted);
            await database.ExecuteAsync("UPDATE identity.passkeys SET sign_count = greatest(sign_count, $2), last_used_at = now() WHERE credential_id = $1",
                context.RequestAborted, response.RawId, (long)result.SignCount);
            return (keys[0].UserId, keys[0].Stamp);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogInformation("Odrzucono passkey: {Reason}", exception.Message);
            return null;
        }
    }
}
