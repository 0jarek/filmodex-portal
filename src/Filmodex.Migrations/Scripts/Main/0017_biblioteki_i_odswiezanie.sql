-- BIBLIOTEKI

-- Kiedy naprawdę zmienił się plik lub jego dane. updated_at zmienia też każda pełna synchronizacja.
ALTER TABLE availability.copies ADD COLUMN changed_at timestamptz NOT NULL DEFAULT now();
UPDATE availability.copies SET changed_at = coalesce(removed_at, updated_at);

-- RĘCZNE ODŚWIEŻANIE

-- Prośby do pluginów o ponowne przysłanie kopii. Portal podaje je w refreshCopies.
CREATE TABLE availability.refresh_requests (
    instance_id    uuid NOT NULL REFERENCES availability.instances,
    copy_id        text NOT NULL,
    -- Rewizja kopii w chwili prośby. Wyższa oznacza, że serwer przysłał nowe dane.
    revision       bigint NOT NULL,
    requested_by   uuid NOT NULL,
    requested_at   timestamptz NOT NULL DEFAULT now(),
    -- Kiedy plugin dostał prośbę pierwszy i ostatni raz.
    first_asked_at timestamptz,
    asked_at       timestamptz,
    PRIMARY KEY (instance_id, copy_id)
);

-- Stan prośby wynika z kopii, więc import nie musi o niej wiedzieć. waiting i asked to prośby otwarte.
CREATE VIEW availability.refresh_states AS
SELECT r.instance_id, r.copy_id, c.media_id, r.requested_at, r.first_asked_at, r.asked_at,
    CASE WHEN c.removed_at IS NOT NULL THEN 'removed'
         WHEN c.revision > r.revision THEN 'done'
         -- Plugin ma na odpowiedź dobę. Prośba, której nikt nie odebrał, czeka tydzień.
         WHEN coalesce(r.first_asked_at + interval '24 hours', r.requested_at + interval '7 days') <= now() THEN 'expired'
         WHEN r.asked_at IS NOT NULL THEN 'asked' ELSE 'waiting' END AS state,
    CASE WHEN c.removed_at IS NOT NULL THEN c.removed_at WHEN c.revision > r.revision THEN c.updated_at END AS finished_at
FROM availability.refresh_requests r JOIN availability.copies c USING (instance_id, copy_id);
