-- Kolejność wysyłki: 0 to sprawy techniczne konta, 1 powiadomienia, 2 zostaje dla newslettera.
ALTER TABLE integration.mail_queue
    ADD COLUMN priority  smallint NOT NULL DEFAULT 0 CHECK (priority BETWEEN 0 AND 2),
    -- Od tej chwili serwer poczty mógł już przyjąć wiadomość. Powiadomienia po przerwanej wysyłce nie ponawiamy.
    ADD COLUMN handed_at timestamptz,
    DROP CONSTRAINT mail_queue_status_check,
    -- skipped: przed wysłaniem okazało się, że nie ma już czego albo komu wysłać.
    ADD CONSTRAINT mail_queue_status_check CHECK (status IN ('queued', 'sent', 'failed', 'skipped'));
DROP INDEX integration.mail_queue_next;
CREATE INDEX mail_queue_next ON integration.mail_queue (priority, next_attempt_at) WHERE status = 'queued';
GRANT UPDATE (handed_at) ON integration.mail_queue TO filmodex_secrets_worker;
