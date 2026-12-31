namespace Filmodex.Data;

/// <summary>Role bazy danych. Każda ma osobne hasło i osobną pulę połączeń.</summary>
public enum DbRole
{
    Migrator,
    Identity,
    Catalog,
    Availability,
    UserData,
    Search,
    SecretsApi,
    SecretsWorker,
    /// <summary>Czyta obie bazy, żeby zrobić kopię, a zapisuje tylko w schemacie backup.</summary>
    Backup,
}

public static class DbRoles
{
    /// <summary>Nazwa roli w PostgreSQL, taka sama jak w db/bootstrap.sh.</summary>
    public static string UserName(DbRole role) => "filmodex_" + Key(role);

    /// <summary>Nazwa pliku z hasłem roli w katalogu sekretów.</summary>
    public static string PasswordKey(DbRole role) => "db_" + Key(role);

    public static bool UsesSecretsDatabase(DbRole role) => role is DbRole.SecretsApi or DbRole.SecretsWorker;

    private static string Key(DbRole role) => role switch
    {
        DbRole.Migrator => "migrator",
        DbRole.Identity => "identity",
        DbRole.Catalog => "catalog",
        DbRole.Availability => "availability",
        DbRole.UserData => "user_data",
        DbRole.Search => "search",
        DbRole.SecretsApi => "secrets_api",
        DbRole.SecretsWorker => "secrets_worker",
        DbRole.Backup => "backup",
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };
}
