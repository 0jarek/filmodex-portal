namespace Filmodex.Data;

/// <summary>Kiedy portal robi kopię. Godzina jest w strefie czasowej administratora, a <c>Weekday</c> null oznacza codziennie.</summary>
public sealed record BackupSchedule(int? Weekday, int Hour, int Minute, string TimeZone)
{
    private TimeZoneInfo Zone => TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out var zone) ? zone : TimeZoneInfo.Utc;

    public DateTimeOffset Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Zone);

    /// <summary>Ostatni termin, który już minął.</summary>
    public DateTimeOffset Last(DateTimeOffset now) => Slots(now, -8).Last(slot => slot <= now);

    public DateTimeOffset Next(DateTimeOffset now) => Slots(now, -1).First(slot => slot > now);

    private IEnumerable<DateTimeOffset> Slots(DateTimeOffset now, int from)
    {
        var today = Local(now).Date;
        for (var offset = from; offset <= 8; offset++)
        {
            var day = today.AddDays(offset);
            if (Weekday is null || Weekday == IsoWeekday(day)) yield return At(day.AddHours(Hour).AddMinutes(Minute));
        }
    }

    private DateTimeOffset At(DateTime local)
    {
        // Wiosną jednej godziny nie ma. Kopia robi się wtedy godzinę później.
        if (Zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }

    private static int IsoWeekday(DateTime day) => day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;
}

/// <summary>Ile kopii zostaje: najnowsza z każdego z ostatnich dni, tygodni i miesięcy, w których była kopia.</summary>
public sealed record BackupRotation(int Daily, int Weekly, int Monthly)
{
    /// <summary>Wybiera kopie do zostawienia. Najnowsza zostaje zawsze.</summary>
    public HashSet<DateTimeOffset> Keep(IEnumerable<DateTimeOffset> copies, BackupSchedule schedule)
    {
        var ordered = copies.Distinct().OrderDescending().Select(copy => (Copy: copy, Day: schedule.Local(copy).Date)).ToList();
        IEnumerable<DateTimeOffset> Newest(Func<DateTime, object> period, int count) =>
            ordered.GroupBy(entry => period(entry.Day)).Take(count).Select(group => group.First().Copy);

        return
        [
            .. Newest(day => day, Math.Max(1, Daily)),
            .. Newest(day => (System.Globalization.ISOWeek.GetYear(day), System.Globalization.ISOWeek.GetWeekOfYear(day)), Weekly),
            .. Newest(day => (day.Year, day.Month), Monthly),
        ];
    }

    /// <summary>Co zostanie, gdy ten harmonogram będzie działał od lat. Na tym opiera się podgląd w panelu.</summary>
    public IReadOnlyList<DateTimeOffset> Preview(BackupSchedule schedule, DateTimeOffset now)
    {
        // Rotacja działa po każdej kopii, więc podgląd też idzie po kolei, a nie liczy wszystkiego naraz.
        HashSet<DateTimeOffset> kept = [];
        for (var slot = schedule.Next(now.AddDays(-31 * (Monthly + 3) - 7 * Weekly - 8 * Daily)); slot <= now; slot = schedule.Next(slot))
            kept = Keep([.. kept, slot], schedule);
        return [.. kept.OrderDescending()];
    }
}
