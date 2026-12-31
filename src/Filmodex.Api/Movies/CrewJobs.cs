using System.Text.RegularExpressions;

namespace Filmodex.Api.Movies;

/// <summary>Jellyfin i TMDB podają czasem ekipę jako aktorów, a w miejscu postaci wpisują jej pracę, na przykład „Makeup Artist”.</summary>
public static partial class CrewJobs
{
    /// <summary>Kilka prac TMDB łączy ukośnikiem, a w nawiasie bywa dopisek „uncredited”. Kto ma choć jedną rolę, zostaje aktorem.</summary>
    public static bool Is(string? character) => character is not null
        && character.Split('/').All(part => JobPattern().IsMatch(NotePattern().Replace(part, "").Trim()));

    [GeneratedRegex(@"\([^)]*\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex NotePattern();

    // Tylko prace, których nikt nie weźmie za postać. „Driver” albo „Security” mogą być rolą.
    [GeneratedRegex("""
        ^(
          ((key|lead|assistant|additional|chief|special\ effects|prosthetic|sfx|senior)\ )*(make-?up(\ and\ hair|\ &\ hair)?|hair|hair\ stylist|hairstylist|storyboard|concept|foley|matte\ painting|visual\ effects|vfx|digital|roto)(\ (artist|designer|stylist|supervisor|department\ head))?s?
          | ((assistant|associate|supervising|additional|co-?)\ ?)*(script|music|art|post[\ -]production|visual\ effects|vfx|special\ effects|sound|stunt|costume|casting|production|location|locations|choreography|dialogue|property|set|lighting|animation)\ (supervisor|coordinator|director|manager|designer|decorator|editor|assistant|associate|consultant|department|coach|dresser|buyer|producer|effects\ editor|re-?recording\ mixer)s?
          | ((executive|associate|co-?|line|assistant|supervising|field|consulting|segment|coordinating)\ ?)+producer
          | ((first|second|third|1st|2nd|3rd|additional|key)\ )*((second|2nd)\ unit\ )?(assistant\ )?(assistant\ director|director\ of\ photography|camera\ operator|steadicam\ operator|boom\ operator|sound\ mixer|sound\ re-?recording\ mixer|unit\ production\ manager|production\ manager)
          | (original\ music\ composer|orchestrator|gaffer|best\ boy(\ (electric|grip))?|key\ grip|dolly\ grip|rigging\ (gaffer|grip)|screenplay|screenwriter|co-?writer|cinematography|cinematographer|costume\ design|production\ design|sound\ design|set\ decoration|art\ direction|colou?rist|still\ photographer|film\ editor|negative\ cutter|stunt\ double|stunts\ coordinator|continuity|prop\ maker|property\ master|location\ scout|color\ timer|focus\ puller|clapper\ loader)
        )$
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex JobPattern();
}
