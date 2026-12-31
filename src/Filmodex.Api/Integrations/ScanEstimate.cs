namespace Filmodex.Api.Integrations;

/// <summary>Kiedy wolno pytać TMDB: najwyżej tyle tytułów na dobę i w tych godzinach. Null oznacza brak ograniczenia.</summary>
public sealed record ScanWindow(int? DailyLimit, int? HourFrom, int? HourTo);

/// <summary>Przybliżony czas do końca skanu, liczony z zapytań, a nie z tytułów.</summary>
public static class ScanEstimate
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>Najkrótszy odstęp między zapytaniami w danym sposobie skanowania.</summary>
    public static TimeSpan Interval(string mode) => mode switch
    {
        "very_slow" => TimeSpan.FromSeconds(10),
        "slow" => TimeSpan.FromSeconds(1),
        _ => TimeSpan.FromMilliseconds(520),
    };

    /// <param name="now">Czas miejscowy administratora.</param>
    /// <param name="doneToday">Tytuły zaliczone już do dzisiejszego limitu.</param>
    public static TimeSpan Left(DateTime now, int titles, int requests, TimeSpan perRequest, ScanWindow window, int doneToday)
    {
        if (titles == 0) return TimeSpan.Zero;
        var perTitle = perRequest * ((double)requests / titles);
        var (left, moment) = ((double)titles, now);
        // Dzień po dniu. Przy bardzo niskim limicie resztę dni po prostu mnożymy.
        for (var day = 0; day < 1000; day++)
        {
            var quota = window.DailyLimit is { } limit ? Math.Max(0, limit - (day == 0 ? doneToday : 0)) : double.PositiveInfinity;
            foreach (var (from, to) in Open(moment.Date, window))
            {
                var start = from > moment ? from : moment;
                if (start >= to || quota <= 0) continue;
                var fits = Math.Min(quota, (to - start) / perTitle);
                if (fits >= left) return start + perTitle * left - now;
                (left, quota) = (left - fits, quota - fits);
            }

            moment = moment.Date + Day;
        }

        return (moment - now) * (titles / Math.Max(1, titles - left));
    }

    /// <summary>Godziny pracy w danym dniu. Zakres przez północ ma dwie części.</summary>
    private static IEnumerable<(DateTime From, DateTime To)> Open(DateTime day, ScanWindow window)
    {
        if (window is not { HourFrom: { } from, HourTo: { } to }) return [(day, day + Day)];
        return from < to ? [(day.AddHours(from), day.AddHours(to))] : [(day, day.AddHours(to)), (day.AddHours(from), day + Day)];
    }
}
