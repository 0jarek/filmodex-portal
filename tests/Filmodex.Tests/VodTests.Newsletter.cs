using System.Text.Json;
using Filmodex.Api.Newsletters;
using Filmodex.Data;
using Filmodex.Images;
using Microsoft.Extensions.DependencyInjection;

namespace Filmodex.Tests;

/// <summary>Newsletter na atrapie poczty.</summary>
public sealed partial class VodTests
{
    private const string Letters = "/api/admin/newsletters";
    private NewsletterService Sender => _api.Services.GetRequiredService<NewsletterService>();

    /// <summary>Portal sam też zagląda do kolejki co 10 sekund, a wtedy to wywołanie nic nie robi. Dlatego kilka prób.</summary>
    private async Task TickAsync(NewsletterService? sender = null)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await (sender ?? Sender).TickAsync(Cancel);
            await Task.Delay(20, Cancel);
        }
    }

    /// <summary>Jakby minęła minuta od ostatniej porcji.</summary>
    private Task MinuteAsync() => UserSqlAsync("UPDATE user_data.newsletter_mails SET queued_at = queued_at - interval '2 minutes'");

    private async Task<Guid> LetterAsync() => (await _admin.PostAsync(Letters, new { })).Body.GetProperty("newsletterId").GetGuid();
    private async Task<JsonElement> LetterAsync(Guid id) => Items((await _admin.GetAsync(Letters)).Body, "newsletters").Single(row => row.GetProperty("newsletterId").GetGuid() == id);
    private async Task<string> ResultAsync(Guid id) => await LetterAsync(id) is var row ? $"{row.GetProperty("state").GetString()} {Int(row, "sent")}/{Int(row, "failed")}/{Int(row, "skipped")} z {Int(row, "people")}" : "";
    private Task<Reply> StateAsync(Guid id, string state) => _admin.SendAsync(HttpMethod.Put, $"{Letters}/{id}/state", new { state });

    private async Task<Reply> WriteAsync(Guid id, object content, Guid[] titles, string kind = "template", string whenEmpty = "text", int showMax = 20, int? version = null, DateTime? since = null)
    {
        var now = (await _admin.GetAsync($"{Letters}/{id}")).Body;
        return await _admin.SendAsync(HttpMethod.Put, $"{Letters}/{id}", new
        {
            version = version ?? Int(now, "version"), kind, content, titles, since = since ?? now.GetProperty("since").GetDateTime(), until = DateTime.UtcNow.AddMinutes(1), showMax, whenEmpty,
        });
    }

    private static object Content(string subject, string intro = "Cześć!") => new { pl = new { subject, intro, outro = "Miłego oglądania", html = "" } };

    private async Task<Guid[]> NewsAsync(string expected)
    {
        var body = (await _admin.GetAsync($"{Letters}/news?since={DateTime.UtcNow.AddDays(-1):O}&until={DateTime.UtcNow.AddMinutes(1):O}&lang=pl")).Body;
        var titles = Items(body, "titles");
        Assert.Equal(expected, string.Join(", ", titles.Select(row => $"{row.GetProperty("title").GetString()} {Int(row, "episodes")} [{string.Join("+", row.GetProperty("servers").EnumerateArray().Select(name => name.GetString()))}]").Order()));
        return [.. titles.OrderBy(row => row.GetProperty("title").GetString()).Select(row => row.GetProperty("mediaId").GetGuid())];
    }

    /// <summary>Drugi serwer po pierwszym imporcie.</summary>
    private async Task<Syncer> SettledAsync(string name, string copy, string title, string tmdb)
    {
        var server = await Syncer.CreateAsync(_api, _admin);
        await CopiesSqlAsync($"UPDATE availability.instances SET name = '{name}' WHERE instance_id = '{server.InstanceId}'");
        await server.FullAsync(server.Movie(copy, title, tmdb: tmdb));
        await ProcessAsync();
        await server.Plugin.StatusAsync(_api);
        return server;
    }

    private Task<object?> QueueAsync(string what = "count(*)", string where = "true") => _database.RunAsync(DbRole.SecretsWorker, $"SELECT {what} FROM integration.mail_queue WHERE kind = 'newsletter' AND {where}");

    [Fact]
    public async Task Newsletter_ma_dla_kazdego_wlasna_liste_i_wypisuje_jednym_kliknieciem()
    {
        await using var server = new MailServer();
        await server.StartAsync();
        await ImportSeenAsync(_syncer.Movie("mam", "Dawny film", tmdb: "1"), Series("s", tmdb: "9"), Episode("s1", "s", 1, 1));
        await _syncer.Plugin.StatusAsync(_api);
        var second = await SettledAsync("Domek", "dom", "Domowy", "2");
        // Zastany zbiór obu serwerów nie jest nowością, tak samo jak lepszy plik znanego filmu.
        await NewsAsync("");
        await ChangeAsync(_syncer, _syncer.Movie("mam2", "Dawny film", tmdb: "1"), _syncer.Movie("n", "Nowy film", tmdb: "3"), Episode("s2", "s", 1, 2), Episode("s3", "s", 2, 1));
        await ChangeAsync(second, second.Movie("t", "Tajny film", tmdb: "4"));
        var titles = await NewsAsync("Nowy film 0 [Serwer domowy], Serial s 2 [Serwer domowy], Tajny film 0 [Domek]");
        // Plakat: w mailu ma być mały JPEG dołączony do wiadomości.
        var cover = new string('c', 64);
        var webp = (await SafeImage.ConvertAsync(Image(400, 600), new ImageLimits(400, 600, 50, 5000), Cancel))!;
        await _database.RunAsync(DbRole.Catalog, $"INSERT INTO catalog.covers (sha256, picture) VALUES ('{cover}', '{await _database.Pictures().SaveAsync(webp, Cancel)}')");
        await _database.RunAsync(DbRole.Catalog, $"UPDATE catalog.media SET cover_sha256 = '{cover}' WHERE media_id = '{titles[0]}'");

        var (ola, olaId, olaMail) = await MailPersonAsync();
        var (jan, janId, janMail) = await MailPersonAsync();
        await AssignAsync(janId, second);
        var (ewa, _, ewaMail) = await MailPersonAsync();
        var (off, offId, _) = await MailPersonAsync();
        Assert.Equal((403, 403, 401), ((await ola.GetAsync(Letters)).Status, (await ola.PostAsync(Letters, new { })).Status, (await _api.NewBrowser().GetAsync(Letters)).Status));

        // Bez poczty szkic i podgląd działają, a wysłać się nie da.
        var id = await LetterAsync();
        Assert.Equal(200, (await WriteAsync(id, new { pl = new { subject = "Nowości\r\nBcc: zly@zly.example", intro = "Cześć! https://example.test/a.", outro = "Na razie" }, en = new { subject = "News", intro = "Hi!", outro = "Bye" } }, titles)).Status);
        Assert.Equal("mail_not_configured", (await _admin.PostAsync($"{Letters}/{id}/send", new { })).ErrorCode);
        Assert.False((await _admin.GetAsync(Letters)).Body.GetProperty("canMail").GetBoolean());
        await Post().PublishKeyAsync(Cancel);
        Assert.Equal(204, (await SmtpAsync(server.Host, server.Port)).Status);

        // Zgoda jest domyślnie wyłączona, każdy włącza ją sam i widzi jej datę.
        Assert.Equal("newsletter_no_readers", (await _admin.PostAsync($"{Letters}/{id}/send", new { })).ErrorCode);
        Assert.False((await ola.GetAsync("/api/account/newsletter")).Body.GetProperty("enabled").GetBoolean());
        foreach (var person in new[] { ola, jan, ewa, off }) Assert.Equal(204, (await person.SendAsync(HttpMethod.Put, "/api/account/newsletter", new { enabled = true })).Status);
        var agreed = (await ola.GetAsync("/api/account/newsletter")).Body.GetProperty("agreedAt").GetDateTime();
        await ola.SendAsync(HttpMethod.Put, "/api/account/newsletter", new { enabled = true });
        Assert.Equal(agreed, (await ola.GetAsync("/api/account/newsletter")).Body.GetProperty("agreedAt").GetDateTime());
        await _database.RunAsync(DbRole.Identity, $"UPDATE identity.users SET email_verified_at = NULL WHERE user_id = '{offId}'");
        Assert.Equal(3, Int((await _admin.GetAsync(Letters)).Body, "readers"));
        await jan.SendAsync(HttpMethod.Put, "/api/account/language", new { language = "en" });

        // Podgląd „jako osoba” zna tylko jej serwery i język.
        var asOla = (await _admin.GetAsync($"{Letters}/{id}/summary?person={olaId}")).Body;
        Assert.Equal((2, 2, "pl"), (Int(asOla, "shown"), Int(asOla, "total"), asOla.GetProperty("language").GetString()));
        Assert.DoesNotContain("Tajny", asOla.GetRawText());
        Assert.DoesNotContain(olaMail, asOla.GetRawText());
        Assert.Equal("en", (await _admin.GetAsync($"{Letters}/{id}/summary?person={janId}")).Body.GetProperty("language").GetString());
        using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, $"{Letters}/{id}/preview")))
        {
            request.Headers.Add("Cookie", $"{Filmodex.Api.Accounts.SessionStore.CookieName}={_admin.Cookie}");
            var response = await _api.Http.SendAsync(request, Cancel);
            Assert.StartsWith("sandbox; default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
            var page = await response.Content.ReadAsStringAsync(Cancel);
            Assert.Contains("data:image/jpeg;base64,", page);
            Assert.Contains("Tajny film", page);
        }

        // Osoba traci serwer już po starcie. Lista powstaje dopiero przy wysyłaniu.
        Assert.Equal(204, (await _admin.PostAsync($"{Letters}/{id}/send", new { })).Status);
        Assert.Equal("newsletter_changed", (await _admin.PostAsync($"{Letters}/{id}/send", new { })).ErrorCode);
        Assert.Equal(409, (await WriteAsync(id, Content("Inny"), [])).Status);
        await TickAsync();
        Assert.Equal(3L, await QueueAsync(where: "priority = 2"));
        Assert.Equal(204, (await UnassignAsync(janId, _syncer)).Status);
        Assert.Equal(204, (await ewa.SendAsync(HttpMethod.Put, "/api/account/newsletter", new { enabled = false })).Status);
        await SendMailAsync();
        await TickAsync();
        Assert.Equal("done 2/0/1 z 3", await ResultAsync(id));
        Assert.Equal((0L, 0L), (await QueueAsync(), await UserSqlAsync("SELECT count(*) FROM user_data.newsletter_mails")));
        Assert.DoesNotContain(olaMail, (await _admin.GetAsync("/api/admin/mail")).Body.GetRawText());
        Assert.Empty(await server.ReadAsync(ewaMail));

        var text = Assert.Single(await server.ReadAsync(olaMail));
        Assert.Matches(@"- Nowy film \(Film, \d{4}\)\. Serwer domowy", text);
        Assert.Contains("Nowe odcinki: 2 (sezony 1, 2)", text);
        Assert.DoesNotContain("Tajny", text);
        Assert.Contains("- Tajny film", Assert.Single(await server.ReadAsync(janMail)));
        Assert.Contains("Hi!", (await server.ReadAsync(janMail))[0]);
        Assert.DoesNotContain("Nowy film", (await server.ReadAsync(janMail))[0]);
        var raw = await server.RawAsync(olaMail);
        Assert.DoesNotContain("\nBcc:", raw);
        Assert.Contains("List-Unsubscribe-Post: List-Unsubscribe=One-Click", raw);
        Assert.Contains("Content-Type: image/jpeg", raw);
        Assert.Contains("multipart/alternative", raw);
        Assert.DoesNotContain("image/webp", raw);
        Assert.DoesNotContain(janMail, raw);

        // Wypisanie bez logowania nie rusza powiadomień, a link powiadomień nie rusza newslettera.
        var token = System.Text.RegularExpressions.Regex.Match(text, "/unsubscribe/newsletter#([0-9a-f]{32})").Groups[1].Value;
        await UserSqlAsync($"INSERT INTO user_data.mail_preferences (user_id) VALUES ('{olaId}') ON CONFLICT DO NOTHING");
        Assert.Equal(404, (await _api.NewBrowser().SendAsync(HttpMethod.Post, $"/api/unsubscribe/{token}", null)).Status);
        Assert.Equal(204, (await _api.NewBrowser().SendAsync(HttpMethod.Post, $"/api/unsubscribe/newsletter/{token}", null)).Status);
        Assert.Equal(404, (await _api.NewBrowser().SendAsync(HttpMethod.Post, $"/api/unsubscribe/newsletter/{Guid.NewGuid():N}", null)).Status);
        Assert.False((await ola.GetAsync("/api/account/newsletter")).Body.GetProperty("enabled").GetBoolean());
        Assert.False((await ola.GetAsync("/api/account/mail")).Body.GetProperty("stopped").GetBoolean());
        Assert.Equal(204, (await _api.NewBrowser().SendAsync(HttpMethod.Post, $"/api/unsubscribe/newsletter/{token}/undo", null)).Status);
        Assert.True((await ola.GetAsync("/api/account/newsletter")).Body.GetProperty("agreedAt").GetDateTime() > agreed);

        // Następny szkic zaczyna się tam, gdzie skończył się poprzedni.
        var next = (await _admin.GetAsync($"{Letters}/{await LetterAsync()}")).Body;
        Assert.True(next.GetProperty("since").GetDateTime() > DateTime.UtcNow.AddMinutes(-5));
        Assert.DoesNotContain(_logs, line => line.Contains("film", StringComparison.OrdinalIgnoreCase) || line.Contains("@example.test", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Newsletter_do_200_osob_mozna_zatrzymac_a_restart_nic_nie_dubluje()
    {
        await using var server = new MailServer();
        await server.StartAsync();
        await ImportSeenAsync(_syncer.Movie("mam", "Dawny film", tmdb: "1"));
        await _syncer.Plugin.StatusAsync(_api);
        await ChangeAsync(_syncer, _syncer.Movie("n", "Nowy film", tmdb: "3"));
        await Post().PublishKeyAsync(Cancel);
        Assert.Equal(204, (await SmtpAsync(server.Host, server.Port)).Status);
        await _database.RunAsync(DbRole.Identity,
            """
            INSERT INTO identity.users (user_id, email, email_normalized, display_name, password_hash, email_verified_at)
            SELECT gen_random_uuid(), 'czytelnik' || n || '@example.test', 'czytelnik' || n || '@example.test', 'Czytelnik', 'x', now() FROM generate_series(1, 200) n
            """);
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.users SET blocked_at = now() WHERE email = 'czytelnik200@example.test'");
        var ids = ((string)(await _database.RunAsync(DbRole.Identity, "SELECT string_agg(user_id::text, ',' ORDER BY length(email), email) FROM identity.users WHERE email LIKE 'czytelnik%'"))!).Split(',');
        await UserSqlAsync($"INSERT INTO user_data.newsletter_people (user_id) SELECT unnest('{{{string.Join(',', ids)}}}'::uuid[])");

        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Letters}/settings", new { perMinute = 120 })).Status);
        Assert.Equal(422, (await _admin.SendAsync(HttpMethod.Put, $"{Letters}/settings", new { perMinute = 0 })).Status);
        var id = await LetterAsync();
        Assert.Equal(200, (await WriteAsync(id, Content("Do wszystkich"), await NewsAsync("Nowy film 0 [Serwer domowy]"))).Status);
        Assert.Equal(204, (await _admin.PostAsync($"{Letters}/{id}/send", new { })).Status);
        Assert.Equal("sending 0/0/0 z 199", await ResultAsync(id));

        // Tempo: najwyżej 120 na minutę, także gdy worker stoi, i to przez dwie repliki naraz.
        using var second = new TestApi(_database);
        var other = second.Services.GetRequiredService<NewsletterService>();
        for (var attempt = 0; attempt < 6; attempt++) await Task.WhenAll(TickAsync(), TickAsync(other));
        Assert.Equal(120L, await QueueAsync());
        await MinuteAsync();
        await TickAsync();
        Assert.Equal(120L, await QueueAsync());

        // W środku wysyłki sprawa techniczna idzie przed resztą.
        var post = Post();
        for (var sent = 0; sent < 5; sent++) Assert.True(await post.ProcessNextAsync(Cancel));
        Assert.Equal(202, (await _admin.PostAsync("/api/admin/mail/test", new { email = "techniczna@example.test", language = "pl" })).Status);
        Assert.True(await post.ProcessNextAsync(Cancel));
        Assert.Single(await server.ReadAsync("techniczna@example.test"));

        // Zatrzymanie zabiera z kolejki to, co jeszcze nie wyszło, a wiadomość, którą worker właśnie zaczął, zaraz potem. Drugi newsletter musi poczekać.
        await _database.RunAsync(DbRole.SecretsWorker, "UPDATE integration.mail_queue SET attempts = 1 WHERE mail_id = (SELECT mail_id FROM integration.mail_queue WHERE kind = 'newsletter' AND status = 'queued' LIMIT 1)");
        Assert.Equal(204, (await StateAsync(id, "paused")).Status);
        Assert.Equal(1L, await QueueAsync(where: "status = 'queued'"));
        await SendMailAsync();
        await TickAsync();
        Assert.Equal(0L, await QueueAsync());
        Assert.Equal("paused 5/0/0 z 199", await ResultAsync(id));
        var waiting = await LetterAsync();
        await WriteAsync(waiting, Content("Drugi"), []);
        Assert.Equal("newsletter_busy", (await _admin.PostAsync($"{Letters}/{waiting}/send", new { })).ErrorCode);

        // Wypisanie i usunięcie adresu w trakcie. Potem dwa workery i dwie repliki naraz, z przerwami jak po restarcie.
        await UserSqlAsync($"UPDATE user_data.newsletter_people SET stopped_at = now() WHERE user_id = '{ids[198]}'");
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.users SET email_verified_at = NULL WHERE email = 'czytelnik198@example.test'");
        Assert.Equal(204, (await StateAsync(id, "sending")).Status);
        for (var round = 0; round < 12 && !(await ResultAsync(id)).StartsWith("done", StringComparison.Ordinal); round++)
        {
            await MinuteAsync();
            await Task.WhenAll(TickAsync(), TickAsync(other));
            await Task.WhenAll(SendMailAsync(Post()), SendMailAsync(Post()));
            await TickAsync();
        }

        Assert.Equal("done 197/0/2 z 199", await ResultAsync(id));
        Assert.Equal(198, await server.CountAsync()); // 197 i jedna techniczna, więc nikt nie dostał dwóch.
        Assert.Single(await server.ReadAsync("czytelnik1@example.test"));
        Assert.Empty(await server.ReadAsync("czytelnik198@example.test"));
        Assert.Empty(await server.ReadAsync("czytelnik199@example.test"));
        Assert.Empty(await server.ReadAsync("czytelnik200@example.test"));
    }

    [Fact]
    public async Task Newsletter_przerwany_nie_wraca_a_zaplanowany_czeka_na_swoja_godzine()
    {
        await ImportSeenAsync(_syncer.Movie("mam", "Dawny film", tmdb: "1"));
        await _syncer.Plugin.StatusAsync(_api);
        await Post().PublishKeyAsync(Cancel);
        using var silent = new SilentMail();
        Assert.Equal(204, (await SmtpAsync("127.0.0.1", silent.Port)).Status);
        var (ola, olaId, email) = await MailPersonAsync();
        await ola.SendAsync(HttpMethod.Put, "/api/account/newsletter", new { enabled = true });

        // Szkic: wersja pilnuje dwóch kart, a braki są nazwane.
        var id = await LetterAsync();
        Assert.Equal("newsletter_incomplete", (await _admin.PostAsync($"{Letters}/{id}/send", new { })).ErrorCode);
        var saved = await WriteAsync(id, new { pl = new { subject = "", html = "<p>Treść {{liczba}}</p><script>x</script>" } }, [], "html");
        Assert.Equal("""["subject_pl"] script False""", $"{saved.Body.GetProperty("check").GetProperty("missing").GetRawText()} {saved.Body.GetProperty("check").GetProperty("removed")[0].GetProperty("name").GetString()} {saved.Body.GetProperty("check").GetProperty("withList").GetBoolean()}");
        Assert.Equal("newsletter_changed", (await WriteAsync(id, Content("Stara karta"), [], version: 1)).ErrorCode);
        Assert.Equal("newsletter_incomplete", (await _admin.PostAsync($"{Letters}/{id}/test", new { })).ErrorCode);
        Assert.Equal("invalid_period", (await WriteAsync(id, Content("Okres"), [], since: DateTime.UtcNow.AddDays(1))).ErrorCode);
        Assert.Equal("newsletter_too_long", (await WriteAsync(id, Content("Długi", new string('a', 10_001)), [])).ErrorCode);
        Assert.Equal(200, (await WriteAsync(id, Content("Zaplanowany"), [])).Status);

        // Zaplanowany można odwołać, a o swojej godzinie rusza sam.
        Assert.Equal("invalid_send_time", (await _admin.PostAsync($"{Letters}/{id}/send", new { at = DateTime.UtcNow.AddMinutes(-1) })).ErrorCode);
        Assert.Equal(204, (await _admin.PostAsync($"{Letters}/{id}/send", new { at = DateTime.UtcNow.AddHours(1) })).Status);
        await TickAsync();
        Assert.Equal("scheduled 0/0/0 z 0", await ResultAsync(id));
        Assert.Equal(204, (await StateAsync(id, "draft")).Status);
        Assert.Equal(204, (await _admin.PostAsync($"{Letters}/{id}/send", new { at = DateTime.UtcNow.AddHours(1) })).Status);
        await UserSqlAsync("UPDATE user_data.newsletters SET scheduled_at = now() - interval '1 second' WHERE state = 'scheduled'");
        await TickAsync();
        Assert.Equal("sending 0/0/0 z 1", await ResultAsync(id));

        // Worker pada, gdy serwer poczty ma już treść. Nie wiadomo, czy doszła, więc drugi raz nie wychodzi.
        _ = Post().ProcessNextAsync(Cancel);
        await silent.Received.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        await _database.RunAsync(DbRole.SecretsWorker, "UPDATE integration.mail_queue SET next_attempt_at = now() WHERE status = 'queued'");
        await SendMailAsync();
        await TickAsync();
        Assert.Equal("done 0/1/0 z 1", await ResultAsync(id));
        Assert.Equal("interrupted", (await LetterAsync(id)).GetProperty("error").GetString());
        Assert.Equal(1, silent.Connections);

        // Serwer poczty nie działa: wiadomość czeka na kolejną próbę, a zakończenie wysyłki ją zabiera.
        Assert.Equal(204, (await SmtpAsync("127.0.0.1", 1)).Status);
        var stopped = await LetterAsync();
        await WriteAsync(stopped, Content("Awaria"), []);
        await _admin.PostAsync($"{Letters}/{stopped}/send", new { });
        await TickAsync();
        await SendMailAsync();
        await TickAsync();
        Assert.Equal("connection", (await LetterAsync(stopped)).GetProperty("error").GetString());
        Assert.Equal(204, (await StateAsync(stopped, "paused")).Status);
        Assert.Equal(0L, await QueueAsync());
        Assert.Equal(204, (await StateAsync(stopped, "stopped")).Status);
        Assert.Equal("stopped 0/0/1 z 1", await ResultAsync(stopped));
        Assert.Equal(409, (await StateAsync(stopped, "sending")).Status);

        // Kto nie ma nowości, nie dostaje nic, jeśli tak wybrano. Próbny mail do siebie wychodzi zawsze, ale tylko pod potwierdzony adres.
        await using var server = new MailServer();
        await server.StartAsync();
        Assert.Equal(204, (await SmtpAsync(server.Host, server.Port)).Status);
        var quiet = await LetterAsync();
        await WriteAsync(quiet, Content("Tylko z nowością"), [], whenEmpty: "nothing");
        Assert.True((await _admin.GetAsync($"{Letters}/{quiet}/summary?person={olaId}")).Body.GetProperty("skipped").GetBoolean());
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.users SET email_verified_at = NULL WHERE is_main_admin");
        Assert.Equal("email_not_verified", (await _admin.PostAsync($"{Letters}/{quiet}/test", new { })).ErrorCode);
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.users SET email_verified_at = now() WHERE is_main_admin");
        Assert.Equal(202, (await _admin.PostAsync($"{Letters}/{quiet}/test?lang=en", new { })).Status);
        await _admin.PostAsync($"{Letters}/{quiet}/send", new { });
        await TickAsync();
        await SendMailAsync();
        await TickAsync();
        Assert.Equal("done 0/0/1 z 1", await ResultAsync(quiet));
        Assert.Empty(await server.ReadAsync(email));
        Assert.Contains("Subject: [Test] ", await server.RawAsync(TestApi.AdminEmail));

        // Usunięcie konta zabiera zgodę i czekającą wiadomość.
        var last = await LetterAsync();
        await WriteAsync(last, Content("Ostatni"), []);
        await _admin.PostAsync($"{Letters}/{last}/send", new { });
        await TickAsync();
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.sessions SET confirmed_at = now()");
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Delete, "/api/account", null)).Status);
        await SendMailAsync();
        await TickAsync();
        Assert.Equal("done 0/0/1 z 1", await ResultAsync(last));
        Assert.Equal(0L, await UserSqlAsync($"SELECT count(*) FROM user_data.newsletter_people WHERE user_id = '{olaId}'"));
        Assert.DoesNotContain("Ostatni", string.Join('\n', await server.ReadAsync(email)));
    }

    [Theory]
    [InlineData("user_data.newsletters")]
    [InlineData("user_data.newsletter_people")]
    [InlineData("user_data.newsletter_mails")]
    [InlineData("user_data.newsletter_settings")]
    public async Task Worker_i_wyszukiwarka_nie_czytaja_newslettera(string table)
    {
        foreach (var role in new[] { DbRole.Catalog, DbRole.Availability, DbRole.Search }) await _database.AssertDeniedAsync(role, $"SELECT count(*) FROM {table}");
        await _database.AssertDeniedAsync(DbRole.Availability, "SELECT * FROM user_data.newsletter_readers()");
        await _database.AssertDeniedAsync(DbRole.Availability, "SELECT user_data.start_newsletter(gen_random_uuid())");
        await _database.AssertDeniedAsync(DbRole.Catalog, "SELECT * FROM availability.newsletter_titles(gen_random_uuid())");
    }
}
