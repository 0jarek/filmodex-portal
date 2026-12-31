-- Logotypy serwisów VOD z TMDB. Jedno logo jest zapisane raz, a oferty tylko na nie wskazują.
CREATE TABLE catalog.vod_logos (
    -- Nazwa pliku w TMDB, ze ściśle sprawdzonym wzorem.
    path          text PRIMARY KEY CHECK (path ~ '^/[A-Za-z0-9]{1,64}\.(jpg|png)$' AND path !~ '\n'),
    -- NULL, dopóki nie udało się pobrać.
    data          bytea,
    fetched_at    timestamptz,
    attempts      integer NOT NULL DEFAULT 0,
    next_fetch_at timestamptz NOT NULL DEFAULT now(),
    -- Kiedy ostatnio jakaś oferta na nie wskazała.
    used_at       timestamptz NOT NULL DEFAULT now(),
    CHECK ((data IS NULL) = (fetched_at IS NULL))
);
-- WebP jest już skompresowany.
ALTER TABLE catalog.vod_logos ALTER COLUMN data SET STORAGE EXTERNAL;
CREATE INDEX vod_logos_next ON catalog.vod_logos (next_fetch_at);

ALTER TABLE catalog.vod_offers ADD COLUMN logo text;
CREATE INDEX vod_offers_logo ON catalog.vod_offers (logo);

-- Logotypy, które wolno pokazać. Regulamin TMDB zabrania trzymać dane dłużej niż 6 miesięcy.
CREATE VIEW catalog.vod_ready_logos AS
SELECT path, data FROM catalog.vod_logos WHERE data IS NOT NULL AND fetched_at > now() - interval '180 days';
GRANT SELECT ON catalog.vod_ready_logos TO filmodex_search;

-- Zapisane oferty nie znają logotypów, więc sprawdzamy te filmy ponownie. Do tego czasu widać nazwy.
-- 2 minuty zapasu, żeby nie zrobił tego działający jeszcze worker z poprzedniej wersji, który logotypy pomija.
UPDATE catalog.vod_checks c SET next_check_at = now() + interval '2 minutes'
WHERE EXISTS (SELECT FROM catalog.vod_offers o WHERE o.media_id = c.media_id);
