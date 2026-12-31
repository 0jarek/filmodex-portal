-- Kolejka TVDB powstała przed 0033, które dodało ważność 4 tylko w kolejce TMDB. Pierwszy serial z premier zatrzymywał przez to planowanie całej kolejki TVDB.
ALTER TABLE catalog.tvdb_queue
    DROP CONSTRAINT tmdb_queue_priority_check,
    ADD CONSTRAINT tmdb_queue_priority_check CHECK (priority BETWEEN 1 AND 4);
