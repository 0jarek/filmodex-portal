using System.Text;
using Filmodex.Api.Suggestions;

namespace Filmodex.Tests;

/// <summary>Układanie podpowiedzi na małych katalogach ze zmyślonymi tytułami, w których dobra kolejność jest oczywista dla człowieka.</summary>
public sealed class TasteTests
{
    private static readonly DateTime Today = new(2026, 12, 27, 15, 0, 0, DateTimeKind.Utc);
    private readonly Dictionary<string, TasteTitle> _titles = [];
    private readonly Dictionary<int, List<Guid?>> _collections = [];
    private readonly List<Signal> _signals = [];
    private readonly HashSet<string> _outside = [];
    private readonly List<NewSeason> _seasons = [];

    /// <summary>„komedia,dramat FR 1995 reż:Nowak gra:Lis,Sowa jęz:fr kol:3 dzieło:7 ocena:1.2”</summary>
    private void Add(string name, string text, bool series = false, bool outside = false, bool upcoming = false)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? After(string prefix) => words.FirstOrDefault(word => word.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
        TastePerson[] People(string prefix) => [.. (After(prefix)?.Split(',') ?? []).Select(person => new TastePerson(null, person))];
        var plain = words.Where(word => !word.Contains(':')).ToArray();
        int? collection = After("kol:") is { } number ? int.Parse(number) : null;
        // Stały numer, żeby wynik testu nie zależał od losu.
        var id = new Guid(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(name)));
        _titles.Add(name, new TasteTitle(id, series, plain.Where(word => int.TryParse(word, out _)).Select(int.Parse).Cast<int?>().FirstOrDefault(),
            [.. plain.Where(word => char.IsLower(word[0])).SelectMany(word => word.Split(','))], [.. plain.Where(word => char.IsUpper(word[0]))], After("jęz:"),
            People("reż:"), People("twórca:"), People("gra:"), [], collection, upcoming, After("ocena:") is { } better ? double.Parse(better, System.Globalization.CultureInfo.InvariantCulture) : null,
            Stories: After("dzieło:")?.Split(',').Select(int.Parse).ToArray()));
        if (outside) _outside.Add(name);
        if (collection is not { } part) return;
        if (!_collections.TryGetValue(part, out var parts)) _collections[part] = parts = [];
        if (!upcoming) parts.Add(id);
    }

    /// <summary>Tło: po kilka tytułów każdego rodzaju, żeby żadna cecha nie była wyjątkowa.</summary>
    private void Background(int each = 3)
    {
        foreach (var genre in new[] { "komedia", "dramat", "horror", "akcja", "western" })
            foreach (var country in new[] { "FR", "US", "PL" })
                for (var number = 1; number <= each; number++) Add($"tło {genre} {country} {number}", $"{genre} {country} {1960 + number % 4 * 10} reż:T{genre}{country}{number}");
    }

    private void Tell(string name, SignalKind kind, int? rating = null, int daysAgo = 10) =>
        _signals.Add(new Signal(_titles[name].Id, kind, Today.AddDays(-daysAgo), rating, kind is SignalKind.Watched or SignalKind.Rated));

    private TasteRanking Ranking(DateTime? day = null, Guid? person = null)
    {
        var known = _signals.Select(signal => signal.Title).ToHashSet();
        return new TasteRanking(new TasteCatalog([.. _titles.Values], _collections.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray())),
            new Person(person ?? new Guid("11111111-1111-1111-1111-111111111111"), _signals, known, _signals.Where(signal => signal.Watched).Select(signal => signal.Title).ToHashSet(),
                _titles.Where(entry => !_outside.Contains(entry.Key)).Select(entry => entry.Value.Id).ToHashSet(), _seasons), day ?? Today);
    }

    private string Name(Guid id) => _titles.Single(entry => entry.Value.Id == id).Key;

    private string[] Chosen(bool here = true, bool? series = null, DateTime? day = null, int count = 10) => [.. Ranking(day).Choose(here, series, null, count).Select(pick => Name(pick.Title))];

    /// <summary>„tytuł: powód”, tak jak przeczyta to człowiek.</summary>
    private string Reason(Pick pick) => $"{Name(pick.Title)}: {Text(pick.Reason)}";

    private string Text(Part part)
    {
        string Titles() => string.Join(", ", (part.Titles ?? []).Select(signal => Name(signal.Title) + (signal.Rating is { } rating ? $" {rating}/10" : "")));
        static string Of(Feature feature) => feature.Name ?? string.Join(" ", new[] { feature.Key, feature.Second }.OfType<string>());
        return part.Kind switch
        {
            "next" => $"następna część po {Titles()}",
            "season" => $"nowy sezon {part.Season!.Season}, poprzedni obejrzany",
            "because" => $"bo {_titles.Single(entry => entry.Value.Id == part.Titles![0].Title).Key} ({part.Titles![0].Kind}{(part.Titles[0].Rating is { } rating ? $" {rating}/10" : "")}), łączy je: {string.Join(", ", part.Links!.Select(Of))}",
            _ => $"{part.Kind} {(part.Feature is null ? "" : Of(part.Feature))} ({part.Count}: {Titles()}) {(part.Effect > 0 ? "+" : "-")}",
        };
    }

    [Fact]
    public void Kto_lubi_francuskie_komedie_dostaje_francuskie_komedie()
    {
        Background();
        for (var number = 1; number <= 4; number++) Add($"widziana {number}", $"komedia FR 1985 reż:W{number}");
        Add("Francuska komedia", "komedia FR 1985 reż:A");
        Add("Amerykański horror", "horror US 1985 reż:B");
        for (var number = 1; number <= 4; number++) Tell($"widziana {number}", SignalKind.Watched);

        var picks = Ranking().Choose(true, null, null, 10);
        Assert.Equal("Francuska komedia", Name(picks[0].Title));
        Assert.StartsWith("mix komedia FR (4: ", Text(picks[0].Reason));
        Assert.Equal(4, picks[0].Reason.Watched);
        Assert.DoesNotContain("Amerykański horror", picks.Select(pick => Name(pick.Title)));
        // Każdy powód naprawdę podniósł wynik.
        Assert.All(picks, pick => Assert.True(pick.Reason.Effect > 0));
    }

    [Fact]
    public void Wspolny_rezyser_znaczy_wiecej_niz_aktor_a_aktor_wiecej_niz_gatunek()
    {
        Background();
        Add("Ulubiony", "dramat PL 1995 reż:Nowak gra:Lis");
        Add("Tego reżysera", "western US 2015 reż:Nowak gra:Żbik");
        Add("Z tym aktorem", "western US 2015 reż:C gra:Lis");
        Add("Z nikim", "western US 2015 reż:D gra:Ryś");
        Add("Ten gatunek", "dramat US 2015 reż:E gra:Kos");
        Tell("Ulubiony", SignalKind.Rated, 9);
        var order = Chosen();
        Assert.True(Array.IndexOf(order, "Tego reżysera") < Array.IndexOf(order, "Z tym aktorem"), string.Join(", ", order));
        Assert.True(Array.IndexOf(order, "Z tym aktorem") < Array.IndexOf(order, "Ten gatunek") || !order.Contains("Ten gatunek"), string.Join(", ", order));
        Assert.DoesNotContain("Z nikim", order);
        Assert.Contains("Tego reżysera: bo Ulubiony (Rated 9/10), łączy je: Nowak", Ranking().Choose(true, null, null, 10).Select(Reason));
    }

    [Fact]
    public void Niska_ocena_odejmuje_a_nie_tylko_dodaje_mniej()
    {
        Background();
        for (var number = 1; number <= 3; number++)
        {
            Add($"dobry {number}", $"akcja US 1995 reż:D{number}");
            Tell($"dobry {number}", SignalKind.Rated, 8);
            Add($"zły {number}", $"akcja US 1995 reż:Zły gra:Z{number}");
            Tell($"zły {number}", SignalKind.Rated, 2);
        }

        Add("Akcja kogoś innego", "akcja US 1995 reż:Inny");
        Add("Akcja złego reżysera", "akcja US 1995 reż:Zły");
        Assert.DoesNotContain("Akcja złego reżysera", Chosen(count: 50));
        // Same złe oceny to jeszcze nie gust.
        _signals.RemoveAll(signal => signal.Rating == 8);
        Assert.False(Ranking().HasTaste);
        Assert.Empty(Chosen());
    }

    [Fact]
    public void Nowsze_licza_sie_bardziej_niz_dawne()
    {
        Background();
        Add("dawny", "horror US 1995 reż:H");
        Add("niedawny", "western PL 1995 reż:W");
        Add("Horror", "horror US 1995 reż:H");
        Add("Western", "western PL 1995 reż:W");
        Tell("dawny", SignalKind.Watched, daysAgo: 2000);
        Tell("niedawny", SignalKind.Watched, daysAgo: 5);
        Assert.Equal(["Western", "Horror"], Chosen().Where(name => !name.StartsWith("tło")));
    }

    [Fact]
    public void Z_kolekcji_tylko_najblizsza_nieobejrzana_czesc()
    {
        Background();
        for (var part = 1; part <= 5; part++) Add($"Smok {part}", $"akcja US 1995 reż:S kol:1");
        for (var part = 1; part <= 3; part++) Add($"Nieznana {part}", $"akcja US 1995 reż:N kol:2", outside: part == 2);
        for (var part = 1; part <= 3; part++) Add($"Nudna {part}", $"akcja US 1995 reż:Z kol:3");
        Tell("Smok 1", SignalKind.Rated, 9);
        Tell("Smok 2", SignalKind.Rated, 8);
        Tell("Nudna 1", SignalKind.Rated, 2);
        var picks = Ranking().Choose(true, null, null, 50);
        var names = picks.Select(pick => Name(pick.Title)).ToArray();
        Assert.Equal("Smok 3: następna część po Smok 2 8/10", Reason(picks[0]));
        Assert.DoesNotContain(names, name => name is "Smok 4" or "Smok 5" or "Nieznana 2" or "Nieznana 3" or "Nudna 3");
        Assert.DoesNotContain(picks, pick => Name(pick.Title) == "Nudna 2" && pick.Reason.Kind == "next");

        // Gdy drugiej części nie ma na serwerach, trzecia nie wchodzi na jej miejsce, a druga jest w grupie spoza serwerów.
        Tell("Nieznana 1", SignalKind.Watched);
        Assert.DoesNotContain("Nieznana 3", Chosen(count: 50));
        Assert.Equal("Nieznana 2", Chosen(here: false)[0]);
        // Tak samo, gdy portal nie zna środkowej części.
        _collections[1][2] = null;
        Assert.DoesNotContain(Chosen(count: 50), name => name.StartsWith("Smok"));
    }

    [Fact]
    public void Nowy_sezon_to_osobny_powod_chyba_ze_serial_sie_nie_podobal()
    {
        Background();
        Add("Serial", "dramat PL 2015 twórca:T", series: true);
        Tell("Serial", SignalKind.Watched);
        _seasons.Add(new NewSeason(_titles["Serial"].Id, 3, 2));
        Assert.Equal("Serial: nowy sezon 3, poprzedni obejrzany", Reason(Ranking().Choose(true, true, null, 5)[0]));
        Assert.DoesNotContain("Serial", Chosen(series: false));
        _signals.Clear();
        Tell("Serial", SignalKind.Rated, 3);
        Assert.DoesNotContain("Serial", Chosen(series: true));
    }

    [Fact]
    public void Ocena_rozstrzyga_miedzy_podobnymi_ale_nie_zastepuje_gustu()
    {
        Background();
        Add("wzór", "komedia FR 1995 reż:K");
        Tell("wzór", SignalKind.Rated, 10);
        Add("Słabsza", "komedia FR 1995 reż:K ocena:-2");
        Add("Bez ocen", "komedia FR 1995 reż:K");
        Add("Arcydzieło obok", "western US 1965 reż:X ocena:3");
        Add("Lepsza", "komedia FR 1995 reż:K ocena:2");
        Assert.Equal(["Lepsza", "Bez ocen"], Chosen(count: 2));
        Assert.DoesNotContain("Arcydzieło obok", Chosen(count: 50));
    }

    [Fact]
    public void Wsrod_dziesieciu_najwyzej_dwa_jednego_rezysera_i_jeden_z_kolekcji()
    {
        Background(40);
        Add("wzór", "komedia FR 1995 reż:K gra:G");
        Tell("wzór", SignalKind.Rated, 10);
        for (var number = 1; number <= 12; number++) Add($"Reżysera {number}", "komedia FR 1995 reż:K");
        for (var number = 1; number <= 12; number++) Add($"Inna {number}", $"komedia FR 1995 reż:I{number}");
        var order = Chosen(count: 30);
        for (var start = 0; start + 10 <= order.Length; start++) Assert.InRange(order[start..(start + 10)].Count(name => name.StartsWith("Reżysera")), 0, 2);
        Assert.StartsWith("Reżysera", order[0]);
        Assert.True(order.Length >= 5, string.Join(", ", order));
    }

    [Fact]
    public void Dziesiec_wersji_jednej_historii_nie_zapelnia_podpowiedzi()
    {
        Background(40);
        Add("wzór", "komedia FR 1995 reż:K gra:G");
        Tell("wzór", SignalKind.Rated, 10);
        for (var number = 1; number <= 10; number++) Add($"Wigilia {number}", $"komedia FR 1995 reż:W{number} dzieło:7{(number == 1 ? ",8" : "")}");
        for (var number = 1; number <= 12; number++) Add($"Inna {number}", $"komedia FR 1995 reż:I{number}");
        var order = Chosen(count: 30);
        for (var start = 0; start + 10 <= order.Length; start++) Assert.InRange(order[start..(start + 10)].Count(name => name.StartsWith("Wigilia")), 0, 1);
        Assert.Contains(order[..10], name => name.StartsWith("Wigilia"));
    }

    [Fact]
    public void Przez_caly_dzien_to_samo_a_jutro_troche_inaczej()
    {
        Background(40);
        Add("wzór", "komedia FR 1995 reż:K");
        Tell("wzór", SignalKind.Rated, 9);
        for (var number = 1; number <= 40; number++) Add($"Podobna {number}", $"komedia FR 1995 reż:P{number % 20}");
        var today = Chosen(count: 20);
        Assert.Equal(today, Chosen(count: 20, day: Today.Date));
        Assert.Equal(today, Chosen(count: 20, day: Today.Date.AddHours(23.9)));
        var tomorrow = Chosen(count: 20, day: Today.AddDays(1));
        Assert.NotEqual(today, tomorrow);
        // Kolejność danych wejściowych nie ma znaczenia.
        _signals.Reverse();
        Assert.Equal(today, Chosen(count: 20));
    }

    [Fact]
    public void Jeden_sygnal_daje_tylko_wyraznie_podobne()
    {
        Background(40);
        // Prawdziwy przypadek: jedna prośba o film o superbohaterze i pięć przypadkowych tytułów „bo prosisz o ten”.
        for (var number = 1; number <= 90; number++) Add($"amerykański {number}", $"dramat US {1960 + number % 6 * 10} reż:A{number} jęz:en ocena:1");
        Add("Bohater", "akcja,sci-fi US 1998 reż:B gra:Lis jęz:en");
        Tell("Bohater", SignalKind.Asked);
        Add("Thriller", "thriller US 1999 reż:C jęz:en ocena:3");
        Add("Sama akcja", "akcja US 1997 reż:D jęz:en ocena:2");
        Add("Ten sam aktor", "dramat US 2010 reż:E gra:Lis jęz:en");
        Add("Drugi bohater", "akcja,sci-fi US 2015 reż:F jęz:en");
        var ranking = Ranking();
        Assert.True(ranking is { HasTaste: true, KnowsLittle: true });
        var picks = ranking.Choose(true, null, null, 50);
        Assert.Equal(["Drugi bohater", "Ten sam aktor"], picks.Select(pick => Name(pick.Title)).Order());
        Assert.All(picks, pick => Assert.Equal("because", pick.Reason.Kind));
    }

    [Fact]
    public void Jeden_tytul_nie_jest_powodem_gdy_laczy_go_tylko_kraj_i_jezyk()
    {
        Background(40);
        for (var number = 1; number <= 5; number++)
        {
            Add($"lubiany {number}", $"{(number == 1 ? "thriller" : "horror")} US 1980 reż:L{number} jęz:en");
            Tell($"lubiany {number}", SignalKind.Rated, number == 1 ? 10 : 7);
        }

        Assert.False(Ranking().KnowsLittle);
        Add("Romans", "romans US 2010 reż:R jęz:en");
        Add("Drugi thriller", "thriller US 1983 reż:S jęz:en");
        var picks = Ranking().Choose(true, null, null, 50);
        Assert.DoesNotContain(picks, pick => Name(pick.Title) == "Romans" && pick.Reason.Kind == "because");
        Assert.All(picks.Where(pick => pick.Reason.Kind == "because"), pick => Assert.Contains(pick.Reason.Links!, link => link.Trait is Trait.Genre));
    }

    [Fact]
    public void Nie_interesuje_mnie_obniza_podobne_tylko_troche()
    {
        Background();
        for (var number = 1; number <= 4; number++)
        {
            Add($"dobry {number}", $"horror US 1995 reż:H{number}");
            Tell($"dobry {number}", SignalKind.Rated, 8);
        }

        Add("Odrzucony", "horror US 1995 reż:O");
        Add("Tego samego reżysera", "horror US 1995 reż:O");
        Add("Innego reżysera", "horror US 1995 reż:Q");
        Tell("Odrzucony", SignalKind.NotInterested);
        var picks = Ranking().Choose(true, null, null, 50);
        var order = picks.Select(pick => Name(pick.Title)).ToList();
        Assert.DoesNotContain("Odrzucony", order);
        Assert.True(order.IndexOf("Innego reżysera") < order.IndexOf("Tego samego reżysera"), string.Join(", ", order));
        // Nadal jest na liście, a „Dlaczego to?” mówi, co go obniżyło.
        Assert.Contains(picks.Single(pick => Name(pick.Title) == "Tego samego reżysera").Parts, part => part is { Kind: "director", Effect: < 0 });
    }

    /// <summary>Wspólny wybór na tym samym katalogu. Każda osoba to lista: tytuł, rodzaj sygnału, ocena.</summary>
    private List<GroupPick> Together(params (string Title, SignalKind Kind, int? Rating)[][] people) => new GroupRanking(
        new TasteCatalog([.. _titles.Values], _collections.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray())),
        [.. people.Select((signals, number) =>
        {
            Signal[] told = [.. signals.Select(signal => new Signal(_titles[signal.Title].Id, signal.Kind, Today.AddDays(-10), signal.Rating))];
            var seen = told.Select(signal => signal.Title).ToHashSet();
            return new Person(new Guid(number + 1, 0, 0, new byte[8]), told, seen, seen, new HashSet<Guid>(), []);
        })], Guid.Empty, Today).Choose(_titles.Values.Select(title => title.Id).ToHashSet(), 20);

    private (string, SignalKind, int?)[] Likes(string genre, string country, int rating = 9) => [.. Enumerable.Range(1, 5).Select(number => ($"tło {genre} {country} {number}", SignalKind.Rated, (int?)rating))];

    [Fact]
    public void Dla_grupy_wygrywa_to_co_pasuje_kazdemu_a_nie_ulubione_jednej_osoby()
    {
        Background(8);
        Add("Dla obojga", "komedia,horror FR 1995 reż:W");
        Add("Tylko dla pierwszej", "komedia FR 1995 reż:TkomediaFR1");
        var alone = Together(Likes("komedia", "FR"));
        Assert.Equal("Tylko dla pierwszej", Name(alone[0].Title));
        var picks = Together(Likes("komedia", "FR"), [.. Likes("horror", "US"), .. Likes("komedia", "FR", 4)]);
        Assert.Equal("horror", _titles[Name(picks[0].Title)].Genres![^1]);
        Assert.DoesNotContain("Tylko dla pierwszej", picks.Take(5).Select(pick => Name(pick.Title)));
        // Obejrzane przez kogokolwiek wypadają.
        Assert.DoesNotContain(picks, pick => Name(pick.Title) is "tło horror US 1" or "tło komedia FR 1");
    }

    [Fact]
    public void Powod_dla_grupy_nie_zdradza_gustu_jednej_osoby()
    {
        Background(8);
        // Jedna osoba z danymi: powód nie wymienia niczego.
        Assert.All(Together(Likes("komedia", "FR")), pick => Assert.Empty(pick.Features));
        Assert.All(Together(Likes("komedia", "FR"), []), pick => Assert.Empty(pick.Features));
        // To, co lubi tylko jedna z dwóch, też nie jest powodem. Wspólne już tak, ale bez nazwisk.
        var picks = Together([.. Likes("komedia", "FR"), .. Likes("western", "PL")], [.. Likes("komedia", "FR"), .. Likes("horror", "US")]);
        Assert.Contains(picks, pick => pick.Features.Any(feature => feature.Key == "komedia"));
        Assert.All(picks.SelectMany(pick => pick.Features), feature => Assert.True(feature.Trait is Trait.Genre or Trait.Country or Trait.Decade && feature.Key is not ("western" or "horror" or "PL" or "US"), feature.Key));
    }

    [Fact]
    public void Zapowiedzi_i_tytuly_spoza_serwerow_nie_mieszaja_sie_z_moimi()
    {
        Background();
        Add("wzór", "komedia FR 1995 reż:K");
        Tell("wzór", SignalKind.Rated, 9);
        Add("Mam", "komedia FR 1995 reż:K");
        Add("Nie mam", "komedia FR 1995 reż:K", outside: true);
        Add("Za rok", "komedia FR 1995 reż:K", outside: true, upcoming: true);
        Assert.Contains("Mam", Chosen());
        Assert.DoesNotContain("Nie mam", Chosen(count: 50));
        Assert.Equal(["Nie mam"], Chosen(here: false));
    }

    [Fact]
    public void Jakosc_uwzglednia_liczbe_glosow_a_brak_ocen_jest_obojetny()
    {
        var (sure, lucky, poor, none) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var quality = TasteCatalogSource.Quality([(sure, "imdb", 8.5m, 900_000), (lucky, "imdb", 9.5m, 12), (poor, "imdb", 4m, 90_000)], new HashSet<Guid>());
        Assert.True(quality[sure] > quality[lucky] && quality[lucky] > quality[poor] && quality[poor] < 0);
        Assert.False(quality.ContainsKey(none));
    }

    // ---------- trzy przykładowe osoby ----------

    /// <summary>Katalog kilkudziesięciu zmyślonych tytułów i trzy profile. Test wypisuje wynik i pilnuje tego, co w nim oczywiste.</summary>
    [Fact]
    public void Kto_sam_wybral_rodzaj_dostaje_z_niego_najlepsze()
    {
        Background();
        Add("Lubiany kryminał", "kryminał PL 1990 reż:Nowak");
        Add("Zły horror", "horror US 1980 reż:Z");
        Add("Horror Nowaka", "horror PL 1980 reż:Nowak");
        Tell("Lubiany kryminał", SignalKind.Rated, 8);
        Tell("Zły horror", SignalKind.Rated, 1);
        var horrors = _titles.Values.Where(title => title.Genres!.Contains("horror")).Select(title => title.Id).ToHashSet();
        var picks = Ranking().Choose(true, null, horrors, 10);
        Assert.Equal("Horror Nowaka", Name(picks[0].Title));
        // Każdy, który trafił na listę, ma prawdziwy powód na plus.
        Assert.All(picks, pick => Assert.True(pick.Reason.Effect > 0));
        Assert.DoesNotContain(Chosen(), name => name.StartsWith("tło horror US", StringComparison.Ordinal));
    }

    [Fact]
    public void Dluga_historia_ze_slabymi_ocenami_nie_wycisza_podpowiedzi()
    {
        // Dramaty to większość tego, co ta osoba ogląda, więc i większość słabych ocen dotyczy dramatów.
        Background();
        for (var number = 1; number <= 300; number++)
        {
            Add($"dramat {number}", $"dramat PL {1960 + number % 60} reż:D{number % 40}");
            if (number <= 200) Tell($"dramat {number}", number % 6 == 0 ? SignalKind.Rated : SignalKind.Watched, number % 6 == 0 ? 3 : null, number * 5);
        }

        Assert.Equal(10, Chosen().Length);
        Assert.Contains(Chosen(), name => name.Contains("dramat", StringComparison.Ordinal));
    }

    [Fact]
    public void Nowe_sezony_nie_wypieraja_reszty_ale_same_tez_wystarcza()
    {
        Background();
        for (var number = 1; number <= 12; number++)
        {
            Add($"serial {number}", $"dramat PL 2010 twórca:S{number}", series: true);
            Tell($"serial {number}", SignalKind.Watched);
            _seasons.Add(new NewSeason(_titles[$"serial {number}"].Id, 2, 1));
        }

        Assert.Equal(10, Chosen(series: true).Length);
        for (var number = 1; number <= 12; number++) Add($"nowy {number}", $"dramat PL 2010 twórca:N{number}", series: true);
        Assert.InRange(Chosen(series: true).Count(name => name.StartsWith("serial", StringComparison.Ordinal)), 1, 3);
    }

    [Theory, InlineData("kryminały"), InlineData("animacje"), InlineData("seriale")]
    public void Przykladowe_profile(string profile)
    {
        Add("Cisza nad fiordem", "kryminał,dramat NO 2009 reż:Hagen gra:Dahl,Moe jęz:no ocena:0.9");
        Add("Lód pod mostem", "kryminał,thriller NO 2012 reż:Hagen gra:Dahl jęz:no ocena:0.6");
        Add("Ostatni prom", "kryminał,dramat NO 2016 reż:Hagen gra:Moe jęz:no ocena:0.2");
        Add("Biała noc", "thriller,kryminał SE 2011 reż:Lund gra:Berg jęz:sv ocena:0.8");
        Add("Klucznik", "kryminał,thriller SE 2014 reż:Lund gra:Dahl jęz:sv ocena:0.4");
        Add("Popiół i sól", "kryminał,dramat PL 2013 reż:Zaremba gra:Wilk,Sowa jęz:pl ocena:0.5");
        Add("Szósty świadek", "kryminał,thriller PL 2018 reż:Zaremba gra:Wilk jęz:pl ocena:-0.3");
        Add("Komisarz Rosa", "kryminał,dramat PL 2006 reż:Kostka gra:Sowa jęz:pl");
        Add("Detektyw Mróz", "kryminał,akcja US 2003 reż:Baker gra:Stone kol:1 jęz:en ocena:0.7");
        Add("Detektyw Mróz: Powrót", "kryminał,akcja US 2005 reż:Baker gra:Stone kol:1 jęz:en ocena:0.3");
        Add("Detektyw Mróz: Finał", "kryminał,akcja US 2008 reż:Baker gra:Stone kol:1 jęz:en ocena:0.1");
        Add("Czarny notes", "kryminał,thriller FR 2010 reż:Morel gra:Petit jęz:fr ocena:0.4");
        Add("Pusty peron", "thriller,dramat FR 2015 reż:Morel gra:Petit jęz:fr ocena:0.2", outside: true);
        Add("Północny wiatr", "kryminał,dramat NO 2019 reż:Vik gra:Dahl jęz:no ocena:0.5", outside: true);
        Add("Lisek i księżyc", "animacja,familijny JP 1988 reż:Aoki jęz:ja ocena:1.3");
        Add("Zamek z papieru", "animacja,fantasy JP 1997 reż:Aoki jęz:ja ocena:1.5");
        Add("Rzeka duchów", "animacja,fantasy JP 2001 reż:Aoki jęz:ja ocena:1.6");
        Add("Latający młyn", "animacja,familijny JP 2008 reż:Aoki jęz:ja ocena:0.8");
        Add("Dziewczynka z latarnią", "animacja,dramat JP 2013 reż:Mori jęz:ja ocena:0.9");
        Add("Morze liści", "animacja,romans JP 2016 reż:Mori jęz:ja ocena:1.0");
        Add("Kot kapitana", "animacja,komedia FR 2010 reż:Blanc jęz:fr ocena:0.5");
        Add("Mały robot", "animacja,familijny US 2008 reż:Parks kol:2 jęz:en ocena:1.1");
        Add("Mały robot 2", "animacja,familijny US 2012 reż:Parks kol:2 jęz:en ocena:0.4");
        Add("Mały robot 3", "animacja,familijny US 2017 reż:Parks kol:2 jęz:en ocena:0.1");
        Add("Żabia orkiestra", "animacja,muzyczny US 2009 reż:Hill jęz:en ocena:0.2");
        Add("Ptaki z cyny", "animacja,fantasy PL 2011 reż:Orłowska jęz:pl ocena:0.3");
        Add("Ogród zegarów", "animacja,fantasy JP 2019 reż:Sato jęz:ja ocena:0.7", outside: true);
        Add("Smok na poddaszu", "familijny,fantasy GB 2004 reż:Ward jęz:en ocena:0.1");
        Add("Stacja Orion", "sci-fi,dramat US 2010 twórca:Reed gra:Cole jęz:en ocena:0.9", series: true);
        Add("Czerwona planeta 9", "sci-fi,przygodowy US 2014 twórca:Reed gra:Fox jęz:en ocena:0.5", series: true);
        Add("Echo z Marsa", "sci-fi,thriller GB 2017 twórca:Nash gra:Cole jęz:en ocena:0.6", series: true);
        Add("Kod ciszy", "sci-fi,thriller DE 2018 twórca:Vogel jęz:de ocena:1.0", series: true);
        Add("Dolina serwerów", "komedia US 2013 twórca:Page jęz:en ocena:0.6", series: true);
        Add("Biuro pod chmurką", "komedia GB 2005 twórca:Moss jęz:en ocena:0.8", series: true);
        Add("Rodzina Kosów", "komedia,familijny PL 2002 twórca:Rybka jęz:pl ocena:-0.6", series: true);
        Add("Ostry dyżur w Gdyni", "dramat PL 2011 twórca:Wrona jęz:pl ocena:-0.4", series: true);
        Add("Zamek Ravensmoor", "historyczny,dramat GB 2010 twórca:Hale jęz:en ocena:0.7", series: true);
        Add("Stacja Hel", "sci-fi,dramat PL 2021 twórca:Wrona jęz:pl ocena:0.2", series: true);
        Add("Ludzie z orbity", "sci-fi,komedia US 2016 twórca:Page gra:Lane jęz:en ocena:0.4", series: true);
        Add("Sygnał", "sci-fi,dramat US 2007 twórca:Boyd gra:Cole jęz:en ocena:0.8", series: true);
        Add("Druga orbita", "sci-fi,dramat US 2020 twórca:Reed gra:Lane jęz:en ocena:0.4", series: true, outside: true);
        Add("Pył i gwiazdy", "sci-fi,przygodowy US 2012 reż:Reed gra:Fox jęz:en ocena:0.6");
        Add("Kosmiczny kurier", "sci-fi,komedia US 1999 reż:Dunn gra:Fox jęz:en ocena:0.2");
        Add("Ostatnia kolonia", "sci-fi,dramat GB 2016 reż:Nash gra:Cole jęz:en ocena:0.7");
        string[] others = ["Letni kiosk|komedia,romans PL 2004 reż:Rybka gra:Sowa jęz:pl ocena:-0.5", "Wesele w Karpaczu|komedia PL 2012 reż:Rybka jęz:pl ocena:-0.8", "Miłość po godzinach|komedia,romans US 2009 reż:Lee jęz:en ocena:-0.2",
            "Rancho Zachód|western US 1966 reż:Ford jęz:en ocena:0.5", "Siedmiu z Laredo|western US 1962 reż:Hart jęz:en ocena:0.6", "Krwawa piwnica|horror US 1984 reż:Craig jęz:en ocena:-0.4", "Lalka z cmentarza|horror US 1989 reż:Craig jęz:en ocena:-0.7",
            "Krzyk w lesie|horror GB 2003 reż:Hale jęz:en ocena:0.1", "Most na Wiśle|wojenny,dramat PL 1970 reż:Bilski jęz:pl ocena:0.7", "Okopy|wojenny,dramat GB 2014 reż:Ward jęz:en ocena:0.6", "Szybcy z Neapolu|akcja IT 2015 reż:Greco jęz:it ocena:-0.3",
            "Pięść smoka|akcja HK 1994 reż:Chan jęz:zh ocena:0.3", "Kawa w Lyonie|romans,komedia FR 2007 reż:Blanc jęz:fr ocena:0.3", "Cztery pory deszczu|dramat,romans JP 2005 reż:Ito jęz:ja ocena:0.4", "Trener|dramat,sport US 2006 reż:Lee jęz:en ocena:0.1",
            "Zimny port|kryminał,dramat NO 2004 reż:Strand gra:Moe jęz:no ocena:0.1", "Trzecie nabrzeże|kryminał,thriller SE 2008 reż:Ek gra:Berg jęz:sv ocena:0.3", "Rdza|kryminał,dramat PL 2019 reż:Zaremba gra:Sowa jęz:pl ocena:0.6",
            "Ślepy zaułek|kryminał,thriller PL 2010 reż:Mazur jęz:pl ocena:-0.1", "Martwa sieć|kryminał,thriller DE 2015 reż:Kranz jęz:de ocena:0.2", "Nocny konwojent|kryminał,akcja US 2011 reż:Quinn jęz:en ocena:0.3",
            "Wyspa kruków|kryminał,thriller SE 2019 reż:Lund gra:Berg jęz:sv ocena:0.1", "Sekret latarnika|kryminał,dramat GB 2012 reż:Marsh jęz:en ocena:0.5", "Chmurny smok|animacja,fantasy JP 2004 reż:Mori jęz:ja ocena:0.3",
            "Tancerka z papieru|animacja,dramat JP 2020 reż:Kudo jęz:ja ocena:0.8", "Miś z Jokohamy|animacja,familijny JP 1996 reż:Kudo jęz:ja ocena:0.2", "Wieloryb i chłopiec|animacja,familijny FR 2016 reż:Blanc jęz:fr ocena:0.4"];
        foreach (var other in others) Add(other.Split('|')[0], other.Split('|')[1]);

        switch (profile)
        {
            case "kryminały":
                Tell("Cisza nad fiordem", SignalKind.Rated, 9);
                Tell("Biała noc", SignalKind.Rated, 8, 200);
                Tell("Popiół i sól", SignalKind.Watched, daysAgo: 60);
                Tell("Detektyw Mróz", SignalKind.Watched, daysAgo: 400);
                Tell("Komisarz Rosa", SignalKind.Watched, daysAgo: 900);
                Tell("Wesele w Karpaczu", SignalKind.Rated, 3);
                Tell("Krwawa piwnica", SignalKind.NotInterested);
                break;
            case "animacje":
                Tell("Lisek i księżyc", SignalKind.Favorite, daysAgo: 100);
                Tell("Rzeka duchów", SignalKind.Rated, 10);
                Tell("Mały robot", SignalKind.Watched, daysAgo: 30);
                Tell("Mały robot 2", SignalKind.Watched, daysAgo: 20);
                Tell("Morze liści", SignalKind.Saved);
                Tell("Lalka z cmentarza", SignalKind.Rated, 2);
                break;
            default:
                Tell("Stacja Orion", SignalKind.Rated, 9);
                Tell("Dolina serwerów", SignalKind.Watched, daysAgo: 300);
                Tell("Kosmiczny kurier", SignalKind.Watched, daysAgo: 50);
                Tell("Rodzina Kosów", SignalKind.Abandoned, daysAgo: 200);
                Tell("Zamek Ravensmoor", SignalKind.Watched, daysAgo: 500);
                _seasons.Add(new NewSeason(_titles["Zamek Ravensmoor"].Id, 4, 3));
                break;
        }

        var picks = Ranking().Choose(true, null, null, 10);
        var outside = Ranking().Choose(false, null, null, 3);
        TestContext.Current.TestOutputHelper!.WriteLine(string.Join("\n", _signals.Select(signal => $"  {Name(signal.Title)}: {signal.Kind} {signal.Rating}").Concat(picks.Select((pick, place) => $"{place + 1}. {Reason(pick)} [{pick.Score:0.00}] | {string.Join("; ", pick.Parts.Select(Text))}"))
            .Concat(outside.Select(pick => $"poza: {Reason(pick)}"))));
        var top = picks.Take(4).Select(pick => Name(pick.Title)).ToArray();
        var (expected, never, away) = profile switch
        {
            "kryminały" => (new[] { "Lód pod mostem", "Detektyw Mróz: Powrót" }, new[] { "Detektyw Mróz: Finał", "Lalka z cmentarza", "Letni kiosk" }, "Północny wiatr"),
            "animacje" => (["Zamek z papieru", "Mały robot 3"], ["Krwawa piwnica", "Szósty świadek"], "Ogród zegarów"),
            _ => (["Zamek Ravensmoor", "Czerwona planeta 9"], ["Letni kiosk", "Krwawa piwnica"], "Druga orbita"),
        };
        Assert.All(expected, name => Assert.Contains(name, top));
        Assert.All(never, name => Assert.DoesNotContain(name, picks.Select(pick => Name(pick.Title))));
        Assert.Equal(away, Name(outside[0].Title));
    }
}
