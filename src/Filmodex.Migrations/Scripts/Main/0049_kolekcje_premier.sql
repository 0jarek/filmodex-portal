-- Film znaleziony w kalendarzu premier wciąga całą swoją kolekcję tak samo jak film z serwera i z prośby.
-- Część dodana dla kolekcji dalej nie otwiera następnych. Gdy premiera wypada z katalogu, wypadają też części, których nikt nie używa.
CREATE OR REPLACE VIEW catalog.collection_anchors AS
SELECT c.collection_id, m.media_id FROM catalog.vod_checks c JOIN catalog.media m USING (media_id)
WHERE c.collection_id IS NOT NULL AND (m.hidden_at IS NULL OR m.away) AND (m.added_by IS NULL OR m.added_by IN ('request', 'premiere'));

-- Kolekcje filmów, które już są w katalogu. Rozłożone na pół godziny, żeby ich części nie przyszły jako jedna duża paczka, która czeka na wybór administratora.
INSERT INTO catalog.film_collections (collection_id, next_check_at)
SELECT collection_id, now() + random() * interval '30 minutes' FROM (SELECT DISTINCT collection_id FROM catalog.collection_anchors WHERE collection_id > 0) a
ON CONFLICT DO NOTHING;
