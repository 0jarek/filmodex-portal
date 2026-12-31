using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Filmodex.Data;

public static class DatabaseRegistration
{
    /// <summary>Dołącza sekrety z plików. Brak katalogu jest dozwolony (testy, uruchomienie lokalne).</summary>
    public static IConfigurationBuilder AddSecretFiles(this IConfigurationManager configuration) =>
        configuration.AddKeyPerFile(configuration["Secrets:Directory"] ?? "/run/secrets", optional: true);

    /// <summary>
    /// Rejestruje źródła połączeń tylko dla podanych ról. Pobiera się je przez
    /// <c>[FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource</c>.
    /// </summary>
    public static IServiceCollection AddFilmodexDatabases(this IServiceCollection services, params DbRole[] roles)
    {
        foreach (var role in roles)
        {
            services.AddKeyedSingleton(role, (provider, _) =>
            {
                var configuration = provider.GetRequiredService<IConfiguration>();
                return NpgsqlDataSource.Create(DatabaseOptions.From(configuration).ConnectionString(role, configuration));
            });
        }

        return services.AddSingleton(provider => new DatabaseProbe(
            [.. roles.Select(role => (role, provider.GetRequiredKeyedService<NpgsqlDataSource>(role)))]));
    }
}

/// <summary>Sprawdza, czy proces łączy się z bazą każdą swoją rolą.</summary>
public sealed class DatabaseProbe(IReadOnlyList<(DbRole Role, NpgsqlDataSource Source)> sources)
{
    public Task CheckAsync(CancellationToken cancellationToken) =>
        Task.WhenAll(sources.Select(async entry =>
        {
            await using var command = entry.Source.CreateCommand("SELECT 1");
            command.CommandTimeout = 5;
            await command.ExecuteScalarAsync(cancellationToken);
        }));
}
