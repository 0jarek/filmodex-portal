using Filmodex.Api.Requests;

namespace Filmodex.Tests;

public class RequestLinkTests
{
    [Theory]
    [InlineData("https://www.themoviedb.org/movie/603-the-matrix?language=pl-PL", "tmdb 603 movie ")]
    [InlineData("https://www.themoviedb.org/movie/603/cast", "tmdb 603 movie ")]
    [InlineData("  themoviedb.org/tv/1396  ", "tmdb 1396 series ")]
    [InlineData("http://themoviedb.org/pl/tv/1396-breaking-bad/season/2/episode/3", "tmdb 1396 series 2")]
    [InlineData("https://www.imdb.com/title/tt0133093/?ref_=nv_sr_1", "imdb tt0133093  ")]
    [InlineData("https://m.imdb.com/title/tt0133093", "imdb tt0133093  ")]
    [InlineData("https://www.imdb.com/es-es/title/tt0133093/", "imdb tt0133093  ")]
    [InlineData("HTTPS://WWW.IMDB.COM/title/tt0133093/", "imdb tt0133093  ")]
    public void Czyta_adresy_tych_serwisow(string link, string expected) =>
        Assert.Equal(expected, TitleLinks.Read(link) is { } title ? $"{title.Provider} {title.Id} {title.Type} {title.Season}" : null);

    [Theory]
    // Podszywanie się pod serwis.
    [InlineData("https://www.themoviedb.org.zly.example/movie/603")]
    [InlineData("https://zly.example/www.themoviedb.org/movie/603")]
    [InlineData("https://zly.example/?u=https://www.themoviedb.org/movie/603")]
    [InlineData("https://zly.example/#https://www.imdb.com/title/tt0133093/")]
    [InlineData("https://www.themoviedb.org@zly.example/movie/603")]
    [InlineData("https://ktos:haslo@www.themoviedb.org/movie/603")]
    [InlineData("https://zly.example\\@www.imdb.com/title/tt0133093/")]
    [InlineData("https://www.imdb.com\\.zly.example/title/tt0133093/")]
    [InlineData("https://wwwimdb.com/title/tt0133093/")]
    [InlineData("https://zly.imdb.com/title/tt0133093/")]
    [InlineData("https://www.іmdb.com/title/tt0133093/")] // Pierwsza litera domeny jest cyrylicą.
    [InlineData("https://www.xn--mdb-gdd.com/title/tt0133093/")]
    [InlineData("https://www.imdb.com:8443/title/tt0133093/")]
    [InlineData("https://127.0.0.1/title/tt0133093/")]
    [InlineData("file://www.imdb.com/title/tt0133093/")]
    [InlineData("javascript://www.imdb.com/title/tt0133093/%0aalert(1)")]
    [InlineData("ftp://www.themoviedb.org/movie/603")]
    // Dobry serwis, ale nie tytuł.
    [InlineData("https://www.themoviedb.org/person/6384")]
    [InlineData("https://www.themoviedb.org/movie/0")]
    [InlineData("https://www.themoviedb.org/movie/99999999999")]
    [InlineData("https://www.themoviedb.org/movie/603abc")]
    [InlineData("https://www.themoviedb.org/x/../person/movie/603")]
    [InlineData("https://www.imdb.com/name/nm0000206/")]
    [InlineData("https://www.imdb.com/title/tt1/")]
    [InlineData("https://www.imdb.com/title/tt0133093' OR 1=1/")]
    [InlineData("https://www.imdb.com/title/tt0133093\nhttps://zly.example")]
    [InlineData("tt0133093")]
    [InlineData("Matrix")]
    [InlineData("")]
    [InlineData(null)]
    public void Odrzuca_wszystko_inne(string? link) => Assert.Null(TitleLinks.Read(link));

    [Fact]
    public void Odrzuca_bardzo_dlugi_link() => Assert.Null(TitleLinks.Read("https://www.imdb.com/title/tt0133093/?" + new string('a', 500)));
}
