using Filmodex.Api.Covers;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Api.Plugin;
using Filmodex.Api.Ratings;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api;

/// <summary>Przy starcie i co 5 minut usuwa wygasłe dane i uzgadnia stan instancji. Może działać w wielu replikach naraz.</summary>
public sealed class CleanupService(
    [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity,
    [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets,
    [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource userData,
    InstanceStore instances, CoverStore covers, ILogger<CleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                // Pierwsze, żeby błąd innego kroku nie przedłużył życia opisów osób.
                await People.CleanUpAsync(catalog, stoppingToken);
                await instances.ReconcileAsync(stoppingToken);
                await covers.DeleteUnusedAsync(stoppingToken);
                await identity.ExecuteAsync("DELETE FROM identity.sessions WHERE expires_at <= now()", stoppingToken);
                await identity.ExecuteAsync("DELETE FROM identity.rate_limits WHERE expires_at <= now()", stoppingToken);
                await identity.ExecuteAsync("DELETE FROM identity.links WHERE expires_at <= now()", stoppingToken);
                await identity.ExecuteAsync("DELETE FROM identity.flows WHERE expires_at <= now()", stoppingToken);
                await identity.ExecuteAsync("DELETE FROM identity.audit WHERE created_at <= now() - interval '1 year'", stoppingToken);
                // Limit 6 miesięcy z regulaminu TMDB działa tylko po włączeniu. Pół roku po wyłączeniu TMDB znika wszystko.
                await catalog.ExecuteAsync("DELETE FROM catalog.vod_checks WHERE checked_at <= catalog.tmdb_since()", stoppingToken);
                // Kraj z TMDB znika też wtedy, gdy tytuł dostał inne ID albo je stracił.
                await catalog.ExecuteAsync(
                    """
                    UPDATE catalog.media m SET tmdb_country_codes = NULL WHERE tmdb_country_codes IS NOT NULL AND NOT EXISTS (
                        SELECT FROM catalog.vod_checks c JOIN catalog.tmdb_lookups i USING (media_id, lookup) WHERE c.media_id = m.media_id AND c.checked_at IS NOT NULL)
                    """, stoppingToken);
                // Tytuły spoza serwerów: premiery, stare dane, brakujące wpisy z próśb i kolekcji oraz części, które nie są już potrzebne.
                await catalog.ExecuteAsync("SELECT catalog.tidy_titles()", stoppingToken);
                await catalog.ExecuteAsync("SELECT catalog.complete_titles(NULL)", stoppingToken);
                // Tytuły z TMDB po usuniętych danych.
                await catalog.ExecuteAsync("SELECT catalog.tidy_names(NULL)", stoppingToken);
                // Odcinki spod poprzedniego ID TVDB.
                await catalog.ExecuteAsync("DELETE FROM catalog.tvdb_checks c WHERE NOT EXISTS (SELECT FROM catalog.tvdb t WHERE t.media_id = c.media_id AND t.lookup = c.lookup)", stoppingToken);
                await catalog.ExecuteAsync("DELETE FROM catalog.episodes e WHERE source = 'tvdb' AND NOT EXISTS (SELECT FROM catalog.tvdb_checks c WHERE c.media_id = e.media_id)", stoppingToken);
                await catalog.ExecuteAsync("UPDATE catalog.vod_logos SET picture = NULL, fetched_at = NULL, next_fetch_at = now(), attempts = 0 WHERE fetched_at <= catalog.tmdb_since(true)", stoppingToken);
                await catalog.ExecuteAsync(
                    """
                    DELETE FROM catalog.vod_logos l WHERE used_at <= now() - interval '7 days'
                        AND NOT EXISTS (SELECT FROM catalog.vod_offers o WHERE o.logo = l.path)
                    """, stoppingToken);
                // Osoby bez tytułów i kolekcje, z których nic już nie zostało. Zdjęcia usuwamy po trochu, a wracają, gdy ktoś otworzy stronę.
                await catalog.ExecuteAsync("DELETE FROM catalog.persons p WHERE NOT EXISTS (SELECT FROM catalog.title_credits c WHERE c.person_id = p.person_id)", stoppingToken);
                await catalog.ExecuteAsync("DELETE FROM catalog.person_details WHERE coalesce(checked_at, wanted_at, next_try_at) <= catalog.tmdb_since()", stoppingToken);
                await catalog.ExecuteAsync("UPDATE catalog.person_details SET photo = NULL, photo_at = NULL WHERE person_id IN (SELECT person_id FROM catalog.person_details WHERE photo_at <= catalog.tmdb_since(true) LIMIT 500)", stoppingToken);
                await catalog.ExecuteAsync("DELETE FROM catalog.person_faces WHERE person_id IN (SELECT person_id FROM catalog.person_faces WHERE face_at <= catalog.tmdb_since(true) LIMIT 500)", stoppingToken);
                await catalog.ExecuteAsync("DELETE FROM catalog.film_collections c WHERE NOT EXISTS (SELECT FROM catalog.vod_checks v WHERE v.collection_id = c.collection_id)", stoppingToken);
                await catalog.ExecuteAsync(
                    """
                    WITH old AS (UPDATE catalog.film_collections SET name_pl = NULL, name_en = NULL, checked_at = NULL WHERE checked_at <= catalog.tmdb_since() RETURNING collection_id)
                    DELETE FROM catalog.collection_parts WHERE collection_id IN (SELECT collection_id FROM old)
                    """, stoppingToken);
                await RatingSettings.CleanUpAsync(catalog, stoppingToken);
                await catalog.ExecuteAsync("SELECT catalog.tidy_works()", stoppingToken);
                await userData.ExecuteAsync("SELECT user_data.tidy_requests()", stoppingToken);
                await userData.ExecuteAsync("SELECT user_data.tidy_circles()", stoppingToken);
                await userData.ExecuteAsync("SELECT user_data.tidy_tracking()", stoppingToken);
                await Favorites.CleanUpAsync(userData, stoppingToken);
                // Wygasłe kody i zakończone powiązania, po których nie ma już historii. Chwila zapasu, bo plugin pyta jeszcze o stan kodu.
                await userData.ExecuteAsync(
                    """
                    DELETE FROM user_data.links l WHERE coalesce(ended_at, CASE WHEN user_id IS NULL THEN expires_at END) <= now() - interval '1 day'
                        AND NOT EXISTS (SELECT FROM user_data.watch_states w WHERE w.link_id = l.link_id)
                    """, stoppingToken);
                await secrets.ExecuteAsync("DELETE FROM integration.mail_queue WHERE finished_at <= now() - interval '30 days'", stoppingToken);
                await secrets.ExecuteAsync("DELETE FROM integration.used_nonces WHERE expires_at <= now()", stoppingToken);
                await secrets.ExecuteAsync("DELETE FROM integration.instance_secrets WHERE expires_at <= now()", stoppingToken);
                await secrets.ExecuteAsync(
                    "DELETE FROM integration.registration_codes WHERE expires_at <= now() - interval '7 days'", stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się usunąć wygasłych danych");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
