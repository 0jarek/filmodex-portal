CREATE TABLE catalog.vod_settings (
    only_row     boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    enabled      boolean NOT NULL DEFAULT false,
    country      text NOT NULL DEFAULT 'PL' CHECK (country ~ '^[A-Z]{2}$'),
    -- Ostatni błąd całej usługi, na przykład odrzucony klucz. Do paused_until worker o nic nie pyta.
    error        text,
    paused_until timestamptz
);
INSERT INTO catalog.vod_settings DEFAULT VALUES;

-- Ostatnie sprawdzenie filmu. lookup i country mówią, o co pytaliśmy: po zmianie ID lub kraju wynik jest nieważny.
CREATE TABLE catalog.vod_checks (
    media_id      uuid PRIMARY KEY REFERENCES catalog.media ON DELETE CASCADE,
    lookup        text NOT NULL,
    country       text NOT NULL,
    attempts      integer NOT NULL DEFAULT 0,
    next_check_at timestamptz NOT NULL,
    -- NULL, dopóki nie udało się sprawdzić.
    checked_at    timestamptz,
    -- false, gdy TMDB nie zna filmu.
    found         boolean NOT NULL DEFAULT false,
    link          text
);
CREATE INDEX vod_checks_next ON catalog.vod_checks (next_check_at);

CREATE TABLE catalog.vod_offers (
    media_id uuid NOT NULL REFERENCES catalog.vod_checks ON DELETE CASCADE,
    kind     text NOT NULL CHECK (kind IN ('flatrate', 'free', 'ads', 'rent', 'buy')),
    name     text NOT NULL,
    position integer NOT NULL,
    PRIMARY KEY (media_id, kind, name)
);

-- Jedyne miejsce, które mówi, o co pytać TMDB i czy zapisany wynik jest jeszcze ważny.
-- Regulamin TMDB zabrania trzymać dane dłużej niż 6 miesięcy.
CREATE VIEW catalog.vod AS
SELECT m.media_id, s.enabled, s.country, i.lookup, c.next_check_at,
    c.checked_at, c.link,
    CASE
        WHEN NOT s.enabled THEN 'disabled'
        WHEN i.lookup IS NULL THEN 'unmatched'
        WHEN c.checked_at IS NULL THEN 'unchecked'
        WHEN NOT c.found THEN 'unmatched'
        WHEN EXISTS (SELECT FROM catalog.vod_offers o WHERE o.media_id = m.media_id) THEN 'available'
        ELSE 'none'
    END AS status
FROM catalog.media m
-- LIMIT mówi planiście, że wiersz jest jeden. Bez tego zgaduje 800 i kilka razy zwalnia katalog.
CROSS JOIN (SELECT * FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN catalog.external_ids tmdb ON tmdb.media_id = m.media_id AND tmdb.provider = 'tmdb'
LEFT JOIN catalog.external_ids imdb ON imdb.media_id = m.media_id AND imdb.provider = 'imdb'
CROSS JOIN LATERAL (SELECT coalesce('tmdb:' || tmdb.value, 'imdb:' || imdb.value) AS lookup) i
LEFT JOIN catalog.vod_checks c ON c.media_id = m.media_id AND c.lookup = i.lookup AND c.country = s.country
    AND (c.checked_at IS NULL OR c.checked_at > now() - interval '180 days')
WHERE m.type = 'movie';

GRANT SELECT ON catalog.vod, catalog.vod_offers TO filmodex_search;
GRANT SELECT (enabled) ON catalog.vod_settings TO filmodex_search;
