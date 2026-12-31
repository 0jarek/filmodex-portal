using System.Net.Mail;
using System.Security.Claims;
using Filmodex.Api.Http;

namespace Filmodex.Api.Accounts;

/// <summary>Zasady dla danych konta i skróty do uprawnień zalogowanej osoby.</summary>
public static class AccountRules
{
    public static ApiError InvalidEmail => new(422, "invalid_email", "Adres e-mail jest nieprawidłowy.");
    public static ApiError InvalidName => new(422, "invalid_name", "Nazwa musi mieć od 2 do 50 znaków i nie może zawierać @.");
    public static ApiError ConfirmRequired => new(403, "confirm_required", "Potwierdź najpierw swoją tożsamość.");
    public static ApiError TestAccount => new(409, "test_account", "Konto testowe ma tylko hasło z pliku na serwerze.");
    public static ApiError InvalidPassword => new(422, "invalid_password",
        $"Hasło musi mieć od {PasswordHasher.MinLength} do {PasswordHasher.MaxLength} znaków.");

    public static string? Email(string? value)
    {
        var email = value?.Trim() ?? "";
        return email.Length <= 254 && !email.Any(char.IsControl) && MailAddress.TryCreate(email, out var parsed) && parsed.Address == email
            ? email : null;
    }

    /// <summary>Nazwę widzą inni, więc znak @ jest zabroniony, żeby nikt nie wpisał tam adresu.</summary>
    public static string? Name(string? value)
    {
        var name = value?.Trim() ?? "";
        return name.Length is >= 2 and <= 50 && !name.Any(char.IsControl) && !name.Contains('@') ? name : null;
    }

    public static bool IsPassword(string? value) => value is { Length: >= PasswordHasher.MinLength and <= PasswordHasher.MaxLength };

    public static string Normalize(string email) => email.Trim().ToLowerInvariant();

    public static Guid Id(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static bool IsConfirmed(this ClaimsPrincipal user) => user.HasClaim(claim => claim.Type == SessionAuthentication.ConfirmedClaim);

    public static bool IsTestAccount(this ClaimsPrincipal user) => user.HasClaim(claim => claim.Type == SessionAuthentication.TestAccountClaim);

    public static bool IsMainAdmin(this ClaimsPrincipal user) => user.IsInRole(SessionAuthentication.MainAdmin);

    public static bool CanModerate(this ClaimsPrincipal user) => SessionAuthentication.ModeratorRoles.Any(user.IsInRole);

    /// <summary>Serwery przypisane administratorowi instancji.</summary>
    public static Guid[] OwnInstances(this ClaimsPrincipal user) =>
        [.. user.FindAll(SessionAuthentication.InstanceClaim).Select(claim => Guid.Parse(claim.Value))];

    /// <summary>Główny administrator zarządza każdym serwerem, administrator instancji tylko swoimi.</summary>
    public static bool Manages(this ClaimsPrincipal user, Guid instanceId) =>
        user.IsMainAdmin() || user.HasClaim(SessionAuthentication.InstanceClaim, instanceId.ToString());

    /// <summary>Dla grupy z {instanceId} w adresie. Cudzy serwer wygląda tak samo jak nieistniejący.</summary>
    public static RouteGroupBuilder RequireOwnInstance(this RouteGroupBuilder group)
    {
        group.RequireAuthorization(SessionAuthentication.ManageInstances);
        group.AddEndpointFilter(async (context, next) =>
            context.HttpContext.User.Manages(Guid.Parse((string)context.HttpContext.Request.RouteValues["instanceId"]!))
                ? await next(context)
                : new ApiError(404, "not_found", "Nie ma takiego serwera."));
        return group;
    }
}
