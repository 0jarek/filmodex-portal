using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Css.Dom;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Filmodex.Data;
using Ganss.Xss;

namespace Filmodex.Api.Newsletters;

/// <summary>Co wypadło z treści: rodzaj, czego dotyczył i ile razy.</summary>
/// <param name="Kind">tag, attribute, style, image, link, hidden_link, comment albo rule.</param>
public sealed record Removed(string Kind, string Name, int Count);

/// <summary>
/// Czyści HTML administratora biblioteką HtmlSanitizer według listy dozwolonych znaczników, atrybutów i stylów.
/// Czego nie ma na liście, to odpada. Obrazków nie ma na niej wcale, bo plakaty dokłada portal.
/// </summary>
public static partial class NewsletterCleaner
{
    private static readonly string[] Tags =
    [
        "a", "b", "strong", "i", "em", "u", "s", "p", "br", "hr", "h1", "h2", "h3", "h4", "ul", "ol", "li", "blockquote", "div", "span", "center", "small", "sub", "sup", "pre", "code",
        "table", "caption", "thead", "tbody", "tfoot", "tr", "th", "td",
    ];

    private static readonly string[] Attributes =
        ["href", "title", "lang", "dir", "role", "align", "valign", "width", "height", "bgcolor", "border", "cellpadding", "cellspacing", "colspan", "rowspan", "style"];

    private static readonly string[] Plain = ["href", "title", "lang", "dir", "colspan", "rowspan"];

    // Bez żadnej właściwości, która przyjmuje adres, i bez położenia, które mogłoby zasłonić link do wypisania się.
    private static readonly string[] Styles =
    [
        "color", "background-color", "font", "font-family", "font-size", "font-style", "font-weight", "line-height", "letter-spacing", "text-align", "text-transform",
        "text-decoration", "text-decoration-line", "vertical-align", "white-space", "display", "width", "max-width", "min-width", "height",
        .. Sides("padding"), .. Sides("margin"), "border", "border-top", "border-right", "border-bottom", "border-left", "border-width", "border-style", "border-color",
        .. Sides("border", "-width")[1..], .. Sides("border", "-style")[1..], .. Sides("border", "-color")[1..],
        "border-radius", "border-top-left-radius", "border-top-right-radius", "border-bottom-left-radius", "border-bottom-right-radius", "border-collapse", "border-spacing",
    ];

    private static readonly string[] Blocks = ["P", "DIV", "H1", "H2", "H3", "H4", "LI", "TR", "BLOCKQUOTE", "PRE", "TABLE", "UL", "OL", "CENTER", "HR", "CAPTION"];

    private static string[] Sides(string name, string end = "") => [name + end, $"{name}-top{end}", $"{name}-right{end}", $"{name}-bottom{end}", $"{name}-left{end}"];

    [GeneratedRegex(@"rgba\((\d+), (\d+), (\d+), 1\)")]
    private static partial Regex Opaque();

    [GeneratedRegex(@"^(?:https?://)?(?<host>[\w-]+(?:\.[\w-]+)+)(?:[:/?#]\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LooksLikeAddress();

    /// <param name="styles">false: bez wyglądu z atrybutów. Zostają odnośniki, język i układ tabeli.</param>
    public static (string Html, string Text, IReadOnlyList<Removed> Removed) Clean(string html, bool styles = true)
    {
        var removed = new Dictionary<(string Kind, string Name), int>();
        void Note(string kind, string name)
        {
            var key = (kind, name.Length > 80 ? name[..80] + "…" : name);
            removed[key] = removed.GetValueOrDefault(key) + 1;
        }

        var cleaner = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = Tags.ToHashSet(StringComparer.OrdinalIgnoreCase), AllowedAttributes = (styles ? Attributes : Plain).ToHashSet(StringComparer.OrdinalIgnoreCase),
            AllowedCssProperties = (styles ? Styles : []).ToHashSet(StringComparer.OrdinalIgnoreCase), AllowedSchemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "https", "mailto" },
            UriAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "href" }, AllowedAtRules = new HashSet<CssRuleType>(), AllowDataAttributes = false,
        });
        cleaner.RemovingTag += (_, e) => Note(e.Tag.LocalName == "img" ? "image" : "tag", e.Tag.LocalName == "img" ? e.Tag.GetAttribute("src") ?? "" : e.Tag.LocalName);
        cleaner.RemovingAttribute += (_, e) => Note(e.Reason == RemoveReason.NotAllowedUrlValue ? "link" : "attribute", e.Reason == RemoveReason.NotAllowedUrlValue ? e.Attribute.Value : e.Attribute.Name);
        cleaner.RemovingStyle += (_, e) =>
        {
            // „background: #fff” rozpada się na kilkanaście pustych właściwości. Nic z nich nie wynika, więc o nich nie mówimy.
            if (e.Style.Value is not ("initial" or "")) Note("style", e.Style.Name);
        };
        cleaner.RemovingAtRule += (_, _) => Note("rule", "@");
        cleaner.RemovingComment += (_, _) => Note("comment", "");
        cleaner.FilterUrl += (_, e) =>
        {
            var url = e.OriginalUrl.Trim();
            e.SanitizedUrl = url == "{{portal}}" ? url : Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "mailto" && (uri.Scheme == "mailto" || uri.UserInfo.Length == 0) ? uri.AbsoluteUri : null;
        };

        using var page = cleaner.SanitizeDom(html);
        var body = page.Body!;
        foreach (var element in body.QuerySelectorAll("*").ToList())
        {
            foreach (var attribute in element.Attributes.ToList())
                if (attribute.Value.Contains(NewsletterPage.Mark)) element.SetAttribute(attribute.Name, attribute.Value.Replace(NewsletterPage.Mark.ToString(), ""));
            Restyle(element);
            if (element is not IHtmlAnchorElement || element.GetAttribute("href") is not { } href) continue;
            if (href == "{{portal}}") element.SetAttribute("href", NewsletterPage.Portal);
            // Napis „https://bank.example”, który prowadzi gdzie indziej.
            else if (LooksLikeAddress().Match(element.TextContent.Trim()) is { Success: true } shown && Uri.TryCreate(href, UriKind.Absolute, out var target) && target.Scheme == "https"
                && !string.Equals(shown.Groups["host"].Value.Replace("www.", ""), target.Host.Replace("www.", ""), StringComparison.OrdinalIgnoreCase))
            {
                Note("hidden_link", $"{shown.Value} → {target.Host}");
                element.RemoveAttribute("href");
            }
        }

        foreach (var text in body.GetDescendants().OfType<IText>().ToList())
        {
            var value = text.Data.Replace(NewsletterPage.Mark.ToString(), "").Replace("{{liczba}}", NewsletterPage.Count).Replace("{{count}}", NewsletterPage.Count).Replace("{{portal}}", NewsletterPage.Portal);
            value = value.Replace("{{nowości}}", "{{nowosci}}").Replace("{{news}}", "{{nowosci}}");
            // Lista to tabela, a tabela nie może być w akapicie, więc zajmuje jego miejsce.
            if (value.Trim() == "{{nowosci}}" && text.ParentElement is { LocalName: "p", ChildNodes.Length: 1 } paragraph) paragraph.Replace(page.CreateTextNode(NewsletterPage.List));
            else text.Data = value.Replace("{{nowosci}}", NewsletterPage.List);
        }

        // Pusty atrybut style znika razem z ostatnią odrzuconą regułą, a o niej już mówimy.
        if (removed.Keys.Any(key => key.Kind == "style")) removed.Remove(("attribute", "style"));
        var plain = new StringBuilder();
        Write(body, plain);
        return (body.InnerHtml, Tidy(plain.ToString()), [.. removed.Select(entry => new Removed(entry.Key.Kind, entry.Key.Name, entry.Value))]);
    }

    /// <summary>Biblioteka zapisuje style po swojemu, np. kolory jako rgba, a tego nie rozumie Outlook.</summary>
    private static void Restyle(IElement element)
    {
        if (!element.HasAttribute("style")) return;
        var rules = new List<string>();
        foreach (var property in element.GetStyle() ?? Enumerable.Empty<ICssProperty>())
        {
            if (property.Value is "initial" or "" || property.Value.Contains("url", StringComparison.OrdinalIgnoreCase) || property.Value.Contains(NewsletterPage.Mark)) continue;
            var value = Opaque().Replace(property.Value, match => string.Concat("#", string.Concat(match.Groups.Values.Skip(1).Select(part => int.Parse(part.Value, CultureInfo.InvariantCulture).ToString("x2", CultureInfo.InvariantCulture)))));
            rules.Add($"{(property.Name == "text-decoration-line" ? "text-decoration" : property.Name)}: {value}");
        }

        if (rules.Count > 0) element.SetAttribute("style", string.Join("; ", rules));
        else element.RemoveAttribute("style");
    }

    /// <summary>Wersja tekstowa: akapity w osobnych wierszach, a przy linkach adres.</summary>
    private static void Write(INode node, StringBuilder text)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is IText words) text.Append(Spaces().Replace(words.Data, " "));
            else if (child is IElement element)
            {
                var block = Blocks.Contains(element.TagName);
                if (block || element.TagName == "BR") text.Append('\n');
                if (element.TagName == "LI") text.Append("- ");
                Write(element, text);
                if (element.TagName is "TD" or "TH") text.Append(' ');
                if (element.GetAttribute("href") is { } href && href != element.TextContent.Trim()) text.Append(" (").Append(href.StartsWith("mailto:", StringComparison.Ordinal) ? href[7..] : href).Append(')');
                if (block) text.Append('\n');
                if (element.TagName is "P" or "H1" or "H2" or "H3" or "H4" or "TABLE" or "UL" or "OL") text.Append('\n');
            }
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex Gaps();

    private static string Tidy(string text) => Gaps().Replace(string.Join('\n', text.Split('\n').Select(line => line.Trim(' '))), "\n\n").Trim();
}
