-- PORÓWNANIE SUMAMI KONTROLNYMI

-- Suma treści pozycji policzona przez plugin. Portal jej nie przelicza, tylko oddaje. NULL: portal nie ma całej treści,
-- więc plugin przyśle ją ponownie. Migracja, po której pozycje trzeba odczytać od nowa, ustawia tu NULL.
ALTER TABLE availability.copies ADD COLUMN item_check text CHECK (item_check ~ '^[0-9a-f]{32}$');

ALTER TABLE availability.instances
    -- last_sync_at to ostatnie potwierdzenie całej listy: pełny przebieg albo zgodne porównanie.
    ADD COLUMN compared_at timestamptz,
    -- Ostatni zakończony przebieg, także niepełny. Po nim portal zna pierwszą listę serwera.
    ADD COLUMN last_run_at timestamptz,
    -- Plugin zgłosił, że części bibliotek lub folderów nie może odczytać. NULL: ostatnio odczytał wszystko.
    ADD COLUMN partial_at timestamptz;
UPDATE availability.instances SET last_run_at = last_sync_at;

-- WYMUSZONA PEŁNA LISTA

-- Ostatnia prośba do każdego serwera, razem z wynikiem.
CREATE TABLE availability.full_sync_requests (
    instance_id     uuid PRIMARY KEY REFERENCES availability.instances,
    -- Numer, który plugin dostaje w /status. Na każdy numer wykonuje jeden pełny przebieg.
    request_id      uuid NOT NULL,
    requested_by    uuid NOT NULL,
    requested_at    timestamptz NOT NULL DEFAULT now(),
    -- Kiedy plugin pierwszy raz dostał ten numer.
    taken_at        timestamptz,
    finished_at     timestamptz,
    received        integer,
    removed         integer,
    -- Lista przyszła cała, ale część pozycji miała błędny identyfikator, więc niczego nie usunięto.
    removal_skipped boolean NOT NULL DEFAULT false
);

-- POWIADOMIENIA

-- Po długim milczeniu serwera ciszę kończy potwierdzenie całej listy. Z odłączonym dyskiem może go nie być bardzo długo, więc
-- wystarcza niepełne porównanie. Godzina to czas na przyjście różnic: uzbierały się w ciszy, więc nie są nowościami.
CREATE FUNCTION user_data.end_partial_quiet() RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    UPDATE user_data.quiet_servers q SET until = now() FROM availability.instances i
    WHERE i.instance_id = q.instance_id AND q.until IS NULL AND i.partial_at > q.since AND i.partial_at < now() - interval '1 hour' AND NOT user_data.is_busy(q.instance_id)
$$;
REVOKE EXECUTE ON FUNCTION user_data.end_partial_quiet() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.end_partial_quiet() TO filmodex_user_data;
