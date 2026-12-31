namespace Filmodex.Api.Suggestions;

/// <summary>Skąd portal wie, że ktoś lubi albo nie lubi tytułu. Od najpewniejszego.</summary>
public enum SignalKind { Rated, NotInterested, Favorite, Liked, Asked, Saved, Rewatched, Watched, Started, Abandoned }

/// <param name="At">Null, gdy data nie jest znana.</param>
/// <param name="Rating">1-10, tylko przy ocenie.</param>
/// <param name="Watched">Tytuł jest też obejrzany.</param>
public sealed record Signal(Guid Title, SignalKind Kind, DateTime? At = null, int? Rating = null, bool Watched = false);

/// <summary>Serial, w którym czeka nowy sezon.</summary>
public sealed record NewSeason(Guid Title, int Season, int SeenSeason);

/// <summary>Wszystko, co wolno wziąć pod uwagę. Dotyczy jednej osoby.</summary>
/// <param name="Known">Tytuły, których nie podpowiadamy: obejrzane, zaczęte, ocenione, ukryte, z listy i te, o które ktoś już poprosił.</param>
/// <param name="Finished">Tytuły, które ta osoba widziała. Po nich wiadomo, która część kolekcji jest następna.</param>
/// <param name="Here">Tytuły na serwerach tej osoby.</param>
public sealed record Person(Guid Id, IReadOnlyList<Signal> Signals, IReadOnlySet<Guid> Known, IReadOnlySet<Guid> Finished, IReadOnlySet<Guid> Here, IReadOnlyList<NewSeason> Seasons);

/// <summary>Jeden składnik wyniku. Pokazujemy tylko te, które naprawdę go zmieniły.</summary>
/// <param name="Kind">season, next, because, quality albo nazwa cechy małymi literami.</param>
/// <param name="Effect">O ile zmienił wynik. Ujemny obniżył.</param>
/// <param name="Titles">Tytuły tej osoby, z których to wynika. Najważniejsze na początku.</param>
/// <param name="Count">Ile jest takich tytułów.</param>
/// <param name="Watched">Ile z nich ta osoba obejrzała.</param>
/// <param name="Links">Przy because: co łączy oba tytuły.</param>
public sealed record Part(string Kind, double Effect, Feature? Feature = null, Signal[]? Titles = null, int Count = 0, int Watched = 0, NewSeason? Season = null, Feature[]? Links = null);

/// <param name="Reason">Główny powód, do pokazania przy tytule.</param>
/// <param name="Parts">Składniki do „Dlaczego to?”, bez głównego powodu.</param>
public sealed record Pick(Guid Title, double Score, Part Reason, Part[] Parts);

/// <summary>
/// Układa podpowiedzi. Sama arytmetyka: bez bazy, bez sieci i bez zapisywania czegokolwiek.
/// Każdy tytuł z historii dodaje swoją wagę do swoich cech, a kandydat zbiera punkty za cechy wspólne.
/// Wynik jest sumą, więc powód to po prostu jej największy składnik, a nie zgadywanie po fakcie.
/// </summary>
public sealed class TasteRanking
{
    private const double SeasonScore = 0.75, NextPart = 0.45, QualityWeight = 0.15, DailyChange = 0.03, Least = 0.1;
    /// <summary>Przy takiej sumie sygnałów to, co w katalogu częste, liczy się już tylko w połowie.</summary>
    private const double Few = 10;
    /// <summary>Od tylu lubianych tytułów można mówić o guście. Wcześniej pokazujemy tylko to, co wyraźnie podobne.</summary>
    private const int EnoughLiked = 4;
    /// <summary>Cecha, którą ma ponad tyle katalogu, nie świadczy o podobieństwie. Zwykle to język angielski, USA i dramat.</summary>
    private const double Ordinary = 0.4, OrdinaryGenre = 0.6;
    private const int Window = 10, Pool = 300, MostParts = 4, Continued = 3;

    private readonly TasteCatalog _catalog;
    private readonly Person _person;
    private readonly DateTime _today;
    private readonly List<(int Place, Signal Signal, double Value)> _sources = [];
    private readonly Dictionary<int, Taste> _tastes = [];
    private readonly Dictionary<Guid, double> _values = [];
    private readonly Dictionary<(int Feature, bool Up), Part> _described = [];

    /// <summary>Co wiadomo o jednej cesze.</summary>
    private sealed class Taste
    {
        public double Up, Down, Strength;
        public readonly List<int> Sources = [];
    }

    /// <param name="now">Liczy się tylko dzień, więc przez cały dzień wynik jest ten sam.</param>
    public TasteRanking(TasteCatalog catalog, Person person, DateTime now)
    {
        (_catalog, _person, _today) = (catalog, person, now.Date);
        foreach (var signal in person.Signals)
        {
            // Tytułu ukrytego przez moderatora nie bierzemy pod uwagę ani nie wymieniamy.
            if (!catalog.TryFind(signal.Title, out var place)) continue;
            var value = ValueOf(signal) * Freshness(signal.At);
            if (value == 0) continue;
            _values[signal.Title] = value;
            foreach (var (feature, _) in catalog.Of[place])
            {
                if (!_tastes.TryGetValue(feature, out var taste)) _tastes[feature] = taste = new Taste();
                if (value > 0) taste.Up += value;
                else taste.Down -= value;
                taste.Sources.Add(_sources.Count);
            }

            _sources.Add((place, signal, value));
        }

        var liked = _sources.Where(source => source.Value > 0).Sum(source => source.Value);
        var disliked = _sources.Where(source => source.Value < 0).Sum(source => -source.Value);
        foreach (var (feature, taste) in _tastes)
        {
            // Połowa katalogu to dramaty, więc połowa dramatów w długiej historii nic nie znaczy. Liczy się dopiero nadwyżka.
            // Przy kilku tytułach jeszcze nie wiadomo, co jest przypadkiem, więc wierzymy im prawie w całości.
            var expected = liked * catalog.Spread[feature] / Math.Max(1, catalog.Titles.Length) * liked / (liked + Few);
            // Kto ogląda głównie dramaty, ten i słabe oceny wystawia głównie dramatom. To jeszcze nie niechęć do dramatów.
            var usual = disliked * taste.Sources.Count / _sources.Count * disliked / (disliked + Few);
            // Logarytm, żeby setny obejrzany kryminał nie zagłuszył trzech filmów ulubionego reżysera.
            taste.Strength = Math.Log(1 + Math.Max(0, taste.Up - expected)) - 1.2 * Math.Log(1 + Math.Max(0, taste.Down - usual));
        }
    }

    /// <summary>Czy portal wie o tej osobie cokolwiek dobrego. Bez tego podpowiedzi byłyby zgadywaniem.</summary>
    public bool HasTaste => _sources.Exists(source => source.Value > 0);

    /// <summary>Lubianych tytułów jest za mało, żeby zgadywać gust.</summary>
    public bool KnowsLittle => _sources.Count(source => source.Value > 0) < EnoughLiked;

    private static double ValueOf(Signal signal) => signal.Kind switch
    {
        SignalKind.Rated => signal.Rating switch { >= 10 => 2.0, 9 => 1.7, 8 => 1.3, 7 => 0.8, 6 => 0.3, 5 => -0.4, 4 => -0.9, 3 => -1.4, 2 => -1.8, _ => -2.0 },
        SignalKind.Favorite => 1.2, SignalKind.Liked => 1.0, SignalKind.Rewatched => 0.9, SignalKind.Asked => 0.6, SignalKind.Saved or SignalKind.Watched => 0.5, SignalKind.Started => 0.3,
        SignalKind.Abandoned => -0.3, _ => -0.2,
    };

    /// <summary>Po dwóch latach liczy się trochę ponad połowa, ale nigdy mniej niż 30%. Nieznana data jest pośrodku.</summary>
    private double Freshness(DateTime? at) => at is not { } day ? 0.65 : 0.3 + 0.7 * Math.Pow(0.5, Math.Max(0, (_today - day.Date).TotalDays) / 730);

    /// <summary>Podpowiedzi w kolejności pokazywania. Powtórny wybór z tych samych danych daje tego samego dnia to samo.</summary>
    /// <param name="here">True: z serwerów tej osoby, false: spoza nich.</param>
    /// <param name="allowed">Tylko te tytuły, na przykład po filtrach. Null: wszystkie.</param>
    public List<Pick> Choose(bool here, bool? series, IReadOnlySet<Guid>? allowed, int count)
    {
        var candidates = Candidates();
        // Najlepszy ze wszystkich, a nie z wybranych, żeby filtr nie zmieniał kolejności.
        var best = candidates.Select(candidate => candidate.Taste).Where(taste => taste > 0).DefaultIfEmpty(1).Max();
        bool Wanted(int place) => (series is null || _catalog.Titles[place].IsSeries == series) && allowed?.Contains(_catalog.Titles[place].Id) != false;
        List<(int Place, Pick Pick)> found = here ? [.. Seasons().Where(entry => Wanted(entry.Place))] : [];
        // Kto wybrał filtr, sam zapytał o ten rodzaj, więc dostaje najlepsze z pasujących, nawet gdy zwykle ogląda co innego.
        // Najpierw sam wynik dla wszystkich, a powody, które liczy się dłużej, tylko dla czołówki.
        var leading = candidates.Where(entry => (allowed is not null || entry.Taste / best >= Least || entry.After is not null) && _person.Here.Contains(_catalog.Titles[entry.Place].Id) == here && Wanted(entry.Place))
            .Select(entry => (Entry: entry, Score: Score(entry.Place, entry.Taste / best, entry.After))).OrderByDescending(entry => entry.Score).ThenBy(entry => _catalog.Titles[entry.Entry.Place].Id).Take(Pool);
        foreach (var ((place, _, after), score) in leading)
            if (Finish(place, score, best, after) is { } pick) found.Add((place, pick));
        var scored = found.OrderByDescending(entry => entry.Pick.Score).ThenBy(entry => entry.Pick.Title).ToList();
        return Vary(_catalog, scored, count);
    }

    /// <summary>Do wspólnego wyboru: jak bardzo ten tytuł pasuje tej osobie, najwyżej 1. Tytułów, których nie wolno jej podpowiedzieć, nie ma.</summary>
    public Dictionary<int, double> Matches()
    {
        var candidates = Candidates();
        var best = candidates.Select(candidate => candidate.Taste).Where(taste => taste > 0).DefaultIfEmpty(1).Max();
        // Kilka tytułów to jeszcze nie gust, więc nie może przeważyć nad kimś, kogo portal zna dobrze.
        var known = Math.Min(1, _sources.Count(source => source.Value > 0) / (double)EnoughLiked);
        return candidates.ToDictionary(candidate => candidate.Place, candidate => Math.Max(-1, candidate.Taste / best) * known);
    }

    /// <summary>Czy ta osoba lubi (powyżej zera), czy nie lubi tej cechy.</summary>
    public double StrengthOf(int feature) => _tastes.TryGetValue(feature, out var taste) ? taste.Strength : 0;

    /// <summary>Tytuły, które można podpowiedzieć. Z kolekcji tylko najbliższa nieobejrzana część.</summary>
    private List<(int Place, double Taste, Signal? After)> Candidates()
    {
        List<(int, double, Signal?)> found = [];
        for (var place = 0; place < _catalog.Titles.Length; place++)
        {
            var title = _catalog.Titles[place];
            if (title.Upcoming || _person.Known.Contains(title.Id)) continue;
            Signal? after = null;
            if (title.Collection is { } collection && _catalog.Collections.TryGetValue(collection, out var parts))
            {
                var next = Array.FindIndex(parts, part => part is not { } id || !_person.Finished.Contains(id));
                if (next < 0 || parts[next] != title.Id) continue;
                // Po części, która się nie podobała, następnej nie wyróżniamy.
                if (next > 0 && _values.GetValueOrDefault(parts[next - 1]!.Value) >= 0)
                    after = _person.Signals.FirstOrDefault(signal => signal.Title == parts[next - 1]) ?? new Signal(parts[next - 1]!.Value, SignalKind.Watched, Watched: true);
            }

            double taste = 0;
            foreach (var (feature, weight) in _catalog.Of[place])
                if (_tastes.TryGetValue(feature, out var known)) taste += known.Strength * weight;
            found.Add((place, taste, after));
        }

        return found;
    }

    private double QualityOf(int place) => _catalog.Titles[place].Quality is { } better ? QualityWeight * Math.Clamp(better / 1.5, -1, 1) : 0;

    private double Score(int place, double match, Signal? after) => match + (after is null ? 0 : NextPart) + QualityOf(place) + DailyChange * Chance(_catalog.Titles[place].Id);

    private Pick? Finish(int place, double score, double best, Signal? after)
    {
        List<Part> parts = [];
        if (after is not null) parts.Add(new Part("next", NextPart, Titles: [after]));
        var quality = QualityOf(place);
        if (Math.Abs(quality) >= 0.03) parts.Add(new Part("quality", quality));

        // Główny składnik gustu: osoba, tytuł albo rodzaj filmów.
        var shares = _catalog.Of[place].Where(entry => _tastes.ContainsKey(entry.Feature)).Select(entry => (entry.Feature, Effect: _tastes[entry.Feature].Strength * entry.Weight / best)).ToList();
        var up = shares.Where(share => share.Effect > 0).Sum(share => share.Effect);
        var traits = shares.Where(share => Math.Abs(share.Effect) >= 0.07 * up && (after is null || _catalog.Features[share.Feature].Trait != Trait.Collection)).OrderByDescending(share => share.Effect).Select(share => Describe(share.Feature, share.Effect)).ToList();
        // „Komedia, Francja” mówi już wszystko, więc osobno gatunku i kraju nie powtarzamy.
        var mixes = traits.Where(part => part.Feature!.Trait == Trait.Mix).ToList();
        traits.RemoveAll(part => mixes.Exists(mix => mix.Effect > 0 == part.Effect > 0 && (part.Feature!.Trait, part.Feature.Key) is var (trait, key) && (trait == Trait.Genre && key == mix.Feature!.Key || trait == Trait.Country && key == mix.Feature!.Second)));
        traits = [.. traits.Where(part => part.Effect > 0).Take(MostParts), .. traits.Where(part => part.Effect < 0).TakeLast(MostParts)];
        if (Because(place, best) is { } because)
        {
            var person = traits.Find(part => part.Feature!.Trait is Trait.Director or Trait.Creator or Trait.Actor && part.Count >= 2 && part.Effect >= 0.25 * up);
            var often = traits.Find(part => part.Feature!.Trait is Trait.Mix or Trait.Genre or Trait.Country && part.Count >= 3 && part.Effect >= 0.12 * up)
                // Język i dekada mało komu coś mówią, więc są powodem dopiero wtedy, gdy nie ma niczego konkretniejszego.
                ?? traits.Find(part => part.Feature!.Trait is Trait.Director or Trait.Creator or Trait.Actor && part.Effect >= 0.12 * up)
                ?? traits.Find(part => part.Feature!.Trait is Trait.Language or Trait.Decade && part.Count >= 3 && part.Effect >= 0.12 * up);
            // Powody w kolejności: ta sama osoba w kilku lubianych tytułach, jeden wyraźnie podobny tytuł, a dopiero potem ogólny gust.
            // Pojedynczy tytuł może być powodem tylko wtedy, gdy oba naprawdę są podobne, a nie tylko oba amerykańskie.
            var similar = Similar(place, _sources.FindIndex(source => source.Signal == because.Titles![0]), KnowsLittle);
            // Osoba, która zna mało tytułów, dostaje tylko to, co wyraźnie podobne.
            if (KnowsLittle && !similar && person is null && after is null) return null;
            var main = person ?? (similar && because.Effect >= 0.35 * up ? because : often ?? (similar ? because : traits.Find(part => part.Effect > 0 && part.Feature!.Trait is not (Trait.Language or Trait.Decade or Trait.Type or Trait.Country))));
            if (main is null && after is null) return null;
            // Pojedynczy tytuł powtarza te same punkty co cechy, więc między składnikami jest tylko jako powód.
            parts.AddRange(main is null ? traits : main.Kind == "because" ? [main, .. traits] : [main, .. traits.Where(part => part != main)]);
        }

        if (parts.Count == 0 || parts.TrueForAll(part => part.Effect <= 0)) return null;
        var reason = parts.Find(part => part.Kind == "next") ?? parts.Find(part => part.Kind != "quality" && part.Effect > 0);
        if (reason is null) return null;
        return new Pick(_catalog.Titles[place].Id, score, reason, [.. parts.Where(part => part != reason)]);
    }

    /// <summary>Wspólna osoba, kolekcja albo co najmniej dwie wspólne cechy, w tym gatunek. Cech, które ma prawie wszystko, nie liczymy.</summary>
    /// <param name="clearly">Ostrzej: sama dekada albo język obok gatunku nie wystarczą.</param>
    private bool Similar(int place, int source, bool clearly)
    {
        var other = _catalog.Of[_sources[source].Place].Select(entry => entry.Feature).ToHashSet();
        var shared = _catalog.Of[place].Where(entry => other.Contains(entry.Feature)).Select(entry => (_catalog.Features[entry.Feature].Trait, Rare: _catalog.Spread[entry.Feature] <= (_catalog.Features[entry.Feature].Trait == Trait.Genre ? OrdinaryGenre : Ordinary) * _catalog.Titles.Length)).ToList();
        if (shared.Exists(entry => entry.Trait is Trait.Director or Trait.Creator or Trait.Actor or Trait.Collection)) return true;
        var genres = shared.Count(entry => entry is { Trait: Trait.Genre, Rare: true });
        // Kraj i język mówią zwykle to samo, więc razem liczą się raz.
        var origin = shared.Exists(entry => entry.Rare && (entry.Trait == Trait.Country || !clearly && entry.Trait == Trait.Language)) ? 1 : 0;
        var decade = !clearly && shared.Exists(entry => entry is { Trait: Trait.Decade, Rare: true }) ? 1 : 0;
        return genres > 0 && genres + origin + decade > 1;
    }

    private Part Describe(int feature, double effect)
    {
        // Ta sama cecha opisuje wiele tytułów, a przy długiej historii ma setki źródeł.
        if (!_described.TryGetValue((feature, effect > 0), out var part))
        {
            var agreeing = _tastes[feature].Sources.Select(source => _sources[source]).Where(source => source.Value > 0 == effect > 0).OrderByDescending(source => Math.Abs(source.Value)).ToList();
            var described = _catalog.Features[feature];
            _described[(feature, effect > 0)] = part = new Part(described.Trait.ToString().ToLowerInvariant(), effect, described, [.. agreeing.Take(3).Select(source => source.Signal)], agreeing.Count, agreeing.Count(source => source.Signal.Watched));
        }

        return part with { Effect = effect };
    }

    /// <summary>Jeden tytuł tej osoby, któremu kandydat zawdzięcza najwięcej, i to, co je łączy.</summary>
    private Part? Because(int place, double best)
    {
        var given = new double[_sources.Count];
        foreach (var (feature, weight) in _catalog.Of[place])
        {
            if (!_tastes.TryGetValue(feature, out var taste) || taste.Strength <= 0) continue;
            foreach (var source in taste.Sources)
                if (_sources[source].Value > 0) given[source] += taste.Strength * weight / best * _sources[source].Value / taste.Up;
        }

        // Sygnały są ułożone po numerze tytułu, więc przy remisie zawsze wygrywa ten sam.
        var effect = given.Length == 0 ? 0 : given.Max();
        if (effect <= 0) return null;
        var top = Array.IndexOf(given, effect);
        var own = _catalog.Of[_sources[top].Place].Select(entry => entry.Feature).ToHashSet();
        var links = _catalog.Of[place].Where(entry => own.Contains(entry.Feature) && _tastes[entry.Feature].Strength > 0).OrderByDescending(entry => _tastes[entry.Feature].Strength * entry.Weight)
            .Select(entry => _catalog.Features[entry.Feature]).Where(feature => feature.Trait is not (Trait.Mix or Trait.Type or Trait.Collection)).Take(3).ToArray();
        return new Part("because", effect, Titles: [_sources[top].Signal], Count: 1, Watched: _sources[top].Signal.Watched ? 1 : 0, Links: links);
    }

    /// <summary>Serial, który ta osoba zna i skończyła na jednym z sezonów. Podobieństwo nic tu nie wnosi.</summary>
    private IEnumerable<(int Place, Pick Pick)> Seasons()
    {
        foreach (var season in _person.Seasons)
        {
            var value = _values.GetValueOrDefault(season.Title);
            if (value < 0 || !_catalog.TryFind(season.Title, out var place)) continue;
            var own = _person.Signals.FirstOrDefault(signal => signal.Title == season.Title && signal.Kind is SignalKind.Rated or SignalKind.Favorite);
            Part[] parts = own is null ? [] : [new Part("own", 0.15 * value, Titles: [own])];
            yield return (place, new Pick(season.Title, SeasonScore + 0.15 * value + DailyChange * Chance(season.Title), new Part("season", SeasonScore, Season: season), parts));
        }
    }

    /// <summary>
    /// Wśród dziesięciu kolejnych tytułów najwyżej dwa jednej osoby i jeden z kolekcji. Powtórzenia powodu i gatunku schodzą niżej.
    /// Nowe sezony i następne części nie wypierają reszty: ponad trzy są dopiero wtedy, gdy nie ma nic innego.
    /// </summary>
    public static List<Pick> Vary(TasteCatalog catalog, List<(int Place, Pick Pick)> scored, int count)
    {
        List<(TasteTitle Title, Pick Pick)> chosen = [];
        while (chosen.Count < count && scored.Count > 0)
        {
            var recent = chosen.TakeLast(Window - 1).ToList();
            var (found, top) = (-1, double.MinValue);
            for (var index = 0; index < scored.Count; index++)
            {
                var (title, pick) = (catalog.Titles[scored[index].Place], scored[index].Pick);
                // Lista jest ułożona od najlepszego, więc dalej lepszego już nie będzie.
                if (pick.Score <= top) break;
                if (Fits(title, pick, recent) is { } penalty && pick.Score - penalty > top) (found, top) = (index, pick.Score - penalty);
            }

            if (found < 0) break;
            chosen.Add((catalog.Titles[scored[found].Place], scored[found].Pick));
            scored.RemoveAt(found);
        }

        return [.. chosen.Select(entry => entry.Pick)];
    }

    private static double? Fits(TasteTitle title, Pick pick, List<(TasteTitle Title, Pick Pick)> recent)
    {
        static IEnumerable<string> Makers(TasteTitle title) => (title.Directors ?? []).Concat(title.Creators ?? []).Take(3).Select(person => person.Name);
        static string? Star(TasteTitle title) => title.Lead is [var first, ..] ? first.Name : null;
        static object? Of(Part reason) => reason.Kind is "season" or "next" ? reason.Kind : reason.Kind == "because" ? reason.Titles![0].Title : reason.Feature;
        if (Makers(title).Any(maker => recent.Count(entry => Makers(entry.Title).Contains(maker)) >= 2)) return null;
        if (Star(title) is { } star && recent.Count(entry => Star(entry.Title) == star) >= 2) return null;
        if (title.Collection is { } collection && recent.Any(entry => entry.Title.Collection == collection)) return null;
        if (title.Stories is { } stories && recent.Any(entry => entry.Title.Stories?.Intersect(stories).Any() == true)) return null;
        if (pick.Reason.Kind is "season" or "next" && recent.Count(entry => entry.Pick.Reason.Kind == pick.Reason.Kind) >= Continued) return 10;
        // Powtórzony powód i gatunek tylko obniżają, bo kto ocenił jeden film, ma na razie jeden powód.
        var again = recent.Count(entry => Equals(Of(entry.Pick.Reason), Of(pick.Reason)));
        var genre = title.Genres is [var main, ..] ? main : null;
        return Math.Max(0, pick.Score) * (0.04 * Math.Min(again, 4) + (genre is null ? 0 : 0.03 * recent.Count(entry => entry.Title.Genres is [var other, ..] && other == genre)));
    }

    /// <summary>Stała dla osoby, tytułu i dnia liczba od -1 do 1. Dzięki niej lista co dzień trochę się zmienia.</summary>
    private double Chance(Guid title) => Chance(title, _person.Id, _today);

    public static double Chance(Guid title, Guid person, DateTime day)
    {
        var hash = 14695981039346656037UL;
        foreach (var part in (ReadOnlySpan<byte>)[.. title.ToByteArray(), .. person.ToByteArray(), .. BitConverter.GetBytes(day.Ticks)]) hash = (hash ^ part) * 1099511628211UL;
        // Ostatnie bajty zmieniają głównie dolne bity, więc mieszamy jeszcze raz.
        hash = (hash ^ (hash >> 33)) * 0xff51afd7ed558ccdUL;
        return (hash >> 33) / (double)(1UL << 30) - 1;
    }
}
