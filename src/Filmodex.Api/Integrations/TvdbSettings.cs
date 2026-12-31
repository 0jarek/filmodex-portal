using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Integrations;

/// <summary>TVDB działa wtedy, gdy ma klucz, więc nie ma osobnego włącznika.</summary>
public sealed class TvdbSettings([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    /// <summary>Nowy klucz albo PIN kończy blokadę po odrzuconym. Przerwy, o którą poprosiło TVDB, nie skraca.</summary>
    public Task RetryAsync(CancellationToken cancellationToken) => database.ExecuteAsync(
        "UPDATE catalog.tvdb_settings SET error = NULL, paused_until = NULL, failures = 0 WHERE error IN ('invalid_key', 'account_blocked')", cancellationToken);

    /// <summary>Od razu ukrywa dane. Zostają w bazie, więc powrót klucza nie wymaga pobierania ich od nowa.</summary>
    public Task DisableAsync(CancellationToken cancellationToken) => database.ExecuteAsync("UPDATE catalog.tvdb_settings SET enabled = false", cancellationToken);
}
