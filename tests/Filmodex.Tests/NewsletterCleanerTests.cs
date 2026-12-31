using Filmodex.Api.Newsletters;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Czyszczenie treści newslettera.</summary>
public sealed class NewsletterCleanerTests
{
    private static string Kinds(string html) => string.Join(", ", NewsletterCleaner.Clean(html).Removed.Select(item => $"{item.Kind} {item.Name}".Trim()).Order());

    [Theory]
    [InlineData("<script>alert(1)</script>", "tag script")]
    [InlineData("<img src=x onerror=alert(1)>", "image x")]
    [InlineData("<img src=\"https://sledzi.example/1.gif\" width=1 height=1>", "image https://sledzi.example/1.gif")]
    [InlineData("<b onclick=\"alert(1)\">a</b>", "attribute onclick")]
    [InlineData("<a href=\"javascript:alert(1)\">a</a>", "link javascript:alert(1)")]
    [InlineData("<a href=\"JaVa\tScript:alert(1)\">a</a>", "link JaVa\tScript:alert(1)")]
    [InlineData("<a href=\"data:text/html,x\">a</a>", "link data:text/html,x")]
    [InlineData("<a href=\"http://bez-szyfrowania.example\">a</a>", "link http://bez-szyfrowania.example")]
    [InlineData("<a href=\"//bez-protokolu.example\">a</a>", "link //bez-protokolu.example")]
    [InlineData("<a href=\"https://bank.example@zly.example\">a</a>", "link https://bank.example@zly.example")]
    [InlineData("<a href=\"https://zly.example/x\">https://bank.example</a>", "hidden_link https://bank.example → zly.example")]
    [InlineData("<svg><a xlink:href=\"javascript:alert(1)\"><text>a</text></a></svg>", "tag svg, tag text")]
    [InlineData("<base href=\"https://zly.example\">", "tag base")]
    [InlineData("<meta http-equiv=refresh content=\"0;url=https://zly.example\">", "tag meta")]
    [InlineData("<link rel=stylesheet href=https://zly.example>", "tag link")]
    [InlineData("<iframe src=https://zly.example></iframe>", "tag iframe")]
    [InlineData("<object data=x></object><embed src=x>", "tag embed, tag object")]
    [InlineData("<form action=https://zly.example><input name=haslo><button>OK</button></form>", "tag button, tag form, tag input")]
    [InlineData("<style>@import 'https://zly.example';p{background:url(https://zly.example)}</style>", "tag style")]
    [InlineData("<p style=\"background-image:url(https://zly.example/a.png)\">a</p>", "style background-image")]
    [InlineData("<p style=\"list-style:url(https://zly.example/a.png)\">a</p>", "attribute style")]
    [InlineData("<p style=\"position:fixed;color:red\">a</p>", "style position")]
    [InlineData("<td background=https://zly.example>a</td><table background=https://zly.example><tr><td>a</td></tr></table>", "attribute background")]
    [InlineData("<!--[if mso]><script>alert(1)</script><![endif]-->", "comment")]
    [InlineData("<math><mtext><table><mglyph><style><img src onerror=alert(1)></style></mglyph></table></mtext></math>", "tag math, tag mglyph, tag mtext, tag style")]
    [InlineData("<video src=https://zly.example poster=x></video><audio src=x></audio>", "tag audio, tag video")]
    public void Zle_rzeczy_odpadaja_a_administrator_wie_jakie(string html, string removed)
    {
        var clean = NewsletterCleaner.Clean($"<p>przed</p>{html}<p>po</p>").Html;
        Assert.Equal(removed, Kinds(html));
        foreach (var bad in new[] { "zly.example\"", "url(", "script", "onerror", "onclick", "<img", "<svg", "<base", "<iframe", "<form", "<style", "<!--", "sledzi", "position" })
            Assert.DoesNotContain(bad, clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<p>po</p>", clean);
    }

    [Fact]
    public void Zwykla_tresc_zostaje_a_kolory_rozumie_outlook()
    {
        var (html, text, removed) = NewsletterCleaner.Clean("""
            <h1 style="color:#a3283a;background:#fff">Cześć &amp; witaj</h1><p style="padding:3px 4px;text-decoration:none">Raz<br>dwa <a href="https://example.test/a?b=1&amp;c=2">tutaj</a>, <a href="mailto:ja@example.test">ja@example.test</a></p><ul><li>jeden</li><li>dwa</li></ul>
            """);
        Assert.Empty(removed);
        Assert.Contains("color: #a3283a; background-color: #ffffff", html);
        Assert.Contains("text-decoration: none", html);
        Assert.DoesNotContain("rgba", html);
        Assert.DoesNotContain("initial", html);
        Assert.Contains("href=\"https://example.test/a?b=1&amp;c=2\"", html);
        Assert.Equal("Cześć & witaj\n\nRaz\ndwa tutaj (https://example.test/a?b=1&c=2), ja@example.test (ja@example.test)\n\n- jeden\n\n- dwa", text);
    }

    [Fact]
    public void Oznaczenia_dzialaja_tylko_w_tresci_a_nie_w_atrybutach()
    {
        var (html, text, _) = NewsletterCleaner.Clean("<p>{{nowosci}}</p><p title=\"{{nowosci}} onmouseover=alert(1)\">Razem {{liczba}}: <a href=\"{{portal}}\">portal</a> \u0001lista\u0001&#1;lista&#1;</p>");
        Assert.StartsWith(NewsletterPage.List + "<p title=\"{{nowosci}} onmouseover=alert(1)\">", html);
        Assert.Equal(2, html.Split(NewsletterPage.List).Length);
        Assert.Contains($"href=\"{NewsletterPage.Portal}\"", html);
        Assert.Contains($"Razem {NewsletterPage.Count}", text);

        var title = new NewsletterTitle(Guid.Empty, "series", "Zły <script>\"", "Bad", 2020, ["Dom & ogród"], 3, [1, 2], null, default, 4);
        var (page, plain) = NewsletterPage.Render(new("Temat <b>", html, text), true, [title], "pl", "pl", "Portal", "https://portal.example.test", "https://portal.example.test/account#newsletter", "https://portal.example.test/unsubscribe/newsletter#x", _ => null);
        Assert.Contains("Zły &lt;script&gt;&quot;", page);
        Assert.Contains("Nowe odcinki: 3 (sezony 1, 2)", page);
        Assert.Contains("oraz 3 innych", page);
        Assert.Contains("Wypisz się jednym kliknięciem", page);
        Assert.Contains("href=\"https://portal.example.test\"", page);
        Assert.Contains("Razem 4", plain);
        Assert.DoesNotContain(NewsletterPage.Mark, page + plain);
    }
}
