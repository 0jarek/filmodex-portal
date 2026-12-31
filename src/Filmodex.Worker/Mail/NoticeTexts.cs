using System.Data.Common;
using System.Globalization;
using System.Text;
using Filmodex.Data;

namespace Filmodex.Worker.Mail;

public sealed record Notice(
    string Kind, string? Server, string? TitlePl, string? TitleEn, int? Year, string? ImdbId, int? TmdbId, int[]? Seasons, string? Reason, int? Amount, DateTime? HappenedAt,
    int? Season = null, int? First = null, int? Last = null, string? Premiere = null, DateOnly? Day = null, DateOnly? OldDay = null);

/// <summary>Treść maila z powiadomieniami po polsku i angielsku. Zwykły tekst, więc bez obrazków i śledzenia.</summary>
public static class NoticeTexts
{
    /// <summary>Tyle tytułów wymieniamy pod jednym nagłówkiem.</summary>
    private const int MaxTitles = 20;

    public static Notice Read(DbDataReader row) => new(row.GetString(0), row.Nullable<string>(1), row.Nullable<string>(2), row.Nullable<string>(3), row.Nullable<int?>(4), row.Nullable<string>(5),
        row.Nullable<int?>(6), row.Nullable<int[]>(7), row.Nullable<string>(8), row.Nullable<int?>(9), row.Nullable<DateTime?>(10),
        row.Nullable<int?>(11), row.Nullable<int?>(12), row.Nullable<int?>(13), row.Nullable<string>(14), row.Nullable<DateOnly?>(15), row.Nullable<DateOnly?>(16));

    public static (string Subject, string Body) For(IReadOnlyList<Notice> notices, MailPayload payload)
    {
        var polish = payload.Language != "en";
        var groups = notices.GroupBy(notice => (notice.Kind, Server: notice.Kind == "watchlist" ? null : notice.Server)).ToList();
        var text = new StringBuilder();
        foreach (var group in groups)
        {
            text.Append(Heading(group.Key.Kind, group.Key.Server, group.First(), polish)).Append('\n');
            var titles = group.Where(notice => notice.Kind is "watchlist" or "new_request" or "premiere" or "tracked_here" or "date_moved" or "in_subscription" || notice is { Kind: "vote_ended", TitleEn: not null } || notice.Kind.StartsWith("request_", StringComparison.Ordinal)).Select(notice => Title(notice, polish)).Distinct().ToList();
            foreach (var title in titles.Take(MaxTitles)) text.Append("- ").Append(title).Append('\n');
            if (titles.Count > MaxTitles) text.Append(polish ? $"- i jeszcze {titles.Count - MaxTitles}" : $"- and {titles.Count - MaxTitles} more").Append('\n');
            text.Append('\n');
        }

        text.Append(polish ? $"Ustawienia powiadomień: {payload.Link}\nWyłącz te maile jednym kliknięciem: {payload.Stop!.Page}\n" : $"Notification settings: {payload.Link}\nTurn these e-mails off with one click: {payload.Stop!.Page}\n");
        var subject = groups.Count == 1 ? Subject(groups[0].Key.Kind, polish) : polish ? "Nowe powiadomienia" : "New notifications";
        return ($"{payload.AppName}: {subject}", text.ToString());
    }

    private static string Subject(string kind, bool polish) => (kind, polish) switch
    {
        ("request_accepted", true) => "prośba przyjęta",
        ("request_accepted", _) => "request accepted",
        ("request_rejected", true) => "prośba odrzucona",
        ("request_rejected", _) => "request declined",
        ("request_done", true) => "tytuł, o który prosisz, już jest",
        ("request_done", _) => "a title you asked for is here",
        ("watchlist", true) => "można już obejrzeć",
        ("watchlist", _) => "ready to watch",
        ("premiere", true) => "premiery śledzonych tytułów",
        ("premiere", _) => "premieres of titles you track",
        ("tracked_here", true) => "śledzone tytuły są na serwerze",
        ("tracked_here", _) => "tracked titles are on the server",
        ("date_moved", true) => "zmiana daty premiery",
        ("date_moved", _) => "a premiere date has changed",
        ("in_subscription", true) => "śledzone tytuły w Twoich subskrypcjach",
        ("in_subscription", _) => "tracked titles in your subscriptions",
        ("linked", true) => "połączono Twoje konto",
        ("linked", _) => "your account was linked",
        ("new_request", true) => "nowe prośby o tytuły",
        ("new_request", _) => "new title requests",
        ("moderation", true) => "tytuły czekają w moderacji",
        ("moderation", _) => "titles are waiting for moderation",
        ("server_silent", true) => "serwer się nie odzywa",
        ("server_silent", _) => "a server is not responding",
        ("backup_failed", true) => "kopie zapasowe się nie robią",
        ("backup_failed", _) => "backups are not being made",
        ("friend_invited", true) => "zaproszenie do znajomych",
        ("friend_invited", _) => "friend invitation",
        ("group_invited", true) => "zaproszenie do grupy",
        ("group_invited", _) => "group invitation",
        ("vote_started", true) => "zaczęło się głosowanie",
        ("vote_started", _) => "a vote has started",
        ("vote_ended", true) => "głosowanie zakończone",
        ("vote_ended", _) => "a vote has ended",
        _ => throw new InvalidOperationException($"Nieznany rodzaj powiadomienia: {kind}"),
    };

    private static string Heading(string kind, string? server, Notice notice, bool polish) => (kind, polish) switch
    {
        ("request_accepted", true) => $"Przyjęte prośby na serwerze {server}:",
        ("request_accepted", _) => $"Accepted requests on {server}:",
        ("request_rejected", true) => $"Odrzucone prośby na serwerze {server}:",
        ("request_rejected", _) => $"Declined requests on {server}:",
        ("request_done", true) => $"Prosisz i już jest, na serwerze {server}:",
        ("request_done", _) => $"You asked, and it is here, on {server}:",
        ("watchlist", true) => "Z listy „Chcę obejrzeć”, już na Twoich serwerach:",
        ("watchlist", _) => "From your watchlist, now on your servers:",
        ("premiere", true) => "Premiery tytułów, które śledzisz:",
        ("premiere", _) => "Premieres of titles you track:",
        ("tracked_here", true) => "Śledzisz i już jest na Twoich serwerach:",
        ("tracked_here", _) => "You track it, and it is now on your servers:",
        ("date_moved", true) => "Zmieniły się daty premier, które śledzisz:",
        ("date_moved", _) => "Premiere dates you track have changed:",
        ("in_subscription", true) => "Śledzisz i już jest w Twoich subskrypcjach:",
        ("in_subscription", _) => "You track it, and it is now in your subscriptions:",
        ("linked", true) => $"Administrator serwera {server} połączył Twoje konto w portalu z kontem w Jellyfinie. Szczegóły i rozłączenie są na stronie konta.",
        ("linked", _) => $"The administrator of {server} linked your portal account with a Jellyfin account. See your account page for details or to unlink it.",
        ("new_request", true) => $"Nowe prośby na serwerze {server}:",
        ("new_request", _) => $"New requests on {server}:",
        ("moderation", true) => $"W moderacji czekają tytuły, których portal nie dopasował. Liczba: {notice.Amount}.",
        ("moderation", _) => $"Titles the portal could not match are waiting for moderation. Count: {notice.Amount}.",
        ("server_silent", true) => $"Serwer {server} nie odzywa się od ponad doby. Ostatni kontakt: {When(notice.HappenedAt)}.",
        ("server_silent", _) => $"{server} has not responded for more than a day. Last contact: {When(notice.HappenedAt)}.",
        ("backup_failed", true) => "Ostatnia kopia zapasowa się nie udała albo proces kopii nie działa. Starsze kopie zostały bez zmian. Powód i listę kopii zobaczysz w portalu.",
        ("backup_failed", _) => "The last backup failed, or the backup process is not running. Older backups are untouched. The portal shows the reason and the list of backups.",
        // Bez nazw osób i grup: poczta to już nie portal.
        ("friend_invited", true) => "Ktoś zaprasza Cię do znajomych. Kto, zobaczysz w portalu, na stronie „Razem”.",
        ("friend_invited", _) => "Someone has sent you a friend invitation. See who it is in the portal, on the Together page.",
        ("group_invited", true) => "Masz zaproszenie do grupy. Szczegóły są w portalu, na stronie „Razem”.",
        ("group_invited", _) => "You have been invited to a group. See the details in the portal, on the Together page.",
        ("vote_started", true) => "W Twojej grupie zaczęło się głosowanie. Zagłosujesz w portalu, na stronie „Razem”.",
        ("vote_started", _) => "A vote has started in your group. Cast your votes in the portal, on the Together page.",
        ("vote_ended", true) => notice.TitleEn is null ? "Głosowanie w Twojej grupie się skończyło. Żaden tytuł nie wygrał." : "Głosowanie w Twojej grupie się skończyło. Wygrywa:",
        ("vote_ended", _) => notice.TitleEn is null ? "The vote in your group has ended. No title won." : "The vote in your group has ended. The winner:",
        _ => throw new InvalidOperationException($"Nieznany rodzaj powiadomienia: {kind}"),
    };

    private static string When(DateTime? time) => time?.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) ?? "-";

    private static string? PremiereName(string? kind, bool polish) => (kind, polish) switch
    {
        ("cinema", true) => "w kinach",
        ("cinema", _) => "in cinemas",
        ("digital", true) => "na VOD",
        ("digital", _) => "on VOD",
        ("tv", true) => "w telewizji",
        ("tv", _) => "on television",
        _ => null,
    };

    private static string Title(Notice notice, bool polish)
    {
        var name = (polish ? notice.TitlePl : notice.TitleEn) ?? (notice.ImdbId is not null ? $"IMDb {notice.ImdbId}" : $"TMDB {notice.TmdbId}");
        var text = new StringBuilder(name);
        if (notice.Year is { } year) text.Append($" ({year})");
        if (notice.Seasons is { Length: > 0 } seasons) text.Append($", {SeasonNames.Text(seasons, polish)}");
        if (notice.Season is { } season)
        {
            text.Append(polish ? $", sezon {season}" : $", season {season}");
            if (notice.First is { } first) text.Append(notice.Last > first ? polish ? $", odcinki {first}–{notice.Last}" : $", episodes {first}–{notice.Last}" : polish ? $", odcinek {first}" : $", episode {first}");
            else if (notice.Kind != "date_moved") text.Append(polish ? " w całości" : ", complete");
        }

        if ((notice.Kind == "in_subscription" ? notice.Premiere : PremiereName(notice.Premiere, polish)) is { } where) text.Append($", {where}");
        if (notice.Day is { } day) text.Append(notice.OldDay is { } old ? $": {day:yyyy-MM-dd} ({(polish ? "było" : "was")} {old:yyyy-MM-dd})" : $": {day:yyyy-MM-dd}");
        if (notice.Kind == "date_moved" && notice.Amount > 1) text.Append(polish ? $" i jeszcze {notice.Amount - 1}" : $" and {notice.Amount - 1} more");
        if (notice.Kind == "request_rejected" && notice.Reason is { } reason) text.Append(polish ? $". Powód: {reason}" : $". Reason: {reason}");
        return text.ToString();
    }
}
