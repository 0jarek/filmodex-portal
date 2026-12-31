using System.Globalization;
using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Suggestions;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Stats;

/// <param name="At">Ostatnia znana data w strefie tej osoby. Null: oznaczone bez daty.</param>
/// <param name="Minutes">Długość z pliku. Null: nieznana.</param>
public sealed record SeenPart(Guid MediaId, string Part, DateTime? At, double? Minutes);

/// <param name="Title">Null, gdy tytuł jest ukryty albo go nie ma. Liczy się wtedy, ale nikt nie zobaczy nazwy.</param>
public sealed record StatTitle(Guid MediaId, bool IsSeries, string? Title, int? Year, int? Runtime, decimal? Tmdb, decimal? Community);

/// <summary>
/// Statystyki zalogowanego. Nie ma tu parametru z numerem osoby, więc nikt, także administrator, nie obejrzy cudzych.
/// Wszystko powstaje przy otwarciu z historii, którą portal już ma, i niczego nie zapisujemy.
/// </summary>
public sealed class PersonStats(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource search, TasteCatalogSource catalog)
{
    private const int Top = 10;

    public static void Map(IEndpointRouteBuilder app) => app.MapGet("/api/stats", async Task<IResult> (
        HttpContext context, ClaimsPrincipal user, PersonStats stats, CancellationToken cancellationToken, string? year = null, string? lang = null) =>
    {
        int? chosen = null;
        if (!string.IsNullOrEmpty(year)) if (int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var one) && one is >= 1900 and <= 2200) chosen = one; else return new ApiError(400, "invalid_filter", "Nieprawidłowy rok.", "year");
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(await stats.ReadAsync(user.Id(), chosen, lang, cancellationToken));
    });

    /// <param name="year">Null: cała historia.</param>
    private async Task<object> ReadAsync(Guid viewer, int? year, string? lang, CancellationToken cancellationToken)
    {
        var rating = database.QueryAsync("SELECT media_id, value::int FROM user_data.ratings WHERE user_id = $1", row => (Id: row.GetGuid(0), Value: row.GetInt32(1)), cancellationToken, viewer);
        var parts = await database.QueryAsync(
            """
            SELECT media_id, part, played_at AT TIME ZONE coalesce((SELECT time_zone FROM user_data.mail_preferences WHERE user_id = $1), 'Europe/Warsaw'), minutes FROM user_data.seen_parts($1)
            """, row => new SeenPart(row.GetGuid(0), row.GetString(1), row.Nullable<DateTime?>(2), row.Nullable<double?>(3)), cancellationToken, viewer);
        var marks = await rating;
        var ids = parts.Select(part => part.MediaId).Concat(marks.Select(mark => mark.Id)).Distinct().ToArray();
        var naming = search.QueryAsync(
            $"""
            SELECT m.media_id, m.type = 'series', CASE WHEN m.hidden_at IS NULL THEN t.title END,
                m.year, m.runtime_minutes, r.value, c.value
            FROM catalog.media m LEFT {MovieSearch.BestTitle("$3", "$2")}
            LEFT JOIN catalog.source_ratings r ON r.media_id = m.media_id AND r.source = 'tmdb'
            -- Średnia z jednego głosu to własny głos, więc nie ma z czym porównać.
            LEFT JOIN catalog.community_ratings c ON c.media_id = m.media_id AND c.votes > 1
            WHERE m.media_id = ANY ($1)
            """, row => new StatTitle(row.GetGuid(0), row.GetBoolean(1), row.Nullable<string>(2), row.Nullable<int?>(3), row.Nullable<int?>(4), row.Nullable<decimal?>(5), row.Nullable<decimal?>(6)), cancellationToken, ids, lang ?? "", viewer);
        var features = await catalog.GetAsync(cancellationToken);
        return Count(parts, marks, (await naming).DistinctBy(title => title.MediaId).ToDictionary(title => title.MediaId), features, year);
    }

    public static object Count(IReadOnlyCollection<SeenPart> all, IReadOnlyCollection<(Guid Id, int Value)> marks, IReadOnlyDictionary<Guid, StatTitle> titles, TasteCatalog catalog, int? year)
    {
        // Część serialu ma niepusty zapis, więc rodzaj znamy także wtedy, gdy tytułu już nie ma.
        static bool IsFilm(SeenPart part) => part.Part.Length == 0;
        double? Length(SeenPart part) => (IsFilm(part) ? titles.GetValueOrDefault(part.MediaId)?.Runtime : null) is > 0 and var minutes ? minutes : part.Minutes;
        SeenPart[] chosen = [.. all.Where(part => year is null || part.At?.Year == year)];
        SeenPart[] dated = [.. chosen.Where(part => part.At is not null).OrderBy(part => part.At).ThenBy(part => part.MediaId)];
        var watched = chosen.Select(part => part.MediaId).Distinct().ToArray();
        var found = watched.Select(id => catalog.TryFind(id, out var place) ? catalog.Titles[place] : null).OfType<TasteTitle>().ToArray();

        object[] Ranked<T>(IEnumerable<T> values, Func<T, object> show, int least = 1) where T : notnull =>
            [.. values.GroupBy(value => value).Select(same => (same.Key, Count: same.Count())).Where(row => row.Count >= least).OrderByDescending(row => row.Count).ThenBy(row => row.Key.ToString(), StringComparer.Ordinal).Take(Top).Select(row => new { value = show(row.Key), count = row.Count })];
        // Osoba bez numeru to samo nazwisko. Reżyser i aktor liczą się od dwóch tytułów, bo z jednego nic nie wynika.
        object[] People(Func<TasteTitle, IEnumerable<TastePerson>> role) => Ranked(found.SelectMany(title => role(title).DistinctBy(person => person.Id?.ToString(CultureInfo.InvariantCulture) ?? person.Name)), person => new { personId = person.Id, name = person.Name }, 2);
        object? Event(SeenPart? part) => part is null || titles.GetValueOrDefault(part.MediaId) is not { Title: { } name } title ? null : new { mediaId = part.MediaId, title = name, type = title.IsSeries ? "series" : "movie", at = DateOnly.FromDateTime(part.At!.Value), part = IsFilm(part) ? null : part.Part };
        object Period(int number, IEnumerable<SeenPart> inside)
        {
            var list = inside.ToArray();
            return new { period = number, films = list.Count(IsFilm), episodes = list.Count(part => !IsFilm(part)), minutes = Math.Round(list.Sum(part => Length(part) ?? 0)) };
        }

        var seen = watched.ToHashSet();
        var own = marks.Where(mark => (year is null || seen.Contains(mark.Id)) && titles.ContainsKey(mark.Id)).ToArray();
        object? Compared(Func<StatTitle, decimal?> other)
        {
            var both = own.Select(mark => (Mine: (decimal)mark.Value, Other: other(titles[mark.Id]))).Where(pair => pair.Other is not null).ToArray();
            return both.Length == 0 ? null : new { count = both.Length, mine = Math.Round(both.Average(pair => pair.Mine), 1), other = Math.Round(both.Average(pair => pair.Other!.Value), 1) };
        }

        var longest = chosen.Where(IsFilm).Select(part => titles.GetValueOrDefault(part.MediaId)).OfType<StatTitle>().Where(title => title is { Title: not null, Runtime: > 0 }).OrderByDescending(title => title.Runtime).ThenBy(title => title.Title, StringComparer.Ordinal).FirstOrDefault();
        var lengths = chosen.Select(Length).ToArray();
        return new
        {
            year,
            years = all.Where(part => part.At is not null).Select(part => part.At!.Value.Year).Distinct().OrderDescending(),
            // Od kiedy są daty i ile obejrzanych części ich nie ma. Takich nie przypisujemy do żadnego roku.
            since = all.Min(part => part.At) is { } first ? DateOnly.FromDateTime(first) : (DateOnly?)null,
            undated = new { films = all.Count(part => part.At is null && IsFilm(part)), episodes = all.Count(part => part.At is null && !IsFilm(part)) },
            films = chosen.Count(IsFilm), series = chosen.Where(part => !IsFilm(part)).Select(part => part.MediaId).Distinct().Count(), episodes = chosen.Count(part => !IsFilm(part)),
            minutes = Math.Round(lengths.Sum(length => length ?? 0)), unknownLength = lengths.Count(length => length is null),
            // W roku miesiące, a w całej historii lata, od najstarszego.
            periods = year is null ? dated.GroupBy(part => part.At!.Value.Year).Select(same => Period(same.Key, same)) : dated.Length == 0 ? [] : Enumerable.Range(1, 12).Select(month => Period(month, dated.Where(part => part.At!.Value.Month == month))),
            genres = Ranked(found.SelectMany(title => title.Genres ?? []), genre => genre), countries = Ranked(found.SelectMany(title => title.Countries ?? []), country => country),
            decades = found.Where(title => title.Year is not null).GroupBy(title => title.Year!.Value / 10 * 10).OrderBy(same => same.Key).Select(same => new { value = same.Key, count = same.Count() }),
            directors = People(title => title.Directors ?? []), actors = People(title => [.. title.Lead ?? [], .. title.Cast ?? []]),
            ratings = own.Length == 0 ? null : new { count = own.Length, average = Math.Round(own.Average(mark => (decimal)mark.Value), 1), values = Enumerable.Range(1, 10).Select(value => new { value, count = own.Count(mark => mark.Value == value) }), tmdb = Compared(title => title.Tmdb), community = Compared(title => title.Community) },
            longest = longest is null ? null : new { mediaId = longest.MediaId, title = longest.Title, minutes = longest.Runtime },
            first = Event(dated.FirstOrDefault(part => titles.GetValueOrDefault(part.MediaId)?.Title is not null)), last = Event(dated.LastOrDefault(part => titles.GetValueOrDefault(part.MediaId)?.Title is not null)),
        };
    }
}
