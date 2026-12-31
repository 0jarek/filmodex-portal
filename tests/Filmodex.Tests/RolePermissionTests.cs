using Filmodex.Data;
using Npgsql;

namespace Filmodex.Tests;

public class RolePermissionTests(DatabaseFixture database)
{
    private static readonly Dictionary<DbRole, string> OwnTable = new()
    {
        [DbRole.Identity] = "identity.users",
        [DbRole.Catalog] = "catalog.media",
        [DbRole.Availability] = "availability.instances",
        [DbRole.UserData] = "user_data.watchlist",
    };

    public static TheoryData<DbRole, string> ForeignTables()
    {
        var data = new TheoryData<DbRole, string>();
        foreach (var role in OwnTable.Keys)
            foreach (var table in OwnTable.Where(entry => entry.Key != role).Select(entry => entry.Value))
                data.Add(role, table);
        data.Add(DbRole.Search, "identity.users");
        data.Add(DbRole.Search, "user_data.watchlist");
        data.Add(DbRole.Search, "user_data.searches");
        foreach (var table in new[] { "links", "watch_states", "watched", "ratings", "favorites", "preferences", "taste", "friends", "friend_codes", "person_blocks", "group_members", "ballots", "tracks", "track_told", "lists", "list_titles", "list_saves", "list_reports", "calendar_links", "avatars", "avatar_downloads" })
            foreach (var role in new[] { DbRole.Search, DbRole.Identity, DbRole.Availability, DbRole.Catalog }) data.Add(role, "user_data." + table);
        data.Add(DbRole.Identity, "user_data.searches");
        return data;
    }

    [Theory]
    [InlineData(DbRole.Identity)]
    [InlineData(DbRole.Catalog)]
    [InlineData(DbRole.Availability)]
    [InlineData(DbRole.UserData)]
    public async Task Rola_czyta_i_zmienia_wlasny_schemat(DbRole role)
    {
        await database.RunAsync(role, $"SELECT count(*) FROM {OwnTable[role]}");
        await database.RunAsync(role, $"DELETE FROM {OwnTable[role]} WHERE false");
    }

    [Theory]
    [MemberData(nameof(ForeignTables))]
    public async Task Rola_nie_czyta_ani_nie_zmienia_cudzego_schematu(DbRole role, string table)
    {
        await database.AssertDeniedAsync(role, $"SELECT count(*) FROM {table}");
        await database.AssertDeniedAsync(role, $"DELETE FROM {table}");
    }

    [Theory]
    [InlineData("catalog.media")]
    [InlineData("availability.instances")]
    public async Task Wyszukiwarka_tylko_czyta(string table)
    {
        await database.RunAsync(DbRole.Search, $"SELECT count(*) FROM {table}");
        // Jawna transakcja do zapisu omija ustawienie "tylko odczyt", ale rola nie ma też uprawnień.
        await database.AssertDeniedAsync(
            DbRole.Search, $"BEGIN READ WRITE; DELETE FROM {table}");
    }

    [Theory]
    [InlineData("identity.users")]
    [InlineData("user_data.watchlist")]
    [InlineData("user_data.searches")]
    [InlineData("catalog.media")]
    public async Task Proces_kopii_czyta_wszystko_a_zmienia_tylko_swoje(string table)
    {
        await database.RunAsync(DbRole.Backup, $"SELECT count(*) FROM {table}");
        await database.AssertDeniedAsync(DbRole.Backup, $"DELETE FROM {table}");
        await database.RunAsync(DbRole.Backup, "SELECT count(*) FROM integration.worker_secrets", true);
        await database.AssertDeniedAsync(DbRole.Backup, "DELETE FROM integration.worker_secrets", true);
        await database.AssertDeniedAsync(DbRole.Backup, "CREATE TABLE backup.nowa (id int)");
        await database.AssertDeniedAsync(DbRole.Catalog, "SELECT count(*) FROM backup.settings");
    }

    [Fact]
    public async Task Nowa_tabela_jest_dostepna_dla_swojej_roli_ale_nie_dla_wyszukiwarki()
    {
        await database.RunAsync(DbRole.Migrator, "CREATE TABLE catalog.probe (id bigint GENERATED ALWAYS AS IDENTITY, x int)");
        try
        {
            await database.RunAsync(DbRole.Catalog, "INSERT INTO catalog.probe (x) VALUES (1)");
            await database.AssertDeniedAsync(DbRole.Search, "SELECT * FROM catalog.probe");
            await database.AssertDeniedAsync(DbRole.Availability, "SELECT * FROM catalog.probe");
        }
        finally
        {
            await database.RunAsync(DbRole.Migrator, "DROP TABLE catalog.probe");
        }
    }

    [Theory]
    [InlineData(DbRole.Identity, "identity")]
    [InlineData(DbRole.Catalog, "catalog")]
    [InlineData(DbRole.Availability, "availability")]
    [InlineData(DbRole.UserData, "user_data")]
    [InlineData(DbRole.SecretsApi, "integration")]
    [InlineData(DbRole.SecretsWorker, "integration")]
    public async Task Role_procesow_nie_zmieniaja_struktury(DbRole role, string schema)
    {
        await database.AssertDeniedAsync(role, $"CREATE TABLE {schema}.x (id int)");
        await database.AssertDeniedAsync(role, "CREATE TABLE public.x (id int)");
        await database.AssertDeniedAsync(role, "CREATE SCHEMA x");
        await database.AssertDeniedAsync(role, "SELECT * FROM migrations.applied");
    }

    [Theory]
    [InlineData(DbRole.Identity, true)]
    [InlineData(DbRole.Catalog, true)]
    [InlineData(DbRole.Availability, true)]
    [InlineData(DbRole.UserData, true)]
    [InlineData(DbRole.Search, true)]
    [InlineData(DbRole.SecretsApi, false)]
    [InlineData(DbRole.SecretsWorker, false)]
    public Task Rola_nie_polaczy_sie_z_druga_baza(DbRole role, bool secretsDatabase) =>
        database.AssertDeniedAsync(role, "SELECT 1", secretsDatabase);

    [Fact]
    public async Task Role_nie_maja_szczegolnych_praw_ani_czlonkostwa()
    {
        Assert.Equal(0L, await database.RunAsync(DbRole.Migrator, """
            SELECT count(*) FROM pg_roles WHERE rolname LIKE 'filmodex%'
            AND (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)
            """));
        // Jedyny wyjątek: proces kopii musi przeczytać całą bazę.
        Assert.Equal("filmodex_backup pg_read_all_data", await database.RunAsync(DbRole.Migrator, """
            SELECT string_agg(r.rolname || ' ' || g.rolname, ', ') FROM pg_auth_members m JOIN pg_roles r ON r.oid = m.member JOIN pg_roles g ON g.oid = m.roleid
            WHERE r.rolname LIKE 'filmodex%'
            """));
        await database.AssertDeniedAsync(DbRole.Catalog, "SET ROLE filmodex_identity");
    }

    [Fact]
    public async Task Api_zapisuje_sekret_workera_ale_go_nie_odczyta()
    {
        const string upsert = """
            INSERT INTO integration.worker_secrets (name, ciphertext, key_version, hint)
            VALUES ('smtp_password', '\x01', 'v1', 'abcd')
            ON CONFLICT (name) DO UPDATE SET ciphertext = '\x02', key_version = 'v1', hint = 'abcd', updated_at = now()
            """;
        await database.RunAsync(DbRole.SecretsApi, upsert);
        await database.RunAsync(DbRole.SecretsApi, upsert);

        Assert.Equal("abcd", await database.RunAsync(
            DbRole.SecretsApi, "SELECT hint FROM integration.worker_secrets WHERE name = 'smtp_password'"));
        Assert.Equal(new byte[] { 2 }, await database.RunAsync(
            DbRole.SecretsWorker, "SELECT ciphertext FROM integration.worker_secrets WHERE name = 'smtp_password'"));

        string[] attempts =
        [
            "SELECT ciphertext FROM integration.worker_secrets",
            "SELECT * FROM integration.worker_secrets",
            "SELECT name FROM integration.worker_secrets WHERE ciphertext = '\\x02'",
            "UPDATE integration.worker_secrets SET hint = 'x' RETURNING ciphertext",
            "UPDATE integration.worker_secrets SET hint = left(encode(ciphertext, 'hex'), 4)",
            "COPY integration.worker_secrets TO STDOUT",
        ];
        foreach (var attempt in attempts)
            await database.AssertDeniedAsync(DbRole.SecretsApi, attempt);
    }

    [Theory]
    [InlineData("instances")]
    [InlineData("registration_codes")]
    [InlineData("instance_secrets")]
    [InlineData("used_nonces")]
    [InlineData("api_secrets")]
    public async Task Worker_nie_widzi_sekretow_api(string table)
    {
        await database.RunAsync(DbRole.SecretsApi, $"SELECT count(*) FROM integration.{table}");
        await database.AssertDeniedAsync(DbRole.SecretsWorker, $"SELECT count(*) FROM integration.{table}");
    }

    [Fact]
    public Task Worker_nie_zmienia_swoich_sekretow() =>
        database.AssertDeniedAsync(DbRole.SecretsWorker, "DELETE FROM integration.worker_secrets");
}
