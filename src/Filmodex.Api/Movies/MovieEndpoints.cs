using System.Security.Claims;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Api.Calendar;
using Filmodex.Api.Http;
using Filmodex.Api.Integrations;
using Filmodex.Api.Personal;
using Filmodex.Api.Tidy;
using Filmodex.Api.Search;
using Filmodex.Api.Requests;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <summary>
/// Katalog i „Gdzie obejrzeć”. Wszystkie zapytania idą rolą wyszukiwarki, a kopie wyłącznie przez
/// availability.visible_copies, czyli jedną politykę dostępu.
/// </summary>
public static class MovieEndpoints
{
    public static void MapMovies(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/movies", ListAsync).WithMetadata(new LoadAttribute(Load.Search)).AddEndpointFilter(MovieFilter.RefuseWrong);
        app.MapGet("/api/movies/filters", (MovieFilter filter, ClaimsPrincipal user, MovieSearch search, CancellationToken cancellationToken, bool types = false) =>
            search.OptionsAsync(user.Id(), filter, types, cancellationToken)).WithMetadata(new LoadAttribute(Load.Search)).AddEndpointFilter(MovieFilter.RefuseWrong);
        app.MapGet("/api/movies/suggest", async (ClaimsPrincipal user, MovieSearch search, CancellationToken cancellationToken, string? q = null, string? lang = null) =>
        {
            var (total, movies, people) = await search.SuggestAsync(user.Id(), q, lang, cancellationToken);
            return new { total, movies, people };
        }).WithMetadata(new LoadAttribute(Load.Suggest));
        app.MapGet("/api/movies/phrase", async Task<IResult> (string? q, PhraseReader reader, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(q) || q.Length > Phrase.MaxLength) return new ApiError(400, "invalid_filter", "Fraza jest pusta albo za długa.", "q");
            var (result, other) = await reader.ReadAsync(q, cancellationToken);
            return Results.Ok(new
            {
                filters = result.Filters,
                text = result.Text,
                ignored = result.Ignored,
                corrected = result.Corrected,
                title = result.Title,
                // Gdy wygrał tytuł: te same słowa jako filtry, do pokazania obok.
                other = other is null ? null : new { filters = other.Filters, text = other.Text },
            });
        }).WithMetadata(new LoadAttribute(Load.Suggest));
        app.MapGet("/api/movies/rescue", (MovieFilter filter, ClaimsPrincipal user, MovieSearch search, CancellationToken cancellationToken) =>
            search.RescueAsync(user.Id(), filter, cancellationToken)).WithMetadata(new LoadAttribute(Load.Search)).AddEndpointFilter(MovieFilter.RefuseWrong);
        app.MapGet("/api/movies/{mediaId:guid}", async Task<IResult> (
            Guid mediaId, ClaimsPrincipal user, Watchlist list, Subscriptions subscriptions, InstanceStore instances, DataAge ages, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database,
            CancellationToken cancellationToken, string? lang = null) =>
        {
            if (await DetailsAsync(mediaId, user.Id(), lang, list, subscriptions, instances, database, cancellationToken) is not { } movie) return new ApiError(404, "not_found", "Nie ma takiego tytułu.");
            await ages.OpenedAsync(mediaId, cancellationToken);
            return Results.Ok(movie);
        });
    }

    private static async Task<IResult> ListAsync(
        MovieFilter filter, ClaimsPrincipal user, MovieSearch search, TileMarks marks, CancellationToken cancellationToken)
    {
        var (total, movies) = await search.FindAsync(user.Id(), filter, null, cancellationToken);
        var mine = await marks.ReadAsync(user.Id(), movies.Select(movie => movie.MediaId), RequestEndpoints.Managed(user), cancellationToken);
        var titles = movies.Select(movie => Tile(movie, mine));
        if (filter.By.Length == 0) return Results.Ok(new { total, page = filter.Page, pageSize = MovieSearch.PageSize, movies = titles });
        var used = await search.UsedAsync([.. movies.Select(movie => movie.MediaId)], filter.By, cancellationToken);
        return Results.Ok(new
        {
            total, page = filter.Page, pageSize = MovieSearch.PageSize, movies = titles,
            // Oceny z wybranych źródeł w kolejności tytułów i wynik w skali 0-10, gdy lista jest według niego ułożona.
            scores = movies.Select(movie => new { score = movie.Score, ratings = used[movie.MediaId] }),
        });
    }

    /// <summary>Najlepsza kopia wśród serwerów, które ta osoba może zobaczyć. W serialu jakość większości odcinków, a part to lepsza, którą ma tylko część.</summary>
    public static object? Best(MovieRow movie) => movie.IsHidden || movie.BestServer is null ? null : new
    {
        server = movie.BestServer,
        serverId = movie.BestServerId,
        // Pozostałe serwery tej osoby z tym tytułem. Strona pokazuje je ikonami.
        others = movie.Servers.Where(id => id != movie.BestServerId),
        width = movie.Width,
        height = movie.Height,
        part = movie.PartWidth is null && movie.PartHeight is null ? null : new { width = movie.PartWidth, height = movie.PartHeight },
    };

    /// <summary>Tytuł na liście. O ukrytym mówimy tylko, że jest ukryty.</summary>
    public static object Tile(MovieRow movie, Marks mine) => new
    {
        mediaId = movie.MediaId,
        type = movie.Type,
        title = movie.Title,
        originalTitle = movie.OriginalTitle,
        year = movie.Year,
        genres = movie.IsHidden ? [] : movie.Genres,
        // Wspólny klucz gatunku w tej samej kolejności, żeby strona pokazała nazwę w swoim języku.
        genreKeys = movie.IsHidden ? [] : movie.GenreKeys,
        serverCount = movie.IsHidden ? 0 : movie.ServerCount,
        best = Best(movie),
        onVod = !movie.IsHidden && movie.OnVod,
        // Najwyżej dwa serwisy, które ta osoba opłaca, i ile jest wszystkich.
        subscribed = movie.IsHidden || !mine.Services.TryGetValue(movie.MediaId, out var services) ? null : new { services = services.Take(2), count = services.Length },
        rating = movie.IsHidden ? null : movie.Rating,
        coverUrl = movie.IsHidden ? null : movie.CoverUrl,
        isAnnouncement = movie.IsAnnouncement,
        isHidden = movie.IsHidden,
        community = movie.IsHidden ? null : movie.Community,
        saved = mine.Saved.Contains(movie.MediaId),
        // watched, progress albo null.
        seen = mine.Seen(movie.MediaId),
        // Tylko moja ocena, więc nikt inny jej w tej odpowiedzi nie zobaczy.
        myRating = movie.IsHidden ? null : mine.Rating(movie.MediaId),
        reason = movie.IsHidden ? null : movie.Reason,
        // can, others albo mine. Null, gdy tytuł jest na moim serwerze.
        ask = movie.IsHidden || movie.ServerCount > 0 ? null : mine.Ask(movie.MediaId),
        // Tylko dla administratorów: ile osób prosi na ich serwerach.
        wanted = mine.People(movie.MediaId),
    };

    /// <summary>Wszystko o jednym filmie albo serialu. Null, gdy go nie ma.</summary>
    public static async Task<object?> DetailsAsync(
        Guid mediaId, Guid viewer, string? lang, Watchlist list, Subscriptions subscriptions, InstanceStore instances, NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var movies = await database.QueryAsync(
            $"""
            SELECT t.title, t.original_title, m.year,
                (SELECT jsonb_object_agg(provider, value) FROM catalog.external_ids WHERE media_id = m.media_id)::text,
                {MovieSearch.Cover}, m.runtime_minutes, m.country_codes,
                d.language, d.overview, d.genres::text, d.age_rating, d.people::text, m.is_announcement, r.value, r.source, r.votes, m.type, m.end_year, m.series_status, d.genre_keys
            FROM catalog.media m JOIN catalog.ratings r USING (media_id) {MovieSearch.BestTitle("$3", "$2")}
            LEFT JOIN LATERAL (
                SELECT * FROM catalog.media_details WHERE media_id = m.media_id
                ORDER BY language = $2 DESC, language = 'en' DESC, language LIMIT 1
            ) d ON true
            WHERE m.media_id = $1 AND m.hidden_at IS NULL
            """,
            row => (Title: row.GetString(0), OriginalTitle: row.Nullable<string>(1), Year: row.Nullable<int?>(2),
                Ids: Json(row.Nullable<string>(3) ?? "{}"), CoverUrl: row.Nullable<string>(4),
                Runtime: row.Nullable<int?>(5), Countries: row.Nullable<string[]>(6) ?? [],
                Language: row.Nullable<string>(7), Overview: row.Nullable<string>(8), Genres: Json(row.Nullable<string>(9) ?? "[]"),
                AgeRating: row.Nullable<string>(10), People: Json(row.Nullable<string>(11) ?? "[]"), IsAnnouncement: row.GetBoolean(12), Rating: Rating.Read(row, 13),
                Type: row.GetString(16), EndYear: row.Nullable<int?>(17), Status: row.Nullable<string>(18), GenreKeys: row.Nullable<string[]>(19) ?? []),
            cancellationToken, mediaId, lang ?? "", viewer);
        if (movies.Count == 0) return null;

        var movie = movies[0];
        var files = await FilesAsync(mediaId, viewer, lang, database, cancellationToken);
        // Nazwy z serwerów, które ta osoba widzi, i tylko inne niż tytuł na górze strony.
        var names = files.Count == 0 ? [] : (await database.QueryAsync(
            "SELECT instance_id, (array_agg(title ORDER BY title))[1:3] FROM availability.server_titles($1, $2) WHERE NOT catalog.same_title(title, $3) GROUP BY instance_id",
            row => (Server: row.GetGuid(0), Titles: row.GetFieldValue<string[]>(1)), cancellationToken, viewer, mediaId, movie.Title)).ToDictionary(row => row.Server, row => row.Titles);
        // Sezon ma zwykle dziesiątki plików o tych samych cechach. Zestaw cech wysyłamy raz, a odcinki podają tylko jego numer.
        var copies = files.GroupBy(file => movie.Type == "series" ? file.Copy.Features : file.CopyId).Select((same, id) => (
            same.First().Server, Files: same.ToList(),
            Copy: new
            {
                id,
                library = same.First().Copy.Library,
                width = same.Max(file => file.Copy.Width),
                height = same.Max(file => file.Copy.Height),
                videoRange = same.First().Copy.VideoRange,
                videoCodec = same.First().Copy.VideoCodec,
                edition = same.First().Copy.Edition,
                audio = Json(same.First().Copy.Audio),
                subtitles = Json(same.First().Copy.Subtitles),
            })).ToList();
        var numbers = copies.SelectMany(copy => copy.Files.Select(file => (file.CopyId, copy.Copy.id))).ToDictionary(pair => pair.CopyId, pair => pair.id);

        // Zapisany wynik. Otwarcie strony nigdy nie pyta TMDB.
        var vod = (await database.QueryAsync("SELECT status, country, checked_at, link, season_count, episode_count FROM catalog.vod WHERE media_id = $1",
            row => (Status: row.GetString(0), Country: row.GetString(1), CheckedAt: row.Nullable<DateTime?>(2), Link: row.Nullable<string>(3), Seasons: row.Nullable<int?>(4), Episodes: row.Nullable<int?>(5)),
            cancellationToken, mediaId)).Single();
        var offers = vod.Status != "available" ? [] : await database.QueryAsync(
            "SELECT o.kind, o.name, l.path, o.service FROM catalog.vod_offers o LEFT JOIN catalog.vod_ready_logos l ON l.path = o.logo WHERE o.media_id = $1 ORDER BY o.position",
            row => (Kind: row.GetString(0), Name: row.GetString(1), Logo: row.Nullable<string>(2), Service: row.GetString(3)), cancellationToken, mediaId);
        var own = await subscriptions.OwnAsync(viewer, cancellationToken);
        // Skąd stare dane: serwer się nie odzywa, odpowiada, ale nie może odczytać części dysków, albo nie wiadomo.
        var seen = files.Any(file => file.Server.Stale) ? await instances.LastSeenAsync(cancellationToken) : [];
        string? StaleReason(bool isStale, bool isPartial, Guid server) => !isStale ? null
            : seen.GetValueOrDefault(server) is not { } last || last < DateTime.UtcNow - InstanceRow.Silence ? "silent" : isPartial ? "partial" : "old";
        bool IsOwn(string kind, string service) => kind == "flatrate" ? own.Services.Contains(service) : own.Free && kind is ("free" or "ads");

        var (seasons, comparison) = movie.Type == "series" ? await SeasonsAsync(mediaId, lang, [.. files.GroupBy(file => file.Server.Id).Select(server => server.Select(file => new FileNumbers(file.Episode.Season, file.Episode.Number, file.Episode.NumberEnd, file.Episode.AirDate, file.Server.Order)).ToArray())],
            [.. files.OrderByDescending(file => file.OwnLanguage).Select(file => file.Episode with { Copy = numbers[file.CopyId] })], database, cancellationToken) : (null, null);
        var people = await People.OfTitleAsync(mediaId, movie.People, database, cancellationToken);
        var collection = await Collections.OfTitleAsync(mediaId, lang, database, cancellationToken);
        var trailer = await Trailers.BestAsync(mediaId, lang, database, cancellationToken);
        return new
        {
            mediaId,
            type = movie.Type,
            saved = (await list.SavedAsync(viewer, [mediaId], cancellationToken)).Count > 0,
            title = movie.Title,
            originalTitle = movie.OriginalTitle,
            year = movie.Year,
            endYear = movie.EndYear,
            seriesStatus = movie.Status,
            externalIds = movie.Ids,
            isAnnouncement = movie.IsAnnouncement,
            coverUrl = movie.CoverUrl,
            runtimeMinutes = movie.Runtime,
            rating = movie.Rating,
            // Kod ISO albo, gdy kraj jest nieznany, nazwa z importu.
            countries = movie.Countries,
            // Język opisu, gatunków, klasyfikacji i osób. Może być inny niż wybrany, gdy w wybranym ich nie ma.
            detailsLanguage = movie.Language,
            overview = movie.Overview,
            genres = movie.Genres,
            genreKeys = movie.GenreKeys,
            ageRating = movie.AgeRating,
            people,
            // Null, gdy film nie należy do żadnej kolekcji. To samo ze zwiastunem.
            collection,
            trailer,
            // Przy filmie wszystkie znane daty, a przy serialu najbliższa.
            premieres = await PremiereDates.OfTitleAsync(mediaId, movie.Type, vod.Country, database, cancellationToken),
            vod = vod.Status == "disabled" ? (object)new { status = vod.Status } : new
            {
                status = vod.Status,
                country = vod.Country,
                checkedAt = vod.CheckedAt,
                link = vod.Link,
                // Najpierw serwisy, które ta osoba opłaca. OrderBy zostawia pozostałe w kolejności TMDB.
                offers = offers.GroupBy(offer => offer.Kind).Select(kind => new { kind = kind.Key, services = kind.OrderByDescending(offer => IsOwn(offer.Kind, offer.Service)).Select(offer => new { own = IsOwn(offer.Kind, offer.Service), name = offer.Name, logoUrl = offer.Logo is null ? null : LogoEndpoints.Url(offer.Logo) }) }),
            },
            servers = copies.GroupBy(copy => copy.Server).Select(server => new
            {
                instanceId = server.Key.Id,
                name = server.Key.Name,
                lastSyncAt = server.Key.LastSyncAt,
                stale = server.Key.Stale,
                staleReason = StaleReason(server.Key.Stale, server.Key.IsPartial, server.Key.Id),
                // dvd albo absolute: numery odcinków z tego serwera mogą nie pasować do innych.
                displayOrder = server.Key.Order,
                // Jak ten serwer nazywa tytuł, gdy inaczej niż portal.
                titles = names.GetValueOrDefault(server.Key.Id) ?? [],
                copies = server.Select(copy => copy.Copy),
            }),
            // Ile sezonów i odcinków ma cały serial według TMDB, bez specjalnych. Null, gdy tego nie wiemy.
            whole = vod.Status == "disabled" || vod.Seasons is null || vod.Episodes is null ? null : new { seasons = vod.Seasons, episodes = vod.Episodes },
            seasons,
            // same: porównano z listą TVDB. different: lista jest, ale serwer numeruje inaczej. Null: nie ma listy albo plików.
            comparison,
        };
    }

    private static async Task<(Season[], string?)> SeasonsAsync(
        Guid mediaId, string? lang, FileNumbers[][] servers, EpisodeFile[] files, NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        // Bez plików strona mówi po prostu, że serialu nie ma na serwerach. Lista samych braków nic by nie dodała.
        var known = files.Length == 0 ? [] : await database.QueryAsync(
            "SELECT season_number, episode_number, air_date, CASE WHEN $2 = 'en' THEN coalesce(title_en, title_pl) ELSE coalesce(title_pl, title_en) END FROM catalog.known_episodes WHERE media_id = $1",
            row => new KnownEpisode(row.GetInt32(0), row.GetInt32(1), row.Nullable<DateOnly?>(2), row.Nullable<string>(3)), cancellationToken, mediaId, lang ?? "");
        if (known.Count == 0) return (Seasons.Build(files), null);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        // Ta sama reguła co w „Brakach i porządkach”. Wystarczy jeden serwer z inną numeracją, bo odcinki ze wszystkich są tu razem.
        var different = servers.Any(server => Gaps.Judge(server, known, null, null, today, false).State == "different");
        var compared = different ? null : Seasons.Compare(files, known, today);
        return (compared ?? Seasons.Build(files), compared is null ? "different" : "same");
    }

    /// <summary>Cechy pliku, które widać na stronie.</summary>
    private sealed record FileCopy(string Library, int? Width, int? Height, string? VideoRange, string? VideoCodec, string? Edition, string Audio, string Subtitles, string? Quality, Guid Server)
    {
        /// <summary>Drobna różnica w wymiarach obrazu, na przykład przez obcięte pasy, to dalej ta sama jakość.</summary>
        public object Features => (Server, Library, Quality, VideoRange, VideoCodec, Edition, Audio, Subtitles);
    }

    /// <param name="CopyId">Serwer i kopia, bo dwa serwery mogłyby podać ten sam numer.</param>
    private sealed record TitleFile((Guid, string) CopyId, (Guid Id, string Name, DateTime? LastSyncAt, bool Stale, bool IsPartial, string? Order) Server, FileCopy Copy, EpisodeFile Episode, bool OwnLanguage);

    /// <summary>Pliki tytułu widoczne dla tej osoby. Przy serialu to odcinki.</summary>
    private static Task<List<TitleFile>> FilesAsync(Guid mediaId, Guid viewer, string? lang, NpgsqlDataSource database, CancellationToken cancellationToken) =>
        database.QueryAsync(
            """
            SELECT i.instance_id, i.name, i.last_sync_at,
                coalesce(i.last_sync_at < now() - interval '48 hours', true),
                l.name, c.width, c.height, c.video_range, c.video_codec, c.edition, c.audio::text, c.subtitles::text, c.quality,
                max(s.display_order) OVER (PARTITION BY i.instance_id), c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.episode_title, c.runtime_minutes,
                coalesce(s.source_language = $3, false), c.copy_id,
                coalesce(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id), '{}'), i.partial_at IS NOT NULL
            FROM availability.visible_copies($1) v
            JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id
            JOIN availability.libraries l ON l.instance_id = v.instance_id AND l.library_id = v.library_id
            JOIN availability.instances i ON i.instance_id = v.instance_id
            LEFT JOIN availability.copies s ON s.instance_id = c.instance_id AND s.copy_id = c.series_copy_id
            WHERE v.media_id = $2
            ORDER BY i.name, i.instance_id, c.width DESC NULLS LAST, c.copy_id
            """,
            row => new TitleFile(
                (row.GetGuid(0), row.GetString(21)),
                (row.GetGuid(0), row.GetString(1), row.Nullable<DateTime?>(2), row.GetBoolean(3), row.GetBoolean(23), row.Nullable<string>(13)),
                new FileCopy(row.GetString(4), row.Nullable<int?>(5), row.Nullable<int?>(6), row.Nullable<string>(7), row.Nullable<string>(8), row.Nullable<string>(9),
                    row.GetString(10), row.GetString(11), row.Nullable<string>(12), row.GetGuid(0)),
                new EpisodeFile(row.Nullable<int?>(14), row.Nullable<int?>(15), row.Nullable<int?>(16), row.Nullable<DateOnly?>(17), row.Nullable<string>(18), row.Nullable<int?>(19), 0, row.GetFieldValue<string[]>(22)),
                row.GetBoolean(20)),
            cancellationToken, viewer, mediaId, lang ?? "");

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;
}
