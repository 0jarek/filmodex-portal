-- Jak popularny jest tytuł według TMDB, do kolejności w kalendarzu. Najpierw liczba z ostatnich list premier, a potem ta z dnia, gdy portal go znalazł.
-- Tytułu, którego nie było na żadnej liście, tu nie ma.
CREATE VIEW catalog.title_popularity AS
SELECT x.media_id, coalesce(max(x.popularity) FILTER (WHERE x.is_listed), max(x.popularity)) AS popularity
FROM (
    SELECT v.media_id, f.popularity, true AS is_listed
    FROM catalog.vod_checks v JOIN catalog.media m USING (media_id) JOIN catalog.found_titles f ON f.type = m.type AND f.tmdb_id = v.tmdb_id
    UNION ALL
    SELECT p.media_id, p.popularity, false FROM catalog.probes p WHERE p.media_id IS NOT NULL) x
GROUP BY x.media_id;
GRANT SELECT ON catalog.title_popularity TO filmodex_search;
