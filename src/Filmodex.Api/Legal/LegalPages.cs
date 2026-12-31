using System.Net;
using System.Reflection;
using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Newsletters;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Legal;

public sealed record OperatorRequest(string? Name, string? Address, string? Contact);
public sealed record LegalTextRequest(string? Html);
public sealed record TermsRequest(int Version);

/// <summary>
/// Polityka prywatności, ciasteczka i regulamin. Teksty domyślne są w programie, a zmienione przez administratora w bazie.
/// Obowiązuje jeden numer wersji regulaminu. Podnosi go tylko administrator, gdy uzna zmianę za istotną.
/// </summary>
public sealed class LegalPages([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, IConfiguration configuration, PublicUrl url)
{
    private const int MaxHtml = 200_000;
    private static readonly string[] Pages = ["privacy", "cookies", "terms"];
    private static readonly string[] Languages = ["pl", "en"];

    private static readonly Dictionary<(string Page, string Language), string> Defaults = Pages.SelectMany(_ => Languages, (page, language) => (page, language)).ToDictionary(key => key, key => Read($"{key.page}.{key.language}.html"));

    private sealed record State(string? Name, string? Address, string? Contact, int Version, DateTime ChangedAt)
    {
        public bool IsComplete => Name is not null && Address is not null && Contact is not null;
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/legal/{page}", async Task<IResult> (string page, LegalPages legal, CancellationToken cancellationToken, string? lang = null) =>
        {
            var language = lang == "en" ? "en" : "pl";
            if (!Pages.Contains(page)) return NotFound;
            var (html, updatedAt) = await legal.TextAsync(page, language, cancellationToken);
            var state = await legal.StateAsync(cancellationToken);
            return Results.Ok(new { html = legal.Fill(html, language, state), updatedAt, termsVersion = state.Version, termsChangedAt = state.ChangedAt });
        }).AllowAnonymous();
        app.MapPost("/api/account/terms", async Task<IResult> (TermsRequest request, ClaimsPrincipal user, LegalPages legal, CancellationToken cancellationToken) =>
            await legal.AcceptAsync(user.Id(), request.Version, cancellationToken) ? Results.NoContent() : TermsChanged);

        var admin = app.MapGroup("/api/admin/legal").RequireAuthorization(SessionAuthentication.MainAdmin);
        admin.MapGet("", async (LegalPages legal, CancellationToken cancellationToken) => await legal.AdminAsync(cancellationToken));
        admin.MapGet("/alert", async (LegalPages legal, CancellationToken cancellationToken) => new { incomplete = !(await legal.StateAsync(cancellationToken)).IsComplete });
        admin.MapPut("/operator", async Task<IResult> (OperatorRequest request, ClaimsPrincipal user, LegalPages legal, AuditLog audit, CancellationToken cancellationToken) =>
        {
            static string? Line(string? value) => value?.Trim() is { Length: > 0 } text ? text : null;
            var (name, address, contact) = (Line(request.Name), Line(request.Address), Line(request.Contact));
            foreach (var (field, value) in new[] { ("name", name), ("address", address), ("contact", contact) })
                if (value is { Length: > 300 } || value?.Any(char.IsControl) == true) return new ApiError(422, "invalid_data", "Wpisz najwyżej 300 znaków w jednym wierszu.", field);
            await legal.SaveOperatorAsync(name, address, contact, cancellationToken);
            // Same dane są na publicznej stronie, a dziennik ma ich nie powtarzać.
            await audit.WriteAsync(user.Id(), "legal_operator_changed", cancellationToken);
            return Results.NoContent();
        });
        admin.MapPost("/preview/{language}", async Task<IResult> (string language, LegalTextRequest request, LegalPages legal, CancellationToken cancellationToken) =>
        {
            if (!Languages.Contains(language)) return NotFound;
            if (request.Html is not { Length: <= MaxHtml } html) return TooLong;
            var (clean, removed) = Clean(html);
            return Results.Ok(new { html = legal.Fill(clean, language, await legal.StateAsync(cancellationToken)), removed });
        });
        admin.MapPut("/texts/{page}/{language}", async Task<IResult> (
            string page, string language, LegalTextRequest request, ClaimsPrincipal user, LegalPages legal, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (!Defaults.ContainsKey((page, language))) return NotFound;
            if (request.Html is not { Length: <= MaxHtml } html) return TooLong;
            var (clean, _) = Clean(html);
            if (string.IsNullOrWhiteSpace(clean)) return new ApiError(422, "legal_empty", "Tekst nie może być pusty.", "html");
            await legal.SaveAsync(page, language, clean, cancellationToken);
            await audit.WriteAsync(user.Id(), "legal_text_changed", cancellationToken, details: new { legalPage = page, language });
            return Results.NoContent();
        });
        admin.MapDelete("/texts/{page}/{language}", async Task<IResult> (string page, string language, ClaimsPrincipal user, LegalPages legal, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (!Defaults.ContainsKey((page, language))) return NotFound;
            if (await legal.ResetAsync(page, language, cancellationToken)) await audit.WriteAsync(user.Id(), "legal_text_reset", cancellationToken, details: new { legalPage = page, language });
            return Results.NoContent();
        });
        // Wersja z ekranu sprawia, że podwójne kliknięcie nie zapyta wszystkich dwa razy.
        admin.MapPost("/ask-again", async Task<IResult> (TermsRequest request, ClaimsPrincipal user, LegalPages legal, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (!await legal.RaiseAsync(request.Version, cancellationToken)) return TermsChanged;
            await audit.WriteAsync(user.Id(), "terms_asked_again", cancellationToken);
            return Results.NoContent();
        });
    }

    public static ApiError TermsChanged => new(409, "terms_changed", "Regulamin właśnie się zmienił. Przeczytaj go i spróbuj jeszcze raz.");
    public static ApiError TermsRequired => new(422, "terms_required", "Zaakceptuj regulamin.", "terms");
    private static ApiError NotFound => new(404, "not_found", "Nie ma takiej strony.");
    private static ApiError TooLong => new(422, "invalid_data", $"Tekst może mieć najwyżej {MaxHtml} znaków.", "html");

    public async Task<int> VersionAsync(CancellationToken cancellationToken) => (await StateAsync(cancellationToken)).Version;

    /// <summary>
    /// Wersja regulaminu, o którą trzeba zapytać tę osobę, albo null. Głównego administratora portal nie pyta, bo to on ustala regulamin
    /// i nie może się przez niego odciąć. Konta testowego też nie.
    /// </summary>
    public async Task<int?> ToAcceptAsync(Guid userId, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT l.terms_version FROM identity.users u, identity.legal l WHERE u.user_id = $1 AND NOT u.is_main_admin AND NOT u.is_test_account AND u.terms_version IS DISTINCT FROM l.terms_version",
        row => (int?)row.GetInt32(0), cancellationToken, userId)).FirstOrDefault();

    /// <summary>Zapisuje zgodę tylko na wersję, która teraz obowiązuje.</summary>
    private async Task<bool> AcceptAsync(Guid userId, int version, CancellationToken cancellationToken) => await database.ExecuteAsync(
        """
        UPDATE identity.users u SET terms_accepted_at = CASE WHEN u.terms_version = $2 THEN u.terms_accepted_at ELSE now() END, terms_version = $2
        FROM identity.legal l WHERE u.user_id = $1 AND l.terms_version = $2
        """, cancellationToken, userId, version) > 0;

    private async Task<State> StateAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT operator_name, operator_address, contact, terms_version, terms_changed_at FROM identity.legal",
        row => new State(row.Nullable<string>(0), row.Nullable<string>(1), row.Nullable<string>(2), row.GetInt32(3), row.GetDateTime(4)), cancellationToken)).Single();

    /// <summary>Tekst administratora albo domyślny. Bez daty jest domyślny.</summary>
    private async Task<(string Html, DateTime? UpdatedAt)> TextAsync(string page, string language, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT html, updated_at FROM identity.legal_texts WHERE page = $1 AND language = $2", row => (row.GetString(0), (DateTime?)row.GetDateTime(1)), cancellationToken, page, language))
        .DefaultIfEmpty((Defaults[(page, language)], null)).Single();

    private async Task<object> AdminAsync(CancellationToken cancellationToken)
    {
        var state = await StateAsync(cancellationToken);
        var own = (await database.QueryAsync("SELECT page, language, html, updated_at FROM identity.legal_texts",
            row => (Key: (row.GetString(0), row.GetString(1)), Html: row.GetString(2), At: row.GetDateTime(3)), cancellationToken)).ToDictionary(row => row.Key);
        var (people, accepted) = (await database.QueryAsync(
            "SELECT count(*)::int, count(*) FILTER (WHERE u.terms_version = l.terms_version)::int FROM identity.users u, identity.legal l WHERE NOT u.is_main_admin AND NOT u.is_test_account",
            row => (row.GetInt32(0), row.GetInt32(1)), cancellationToken)).Single();
        return new
        {
            @operator = new { state.Name, state.Address, state.Contact }, incomplete = !state.IsComplete, termsVersion = state.Version, termsChangedAt = state.ChangedAt, people, accepted,
            texts = Defaults.Select(text => new
            {
                page = text.Key.Page, language = text.Key.Language, html = own.TryGetValue(text.Key, out var changed) ? changed.Html : text.Value,
                updatedAt = own.TryGetValue(text.Key, out var at) ? at.At : (DateTime?)null,
            }),
        };
    }

    private Task SaveOperatorAsync(string? name, string? address, string? contact, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE identity.legal SET operator_name = $1::text, operator_address = $2::text, contact = $3::text", cancellationToken, name, address, contact);

    private Task SaveAsync(string page, string language, string html, CancellationToken cancellationToken) => database.ExecuteAsync(
        "INSERT INTO identity.legal_texts (page, language, html) VALUES ($1, $2, $3) ON CONFLICT (page, language) DO UPDATE SET html = excluded.html, updated_at = now()",
        cancellationToken, page, language, html);

    private async Task<bool> ResetAsync(string page, string language, CancellationToken cancellationToken) =>
        await database.ExecuteAsync("DELETE FROM identity.legal_texts WHERE page = $1 AND language = $2", cancellationToken, page, language) > 0;

    private async Task<bool> RaiseAsync(int version, CancellationToken cancellationToken) =>
        await database.ExecuteAsync("UPDATE identity.legal SET terms_version = terms_version + 1, terms_changed_at = now() WHERE terms_version = $1", cancellationToken, version) > 0;

    /// <summary>Te same zasady co w newsletterze, tylko bez stylów, bo strona portalu ich nie przyjmuje (CSP) i ma własny wygląd.</summary>
    private static (string Html, IReadOnlyList<Removed> Removed) Clean(string html)
    {
        var (clean, _, removed) = NewsletterCleaner.Clean(html, styles: false);
        // Znaczniki newslettera wracają do zwykłej postaci albo znikają.
        return (clean.Replace(NewsletterPage.Portal, "{{portal}}", StringComparison.Ordinal).Replace(NewsletterPage.List, "", StringComparison.Ordinal).Replace(NewsletterPage.Count, "", StringComparison.Ordinal), removed);
    }

    /// <summary>Wstawia nazwę portalu i dane prowadzącego. Są zakodowane, więc nie dodadzą do strony żadnego znacznika.</summary>
    private string Fill(string html, string language, State state)
    {
        string Value(string? value) => WebUtility.HtmlEncode(value ?? (language == "en" ? "[not provided yet]" : "[jeszcze nie podano]"));
        return html.Replace("href=\"{{portal}}\"", $"href=\"{WebUtility.HtmlEncode(url.Value)}\"", StringComparison.Ordinal)
            .Replace("{{portal}}", WebUtility.HtmlEncode(configuration["App:Name"] ?? ""), StringComparison.Ordinal)
            .Replace("{{prowadzący}}", Value(state.Name), StringComparison.Ordinal).Replace("{{operator}}", Value(state.Name), StringComparison.Ordinal)
            .Replace("{{adres}}", Value(state.Address), StringComparison.Ordinal).Replace("{{address}}", Value(state.Address), StringComparison.Ordinal)
            .Replace("{{kontakt}}", Value(state.Contact), StringComparison.Ordinal).Replace("{{contact}}", Value(state.Contact), StringComparison.Ordinal);
    }

    private static string Read(string name)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Brak tekstu {name}."));
        return reader.ReadToEnd().Trim();
    }
}
