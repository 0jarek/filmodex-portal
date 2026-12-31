using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Filmodex.Data;

/// <summary>Treść w jednym języku, już oczyszczona. Miejsca na listę, liczbę i adres portalu oznaczają znaki z <see cref="NewsletterPage"/>.</summary>
public sealed record NewsletterBody(string Subject, string Html, string Text);

/// <summary>Tytuł na liście nowości jednej osoby.</summary>
public sealed record NewsletterTitle(
    Guid MediaId, string Type, string TitlePl, string TitleEn, int? Year, string[] Servers, int Episodes, int[] Seasons, string? Cover, DateTime ArrivedAt, int Total)
{
    public const string Columns = "media_id, type, title_pl, title_en, year, servers, episodes, seasons, cover, arrived_at, total";

    public static NewsletterTitle Read(DbDataReader row) => new(row.GetGuid(0), row.GetString(1), row.Nullable<string>(2) ?? "", row.Nullable<string>(3) ?? "", row.Nullable<int?>(4),
        row.GetFieldValue<string[]>(5), row.GetInt32(6), row.GetFieldValue<int[]>(7), row.Nullable<string>(8), row.GetDateTime(9), row.GetInt32(10));
}

/// <summary>
/// Składa gotowy mail. Z tego samego kodu korzysta podgląd w portalu i wysyłka, więc wyglądają tak samo.
/// Układ jest na tabelach, a style w znacznikach, bo inaczej nie działa w Outlooku. Reguły w nagłówku tylko ulepszają: tryb ciemny i telefon.
/// </summary>
public static class NewsletterPage
{
    // Znak \u0001 jest usuwany z każdej treści administratora, więc nikt nie wpisze tych oznaczeń, na przykład w atrybucie.
    public const char Mark = '\u0001';
    public const string List = "\u0001lista\u0001";
    public const string Count = "\u0001liczba\u0001";
    public const string Portal = "\u0001portal\u0001";

    // Dwa razy więcej niż na ekranie, żeby były ostre na telefonie.
    public const int PosterWidth = 144;
    public const int PosterHeight = 216;

    private const string Font = "font-family:Verdana,Geneva,sans-serif;";
    private const string Ink = "color:#2a0a16;";
    private const string Muted = "color:#6b4a52;";
    private const string Accent = "color:#a3283a;";

    /// <summary>Treść w języku odbiorcy, a gdy jej nie ma, to w drugim.</summary>
    public static (NewsletterBody Body, string Language)? Choose(string prepared, string language)
    {
        var bodies = JsonSerializer.Deserialize<Dictionary<string, NewsletterBody>>(prepared)!;
        foreach (var key in new[] { language, "pl", "en" })
            if (bodies.TryGetValue(key, out var body)) return (body, key);
        return null;
    }

    /// <param name="language">Język odbiorcy: tytuły i stałe napisy.</param>
    /// <param name="written">Język samej treści.</param>
    /// <param name="picture">Adres plakatu albo null, gdy go nie ma.</param>
    public static (string Html, string Text) Render(
        NewsletterBody body, bool ownHtml, IReadOnlyList<NewsletterTitle> titles, string language, string written, string appName, string portal, string settings, string stop, Func<NewsletterTitle, string?> picture)
    {
        var polish = language != "en";
        var total = titles.Count == 0 ? 0 : titles[0].Total;
        var content = body.Html.Replace(List, ListHtml(titles, total, polish, portal, picture), StringComparison.Ordinal)
            .Replace(Count, total.ToString(), StringComparison.Ordinal).Replace(Portal, E(portal), StringComparison.Ordinal);
        var why = polish ? $"Ten list przyszedł, bo na Twoim koncie w {appName} jest włączony newsletter." : $"You are getting this because the newsletter is turned on in your {appName} account.";
        var (stopText, settingsText) = polish ? ("Wypisz się jednym kliknięciem", "Ustawienia") : ("Unsubscribe with one click", "Settings");
        var footer = $"""
            <p class="fx-muted" style="margin:0;{Font}font-size:12px;line-height:19px;{Muted}">{E(why)}<br><a class="fx-link" href="{E(stop)}" style="{Accent}text-decoration:underline;">{stopText}</a> &nbsp;·&nbsp; <a class="fx-link" href="{E(settings)}" style="{Accent}text-decoration:underline;">{settingsText}</a></p>
            """;
        var inside = ownHtml
            ? $"""
              <div lang="{written}">{content}</div>
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr><td align="center" style="padding:24px 16px;">{footer}</td></tr></table>
              """
            : $"""
              <table role="presentation" class="fx-page" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#f3e9e4" style="background-color:#f3e9e4;"><tr><td align="center" style="padding:24px 8px;">
              <table role="presentation" class="fx-wide" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:100%;">
              <tr><td bgcolor="#2a0a16" style="background-color:#2a0a16;padding:0 28px;">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">
              <tr><td style="border-top:10px dashed #f3e9e4;font-size:0;line-height:0;height:14px;" class="fx-film">&nbsp;</td></tr>
              <tr><td style="padding:10px 0 16px;"><a href="{E(portal)}" style="{Font}font-size:26px;line-height:32px;font-weight:bold;color:#ff8f7a;text-decoration:none;">{E(appName)}</a></td></tr>
              <tr><td style="border-bottom:10px dashed #f3e9e4;font-size:0;line-height:0;height:4px;" class="fx-film">&nbsp;</td></tr>
              </table></td></tr>
              <tr><td class="fx-card" bgcolor="#ffffff" style="background-color:#ffffff;padding:28px;">
              <h1 class="fx-ink" lang="{written}" style="margin:0 0 18px;{Font}font-size:22px;line-height:30px;{Ink}">{E(body.Subject)}</h1>
              <div lang="{written}">{content}</div>
              </td></tr>
              <tr><td class="fx-foot" align="center" style="padding:20px 28px;">{footer}</td></tr>
              </table></td></tr></table>
              """;
        var html = $$$"""
            <!DOCTYPE html>
            <html lang="{{{language}}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><meta name="color-scheme" content="light dark"><meta name="supported-color-schemes" content="light dark">
            <title>{{{E(body.Subject)}}}</title><style>
            :root{color-scheme:light dark;supported-color-schemes:light dark}
            @media (max-width:620px){.fx-wide{width:100%!important}.fx-card{padding:20px 16px!important}}
            @media (prefers-color-scheme:dark){.fx-page{background-color:#16050c!important}.fx-card,.fx-item{background-color:#2a0a16!important}.fx-item{border-color:#7a3a4c!important}.fx-ink{color:#fff1ea!important}.fx-muted{color:#d5a9ac!important}.fx-link{color:#ff8f7a!important}.fx-film{border-color:#16050c!important}.fx-blank{background-color:#4a1628!important}}
            </style></head><body style="margin:0;padding:{{{(ownHtml ? "16px" : "0")}}};">{{{inside}}}</body></html>
            """;
        var text = body.Text.Replace(List, ListText(titles, total, polish, portal), StringComparison.Ordinal).Replace(Count, total.ToString(), StringComparison.Ordinal)
            .Replace(Portal, portal, StringComparison.Ordinal);
        return (html, $"{text.Trim()}\n\n--\n{why}\n{stopText}: {stop}\n{settingsText}: {settings}\n");
    }

    /// <summary>Akapity szablonu ze zwykłego tekstu. Pusty wiersz zaczyna nowy akapit, a adresy https same stają się linkami.</summary>
    public static string Paragraphs(string text)
    {
        var html = new StringBuilder();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = paragraph.Split('\n').Select(line => string.Join(' ', line.Split(' ').Select(Word)));
            html.Append($"<p class=\"fx-ink\" style=\"margin:0 0 16px;{Font}font-size:15px;line-height:24px;{Ink}\">{string.Join("<br>", words)}</p>");
        }

        return html.ToString();
    }

    private static string Word(string word)
    {
        var address = word.TrimEnd('.', ',', ')', ';', ':', '!', '?');
        return address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0
            ? $"<a class=\"fx-link\" href=\"{E(uri.AbsoluteUri)}\" style=\"{Accent}\">{E(address)}</a>{E(word[address.Length..])}" : E(word);
    }

    private static string ListHtml(IReadOnlyList<NewsletterTitle> titles, int total, bool polish, string portal, Func<NewsletterTitle, string?> picture)
    {
        if (titles.Count == 0) return "";
        var html = new StringBuilder("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"margin:0 0 20px;\">");
        foreach (var title in titles)
        {
            var (name, facts, news) = Describe(title, polish);
            var poster = picture(title) is { } source
                ? $"<img src=\"{E(source)}\" width=\"72\" alt=\"\" style=\"display:block;width:72px;height:auto;border:0;\">"
                : "<table role=\"presentation\" width=\"72\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr><td class=\"fx-blank\" bgcolor=\"#ecd9d3\" height=\"104\" style=\"background-color:#ecd9d3;height:104px;font-size:0;\">&nbsp;</td></tr></table>";
            html.Append($"""
                <tr><td class="fx-item" bgcolor="#ffffff" style="background-color:#ffffff;border-bottom:1px solid #e3cfc8;padding:14px 0;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr>
                <td width="72" valign="top" style="width:72px;">{poster}</td><td valign="top" style="padding-left:16px;">
                <a class="fx-link" href="{E($"{portal}/movies/{title.MediaId}")}" style="{Font}font-size:17px;line-height:24px;font-weight:bold;{Accent}text-decoration:underline;">{E(name)}</a>
                <div class="fx-muted" style="{Font}font-size:13px;line-height:21px;{Muted}">{E(facts)}</div>{(news is null ? "" : $"<div class=\"fx-ink\" style=\"{Font}font-size:14px;line-height:22px;{Ink}\">{E(news)}</div>")}
                <div class="fx-muted" style="{Font}font-size:13px;line-height:21px;{Muted}">{E(string.Join(", ", title.Servers))}</div></td></tr></table></td></tr>
                """);
        }

        if (total > titles.Count)
            html.Append($"<tr><td style=\"padding:16px 0 0;\"><a class=\"fx-link\" href=\"{E(portal)}\" style=\"{Font}font-size:15px;line-height:22px;{Accent}\">{E(Others(total - titles.Count, polish))}</a></td></tr>");
        return html.Append("</table>").ToString();
    }

    private static string ListText(IReadOnlyList<NewsletterTitle> titles, int total, bool polish, string portal)
    {
        var text = new StringBuilder();
        foreach (var title in titles)
        {
            var (name, facts, news) = Describe(title, polish);
            text.Append($"- {name} ({facts})").Append(news is null ? "" : $", {news}").Append($". {string.Join(", ", title.Servers)}\n  {portal}/movies/{title.MediaId}\n");
        }

        if (total > titles.Count) text.Append($"- {Others(total - titles.Count, polish)}: {portal}\n");
        return text.ToString();
    }

    private static string Others(int amount, bool polish) => polish ? $"oraz {amount} {(amount == 1 ? "inny" : "innych")}" : $"and {amount} more";

    private static (string Name, string Facts, string? News) Describe(NewsletterTitle title, bool polish)
    {
        var kind = title.Type == "series" ? polish ? "Serial" : "Series" : polish ? "Film" : "Movie";
        string? news = null;
        if (title.Episodes > 0)
        {
            news = polish ? $"Nowe odcinki: {title.Episodes}" : $"New episodes: {title.Episodes}";
            if (title.Seasons.Length > 0) news += $" ({SeasonNames.Text(title.Seasons, polish)})";
        }

        return (polish ? title.TitlePl : title.TitleEn, title.Year is { } year ? $"{kind}, {year}" : kind, news);
    }

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
