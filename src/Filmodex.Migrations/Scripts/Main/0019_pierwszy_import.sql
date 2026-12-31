-- Do końca pierwszego importu plugin wysyła tylko import i okładki. Raz ustawione, zostaje na zawsze.
ALTER TABLE availability.instances
    ADD COLUMN is_initialized boolean NOT NULL DEFAULT false,
    -- NULL także przy serwerach sprzed tej zmiany, bo daty ich pierwszego importu nikt nie zapisał.
    ADD COLUMN initialized_at timestamptz;
UPDATE availability.instances SET is_initialized = true WHERE last_sync_at IS NOT NULL;
