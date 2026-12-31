using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Filmodex.Worker.Vod;

namespace Filmodex.Worker.Tvdb;

public sealed record TvdbEpisode(int Season, int Number, DateOnly? AirDate, string? Polish, string? English, int? Runtime);

/// <param name="Status">Stan serialu według TVDB, na przykład "Continuing" albo "Ended".</param>
public sealed record TvdbSeries(string? Status, IReadOnlyList<TvdbEpisode> Episodes);

/// <param name="Series">Null, gdy TVDB nie zna serialu albo gdy nic się nie zmieniło.</param>
public sealed record TvdbAnswer(bool IsUnchanged, TvdbSeries? Series);

/// <summary>
/// Pyta TVDB o listę odcinków serialu. Wysyła tylko ID serialu i klucz. Token z logowania trzyma w pamięci, nigdy w bazie ani w logach.
/// Klient HTTP powstaje bez IHttpClientFactory z tego samego powodu co przy TMDB.
/// </summary>
public sealed class TvdbClient : IDisposable
{
    /// <summary>Strona ma 500 odcinków, więc tyle wystarcza każdemu serialowi, a błąd usługi nie zapętli pytań.</summary>
    private const int MaxPages = 40;

    /// <summary>Token działa miesiąc. Odnawiamy go wcześniej.</summary>
    private static readonly TimeSpan TokenLife = TimeSpan.FromDays(25);

    /// <summary>Odpowiedź „nic się nie zmieniło”. Null oznacza co innego: usługa nie zna serialu.</summary>
    private static readonly JsonElement Unchanged = JsonDocument.Parse("null").RootElement;

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _login = new(1, 1);
    private (string Key, string? Pin, string Token, DateTime Since)? _session;

    public TvdbClient(IConfiguration configuration)
    {
        // Bez przekierowań, żeby klucz nie poszedł pod inny adres. Kompresja oszczędza ruch.
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
        {
            BaseAddress = new Uri(configuration["Tvdb:BaseUrl"] ?? "https://api4.thetvdb.com/v4/"),
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 16 * 1024 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Filmodex");
    }

    /// <param name="since">Pyta tylko o zmiany od tej chwili. Null prosi o całą listę.</param>
    public async Task<TvdbAnswer> FindAsync(string id, DateTime? since, string key, string? pin, SourceTurn turn, CancellationToken cancellationToken)
    {
        // Najpierw po polsku. O angielskie tytuły pytamy tylko wtedy, gdy polskich brakuje.
        if (await ListAsync(id, "pol", since, key, pin, turn, cancellationToken) is not { } polish) return new TvdbAnswer(false, null);
        if (polish.IsUnchanged) return new TvdbAnswer(true, null);
        var isComplete = polish.Rows.Count > 0 && polish.Total <= polish.Rows.Count && polish.Rows.All(row => row.Title is not null);
        var english = isComplete ? null : await ListAsync(id, "eng", null, key, pin, turn, cancellationToken);

        var titles = polish.Rows.Where(row => row.Title is not null).GroupBy(row => (row.Season, row.Number)).ToDictionary(same => same.Key, same => same.First().Title);
        var other = (english?.Rows ?? []).Where(row => row.Title is not null).GroupBy(row => (row.Season, row.Number)).ToDictionary(same => same.Key, same => same.First().Title);
        var episodes = polish.Rows.Concat(english?.Rows ?? []).GroupBy(row => (row.Season, row.Number)).Select(same => new TvdbEpisode(
            same.Key.Season, same.Key.Number, same.Select(row => row.AirDate).FirstOrDefault(date => date is not null), titles.GetValueOrDefault(same.Key), other.GetValueOrDefault(same.Key), same.Select(row => row.Runtime).FirstOrDefault(minutes => minutes is not null)));
        return new TvdbAnswer(false, new TvdbSeries(polish.Status ?? english?.Status, [.. episodes]));
    }

    /// <summary>Sprawdza klucz samym logowaniem.</summary>
    public Task TestAsync(string key, string? pin, SourceTurn turn, CancellationToken cancellationToken) => LoginAsync(key, pin, turn, cancellationToken);

    private sealed record Row(int Season, int Number, DateOnly? AirDate, string? Title, int? Runtime);

    /// <param name="Total">Ile odcinków zapowiada sama usługa.</param>
    private sealed record EpisodeList(bool IsUnchanged, string? Status, int Total, List<Row> Rows);

    /// <summary>Lista w domyślnej kolejności serialu. Null, gdy TVDB go nie zna.</summary>
    private async Task<EpisodeList?> ListAsync(string id, string language, DateTime? since, string key, string? pin, SourceTurn turn, CancellationToken cancellationToken)
    {
        List<Row> rows = [];
        string? status = null;
        var total = 0;
        for (var page = 0; page < MaxPages; page++)
        {
            // Numer strony liczymy sami, a z odpowiedzi bierzemy tylko to, czy jest następna. Obcy adres nie dostanie tokenu.
            if (await GetAsync($"series/{id}/episodes/default/{language}?page={page}", page == 0 ? since : null, key, pin, turn, cancellationToken) is not { } reply)
                return page == 0 ? null : throw Unexpected();
            if (reply.ValueKind == JsonValueKind.Null) return new EpisodeList(true, null, 0, []);
            var data = Property(reply, "data", JsonValueKind.Object) ?? throw Unexpected();
            // Dokumentacja pokazuje odcinki raz obok serialu, a raz w nim.
            var series = Property(data, "series", JsonValueKind.Object) ?? data;
            var list = Property(data, "episodes", JsonValueKind.Array) ?? Property(series, "episodes", JsonValueKind.Array);
            // Pusta lista może przyjść jako null.
            if (list is null && !data.TryGetProperty("episodes", out _) && !series.TryGetProperty("episodes", out _)) throw Unexpected();
            if (Property(series, "status", JsonValueKind.Object) is { } state) status ??= Text(state, "name", 50);
            foreach (var item in list?.EnumerateArray() ?? default)
            {
                if (Number(item, "seasonNumber") is not (>= 0 and var season) || Number(item, "number") is not (>= 0 and var number)) continue;
                rows.Add(new Row(season, number, DateOnly.TryParseExact(Text(item, "aired", 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null, Text(item, "name", 300), Number(item, "runtime") is > 0 and <= 10_000 and var minutes ? minutes : null));
            }

            if (Property(reply, "links", JsonValueKind.Object) is not { } links) break;
            total = Number(links, "total_items") ?? total;
            if (Text(links, "next", 1000) is null || list is null || list.Value.GetArrayLength() == 0) break;
        }

        return new EpisodeList(false, status, total, rows);
    }

    private async Task<JsonElement?> GetAsync(string path, DateTime? since, string key, string? pin, SourceTurn turn, CancellationToken cancellationToken)
    {
        async Task<JsonElement?> AskAsync(string token) => await turn(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.IfModifiedSince = since;
            return await SendAsync(request, cancellationToken);
        });

        var (token, isNew) = await TokenAsync(key, pin, turn, cancellationToken);
        try
        {
            return await AskAsync(token);
        }
        catch (SourceException problem) when (problem.Message == SourceException.InvalidKey && !isNew)
        {
            // Usługa mogła unieważnić token przed czasem. Nowe logowanie rozstrzygnie, czy to klucz jest zły.
            if (_session?.Token == token) _session = null;
            return await AskAsync((await TokenAsync(key, pin, turn, cancellationToken)).Token);
        }
    }

    private async Task<(string Token, bool IsNew)> TokenAsync(string key, string? pin, SourceTurn turn, CancellationToken cancellationToken)
    {
        await _login.WaitAsync(cancellationToken);
        try
        {
            if (_session is { } session && session.Key == key && session.Pin == pin && DateTime.UtcNow - session.Since < TokenLife) return (session.Token, false);
            var token = await LoginAsync(key, pin, turn, cancellationToken);
            _session = (key, pin, token, DateTime.UtcNow);
            return (token, true);
        }
        finally
        {
            _login.Release();
        }
    }

    private async Task<string> LoginAsync(string key, string? pin, SourceTurn turn, CancellationToken cancellationToken)
    {
        var reply = await turn(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "login");
            // Bez PIN-u pola ma nie być wcale.
            var body = new Dictionary<string, string> { ["apikey"] = key };
            if (pin is not null) body["pin"] = pin;
            request.Content = JsonContent.Create(body);
            // Odrzucone dane logowania to zły klucz, niezależnie od kodu.
            return await SendAsync(request, cancellationToken) ?? throw new SourceException(SourceException.InvalidKey);
        });
        // Token trafia do nagłówka, więc nie może mieć w sobie niczego dziwnego.
        return reply is { } answer && Property(answer, "data", JsonValueKind.Object) is { } data && Text(data, "token", 5000) is { } token && token.All(sign => sign is > ' ' and < (char)127)
            ? token : throw Unexpected();
    }

    /// <summary>Null oznacza, że usługa nie zna tego, o co pytamy.</summary>
    private async Task<JsonElement?> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    using (var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken)))
                        return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : throw Unexpected();
                case HttpStatusCode.NotModified:
                    return Unchanged;
                case HttpStatusCode.NotFound or HttpStatusCode.BadRequest:
                    return null;
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new SourceException(SourceException.InvalidKey);
                case HttpStatusCode.TooManyRequests:
                    var wait = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromMinutes(1);
                    throw new SourceException(SourceException.RateLimited, TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 10, 3600)));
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

    public void Dispose()
    {
        _http.Dispose();
        _login.Dispose();
    }

    private static SourceException Unexpected() => new(SourceException.Unavailable);

    private static int? Number(JsonElement parent, string name) => Property(parent, name, JsonValueKind.Number) is { } value && value.TryGetInt32(out var number) ? number : null;

    private static string? Text(JsonElement parent, string name, int length)
    {
        var text = string.Concat((Property(parent, name, JsonValueKind.String)?.GetString() ?? "").Where(sign => !char.IsControl(sign) && !char.IsSurrogate(sign)).Take(length)).Trim();
        return text == "" ? null : text;
    }

    private static JsonElement? Property(JsonElement parent, string name, JsonValueKind kind) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == kind ? value : null;
}
