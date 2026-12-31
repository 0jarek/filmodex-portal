using System.Globalization;

namespace Filmodex.Api.Tidy;

/// <summary>Lista plików do arkusza kalkulacyjnego. Każdy plik to osobny wiersz, z kolumnami wybranymi na ekranie.</summary>
public static class FileExport
{
    public static byte[] Write(bool pl, FileList.Loaded loaded, IEnumerable<FileItem> items, string[] columns)
    {
        string T(string polish, string english) => pl ? polish : english;
        string Number(double? value, string format = "0.##") => TidyExport.Number(pl, value, format);
        string Languages(string[] known, bool unnamed) => string.Join(" ", unnamed ? [.. known, "?"] : known);
        string Reason(Doubt doubt) => (doubt.Sure ? T("błędny: ", "faulty: ") : T("sprawdź: ", "check: ")) + doubt.Reason switch
        {
            "empty" => T("pusty plik", "empty file"), "unread" => T("Jellyfin nie odczytał pliku", "Jellyfin could not read the file"), "noVideo" => T("brak obrazu", "no video"), "noAudio" => T("brak dźwięku", "no audio"),
            "zero" => T("długość zero", "zero length"), "short" => T("za krótki", "too short"), "long" => T("za długi", "too long"), "tiny" => T("bardzo krótki film", "very short movie"), "cut" => T("prawdopodobnie ucięty", "probably cut off"),
            "low" => T("za mała przepływność", "bit rate too low"), "high" => T("za duża przepływność", "bit rate too high"), _ => T("identyczny plik przy innym tytule", "identical file under another title"),
        };
        var names = loaded.Servers.ToDictionary(server => server.InstanceId);
        (string Name, string Header, Func<TidyFile, FileFacts, string> Cell)[] known =
        [
            ("server", T("Serwer", "Server"), (file, _) => names[file.Server].Name), ("library", T("Biblioteka", "Library"), (file, _) => names[file.Server].Libraries.FirstOrDefault(library => library.LibraryId == file.Library)?.Name ?? ""),
            ("year", T("Rok", "Year"), (_, facts) => $"{facts.Title.Year}"), ("quality", T("Jakość", "Quality"), (file, _) => file.Quality ?? ""), ("range", T("Zakres obrazu", "Video range"), (file, _) => file.Range ?? ""),
            ("videoCodec", T("Kodek obrazu", "Video codec"), (file, _) => file.Codec ?? ""), ("frameRate", T("Klatki na sekundę", "Frames per second"), (file, _) => Number(file.FrameRate, "0.###")), ("bitDepth", T("Głębia bitowa", "Bit depth"), (file, _) => $"{file.BitDepth}"),
            ("audio", T("Dźwięk", "Audio"), (file, _) => Languages(file.Audio, file.AudioUnnamed)), ("channels", T("Kanały", "Channels"), (file, _) => file.Channels > 0 ? $"{file.Channels}" : ""), ("subtitles", T("Napisy", "Subtitles"), (file, _) => Languages(file.Subtitles, file.SubtitlesUnnamed)),
            ("size", T("Rozmiar (MB)", "Size (MB)"), (file, _) => Number(file.Size / 1e6, "0.#")), ("duration", T("Długość (min)", "Length (min)"), (file, _) => Number(file.Duration / 60.0, "0.#")),
            ("bitrate", T("Przepływność (Mb/s)", "Bit rate (Mb/s)"), (file, _) => Number(file.Rate / 1e6)), ("perMinute", T("MB na minutę", "MB per minute"), (file, _) => Number(file.PerMinute)), ("container", T("Kontener", "Container"), (file, _) => file.Container ?? ""),
            ("added", T("Dodano", "Added"), (file, _) => file.AddedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""), ("copies", T("Kopie", "Copies"), (_, facts) => $"{facts.Copies}"),
            ("watched", T("Obejrzane na tym serwerze", "Watched on this server"), (file, facts) => facts.Watched switch
            {
                "someone" => T("ktoś zaczął lub obejrzał", "someone started or watched it"),
                "nobody" => T($"nikt z połączonych kont, które przysłały historię: {loaded.Accounts[file.Server].Reporting}", $"nobody among the linked accounts that sent history: {loaded.Accounts[file.Server].Reporting}"),
                _ => T("nie wiadomo, brak połączonych kont z historią", "unknown, no linked accounts with history"),
            }),
            ("doubt", T("Podejrzenia", "Suspicions"), (_, facts) => string.Join(", ", facts.Doubts.Select(Reason))),
        ];
        var chosen = known.Where(column => columns.Contains(column.Name)).ToArray();
        return TidyExport.Csv(pl, items.SelectMany(item => item.Files.Select(facts => (string[])
            [
                item.Title, item.IsSeries ? T("serial", "series") : T("film", "movie"), facts.File.Season switch { null => "", 0 => T("odcinki specjalne", "specials"), var season => $"{season}" },
                facts.File.Number is { } first ? Gaps.Text([[first, facts.File.Last]]) : facts.File.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", .. chosen.Select(column => column.Cell(facts.File, facts)),
            ]))
            .Prepend([T("Tytuł", "Title"), T("Rodzaj", "Type"), T("Sezon", "Season"), T("Odcinek", "Episode"), .. chosen.Select(column => column.Header)]));
    }
}
