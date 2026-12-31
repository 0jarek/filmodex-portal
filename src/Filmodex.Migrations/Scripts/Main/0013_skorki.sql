-- Skórki zna tylko WWW. Baza pilnuje samego zapisu nazwy, więc nowa skórka nie wymaga migracji.
-- NULL przy koncie oznacza domyślną skórkę portalu.
ALTER TABLE identity.users ADD COLUMN skin text CHECK (skin ~ '^[a-z][a-z0-9-]{0,29}$');
ALTER TABLE identity.settings ADD COLUMN default_skin text NOT NULL DEFAULT 'cinema' CHECK (default_skin ~ '^[a-z][a-z0-9-]{0,29}$');
