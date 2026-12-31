using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <summary>Polecenia uruchamiane na serwerze przez docker compose exec, opisane w docs/ADMINISTRATOR.md.</summary>
public static class ServerCommands
{
    public static async Task<bool> DisableMfaAsync(IServiceProvider services, string email)
    {
        var users = await services.GetRequiredKeyedService<NpgsqlDataSource>(DbRole.Identity).QueryAsync(
            "SELECT user_id FROM identity.users WHERE email_normalized = $1", row => row.GetGuid(0), CancellationToken.None, AccountRules.Normalize(email));
        // Wpis w dzienniku nie ma autora, bo portal nie wie, kto siedzi przy serwerze.
        var done = users.Count > 0 && await services.GetRequiredService<MfaStore>().DisableAsync(null, users[0], CancellationToken.None);
        Console.WriteLine(done ? "Drugi krok logowania wyłączony. Zaloguj się hasłem i włącz go ponownie." : "Nie ma takiego konta albo nie ma ono drugiego kroku.");
        return done;
    }
}
