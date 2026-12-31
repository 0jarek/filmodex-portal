using System.Text.Json;
using System.Text.Json.Nodes;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Strona główna i reguła „Nowo dodanych”.</summary>
public partial class SyncTests
{
    private static object Added(object item, DateTime? at)
    {
        var json = JsonSerializer.SerializeToNode(item)!.AsObject();
        json["addedAt"] = at?.ToString("yyyy-MM-ddTHH:mm:ssZ");
        return json;
    }

    private static DateTime DaysAgo(int days) => DateTime.UtcNow.AddDays(-days);

    /// <summary>Części strony głównej jako "część: tytuł, tytuł".</summary>
    private static async Task<string> HomeAsync(Browser browser, string tag) => string.Join(" | ",
        (await browser.GetAsync("/api/home?lang=pl")).Body.GetProperty("sections").EnumerateArray().Select(section => (Id: section.GetProperty("id").GetString(),
            Titles: section.GetProperty("items").EnumerateArray().Select(item =>
            {
                var title = item.GetProperty("movie").GetProperty("title").GetString()!;
                var episodes = item.GetProperty("episodes");
                return !title.EndsWith(tag) ? null : title[..^tag.Length].Trim() + (episodes.ValueKind == JsonValueKind.Null ? "" : episodes.GetProperty("all").GetBoolean() ? "[serial]"
                    : $"[{episodes.GetProperty("count").GetInt32()}{(episodes.GetProperty("season").ValueKind == JsonValueKind.Null ? "" : $" S{episodes.GetProperty("season")}E{episodes.GetProperty("number")}")}]");
            }).OfType<string>().ToList())).Where(section => section.Titles.Count > 0).Select(section => $"{section.Id}: {string.Join(", ", section.Titles)}"));

    [Fact]
    public async Task Nowo_dodane_nie_licza_zastanej_biblioteki_ani_kolejnych_plikow_znanego_filmu()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var tag = Word();
        string old = Imdb(), dated = Imdb(), fresh = Imdb();
        object Movie(string copy, string title, string imdb, DateTime? at = null, Guid? library = null) => Added(syncer.Movie(copy, $"{title} {tag}", imdb, library: library), at);
        var viewer = (await ViewerAsync(api, syncer)).Browser;

        // Pierwszy import: liczy się tylko data z Jellyfina, a data z przyszłości to brak daty.
        await syncer.FullAsync(Movie("bez", "Bez daty", old), Movie("z", "Z datą", dated, DaysAgo(3)), Movie("jutro", "Z jutra", Imdb(), DaysAgo(-1)), Movie("d", "Dawny", Imdb(), DaysAgo(400)));
        await DrainAsync();
        Assert.Equal("newMovies: Z datą, Dawny", await HomeAsync(viewer, tag));

        // Później plik z datą sprzed lat jest nowy. Inna nazwa pliku i lepsza jakość znanego filmu już nie.
        await syncer.ChangesAsync(syncer.NextRevision(), [Movie("nowy", "Nowy", fresh, DaysAgo(5000)), Movie("bez2", "Bez daty", old, DaysAgo(0)), Movie("z2", "Z datą", dated, DaysAgo(0))], "bez", "z");
        await DrainAsync();
        Assert.Equal("newMovies: Nowy, Z datą, Dawny", await HomeAsync(viewer, tag));
        // Kolejna pełna synchronizacja z nowszą datą niczego nie odświeża, a nowszy plugin może uzupełnić datę zastanego pliku.
        await syncer.FullAsync(Movie("nowy", "Nowy", fresh, DaysAgo(0)), Movie("bez2", "Bez daty", old, DaysAgo(0)), Movie("z2", "Z datą", dated, DaysAgo(0)), Movie("jutro", "Z jutra", Imdb(), DaysAgo(9)), Movie("d", "Dawny", Imdb(), DaysAgo(1)));
        await DrainAsync();
        Assert.Equal("newMovies: Nowy, Z datą, Z jutra, Dawny", await HomeAsync(viewer, tag));
        // Katalog sortuje tą samą datą, a tytuły bez niej daje na koniec.
        Assert.Equal(["Nowy", "Z datą", "Z jutra", "Dawny", "Bez daty"], (await TitlesAsync(viewer, $"sort=added&available=true&q={tag}")).Select(title => title[..^tag.Length].Trim()));

        // Nowa biblioteka to znowu zastany zbiór, aż do końca pełnego przebiegu rozpoczętego po jej dodaniu.
        var library = Guid.NewGuid();
        await syncer.LibrariesAsync(syncer.Library, library);
        await syncer.ChangesAsync(syncer.NextRevision(), [Movie("b1", "Z biblioteki", Imdb(), library: library), Movie("nowy2", "Nowy", fresh, library: library)]);
        await DrainAsync();
        // Znany film w nowej bibliotece bez daty mógł tam być od lat, więc przestaje być nowością.
        Assert.Equal("newMovies: Z datą, Z jutra, Dawny", await HomeAsync(viewer, tag));
        await syncer.FullAsync(partial: true, [Movie("b1", "Z biblioteki", Imdb(), library: library)]);
        await syncer.ChangesAsync(syncer.NextRevision(), [Movie("b2", "Po niepełnym", Imdb(), library: library)]);
        await DrainAsync();
        Assert.DoesNotContain("Po niepełnym", await HomeAsync(viewer, tag));
        await syncer.FullAsync(Movie("b1", "Z biblioteki", Imdb(), library: library), Movie("d", "Dawny", Imdb()));
        await syncer.ChangesAsync(syncer.NextRevision(), [Movie("b3", "Dołożony", Imdb(), library: library)]);
        await DrainAsync();
        Assert.Equal("newMovies: Dołożony, Dawny", await HomeAsync(viewer, tag));
    }

    [Fact]
    public async Task Nowe_odcinki_daja_jeden_wpis_na_serial()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var tag = Word();
        string known = Imdb(), whole = Imdb();
        var viewer = (await ViewerAsync(api, syncer)).Browser;
        await syncer.FullAsync(Series(syncer, "s", $"Znany {tag}", known), Episode(syncer, "s1", "s"), Added(Episode(syncer, "s2", "s", number: 2), DaysAgo(300)));
        await DrainAsync();
        Assert.Equal("newSeries: Znany[1 S1E2]", await HomeAsync(viewer, tag));
        await syncer.ChangesAsync(syncer.NextRevision(), [Episode(syncer, "s3", "s", season: 2, number: 1)]);
        await DrainAsync();
        Assert.Equal("newSeries: Znany[1 S2E1]", await HomeAsync(viewer, tag));
        // Inny plik znanego odcinka to nie nowość, a cały nowy serial jest opisany inaczej niż nowe odcinki.
        await syncer.ChangesAsync(syncer.NextRevision(), [Episode(syncer, "s1b", "s"), Episode(syncer, "s4", "s", season: 2, number: 2), Series(syncer, "n", $"Nowy {tag}", whole), Episode(syncer, "n1", "n"), Episode(syncer, "n2", "n", number: 2)], "s1");
        await DrainAsync();
        var home = await HomeAsync(viewer, tag);
        Assert.Contains("Znany[2]", home);
        Assert.Contains("Nowy[serial]", home);
    }

    [Fact]
    public async Task Strona_glowna_pilnuje_dostepu_i_prywatnosci_listy()
    {
        var (api, admin, mine) = await StartAsync();
        using var _ = api;
        var tag = Word();
        string shared = Imdb(), wanted = Imdb(), have = Imdb();
        var other = await Syncer.CreateAsync(api, admin);
        // Części spoza serwerów widza są wspólne dla całej bazy, więc usuwamy z nich tytuły innych testów.
        await database.RunAsync(DbRole.Availability, $"UPDATE availability.instances SET is_active = false WHERE instance_id NOT IN ('{mine.InstanceId}', '{other.InstanceId}')");
        await database.RunAsync(DbRole.Catalog, "UPDATE catalog.media SET is_announcement = false");
        await mine.FullAsync(Added(mine.Movie("m", $"Mój {tag}", have), DaysAgo(2)));
        await other.FullAsync(Added(other.Movie("o", $"Cudzy {tag}", shared), DaysAgo(1)), Added(other.Movie("w", $"Wymarzony {tag}", wanted), DaysAgo(3000)), other.Movie("x", $"Bez daty {tag}", Imdb()));
        await DrainAsync();
        await database.RunAsync(DbRole.Catalog, $"UPDATE catalog.media SET is_announcement = true WHERE media_id = '{await MediaAsync(other, "x")}'");
        var viewer = (await ViewerAsync(api, mine)).Browser;
        foreach (var (syncer, copy) in new[] { (mine, "m"), (other, "w") })
            Assert.Equal(204, (await viewer.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = await MediaAsync(syncer, copy), saved = true })).Status);
        Assert.Equal("newMovies: Mój | elsewhere: Cudzy, Wymarzony | announcements: Bez daty", await HomeAsync(viewer, tag));

        // Cudzy serwer nie ma nazwy ani śladu, że to serwer.
        var home = (await viewer.GetAsync("/api/home?lang=pl")).Body;
        var stranger = home.GetProperty("sections").EnumerateArray().Single(section => section.GetProperty("id").GetString() == "elsewhere").GetProperty("items").EnumerateArray()
            .First(item => item.GetProperty("movie").GetProperty("title").GetString() == $"Cudzy {tag}").GetProperty("movie");
        Assert.Equal((JsonValueKind.Null, 0), (stranger.GetProperty("best").ValueKind, stranger.GetProperty("serverCount").GetInt32()));
        Assert.DoesNotContain($"{other.InstanceId}", home.ToString());

        // Dostęp do drugiego serwera: wymarzony film pojawia się od razu, choć jego plik ma wiele lat. Filmu, który już tu był, nie ma.
        await database.RunAsync(DbRole.Availability, $"""
            INSERT INTO availability.user_assignments (user_id, instance_id, granted_by)
            SELECT user_id, '{other.InstanceId}', user_id FROM availability.user_assignments WHERE instance_id = '{mine.InstanceId}'
            ON CONFLICT DO NOTHING
            """);
        Assert.Equal("newMovies: Cudzy, Mój, Wymarzony | watchlist: Wymarzony", await HomeAsync(viewer, tag));
        // Listy nie widzi nikt inny, także administrator.
        Assert.DoesNotContain("watchlist", await HomeAsync(admin, tag));

        var nobody = (await ViewerAsync(api)).Browser;
        Assert.Equal((true, false), ((await nobody.GetAsync("/api/home")).Body.GetProperty("hasTitles").GetBoolean(), (await nobody.GetAsync("/api/home")).Body.GetProperty("hasServer").GetBoolean()));
        await admin.SetStatusAsync(other.InstanceId, "blocked");
        Assert.DoesNotContain("Cudzy", await HomeAsync(nobody, tag));
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/home")).Status);
    }
}
