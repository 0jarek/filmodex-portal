using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Małe zdjęcia przy nazwiskach.</summary>
public sealed partial class VodTests
{
    private static string Face(int id, int gender, string? photo) => JsonSerializer.Serialize(new { id, name = $"Osoba {id}", character = "Rola", profile_path = photo, gender, order = id, known_for_department = "Acting" });
    private Task<Reply> FacesAsync(params int[] personIds) => _admin.PostAsync("/api/people/faces", new { personIds });
    private static string Faces(Reply reply) => string.Join(',', Items(reply.Body, "faces").Select(face => Int(face, "personId")).Order()) + (reply.Body.GetProperty("waiting").GetBoolean() ? " czeka" : "");

    private async Task FacesTitleAsync()
    {
        _answers["/3/movie/1"] = (200, Credits(1, [Face(11, 1, "/a.jpg"), Face(12, 2, "/b.jpg"), Face(13, 3, null), Face(14, 0, "/d.jpg")], []));
        foreach (var name in new[] { "a", "b", "d", "nowe" }) _images[$"{name}.jpg"] = (200, Image(185, 278));
        await ImportSeenAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
    }

    [Fact]
    public async Task Zdjecia_przychodza_tylko_dla_osob_ktore_ktos_widzi_i_raz()
    {
        await FacesTitleAsync();
        _requests.Clear();
        var people = Items(await TitleAsync("a"), "people");
        Assert.Equal(["11 female True", "12 male True", "13  False", "14  True"], people.Select(person => $"{person.GetProperty("personId")} {person.GetProperty("figure")} {person.GetProperty("mayAsk").GetBoolean()}"));
        // Samo otwarcie strony niczego nie zamawia: robi to dopiero lista widocznych osób.
        await DrainDetailsAsync();
        Assert.Empty(_imageRequests);

        Assert.Equal(" czeka", Faces(await FacesAsync(11, 12, 13)));
        Assert.Equal(" czeka", Faces(await FacesAsync(11, 12, 13)));
        await DrainDetailsAsync();
        Assert.Equal(["/t/p/w185/a.jpg", "/t/p/w185/b.jpg"], _imageRequests.Order());
        Assert.Empty(_requests); // API TMDB nie jest potrzebne.
        Assert.Equal("11,12", Faces(await FacesAsync(11, 12, 13)));
        var url = Items(await TitleAsync("a"), "people")[0].GetProperty("faceUrl").GetString()!;
        Assert.StartsWith("/api/people/11/face?v=", url);
        Assert.Equal((200, 404), ((await _admin.GetAsync("/api/people/11/photo")).Status == 404 ? 200 : 0, (await _admin.GetAsync("/api/people/14/face")).Status));
        using var anonymous = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, url));
        Assert.Equal(401, (int)(await _api.Http.SendAsync(anonymous, Cancel)).StatusCode);

        // Nowa nazwa pliku w TMDB i upływ czasu niczego nie zmieniają. Zdjęcie jest też w wyszukiwarce.
        _imageRequests.Clear();
        _answers["/3/movie/1"] = (200, Credits(1, [Face(11, 1, "/nowe.jpg"), Face(12, 2, "/b.jpg")], []));
        await AgeAsync("next_check_at = now()");
        await SqlAsync("UPDATE catalog.person_faces SET face_at = now() - interval '400 days'");
        await DrainAsync();
        Assert.Equal("11,12", Faces(await FacesAsync(11, 12)));
        await DrainDetailsAsync();
        Assert.Empty(_imageRequests);
        Assert.Contains("/api/people/11/face", (await _admin.GetAsync("/api/movies/suggest?q=osoba%2011")).Body.GetRawText());

        // Nieznana osoba i za długa lista.
        Assert.Equal("", Faces(await FacesAsync(999)));
        Assert.Equal((422, 422), ((await FacesAsync()).Status, (await FacesAsync([.. Enumerable.Range(1, 101)])).Status));
        await SaveAsync(enabled: false);
        Assert.Equal(("", 404), (Faces(await FacesAsync(11, 12)), (await _admin.GetAsync("/api/people/11/face")).Status));
    }

    [Fact]
    public async Task Male_zdjecie_powstaje_z_duzego_i_ma_wlasny_limit()
    {
        await FacesTitleAsync();
        _answers["/3/person/11"] = (200, """{"id":11,"name":"Osoba 11","profile_path":"/a.jpg","biography":"","translations":{"translations":[]}}""");
        _images["a.jpg"] = (200, Image(400, 600));
        await OpenAsync("/api/people/11");
        await DrainDetailsAsync();
        _imageRequests.Clear();
        await FacesAsync(11);
        await DrainDetailsAsync();
        Assert.Empty(_imageRequests);
        Assert.Equal("11", Faces(await FacesAsync(11)));
        Assert.True((long)(await SqlAsync("SELECT p.bytes - f.bytes FROM catalog.person_details d JOIN catalog.pictures p ON p.sha256 = d.photo JOIN catalog.person_faces n USING (person_id) JOIN catalog.pictures f ON f.sha256 = n.face WHERE person_id = 11"))! > 0);

        // Otwieranie tytułów nie zużywa limitu stron osób, a powtórne pytania o to samo nie zużywają żadnego.
        await _database.RunAsync(DbRole.Identity, "DELETE FROM identity.rate_limits");
        for (var i = 0; i < 5; i++) await FacesAsync(12);
        Assert.Equal(1L, await _database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.rate_limits WHERE hits = 1"));
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.rate_limits SET hits = 120");
        Assert.Equal("", Faces(await FacesAsync(14)));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.person_faces WHERE person_id = 14"));

        // Uszkodzony plik: po trzech próbach spokój, a po dobie następna szansa.
        await _database.RunAsync(DbRole.Identity, "DELETE FROM identity.rate_limits");
        _images["d.jpg"] = (200, [1, 2, 3]);
        await FacesAsync(14);
        for (var i = 0; i < 4; i++)
        {
            await SqlAsync("UPDATE catalog.person_faces SET face_next_at = now() WHERE face_next_at IS NOT NULL");
            await DrainDetailsAsync();
        }
        _imageRequests.Clear();
        await SqlAsync("UPDATE catalog.person_faces SET face_next_at = NULL WHERE person_id = 14");
        await FacesAsync(14);
        await DrainDetailsAsync();
        Assert.Empty(_imageRequests);
        _images["d.jpg"] = (200, Image(185, 278));
        await SqlAsync("UPDATE catalog.person_faces SET asked_at = now() - interval '25 hours' WHERE person_id = 14");
        await FacesAsync(14);
        await DrainDetailsAsync();
        Assert.Equal("14", Faces(await FacesAsync(14)));
    }

    [Fact]
    public async Task Bledne_zdjecie_znika_od_razu_i_wraca_dopiero_inny_plik()
    {
        await FacesTitleAsync();
        string Answer(string photo) => $$$"""{"id":11,"name":"Osoba 11","profile_path":"{{{photo}}}","biography":"","translations":{"translations":[]}}""";
        _answers["/3/person/11"] = (200, Answer("/a.jpg"));
        await OpenAsync("/api/people/11");
        await FacesAsync(11);
        await DrainDetailsAsync();
        const string mark = "/api/admin/people/11/wrong-photo";
        async Task<(bool Photo, bool Wrong, string Face)> SeeAsync()
        {
            var person = (await OpenAsync("/api/people/11")).Body;
            return (person.GetProperty("photoUrl").ValueKind == JsonValueKind.String, person.GetProperty("photoIsWrong").GetBoolean(), Faces(await FacesAsync(11)));
        }
        Assert.Equal((true, false, "11"), await SeeAsync());

        var user = (await PersonAsync(false, _syncer.InstanceId)).Browser;
        Assert.Equal((403, 403), ((await user.SendAsync(HttpMethod.Put, mark, new { })).Status, (await user.SendAsync(HttpMethod.Delete, mark, null)).Status));
        Assert.Equal(404, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/people/12/wrong-photo", new { })).Status);

        // Ten sam plik w TMDB: zostaje rysunek i nic się nie pobiera.
        var moderator = (await PersonAsync(true)).Browser;
        Assert.Equal(204, (await moderator.SendAsync(HttpMethod.Put, mark, new { })).Status);
        Assert.Equal((false, true, ""), await SeeAsync());
        Assert.Equal((404, 404), ((await _admin.GetAsync("/api/people/11/photo")).Status, (await _admin.GetAsync("/api/people/11/face")).Status));
        _imageRequests.Clear();
        _requests.Clear();
        await DrainDetailsAsync();
        Assert.Single(_requests);
        Assert.Empty(_imageRequests);
        Assert.Equal((false, true, ""), await SeeAsync());

        // Cofnięcie przywraca obraz bez pobierania.
        Assert.Equal(204, (await moderator.SendAsync(HttpMethod.Delete, mark, null)).Status);
        Assert.Equal((true, false, "11"), await SeeAsync());
        Assert.Equal(404, (await moderator.SendAsync(HttpMethod.Delete, mark, null)).Status);

        // TMDB ma już inny plik.
        _answers["/3/person/11"] = (200, Answer("/nowe.jpg"));
        await moderator.SendAsync(HttpMethod.Put, mark, new { });
        await DrainDetailsAsync();
        await FacesAsync(11);
        await DrainDetailsAsync();
        Assert.Equal((true, false, "11"), await SeeAsync());
        Assert.Equal("/t/p/h632/nowe.jpg", Assert.Single(_imageRequests)); // Małe powstało z dużego.
        var journal = (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText();
        Assert.Contains("photo_marked_wrong", journal);
        Assert.Contains("photo_mark_undone", journal);
    }
}
