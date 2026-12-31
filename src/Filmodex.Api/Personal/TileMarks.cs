using Filmodex.Api.Movies;
using Filmodex.Api.Requests;

namespace Filmodex.Api.Personal;

/// <summary>To, co o tytułach na liście wie tylko oglądająca je osoba.</summary>
/// <param name="Asked">Tytuły z otwartą prośbą na moich serwerach. True, gdy to także moja prośba.</param>
/// <param name="Ratings">Moje oceny. Cudzych nie ma tu nigdy.</param>
/// <param name="Services">Moje subskrypcje, w których są te tytuły.</param>
/// <param name="Wanted">Ile osób prosi o tytuł na serwerach, którymi ta osoba zarządza. Dla pozostałych osób puste.</param>
public sealed record Marks(HashSet<Guid> Saved, Dictionary<Guid, TitleState> History, Dictionary<Guid, bool> Asked, Dictionary<Guid, int> Wanted, Dictionary<Guid, int> Ratings,
    Dictionary<Guid, ShownService[]> Services)
{
    /// <summary>watched, progress albo null.</summary>
    public string? Seen(Guid mediaId) => History.GetValueOrDefault(mediaId) switch { { InProgress: true } => "progress", { IsWatched: true } => "watched", _ => null };

    /// <summary>Dla tytułu, którego nie mam na swoich serwerach: can, others (ktoś już prosi) albo mine. Czy ma go ktoś inny, nie mówimy.</summary>
    public string Ask(Guid mediaId) => Asked.TryGetValue(mediaId, out var mine) ? mine ? "mine" : "others" : "can";

    public int? Rating(Guid mediaId) => Ratings.TryGetValue(mediaId, out var value) ? value : null;

    public int? People(Guid mediaId) => Wanted.TryGetValue(mediaId, out var people) ? people : null;
}

public sealed class TileMarks(Watchlist list, WatchHistory history, TitleRequests requests, CommunityRatings ratings, Subscriptions subscriptions)
{
    /// <param name="managed">Serwery, dla których policzyć chętnych. Null: wszystkie.</param>
    public async Task<Marks> ReadAsync(Guid userId, IEnumerable<Guid> titles, Guid[]? managed, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. titles.Distinct()];
        if (ids.Length == 0) return new Marks([], [], [], [], [], []);
        var asked = requests.AskedAsync(userId, ids, cancellationToken);
        var wanted = managed is [] ? Task.FromResult<Dictionary<Guid, int>>([]) : requests.WantedAsync(managed, ids, cancellationToken);
        var saved = list.SavedAsync(userId, ids, cancellationToken);
        var rated = ratings.MineAsync(userId, ids, cancellationToken);
        var services = SubscribedAsync(userId, ids, cancellationToken);
        var states = await history.TitlesAsync(userId, ids, cancellationToken);
        return new Marks(await saved, states.ToDictionary(state => state.MediaId), await asked, await wanted, await rated, await services);
    }

    private async Task<Dictionary<Guid, ShownService[]>> SubscribedAsync(Guid userId, Guid[] titles, CancellationToken cancellationToken) =>
        await subscriptions.OfTitlesAsync(await subscriptions.OwnAsync(userId, cancellationToken), titles, cancellationToken);
}
