-- MDBList podaje oceny Letterboxd w skali 0-10, a portal czytał je jako 0-5: wyższe pomijał, a niższe podwajał.
DELETE FROM catalog.outside_ratings WHERE source = 'letterboxd';

-- Otwarcie strony pobierze oceny od razu, a nie dopiero po 72 godzinach. Tytuł nadal jest sprawdzony, więc sama migracja o nic nie pyta.
-- 6 dni to najdłuższy odstęp, jaki da się ustawić, a po 7 dniach tytuł przestałby się liczyć jako mający oceny.
UPDATE catalog.mdblist_checks SET checked_at = least(checked_at, now() - interval '6 days') WHERE checked_at IS NOT NULL;
