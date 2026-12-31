using System.Globalization;

namespace Filmodex.Api.Search;

/// <summary>Polskie i angielskie nazwy krajów z katalogu, także tych, których nie ma w słownikach.</summary>
public static class CountryNames
{
    public static (string Name, string Code)[] For(IEnumerable<string> codes)
    {
        List<(string, string)> names = [];
        var before = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var code in codes)
            {
                // Nieznany kraj ma w katalogu nazwę zamiast kodu.
                if (code.Length != 2) names.Add((Words.Simplify(code), code));
                else
                    foreach (var language in (string[])["pl", "en"])
                    {
                        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                        if (Name(code) is { } name) names.Add((Words.Simplify(name), code));
                    }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }

        // Krótkie skróty i liczby brzmią jak zwykłe słowa.
        return [.. names.Where(name => name.Item1.Length > 3).Distinct()];
    }

    private static string? Name(string code)
    {
        try
        {
            return new RegionInfo(code).DisplayName;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
