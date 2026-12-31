-- Scenariusz, zdjęcia, muzyka, montaż i produkcja z tej samej odpowiedzi TMDB, z której bierzemy reżyserów i obsadę.
-- W „character” jest wtedy nazwa pracy, np. "Screenplay / Producer", tak jak przy ekipie, którą TMDB wpisuje do obsady.
ALTER TABLE catalog.title_credits DROP CONSTRAINT title_credits_role_check;
ALTER TABLE catalog.title_credits ADD CONSTRAINT title_credits_role_check CHECK (role IN ('actor', 'director', 'crew'));
COMMENT ON COLUMN catalog.title_credits.character IS 'Kogo gra, a przy ekipie nazwa pracy po angielsku.';
