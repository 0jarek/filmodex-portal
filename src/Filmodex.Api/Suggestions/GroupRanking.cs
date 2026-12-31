namespace Filmodex.Api.Suggestions;

/// <param name="Features">Co się wszystkim podoba: gatunek, kraj albo dekada. Puste, gdy nic wspólnego nie wiadomo.</param>
/// <param name="WellRated">Ocena jest wyraźnie lepsza od średniej.</param>
public sealed record GroupPick(Guid Title, Feature[] Features, bool WellRated);

/// <summary>
/// Kolejność dla kilku osób naraz. Bierze tylko osoby, które się na to zgodziły, więc danych pozostałych nie dostaje nawet na wejściu.
/// Najmniej zadowolona osoba liczy się bardziej niż średnia: lepszy jest film dobry dla każdego niż świetny dla jednego.
/// </summary>
public sealed class GroupRanking(TasteCatalog catalog, IReadOnlyList<Person> people, Guid viewer, DateTime now)
{
    private const double Weakest = 0.6, QualityWeight = 0.15, DailyChange = 0.03;
    private const int Pool = 300, MostFeatures = 2;

    /// <param name="allowed">Tytuły, które każdy może obejrzeć, po filtrach.</param>
    public List<GroupPick> Choose(IReadOnlySet<Guid> allowed, int count)
    {
        // Także osoba, o której guście nic nie wiadomo, odsiewa to, co już widziała, i dalsze części nieznanych kolekcji.
        // Każdą osobę liczymy niezależnie, więc można kilka naraz.
        var matches = people.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(person => new TasteRanking(catalog, person, now)).Select(ranking => (Ranking: ranking, Matches: ranking.Matches())).ToList();
        var tastes = matches.Where(entry => entry.Ranking.HasTaste).ToList();
        List<(int Place, double Score)> scored = [];
        foreach (var id in allowed)
        {
            if (!catalog.TryFind(id, out var place) || catalog.Titles[place].Upcoming || matches.Exists(entry => !entry.Matches.ContainsKey(place))) continue;
            var taste = tastes.Count == 0 ? 0 : Weakest * tastes.Min(entry => entry.Matches[place]) + (1 - Weakest) * tastes.Average(entry => entry.Matches[place]);
            scored.Add((place, taste + QualityWeight * Quality(place) + DailyChange * TasteRanking.Chance(id, viewer, now.Date)));
        }

        var leading = scored.OrderByDescending(entry => entry.Score).ThenBy(entry => catalog.Titles[entry.Place].Id).Take(Pool)
            .Select(entry => (entry.Place, new Pick(catalog.Titles[entry.Place].Id, entry.Score, new Part("group", entry.Score), []))).ToList();
        return [.. TasteRanking.Vary(catalog, leading, count).Select(pick =>
        {
            catalog.TryFind(pick.Title, out var place);
            return new GroupPick(pick.Title, Shared(place, tastes.ConvertAll(entry => entry.Ranking)), Quality(place) >= 0.4);
        })];
    }

    private double Quality(int place) => catalog.Titles[place].Quality is { } better ? Math.Clamp(better / 1.5, -1, 1) : 0;

    /// <summary>
    /// Cechy, które lubią co najmniej dwie osoby i których nikt nie unika. Gust jednej osoby nie może być powodem, bo grupa od razu wiedziałaby, czyj jest.
    /// Osób z obsady też nie wymieniamy: „bo reżyseruje Nowak” zdradza więcej niż „komedia”.
    /// </summary>
    private Feature[] Shared(int place, List<TasteRanking> tastes) => [.. catalog.Of[place]
        .Select(entry => (Feature: catalog.Features[entry.Feature], entry.Weight, Likes: tastes.ConvertAll(ranking => ranking.StrengthOf(entry.Feature))))
        .Where(entry => entry.Feature.Trait is Trait.Genre or Trait.Country or Trait.Decade && entry.Likes.Count(like => like > 0) >= 2 && entry.Likes.TrueForAll(like => like >= 0))
        .OrderBy(entry => entry.Feature.Trait != Trait.Genre).ThenByDescending(entry => entry.Likes.Sum() * entry.Weight).ThenBy(entry => entry.Feature.Key, StringComparer.Ordinal)
        .Take(MostFeatures).Select(entry => entry.Feature)];
}
