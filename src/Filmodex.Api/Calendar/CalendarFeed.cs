using System.Globalization;
using System.Text;

namespace Filmodex.Api.Calendar;

/// <summary>Kalendarz w formacie iCalendar (RFC 5545). Premiery są wpisami na cały dzień, bez godziny i strefy, więc nigdzie nie przeskoczą na inny dzień.</summary>
public static class CalendarFeed
{
    public static string Write(string name, IEnumerable<Premiere> entries, IReadOnlyDictionary<Guid, CalendarTitle> titles, bool polish, string portal, DateTime now)
    {
        var text = new StringBuilder();
        void Line(string line) => Fold(text, line);
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line($"PRODID:-//{Escape(name)}//Premiery//PL");
        Line("CALSCALE:GREGORIAN");
        Line($"X-WR-CALNAME:{Escape($"{name}: {(polish ? "premiery" : "premieres")}")}");
        foreach (var entry in entries)
        {
            if (!titles.TryGetValue(entry.MediaId, out var title)) continue;
            Line("BEGIN:VEVENT");
            // Stały numer: przesunięta premiera zmienia dzień tego samego wpisu, zamiast dodać drugi. Odcinki z innego dnia to osobny wpis.
            Line($"UID:{entry.MediaId:N}-{entry.Kind}-{entry.Season}-{entry.First}@filmodex");
            Line($"DTSTAMP:{now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}");
            Line($"DTSTART;VALUE=DATE:{Day(entry.Day)}");
            Line($"DTEND;VALUE=DATE:{Day(entry.Day.AddDays(1))}");
            Line($"SUMMARY:{Escape($"{title.Title}: {What(entry, polish)}")}");
            Line($"DESCRIPTION:{Escape((polish ? "Źródło daty: " : "Source of the date: ") + entry.Source.ToUpperInvariant())}");
            Line($"URL:{portal}/movies/{entry.MediaId}");
            Line("TRANSP:TRANSPARENT");
            Line("END:VEVENT");
        }

        Line("END:VCALENDAR");
        return text.ToString();
    }

    private static string What(Premiere entry, bool polish)
    {
        var world = entry.Country is null && entry.Kind is not ("air" or "release") ? polish ? " (data światowa)" : " (worldwide date)" : "";
        return (entry.Kind, polish) switch
        {
            ("cinema", true) => "premiera w kinach",
            ("cinema", _) => "in cinemas",
            ("digital", true) => "premiera VOD",
            ("digital", _) => "on VOD",
            ("tv", true) => "premiera w telewizji",
            ("tv", _) => "on television",
            ("air", true) => entry.Count == 1 ? $"sezon {entry.Season}, odcinek {entry.First}" : $"sezon {entry.Season}, odcinki {entry.First}–{entry.Last}",
            ("air", _) => entry.Count == 1 ? $"season {entry.Season}, episode {entry.First}" : $"season {entry.Season}, episodes {entry.First}–{entry.Last}",
            (_, true) => "premiera",
            _ => "premiere",
        } + world;
    }

    private static string Day(DateOnly day) => day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static string Escape(string text) => string.Concat(text.Where(character => !char.IsControl(character))).Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,");

    /// <summary>Wiersz ma najwyżej 75 bajtów, a dalszy ciąg zaczyna się od spacji. Znaku nie wolno przeciąć w połowie.</summary>
    private static void Fold(StringBuilder text, string line)
    {
        var used = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (used + rune.Utf8SequenceLength > 75)
            {
                text.Append("\r\n ");
                used = 1;
            }

            text.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }

        text.Append("\r\n");
    }
}
