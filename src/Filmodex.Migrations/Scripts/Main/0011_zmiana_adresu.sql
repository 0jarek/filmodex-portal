-- Link do nowego adresu e-mail. Adres konta zmienia się dopiero po jego otwarciu.
ALTER TABLE identity.links DROP CONSTRAINT links_kind_check;
ALTER TABLE identity.links ADD CONSTRAINT links_kind_check CHECK (kind IN ('invitation', 'reset', 'verification', 'email_change'));
