using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Covers;

/// <summary>Okładki w bazie katalogu, wspólne dla wszystkich replik API.</summary>
public sealed class CoverStore([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    /// <summary>
    /// Do 100 skrótów okładek, o które portal prosi tę instancję. Kolejność jest losowa, żeby okładki,
    /// których plugin już nie ma, nie zajęły całej listy na stałe.
    /// </summary>
    public Task<List<string>> MissingAsync(Guid instanceId, CancellationToken cancellationToken) => database.QueryAsync(
        """
        SELECT cover_sha256 FROM (
            SELECT DISTINCT cover_sha256 FROM catalog.media m WHERE cover_instance_id = $1 AND cover_sha256 IS NOT NULL
                AND NOT EXISTS (SELECT FROM catalog.covers c WHERE c.sha256 = m.cover_sha256)
        ) missing ORDER BY random() LIMIT 100
        """, row => row.GetString(0), cancellationToken, instanceId);

    /// <summary>Czy portal prosi tę instancję o okładkę i czy zna już wynik: true przyjęta, false odrzucona, null brak.</summary>
    public async Task<(bool Requested, bool? Accepted)> FindAsync(
        Guid instanceId, string sha256, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            """
            SELECT c.sha256 IS NOT NULL, c.data IS NOT NULL FROM catalog.media m
            LEFT JOIN catalog.covers c ON c.sha256 = m.cover_sha256
            WHERE m.cover_sha256 = $2 AND m.cover_instance_id = $1 LIMIT 1
            """, row => row.GetBoolean(0) ? row.GetBoolean(1) : (bool?)null, cancellationToken, instanceId, sha256);
        return (rows.Count > 0, rows.FirstOrDefault());
    }

    /// <summary>Zapisuje gotową okładkę albo, gdy data jest null, samo odrzucenie.</summary>
    public Task SaveAsync(string sha256, byte[]? data, CancellationToken cancellationToken) => database.ExecuteAsync(
        "INSERT INTO catalog.covers (sha256, data) VALUES ($1, $2::bytea) ON CONFLICT DO NOTHING", cancellationToken, sha256, data);

    /// <summary>Usuwa okładki, których żaden film nie używa ani wpis w historii, bo zmianę można cofnąć. Nowe czekają tydzień.</summary>
    public Task DeleteUnusedAsync(CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        DELETE FROM catalog.covers c WHERE created_at < now() - interval '7 days'
            AND NOT EXISTS (SELECT FROM catalog.media m WHERE m.cover_sha256 = c.sha256)
            AND NOT EXISTS (SELECT FROM catalog.history h WHERE h.field = 'cover'
                AND c.sha256 IN (h.old #>> '{value,sha256}', h.new #>> '{value,sha256}'))
        """, cancellationToken);
}
