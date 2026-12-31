using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Filmodex.Worker.Vod;

namespace Filmodex.Worker.Ratings;

/// <param name="Value">W skali 0-10.</param>
public sealed record OutsideRating(string Source, decimal Value, int? Votes);

/// <summary>Ile zapytań daje konto, według samej usługi.</summary>
public sealed record MdblistUsage(int Limit, int Left, DateTime? ResetsAt);

/// <summary>
/// Pyta MDBList o oceny wielu tytułów naraz. Klucz jest w adresie zapytania, bo usługa nie przyjmuje go inaczej. Dlatego adres nie może trafić
/// do logu ani do treści błędu: klient HTTP powstaje bez IHttpClientFactory, a każdy błąd zamieniamy na sam kod.
/// </summary>
public sealed class MdblistClient : IDisposable
{
    /// <summary>Więcej usługa odrzuca, a zapytanie i tak liczy.</summary>
    public const int MaxTitles = 200;

    /// <summary>Możliwe skale każdego źródła, najpierw zwykła. Nieznane źródła pomijamy.</summary>
    private static readonly Dictionary<string, decimal[]> Scales = new()
    {
        ["imdb"] = [10], ["metacritic"] = [100], ["metacriticuser"] = [10, 100], ["trakt"] = [100, 10], ["tomatoes"] = [100], ["popcorn"] = [100],
        ["tmdb"] = [100, 10], ["letterboxd"] = [10, 5], ["rogerebert"] = [4], ["myanimelist"] = [10],
    };

    /// <summary>Ocena i punktacja są zaokrąglone osobno, więc mogą się różnić o tyle punktów na 100.</summary>
    private const decimal Rounding = 1.5m;

    private readonly HttpClient _http;

    public MdblistClient(IConfiguration configuration)
    {
        // Bez przekierowań, żeby klucz nie poszedł pod inny adres.
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, ActivityHeadersPropagator = null })
        {
            BaseAddress = new Uri(configuration["Mdblist:BaseUrl"] ?? "https://api.mdblist.com/"),
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 16 * 1024 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Filmodex");
    }

    /// <summary>Pyta o konto. Nie zużywa limitu.</summary>
    public async Task TestAsync(string key, Func<MdblistUsage, Task>? onUsage, SourceTurn turn, CancellationToken cancellationToken) => await turn(async () =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "user?apikey=" + Uri.EscapeDataString(key));
        var reply = await SendAsync(request, onUsage, cancellationToken);
        return reply.ValueKind == JsonValueKind.Object ? reply : throw Unexpected();
    });

    /// <summary>Oceny po ID. Tytułu, którego usługa nie zna, nie ma w wyniku.</summary>
    /// <param name="provider">tmdb albo imdb.</param>
    /// <param name="before">Zajmuje miejsce w dziennym limicie. Działa tuż przed wysłaniem.</param>
    public async Task<Dictionary<string, List<OutsideRating>>> FindAsync(
        string provider, string type, IReadOnlyCollection<string> ids, string key, Func<Task> before, Func<MdblistUsage, Task> onUsage, SourceTurn turn, CancellationToken cancellationToken)
    {
        if (ids.Count is 0 or > MaxTitles) throw new ArgumentOutOfRangeException(nameof(ids));
        var reply = await turn(async () =>
        {
            await before();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{provider}/{(type == "series" ? "show" : "movie")}?apikey={Uri.EscapeDataString(key)}");
            // Numery TMDB wysyłamy jako liczby.
            request.Content = JsonContent.Create(new { ids = ids.Select(id => provider == "tmdb" ? long.Parse(id, CultureInfo.InvariantCulture) : (object)id) });
            var answer = await SendAsync(request, onUsage, cancellationToken);
            return answer.ValueKind == JsonValueKind.Array ? answer : throw Unexpected();
        });

        Dictionary<string, List<OutsideRating>> found = [];
        var wanted = ids.ToHashSet();
        // Usługa ma własną kolejność, więc liczą się tylko ID.
        foreach (var item in reply!.Value.EnumerateArray())
            if (Property(item, "ids") is { } all && Text(Property(all, provider)) is { } id && wanted.Contains(id)) found[id] = RatingsOf(item);
        // Odpowiedź, w której nic do nas nie pasuje, to zmiana po stronie usługi, a nie brak ocen.
        return found.Count == 0 && reply.Value.GetArrayLength() > 0 ? throw Unexpected() : found;
    }

    private static List<OutsideRating> RatingsOf(JsonElement item)
    {
        List<OutsideRating> ratings = [];
        if (Property(item, "ratings") is not { ValueKind: JsonValueKind.Array } list) return ratings;
        foreach (var rating in list.EnumerateArray())
        {
            if (Text(Property(rating, "source")) is not { } source || !Scales.TryGetValue(source, out var scales) || ratings.Any(other => other.Source == source)) continue;
            var votes = Number(Property(rating, "votes")) is >= 0 and <= int.MaxValue and var count ? (int?)count : null;
            if (Number(Property(rating, "value")) is not { } value || value < 0) continue;
            var score = Number(Property(rating, "score"));
            // Zero to prawdziwa ocena tylko u krytyków. Gdzie indziej znaczy „nie ma”.
            if (value == 0 && !(source == "rogerebert" || source is "tomatoes" or "popcorn" && votes > 0)) continue;
            // Właściwą skalę wskazuje punktacja 0-100. Gdy żadna do niej nie pasuje, lepiej nie mieć oceny, niż mieć złą.
            var scale = scales.Where(scale => value <= scale && (score is null || Math.Abs(value / scale * 100 - score.Value) <= Rounding)).OrderBy(scale => score is null ? 0 : Math.Abs(value / scale * 100 - score.Value)).FirstOrDefault();
            if (scale > 0) ratings.Add(new OutsideRating(source, Math.Round(value / scale * 10, 2), votes == 0 ? null : votes));
        }

        return ratings;
    }

    private async Task<JsonElement> SendAsync(HttpRequestMessage request, Func<MdblistUsage, Task>? onUsage, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            var usage = UsageOf(response);
            if (usage is not null && onUsage is not null) await onUsage(usage);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    using (var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken))) return document.RootElement.Clone();
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new SourceException(SourceException.InvalidKey);
                case HttpStatusCode.TooManyRequests:
                    var wait = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromMinutes(1);
                    // Wyczerpany dzień kończy się dopiero o godzinie odnowienia.
                    if (usage is { Left: 0, ResetsAt: { } reset }) wait = reset - DateTime.UtcNow;
                    throw new SourceException(SourceException.RateLimited, TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 10, 25 * 3600)));
                default:
                    throw Unexpected();
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw Unexpected();
        }
    }

    private static MdblistUsage? UsageOf(HttpResponseMessage response)
    {
        long? Header(string name) => response.Headers.TryGetValues(name, out var values) && long.TryParse(values.First(), CultureInfo.InvariantCulture, out var number) ? number : null;
        if (Header("x-ratelimit-limit") is not (> 0 and <= int.MaxValue and var limit) || Header("x-ratelimit-remaining") is not (>= 0 and <= int.MaxValue and var left)) return null;
        // Godzina spoza rozsądnego zakresu nie może zatrzymać licznika na zawsze.
        var reset = Header("x-ratelimit-reset") is > 0 and < 100_000_000_000 and var seconds ? DateTime.UnixEpoch.AddSeconds(seconds) : (DateTime?)null;
        return new MdblistUsage((int)limit, (int)Math.Min(left, limit), reset > DateTime.UtcNow && reset < DateTime.UtcNow.AddDays(2) ? reset : null);
    }

    private static JsonElement? Property(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } known && known.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { ValueKind: JsonValueKind.Number } number => number.GetRawText(),
        _ => null,
    };

    private static decimal? Number(JsonElement? value) => value is { ValueKind: JsonValueKind.Number } number && number.TryGetDecimal(out var result) ? result : null;

    private static SourceException Unexpected() => new(SourceException.Unavailable);

    public void Dispose() => _http.Dispose();
}
