# Development

*Wersja polska: [pl/PROGRAMOWANIE.md](pl/PROGRAMOWANIE.md)*

Comments in the code, names of tests and messages of the scripts are in Polish. Issues and pull requests are welcome in English or Polish.

To build the portal from source:

```
export FILMODEX_IMAGES=filmodex- FILMODEX_TAG=local
export COMPOSE_FILE=compose.yaml:compose.build.yaml
docker compose up -d --build --wait
```

## Structure

| Folder | Contents |
|---|---|
| `src/Filmodex.Api` | API for the web page and the plugin |
| `src/Filmodex.Worker` | background work: import in `Import/`, e-mail in `Mail/`, TMDB data in `Vod/`, TVDB episode lists in `Tvdb/`, IMDb and MDBList ratings in `Ratings/`, Wikidata adaptations in `Adaptations/` |
| `src/Filmodex.Backup` | automatic backups of both databases and pictures, a separate container |
| `src/Filmodex.Pictures` | the only place that writes, reads and deletes picture files: a folder or S3 |
| `src/Filmodex.Migrations` | migrations of both databases, SQL files in `Scripts/` |
| `src/Filmodex.Data` | database roles and connections |
| `src/Filmodex.Images` | checking and resizing images |
| `web` | web page, React + TypeScript |
| `db/bootstrap.sh` | creates roles and databases, sets passwords |
| `openapi` | description of the plugin API |
| `tools/atrapa_pluginu.py` | a mock plugin for trials without Jellyfin |
| `docker`, `compose.yaml`, `compose.build.yaml` | images and starting everything |
| `tests` | tests on a real PostgreSQL in a container |

## Databases and roles

One PostgreSQL server, two databases. Each role has its own password.

| Role | Database | Access | Used by |
|---|---|---|---|
| `filmodex_migrator` | both | changes the structure | only `migrations` |
| `filmodex_identity` | `filmodex` | schema `identity` | API |
| `filmodex_catalog` | `filmodex` | schema `catalog` | API, worker |
| `filmodex_availability` | `filmodex` | schema `availability` | API, worker |
| `filmodex_user_data` | `filmodex` | schema `user_data` | API |
| `filmodex_search` | `filmodex` | reads selected tables of `catalog` and `availability` | API |
| `filmodex_secrets_api` | `filmodex_secrets` | registration, plugin secrets, Google, SMTP settings; it can only write the TMDB/TVDB/MDBList keys, the SMTP password and message contents | API |
| `filmodex_secrets_worker` | `filmodex_secrets` | reads the TMDB/TVDB/MDBList keys and the SMTP settings and password; sends from the mail queue | worker |
| `filmodex_backup` | both | reads everything, writes only in the schema `backup` | backups |

## Who sees availability

One database function decides: `availability.visible_copies(user)`. Every query about copies must use it, including filters, their lists of values and counters.

## Search and the watchlist

- Only `MovieFilter` reads filters from the address, and `MovieSearch.ConditionsAsync` builds the conditions. The list, the counters (`MovieSearch.Facets.cs`), the watchlist and “Refresh all matching” use them. Add a new filter in both places and in the counters. The test `SyncTests.Filters` checks that every counter matches the list.
- A repeated parameter means several values (at most 20). A wrong value gives `400 invalid_filter`.
- Counters must read from files collected once (`files`), without joins between intermediate results. Right after a large import the database does not know their sizes, and such a join took 14 seconds.
- The search box is in the top bar (`SearchBox`), and `GET /api/movies/suggest` gives its suggestions. They return nothing about servers. Do not add a second search box.
- **From a phrase to filters:** `GET /api/movies/phrase` returns filters with the same names as in the address, and the page simply goes there. `Search/Phrase.cs` recognises words and does not know the database. `PhraseReader` checks in the catalogue what is a title. Plain `?q=` always looks for exactly the typed words.
- **Dictionaries** are `Search/slowa.pl.json` and `Search/slowa.en.json`. Add a new word to the file of its language and an example to `tests/Filmodex.Tests/frazy.txt`. Genres, countries and services outside the dictionaries come from the portal's own data.
- **Where we search:** `MovieSearch.Match.cs`, in the order from `Places`. Every word is a separate `LIKE`, because only then the `pg_trgm` indexes work. Always read episode titles from files through `visible_copies`.
- **What somebody searches for is not in the logs.** nginx saves only the path. Only `SavedSearches` reads saved searches, and their contents are always in the request body.
- `catalog.search_text` simplifies titles and names. A dictionary in `catalog.genre_keys` joins genres, and one in `catalog.country_codes` countries: an ISO code or, for an unknown name, the imported text. Result columns are calculated on write, so changing one of these functions means recalculating them in the new migration too.
- **The watchlist is private.** Only `Watchlist` reads and changes it, always for the signed-in person. Do not save it in the event log or other logs, do not count people, and do not put a movie's identifier in the address.

## History, favourites and ratings

- **Everything is in the schema `user_data`**, and the code in `Personal/` and `Plugin/LinkEndpoints.cs`. The search role does not read these tables. It gets ready lists of IDs, and from ratings only the view `catalog.community_ratings` with the average and number of votes.
- **The `user_data` role knows about servers only what these functions return:** `user_data.servers`, `title_copies`, `title_parts`, `episodes_due` and `lock_copies`.
- **A title consists of parts:** a movie has one, a series one per episode (`1x5`). Only `availability.copy_parts` creates this value, and the page gets it in the field `parts`.
- **Only the view `user_data.watched` says what has been watched.** It joins the state from servers (`watch_states`) with a person's own marks (`watch_marks`).
- **Only `WatchHistory.PeopleAsync` reads other people's history.** It returns the number of people and the names of those who agreed, the same for an administrator. Do not add episodes or dates there, because they would reveal the contents of other servers.
- **The database ends a link** (`availability.end_links`) when an assignment disappears or a server is revoked.
- **Favourite requests:** the plugin waits up to 45 s in `GET /favorites/requests`. `FavoriteSignal` wakes it up with one query per second per replica, no matter how many servers there are.

## “What to watch” suggestions

The code is in `Suggestions/`.

- **`TasteRanking` orders the list** and knows no database, network or clock. The weights are constants at the beginning of the file. Check a change in `TasteTests`, where the test `Przykladowe_profile` prints the first ten titles for three made-up people.
- **`TasteCatalogSource` keeps features of titles in memory**, shared by everybody, and refreshes them in the background every `Suggestions:CatalogSeconds` (300). Do not put anything about people there.
- **We save neither the result nor the taste**, not even in memory. `SuggestionChoices` reads the signals every time, so deleting the history works immediately.
- Add **a new signal** in `SuggestionChoices.ReadAsync` and a new feature in `TasteCatalog.Read`. Both need the text of a reason in `web/src/suggestions.ts` and in the dictionaries.

## Friends, groups and choosing together

The code is in `Together/` and the database rules in `0038_znajomi_i_grupy.sql`.

- **The query itself leaves out history without consent.** `GroupChoice` does not read it at all, so the result cannot depend on it. Do not add anything there that depends on a person without consent: no number, icon or average rating.
- **The reason speaks about the group.** `GroupRanking` names only a genre, country or decade which at least two people like and nobody avoids.
- **Numbers of people, groups and votes are in the request body**, and in a page address after `#`. That is why reading also uses `POST`.
- **An unknown, a hidden and a blocked person give the same answer** (`Friends.Nobody`).
- **Every change of a group or vote first locks the group row** (`Groups.LockAsync`). Only `user_data.end_vote` ends a vote.
- **None of this goes to the logs or to `AuditLog`.**

## Calendar and tracking

The code is in `Calendar/` and the database rules in `0039_kalendarz_i_sledzenie.sql`.

- **Read dates for one person from the view `catalog.premiere_dates`** (tracking, notifications, calendar on a phone), **and dates with countries and roles from `catalog.calendar_dates`.** It decides whether an episode comes from TVDB or TMDB and whether the data is still valid. `day` is empty when the day is unknown. Do not put the first day of the month or year there.
- **`PremiereDates.EntriesAsync` sets the order within a day** (`Rank`, then popularity from `catalog.title_popularity`). The home page uses it too. `worldOnly` tells the page what it may fold.
- **A premiere is a day, not a moment.** Do not convert it to a time zone. A person's zone (`mail_preferences.time_zone`) says only when the day begins for them.
- **`user_data.collect_tracking(at)` creates notifications**, always at the end of `collect_events`. The time in the argument is for tests. `user_data.track_told` remembers what has been said.
- **`user_data.news_from(server)` says what is new on a server.** NULL means silence: a first import, a restored backup, a long break. A new notification about files must use it.
- **Tracking is as private as the watchlist.** A title's number is in the request body, and the worker learns only whether anybody tracks it (`catalog.is_tracked`).
- **A calendar address is a secret.** nginx saves nothing about it (`location /api/calendar/feed/`), and the API must not log request addresses.

### Looking for premieres

Only the worker asks (`Vod/PremiereFinder.cs`). The database rules are in `0042_premiery_i_subskrypcje.sql`, and the number of queries in `PremierePlan.cs`.

- **One database function says what a premiere is.** Do not decide it again in the API or on the page.
- **A title found this way has `added_by = 'premiere'`.** A new place such as “recently added” or statistics must skip it.
- **`catalog.is_used` says whether anybody uses a title.** The worker does not learn who or how.
- **Take a platform's name only from the source**, through `Platforms.Known`. Skip unknown text.

## Subscriptions

The code is in `Personal/Subscriptions.cs`. Only `user_data.visible_subscriptions` says who sees whose, with no exception for an administrator. `catalog.service_key` joins variants of a service. Do not save changes in `AuditLog`.

## Server icons

The code is in `Plugin/ServerIcons.cs`, and on the page in `servers.ts` and `components/ServerIcon.tsx`.

- **Show a server's name through `ServerName`**, and put `ServerIcon` or `ServerIcons` before a sentence with a name. Pass the server number, and the name only when there is no number.
- **The list of icons and colours is in three places:** `servers.ts`, `variables.css` and migration `0044`. `ServerIcons.test.tsx` checks this. A new icon without a new migration can only be chosen by hand, and then that test must change.

## Titles

The database rules are in `0052_tytuly_w_jezyku_portalu.sql`.

- **Only `catalog.best_title` says which title is shown.** The same parameter takes the page language or the user's order, for example `pl,en,original`. Ready answers are in `catalog.shown_titles`, and `catalog.title_in` chooses from them. Do not sort `media_titles` by language in a new query.
- **A list joins `shown_titles`** through `MovieSearch.BestTitle(person, language)`, and `catalog.shown_title(movie, catalog.titles_for(person, language))` gives a single title. Always pass the person, because they may have their own choice.
- **Sort by what is shown**, and search in `catalog.searched_titles`, which has all versions.
- **Give a name from a server only through `availability.server_titles`.** This function checks access. `media_titles` also has names from servers, so do not send them to the browser.
- **A title added by the portal starts in quarantine** (`media.incomplete`). Only `catalog.complete_titles` and changing `added_by` to `request` reveal it.
- **Do not save a substitute title from TMDB as a translation.** `TmdbClient.NamesOf` gives the real versions.

## Signs of rating sources

The drawings are in `web/src/signs.ts`, and an administrator's own pictures in `Ratings/RatingSigns.cs`.

- **Show a sign through `SourceSign`**, and a rating with a name through `SourceScore` or `Rating`.
- **A new source needs a sign and a name in both languages.** `RatingSigns.test.tsx` checks this. A sign must not resemble the service's logo.

## Rating

The film strip is in `components/MyRating.tsx`, and saving and gestures in `useMyRating.ts`.

- **The same component everywhere.** On lists it has `low`. Do not build a new place for rating from separate buttons.
- **`myRating` on a tile is always the rating of the person who asks** (`Personal/TileMarks.cs`). No address gives anybody else's rating.
- **`touch-action: pan-y` is necessary.** Without it, scrolling the page with a finger rates a title.

## Lists and statistics

The code is in `Lists/` and `Stats/`, and the database rules in `0041_listy_i_statystyki.sql`.

- **Only `user_data.readable_lists(person, list)` decides who sees a list.** A private, hidden, blocked or missing list gives the same answer, `unknown_list`. A moderator has a separate function, `moderated_lists`, which knows only public lists that were reported or hidden.
- **A list's number is in the request body**, and in a page address after `#`, like the numbers of people and groups.
- **`/api/stats` has no parameter with a person.** Do not add it. The result is neither saved nor kept in memory.
- **An administrator learns about watching on a server only from `user_data.touched_titles`**, which says “somebody” or nothing. Do not extend it with a number, date or episode.
- **A chart is a table** (`components/BarTable.tsx`): the bar repeats the number next to it, so it needs no colour or legend.

## Who changes the catalogue

The import (`CatalogMatcher` in the worker) and people (`Moderation` in the API). Both hold the same lock from `CatalogRules.Lock`. Whoever also changes the assignment of a copy first locks a row in `availability.sync_queues`. This order must not be reversed, because the processes would block each other.

**Checksums (`copies.item_check`):**

- The worker saves them with the copy and `SyncCompare` returns them. The portal does not calculate them again.
- A daily full list no longer arrives. When a change in the portal needs contents that were not saved, ask for the copies through `RefreshService` (`RereadAsync`, `RereadGroupAsync`). The checksum is empty until they arrive.
- A migration after which copies must be read again sets `item_check = NULL`.
- `last_sync_at` confirms the whole list. An incomplete run sets only `last_run_at` and `partial_at`.

Add a new field for manual editing in `CatalogEditor.Fields`. The import must check `manual_fields`.

### Series

- A series is a `catalog.media` row of type `series`. Episodes are only in `availability.copies`: `type = 'episode'`, and `series_copy_id` points to the series. The series entry is there too (`type = 'series'`), but it is not a file, so `visible_copies` skips it.
- An episode has its series in `media_id`, and in `pending_reason` the reason of the series, or `no_series` when there is none. The trigger `episodes_follow_series` copies both fields, so the import and moderation change only the series entry.
- A season has no table of its own and follows from `season_number`. `Seasons.Build` puts seasons together for the series page.
- The group key (`match_key`) of a series starts with `series:`, because the same TMDB number can mean a movie and a series. An episode has no key.

## Roles and secrets

| Role | Checked in the API by |
|---|---|
| main administrator | policy `MainAdmin` |
| moderator | policy `ModerateCatalog` |
| server administrator | `RequireOwnInstance()` on an address with `{instanceId}` |

- **E-mail addresses** are returned only by endpoints of the main administrator and by a person's own account. Show others the `display_name`.
- **Save actions on accounts, servers and settings** through `AuditLog`. Without passwords, tokens and links.
- **The API encrypts the SMTP password and message contents** with the worker's public key (`WorkerSeal`) and cannot read them. The private key is in `secrets/worker_encryption_key`, and only the worker has it.
- **Only `SignIn` creates a new session.** Every new way of signing in must go through `FirstStepAsync`, otherwise it bypasses the second step.
- **Add changes of account security** in the group `changes` in `SecurityEndpoints`, because it requires a fresh confirmation of identity.
- **The API encrypts the TOTP secret and the Google secret** with a key from `secrets/api_encryption_keys`. Recovery codes are in the database only as hashes.

## Load limits

`RequestLimits` counts requests in the memory of each replica, separately for a person, a Jellyfin server or the address of somebody not signed in:

| Kind | Per minute |
|---|---|
| search with text | 240, and at most 4 at once in a replica, together with suggestions |
| search suggestions | 300 |
| covers | 3000 |
| plugin | 3000 |
| the rest | 600 |

Mark an expensive endpoint with `LoadAttribute`. `RateLimiter` counts attempts at passwords, codes and links separately, in the database, shared by replicas.

## Manual refresh

- `RefreshService` puts a movie in `catalog.tmdb_queue` with priority 1 and saves requests to servers in `availability.refresh_requests`. The plugin collects them in `refreshCopies` at `GET /status`.
- The view `availability.refresh_states` gives the state of a request. It follows from the revision of the copy, so the import knows nothing about requests.
- The scope depends on the role: a moderator everything, a server administrator only their own servers and without TMDB.
- Versions from the headers `X-Plugin-Version` and `X-Jellyfin-Version` are only for display. Do not make anything depend on them.

### Age of data

- **Only the view `catalog.data_ages` calculates what is new and what is old.** `is_new`: nobody asks again. `on_open`: opening the page puts the title in the queue with priority 2, after manual requests. The numbers are in `catalog.data_age`.
- **`catalog.check_every(title)`** says how often the background asks. An ordinary title gets a random day after that period. `catalog.plan_checks()` plans the dates again and spreads them too.
- **A migration that needs new fields from TMDB sets `vod_checks.complete = false`** and spreads `next_check_at` in time by itself.
- **The 6-month limit is one function, `catalog.tmdb_since()`.** Do not write your own 180 days for TMDB data anywhere. A biography has a separate, fixed limit of one day.
- **Small photos of people** are in `catalog.person_faces` and are read through the view `catalog.faces`. `POST /api/people/faces` orders them, only for people visible on the page. Files marked as wrong are in `catalog.wrong_photos`.

## TMDB and streaming services

- Only the worker asks. The API reads the results and saves an administrator's choices.
- **Every query to TMDB must go through `TmdbLimiter`.** The next free slot is in the database, so the limit of 10 per 5 seconds is shared by workers and survives a restart. Logos have a separate limit.
- `ScanPlanner` divides new titles into current ones and scans, `VodProcessor` picks the next one, and `TmdbState` stops the work after errors. The queue is in `catalog.tmdb_queue`.
- Only the view `catalog.tmdb_lookups` says what to ask about: `tmdb:550` is a movie, and `tv:tmdb:1396` a series. The country from TMDB is in `media.tmdb_country_codes`. Always read the shown country from `media.country_codes`, because that column knows the order: manual, Jellyfin, TMDB.
- Read a rating only from the view `catalog.ratings` and show it with `<Rating />`.
- `Catalog:OptionsCacheSeconds` (15 by default) says how long a replica remembers shared filter values.
- The view `catalog.vod` decides whether a saved result is still valid. Read the state only from it.
- **Every screen with streaming data must have `<VodSource />`.** Without credit to JustWatch, TMDB can withdraw access.
- A separate loop, `LogoWorker`, downloads service logos without a key. Each one is in the database once, and the browser gets it from `/api/vod-logos/`. Read them through the view `catalog.vod_ready_logos`, because it enforces the 6-month limit (`catalog.tmdb_since()`).
- To use your own mock services, set these worker variables: `Tmdb__BaseUrl`, `Tmdb__ImageUrl`, `Tvdb__BaseUrl`, `Mdblist__BaseUrl`, `Wikidata__QueryUrl` and `Imdb__FileUrl` (a short file also needs `Imdb__MinRows`), as in `smoke.sh`.

### TVDB

- The same code handles queues, scans and stops of TMDB and TVDB: `TitleProcessor`, `ScanPlanner` and `SourceState` in the worker and `SourceControl` in the API. They differ in tables, listed by `SourceTables`. The worker sets up both services in `Sources.cs`.
- Existing episodes are in `catalog.episodes`. Read them only through the view `catalog.known_episodes`, because it knows the current ID and whether there is a key. `Seasons.Compare` compares files with them.
- The worker sets `catalog.tvdb_settings.enabled` when a key is saved. The token is only in the memory of `TvdbClient`.
- **Every screen with TVDB data must have `<TvdbSource />`.** This is a condition of the free key.

### IMDb and MDBList

- Outside ratings are in `catalog.outside_ratings`, on a scale of 0–10. **Read them only through the view `catalog.source_ratings`**: every source is there once, the one downloaded directly wins, and ratings from MDBList disappear after 7 days. A query about the whole catalogue takes them through the function `catalog.ratings_of`, because joining the view directly takes a few seconds. `RatingSource` knows the sources, their scales and weights.
- `ImdbFile` downloads the file at most once a day and replaces the ratings only after reading all of it.
- `MdblistProcessor` asks about ratings. The daily limit is in `catalog.mdblist_settings`, so it is shared by workers and survives a restart. The key is in the request address: do not use `IHttpClientFactory` here, because it logs addresses.
- A title page does not ask MDBList. It only saves that somebody is waiting (`mdblist_checks.wanted_at`).
- **Every screen with these ratings must have `<RatingCredits />`.** IMDb and MDBList require it.
- `MovieSearch.Scores` calculates the ranking.

### Wikidata

- Works are in `catalog.works`, and movies and series from their lists in `catalog.work_items`, including those outside the catalogue. **Read them only through the views `catalog.known_works` and `catalog.work_titles`**: they know a moderator's changes, joins, hidden entries and wrong numbers.
- `work_sources` stores the source, and `work_choices` and the columns `own_*` store the moderator's changes. `catalog.build_works` calculates the result. Call it after every change in these tables.
- A title from the catalogue is matched by numbers on read (`catalog.work_media`), so the import and joining need to know nothing about works.
- **Only a title that is here for its own reason opens a work** (`catalog.work_anchors`). `catalog.add_related` adds missing titles of open works with `added_by = 'work'`, and `catalog.tidy_titles` removes unneeded ones. A new origin of a title must also be added in `ScanPlanner` and `MovieSearch.Facets`.
- **Are you changing how works are chosen** in `WikidataClient.DescribeAsync`? In the migration set `works.complete = false` and `next_check_at = now()`. Otherwise tidying will add titles of works chosen the old way.
- `catalog.mark_repeats` calculates `works.repeats` (a repetition of a TMDB collection). Use `catalog.all_work_titles` for lists of all works and `catalog.work_titles` for one.
- The service counts the time of its server, not only queries. That is why `WikidataProcessor` asks about many titles at once, one query per 10 seconds, and after an error one by one.
- **According to Wikidata the current address works until June 2027.** Set a new one with the worker variable `Wikidata__QueryUrl`.

## Networks

| Network | Who is in it | Internet |
|---|---|---|
| `data` | the database and everything that uses it | no |
| `front` | web page and API | no |
| `edge` | web page and `cloudflared` | no |
| `published` | web page, only for the port on this computer | no |
| `outbound` | worker: e-mail, TMDB, TVDB, `datasets.imdbws.com`, `api.mdblist.com`, `query.wikidata.org` and the S3 server | yes |
| `storage` | API and backups: the S3 server | only with `FILMODEX_S3_OFFLINE=false` |
| `google` | API | only with `FILMODEX_API_OFFLINE=false` |
| `tunnel` | `cloudflared` | yes, only with the tunnel |

Add **a new place on the Internet** to `traffic` in `GET /api/admin/integrations`, to the dictionaries and to the table in `docs/ADMINISTRATOR.md` and `docs/pl/ADMINISTRATOR.md`. The smoke test checks that the database, API, web page and backups have no way out.

## Pictures

A file is named after the hash of its contents and never changes. The database has its entry (`catalog.pictures`), and tables with pictures point to that entry with a foreign key.

- **Save a new picture through `PictureLibrary.SaveAsync`**, then point to the hash it returns. The column must have a foreign key to `catalog.pictures` and be listed in `catalog.mark_unused_pictures()`. Without the key, the clean-up deletes a file that is in use.
- **Serve it through `PictureReply`**, after checking access. `SmallPictures` gives small pictures inside an answer.
- **`PictureKeeper` in the API** moves old pictures out of the database, cleans up, and once a day compares the storage with the database.
- A folder can hang forever (NFS), so every operation on it goes through `WorkLane`, and in the backup process through `Progress`. Do not call `File` directly.
- The columns `old_image` keep pictures from before migration 0054 that have not been moved yet.

## Backup and restore

`src/Filmodex.Backup` makes backups according to the settings in the panel, and `scripts/backup.sh` manual ones. The format is the same, and a backup from the panel also has `portal.json`. `scripts/restore.sh` restores both. Pictures lie next to the backups, in the shared folder `obrazki`, and each backup has a list of its own. They are copied after the database and deleted only when no list mentions them. The backup process does not see the encryption keys: the API and the worker save their hashes in the database. A new table goes into the backup by itself. **If it stores something that should not return after going back in time** (sessions, one-time links, queues), add its clean-up in `restore.sh`.

## Web code

| Place in `web/src` | Contents |
|---|---|
| `skins` | looks, each in its own folder |
| `styles/variables.css` | shared spacing, sizes and quality colours, and default values of looks |
| `layout` | page frame and navigation |
| `screens` | screens. The catalogue, list and movie have their data and logic here and take the layout from the look |
| `components` | elements used on many screens, including icons (`Icon`), the portal's sign (`Logo`), illustrations of empty states (`Illustration`, `Empty`) and a scrolled row (`Row`) |
| `home.tsx` | parts of the home page |
| `locales` | texts in Polish and English |

### Looks

Data, texts and logic are shared. A look has its own colours, typeface, layout of the home page, catalogue and movie page, and the background of the sign-in and error pages. Other screens have one layout.

A new look is a new folder in `web/src/skins`. No other files, migrations or API need to change:

| File | Contents |
|---|---|
| `skin.css` | colours and typefaces in the rule `[data-skin='folder-name']`. Values left out have defaults in `styles/variables.css` |
| `Home.tsx`, `Catalog.tsx`, `Movie.tsx` | layout from ready parts described in `home.tsx` (`HomeView`) and `skins/index.ts` (`CatalogView`, `MovieView`) |
| `Scene.tsx` | background of the sign-in and error pages |
| `fonts` | typeface files and their licence `OFL.txt` |
| `index.ts` | name in Polish and English, typeface with its licence, and layouts |

- The folder name is the identifier saved with an account: small letters, digits and hyphens, at most 30 characters. Do not change it after a release. The portal replaces an unknown identifier with the default look.
- Do not change quality colours in a look, because they should be the same everywhere.
- An element across the whole page gets `grid-column: full`.
- The script `/api/skin.js` sets the look before the first drawing. Thanks to this nothing flickers, and the CSP does not allow scripts in HTML.

### Home page

One query, `GET /api/home`, gives the data, without empty parts. A new part, for example “Continue watching”, means four places, and the looks do not need to change:

1. an `IHomeSection` class in `src/Filmodex.Api/Movies/HomeSections.cs`,
2. its registration in `AddHome` in `HomePage.cs`; the order of registration is the order on the page,
3. an icon and a link in `web/src/home.tsx`,
4. the texts `home.sections` in both languages.

Suggestions are a separate field, `suggestions`, because they have reasons and a state. `screens/Home.tsx` makes a row from them.

Read “when it was added” only from the function `availability.arrivals(person)`, and for other people's servers from `availability.arrivals_elsewhere(person)`.

### Browser app (PWA)

`web/pwa/plugin.ts` adds the manifest, service worker and version number during the build. The part that runs on the page is in `web/src/pwa.ts`.

- **The service worker stores only `offline.html` and its files. Do not add API answers, covers or application files there.** It does not touch `/api/`. `scripts/test_pwa.sh` checks this.
- `offline.html` imports nothing from the application and has texts in both languages in the HTML itself.
- `version.json`, compared with `<meta name="build">`, tells about a new version. It does not depend on the service worker, so it also works without HTTPS.
- The nginx map `$cache_control` sets the `Cache-Control` header. Do not add `add_header` in a single `location`, because all headers from the server level would disappear there, including the CSP.
- **Deleting `sw.js` does not remove the service worker.** Build with `SERVICE_WORKER=off` (in `.env`: `FILMODEX_SERVICE_WORKER=off`), and it unregisters itself.
- The PNG icons in `web/src/assets/pwa` were made from `icon.svg`. The masked one and the one for iOS have a background up to the edge and a smaller sign.

## A new migration

Add the next file, for example `src/Filmodex.Migrations/Scripts/Main/0060_description.sql`. Do not change files that have already been executed. In the main database a table gets the permissions of its role by itself. The search role and the roles in the secrets database need a `GRANT` in the migration.

## Tests

You need .NET SDK 10, Node.js 22, Docker and Python 3.

```
dotnet test
```

```
cd web
npm ci
npm test
npm run build
```

A test of the whole set of containers. It creates a temporary installation, removes it at the end and does not touch the normal one:

```
scripts/smoke.sh
```

A test of the browser app in a real Chromium: headers, manifest, lost connection, version change, signing out and withdrawing the service worker. It has its own containers and a mock API. Given a folder, it saves screenshots there:

```
scripts/test_pwa.sh
```

## Mock plugin

Create a code in the portal (**Add server**) and put it instead of `CODE`:

```
python3 tools/atrapa_pluginu.py rejestruj http://localhost:8090 CODE
python3 tools/atrapa_pluginu.py status
python3 tools/atrapa_pluginu.py sprawdz
python3 tools/atrapa_pluginu.py rotuj
python3 tools/atrapa_pluginu.py importuj --filmow 50 --bez-id 3 --okladek 20 --seriali 5
python3 tools/atrapa_pluginu.py polacz
python3 tools/atrapa_pluginu.py ulubione
```

`rotuj` (change the secret) and `importuj` (import) work only after the server is approved in the portal. `sprawdz` deliberately sends wrong requests and checks that the portal rejects them. `polacz` gives a code to type in the portal and sends made-up history. `ulubione` collects favourite requests and confirms them. The mock saves its secret in `secrets/atrapa.json`.

## Releasing

1. `sh scripts/set-version.sh 0.10.1-beta`, the same version in `compose.yaml` and a new part in `CHANGELOG.md`.
2. `scripts/smoke.sh` and the tests.
3. The tag `v0.10.1-beta`. GitHub Actions then builds and publishes the images.
