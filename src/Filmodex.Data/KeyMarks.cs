using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Filmodex.Data;

/// <summary>Skróty kluczy szyfrujących, takie same jak w scripts/common.sh. Trafiają do kopii zamiast kluczy.</summary>
public static class KeyMarks
{
    public static string Of(string line) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(line)));

    /// <param name="owner">"api" albo "worker".</param>
    public static async Task SaveAsync(NpgsqlDataSource database, string owner, IReadOnlyList<string> marks, CancellationToken cancellationToken) =>
        await database.ExecuteAsync(
            """
            WITH fresh AS (SELECT mark, position::integer FROM unnest($2::text[]) WITH ORDINALITY m(mark, position)),
                gone AS (DELETE FROM integration.key_marks WHERE owner = $1 AND position > cardinality($2::text[]))
            INSERT INTO integration.key_marks (owner, position, mark) SELECT $1, position, mark FROM fresh
            ON CONFLICT (owner, position) DO UPDATE SET mark = excluded.mark WHERE key_marks.mark <> excluded.mark
            """, cancellationToken, owner, marks.ToArray());

    /// <summary>Jeden skrót wszystkich kluczy albo null, gdy API lub worker nie podał jeszcze swoich.</summary>
    public static async Task<string?> FingerprintAsync(NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var marks = await database.QueryAsync("SELECT owner, mark FROM integration.key_marks ORDER BY owner, position",
            row => (Owner: row.GetString(0), Mark: row.GetString(1)), cancellationToken);
        return marks.Select(mark => mark.Owner).Distinct().Count() == 2 ? Of(string.Join('\n', marks.Select(mark => mark.Mark))) : null;
    }
}
