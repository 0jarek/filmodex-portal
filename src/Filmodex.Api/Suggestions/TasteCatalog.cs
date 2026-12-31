using System.Runtime.InteropServices;

namespace Filmodex.Api.Suggestions;

/// <summary>Cecha, po której tytuły są do siebie podobne. Nazwy trafiają do API małymi literami.</summary>
public enum Trait { Director, Creator, Actor, Collection, Mix, Genre, Country, Language, Decade, Type }

/// <param name="Id">Numer osoby z TMDB. Null, gdy znamy tylko nazwisko.</param>
public sealed record TastePerson(int? Id, string Name);

/// <summary>Tytuł z katalogu i jego cechy.</summary>
/// <param name="Lead">Główne role, w kolejności obsady.</param>
/// <param name="Cast">Dalsza obsada.</param>
/// <param name="Upcoming">Zapowiedź, której nie da się jeszcze obejrzeć, albo tytuł z wyszukiwania premier. Podpowiedzi ich nie proponują.</param>
/// <param name="Stories">Dzieła, na podstawie których jest tytuł. Podpowiedzi nie pokazują dwóch wersji tej samej historii obok siebie.</param>
/// <param name="Quality">O ile ocena jest lepsza od średniej, w punktach skali 0-10, po uwzględnieniu liczby głosów. Null: brak ocen.</param>
public sealed record TasteTitle(
    Guid Id, bool IsSeries, int? Year = null, string[]? Genres = null, string[]? Countries = null, string? Language = null,
    TastePerson[]? Directors = null, TastePerson[]? Creators = null, TastePerson[]? Lead = null, TastePerson[]? Cast = null, int? Collection = null, bool Upcoming = false, double? Quality = null, int[]? Stories = null);

/// <summary>Cecha razem z tym, jak ją pokazać.</summary>
/// <param name="Key">Klucz gatunku, kod kraju albo języka, dekada, movie lub series. Przy osobie i kolekcji numer albo pusto.</param>
/// <param name="Second">Kraj przy połączeniu gatunku z krajem.</param>
/// <param name="Name">Nazwisko osoby.</param>
public sealed record Feature(Trait Trait, string Key, string? Second = null, string? Name = null);

/// <summary>
/// Cechy wszystkich tytułów, policzone raz dla całego portalu. Nie ma tu niczego o osobach, które z niego korzystają.
/// Rzadka cecha waży więcej niż częsta: wspólny reżyser mówi więcej niż to, że oba filmy są dramatami.
/// </summary>
public sealed class TasteCatalog
{
    /// <summary>Ile znaczy dany rodzaj cechy. Reżyser i twórca więcej niż aktor, a główna rola więcej niż dalsza.</summary>
    private static double WeightOf(Trait trait) => trait switch
    {
        Trait.Director or Trait.Creator => 1.0, Trait.Genre => 0.9, Trait.Collection => 0.8, Trait.Mix => 0.7, Trait.Actor => 0.5, Trait.Country => 0.45, Trait.Language => 0.4, Trait.Decade => 0.35, _ => 0.2,
    };

    private const double SupportingRole = 0.5;

    public TasteTitle[] Titles { get; }
    public Feature[] Features { get; }

    /// <summary>W ilu tytułach jest cecha.</summary>
    public int[] Spread { get; }

    /// <summary>Numery i wagi cech każdego tytułu.</summary>
    public (int Feature, float Weight)[][] Of { get; }

    /// <summary>Części kolekcji w kolejności premier. Null: części nie ma w katalogu. Zapowiedzi tu nie ma.</summary>
    public IReadOnlyDictionary<int, Guid?[]> Collections { get; }

    private readonly Dictionary<Guid, int> _places;

    public TasteCatalog(IReadOnlyCollection<TasteTitle> titles, IReadOnlyDictionary<int, Guid?[]> collections)
    {
        Titles = [.. titles];
        Collections = collections;
        _places = Titles.Select((title, place) => (title.Id, place)).ToDictionary();
        var numbers = new Dictionary<Feature, int>();
        List<Feature> features = [];
        List<int> spread = [];
        var raw = new List<(int Feature, double Weight)>[Titles.Length];
        for (var place = 0; place < Titles.Length; place++)
        {
            raw[place] = [];
            foreach (var (feature, weight) in Read(Titles[place]))
            {
                ref var number = ref CollectionsMarshal.GetValueRefOrAddDefault(numbers, feature with { Name = feature.Key == "" ? feature.Name : null }, out var known);
                if (!known)
                {
                    number = features.Count;
                    features.Add(feature);
                    spread.Add(0);
                }

                var found = number;
                // Ta sama osoba bywa w obsadzie dwa razy.
                if (raw[place].Exists(entry => entry.Feature == found)) continue;
                spread[found]++;
                raw[place].Add((found, weight));
            }
        }

        (Features, Spread) = ([.. features], [.. spread]);
        var all = Math.Log(Math.Max(2, Titles.Length));
        // Cecha jednego tytułu niczego z niczym nie łączy.
        Of = [.. raw.Select(entries => entries.Where(entry => Spread[entry.Feature] > 1)
            .Select(entry => (entry.Feature, (float)(entry.Weight * Math.Log((double)Titles.Length / Spread[entry.Feature]) / all))).ToArray())];
    }

    public bool TryFind(Guid id, out int place) => _places.TryGetValue(id, out place);

    private static IEnumerable<(Feature Feature, double Weight)> Read(TasteTitle title)
    {
        static Feature Person(Trait trait, TastePerson person) => person.Id is { } id ? new Feature(trait, $"{id}", Name: person.Name) : new Feature(trait, "", Name: person.Name);
        // Pięć gatunków nie może znaczyć pięć razy więcej niż jeden.
        static IEnumerable<(Feature, double)> Shared(Trait trait, IReadOnlyCollection<Feature> features, double part = 1) =>
            features.Select(feature => (feature, WeightOf(trait) * part / Math.Sqrt(features.Count)));

        string[] genres = title.Genres ?? [], countries = title.Countries ?? [];
        IEnumerable<(Feature, double)> all =
        [
            .. Shared(Trait.Director, [.. (title.Directors ?? []).Take(3).Select(person => Person(Trait.Director, person))]),
            .. Shared(Trait.Creator, [.. (title.Creators ?? []).Take(3).Select(person => Person(Trait.Creator, person))]),
            .. (title.Lead ?? []).Select(person => (Person(Trait.Actor, person), WeightOf(Trait.Actor))),
            .. (title.Cast ?? []).Select(person => (Person(Trait.Actor, person), WeightOf(Trait.Actor) * SupportingRole)),
            .. Shared(Trait.Genre, [.. genres.Select(genre => new Feature(Trait.Genre, genre))]),
            .. Shared(Trait.Country, [.. countries.Select(country => new Feature(Trait.Country, country))]),
            .. Shared(Trait.Mix, [.. genres.Take(3).SelectMany(_ => countries.Take(2), (genre, country) => new Feature(Trait.Mix, genre, country))]),
            (new Feature(Trait.Type, title.IsSeries ? "series" : "movie"), WeightOf(Trait.Type)),
        ];
        if (title.Language is { } language) all = all.Append((new Feature(Trait.Language, language), WeightOf(Trait.Language)));
        if (title.Year is { } year) all = all.Append((new Feature(Trait.Decade, $"{year / 10 * 10}"), WeightOf(Trait.Decade)));
        if (title.Collection is { } collection) all = all.Append((new Feature(Trait.Collection, $"{collection}"), WeightOf(Trait.Collection)));
        return all;
    }
}
