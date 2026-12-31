# Administrator manual

*Wersja polska: [pl/ADMINISTRATOR.md](pl/ADMINISTRATOR.md)*

Installation, backups and updates are described in [INSTALLATION.md](INSTALLATION.md).

## First administrator

1. On the server, in the `filmodex-portal` folder, read the code:

   ```
   cat secrets/setup_code
   ```

2. Open the portal page and enter the code, your e-mail and a password (at least 12 characters).

The code protects the portal from being taken over by a stranger. It stops working once the account exists.

**Save the password in a password manager.** If you are the only main administrator and e-mail is not set up, nobody can create a new password link for you. Set up e-mail or give this role to a second trusted person. Also turn on the second sign-in step, described in [USER.md](USER.md).

After 5 failed attempts from one place on the same account you must wait 15 minutes. A session ends after 7 days without using the portal, and after 30 days at the latest.

## Connecting a Jellyfin server

1. Open **Servers** and choose **Add server**. You see a code. Save it at once, because the portal shows it only once.
2. Enter the portal address and the code in the plugin settings in Jellyfin. The code works once, for 24 hours.
3. In the portal choose **Refresh**. The server is waiting for approval.
4. Check the name and choose **Approve**. Select how fast to get data from TMDB (see "Data from TMDB") and choose **Approve the server**. If you do not know this server, choose **Reject**.

| State | Meaning |
|---|---|
| Waiting for approval | Connected, but cannot send anything yet |
| Active | Works normally |
| Blocked | Paused, and its movies are not shown as available. You can unblock it |
| Access revoked | Turned off permanently, unless you connect it again |

## Server icon

Each server has its own icon and colour from the start. They appear next to the server name everywhere. The icon does not change when you add another server. E-mails have only the name.

1. Open **Servers** and choose **Change icon** at the server.
2. Click an icon or a colour. Your choice is saved at once.
3. You can also use your own picture: **Choose a file**, JPEG, PNG or WebP, up to 10 MB. Set the crop and choose **Save icon**. The portal keeps only the small cropped picture.

**Back to the default** removes your choice and brings back the first icon.

A server administrator changes the icon of their own server, and the main administrator of any server. The icon is visible to people assigned to the server and to its administrators. Nothing changes in Jellyfin. Icons are included in the portal's backups, and the log records only that someone changed an icon.

## Reconnecting

Use this when the plugin lost its data, registration stopped halfway, or you want to bring back a server with revoked access.

1. At the server choose **Reconnection code**.
2. Enter the code in the plugin. Until you do, the old connection works.

The server stays on the list as the same one. If its access was revoked, it must be approved again.

## Importing movies

The plugin in Jellyfin starts the import. In the portal, each server shows when its whole file list was last confirmed.

- A movie with a recognised ID (IMDb, TMDB or TVDB) goes straight into the catalogue.
- A movie or series without an ID, or with conflicting IDs, waits for moderation and is not visible in the catalogue.
- Series are sent by plugin version 0.2.0 or later. The whole series goes to moderation, not every episode.
- **The first import of a new server** ends when the portal has saved all items and received the covers. The Servers screen shows the progress and then the completion date. Until then, plugin versions that support this hold back other data and send it later. If no cover arrives for an hour, the portal finishes without the missing ones.
- **"The data is incomplete"** on the Servers screen means that the plugin could not read some libraries or folders. The portal saved the rest and removed nothing. Check in Jellyfin that these folders are available, for example that the disk is connected. The plugin will then send complete data.
- **Changes** are sent at once, and once a day the plugin checks the whole list. See [Comparison and the full list](#comparison-and-the-full-list).
- When a movie disappears from Jellyfin, its availability disappears but the movie stays in the catalogue.

### Comparison and the full list

Since version 0.8.0 the plugin no longer sends the whole list every day. It compares checksums with the portal and sends only the differences. The Jellyfin task **Filmodex: pełna synchronizacja** (full synchronisation) now only compares too. An older plugin works as before.

Each server shows one of these states:

| State | What it means | What to do |
|---|---|---|
| **Whole file list confirmed** | the comparison found no differences, or a full list arrived | nothing |
| **List incomplete** | the server responds but cannot read some folders. The portal removes nothing from them, and the confirmation date does not move | check in Jellyfin that the disk is connected |
| **Not responding** | the server has not made contact for over an hour | check that Jellyfin is running and can reach the portal |

**Full list again** is useful when the data in the portal looks wrong:

1. Open **Servers** and choose **Fetch the full list again** at the server. The main administrator and the administrator of that server can do this.
2. Wait. The plugin picks up the request within 15 minutes. The screen shows what is happening, and at the end how many items arrived and how many were removed.

- **Replaced:** this server's file list and the data from Jellyfin, including unchanged items. Files missing from the new list are removed at the very end.
- **Kept:** titles in the catalogue, history, ratings, lists and manual corrections.
- When the server cannot read a folder, the portal removes nothing and says so. The request then waits until the folder is back.
- You can ask once an hour. A request that nobody carried out expires after 7 days.
- A plugin older than 0.8.0 ignores the request. The full synchronisation button on the plugin page in Jellyfin does the same.

### Server libraries

On the **Servers** screen each library shows the number of movies and files, items waiting for moderation and ignored ones, and movies without a description or a cover. The server total is below. A movie found in two libraries counts there once. With a single library there is no total. Series have their own numbers: series and episode files.

- You only see libraries chosen in the plugin. The portal knows nothing about the others.
- The number of movies opens the catalogue narrowed to that library. The link works only when this server is assigned to you (see "Who sees a server").
- The number of items waiting for moderation opens the list of those items.
- The result of the last synchronisation tells how many items arrived, how many are in the catalogue and why the portal skipped the others. These details disappear after 30 days.
- The cover bar shows how many covers the server has already sent.

### What the portal treats as new

The home page shows new titles with the date they were added.

- **A new server or newly chosen library** does not flood the page. For the first import only the date the file was added to Jellyfin counts. Plugin version 0.6.0 or later sends it.
- **Older plugin:** movies from the first import do not appear as new. Later ones appear with the day the portal first saw them.
- **After updating the portal** the list may be empty at first. It fills up after a full synchronisation with plugin 0.6.0, or when something new arrives.
- **Not new:** a renamed file, better quality, or a file that returns within 30 days.
- **A title from moderation** has the date it arrived with, not the date it was approved.

A person without an assigned server sees a hint to ask for one. The portal does not show them the names of servers they cannot access.

## Refreshing data

Use this when the data of a movie or series is old or incomplete.

- **One title:** open **Refresh data** on its page and choose **Refresh**.
- **Several titles:** in the catalogue choose **Refresh title data**, select them and choose **Refresh selected**. The selection stays when you go to another page of the list.
- **Many titles:** set the filters and choose **Refresh all matching**. For a series the server also sends the data of its episodes.

| Source | What arrives | When |
|---|---|---|
| TMDB | streaming services, rating, cast, key crew, trailer, release dates and a missing country of production, and for titles that are not on any server also the title, description, genres and poster | usually within a minute |
| TheTVDB, series only | the list of seasons and episodes, air dates and missing titles | usually within a minute |
| Jellyfin | cover, quality, audio and subtitles, and the fields in the import scope | up to 15 minutes |

- Fields edited by hand do not change.
- **The portal does not fetch data newer than 24 hours from TMDB and TheTVDB again**, also when you refresh many titles. It says how many it left out. Exceptions: the last attempt failed, the title's number or the country changed, or the data is incomplete.
- On the title page each source has its own row: what comes, when, and what is there now. A source that gives nothing says why.
- The movie page shows what is still awaited and what has arrived. Clicking again adds nothing to the queue.
- When a server has several files of the title and sent data for only some of them, the portal says how many arrived and how many did not.
- A server with a plugin older than 0.1.2 does not know this function. A request expires a day after the server picks it up, or after a week if it never does.
- When downloading from TMDB is off, only data from servers is refreshed.
- A moderator and the main administrator can refresh any title. A server administrator can refresh only titles on their own servers, without TMDB.

## How old data can be

The portal asks TMDB and TheTVDB about the same title only when it makes sense:

| Age of data | What the portal does |
|---|---|
| up to 24 hours | does not ask again, even after you choose **Refresh** |
| over 7 days | asks when somebody opens the title page. The page does not wait, and there is one request however many people open it |
| over 30 days | asks by itself, in the background and little by little, when nothing else waits. Titles on servers and lists, tracked and requested ones go first |

The main administrator can change these three numbers in **Keys and connections**, under **How often to refresh data**. Next to them you see how many requests a day this gives now and after the change. Opened pages and manual refreshing are extra.

- **Tracked titles and coming premieres** have their own, more frequent rule.
- **The list of streaming services can be over 30 days old**, also in the "in my subscriptions" filter. The date of the check is on the title page.
- **Ended series** are refreshed from TheTVDB only by hand, or when a page is opened and the data is over 30 days old.
- Nothing starts all at once after a portal update or after you change these numbers.

## Moderation

**Moderation** lists items the portal could not match. Choose **Decide** and then match the item to a movie in the catalogue, enter an ID or create a movie, or ignore the item when it is not a movie or should not be in the catalogue.

- A decision covers all versions of the movie on that server. The next import will not ask again, unless the IDs change in Jellyfin.
- **Everyone will see the title of a new movie.** If it is a file name, correct it before saving.
- The server usually sends the description and genres of a matched movie within 15 minutes.
- To see ignored items, select **Show ignored**.

Do you want to approve every new movie? Turn off **Add new titles automatically** in **Settings**. When you turn it on again, the portal asks the servers for the waiting movies, 100 at a time every 15 minutes. The next list comparison brings the rest.

### Reported lists

At the bottom of **Moderation** are lists seen by everyone signed in that someone has reported. You can hide the whole list or only its name, description and notes. Enter a reason, because the author will see it. The other button closes the reports without changes.

- You do not see private lists or lists for friends, even if someone sends you the address. When the author makes a reported list private, it disappears from here.
- The portal does not show who reported a list. The event log keeps only the decision and the list's author, without its name or content.
- The list stays hidden when the author corrects it. You then see **Changed after hiding** and can show it again.

## Adding and correcting movies

- **Adding:** in **Moderation** choose **Add a movie or series manually**. You can add an announcement this way too. Enter an ID, and the portal connects the movie with its copy when it appears on a server.
- **Correcting:** at a movie choose **Edit**. The import does not change manually corrected fields. They are listed below the form; choose a field to hand it back to the import. Separate countries with commas, in Polish or English; if the portal does not know a name, it shows it as you typed it.
- **Series:** you add and correct them the same way, and choose the **Kind** when adding. A series also has an end year and a status. Episodes are not corrected by hand, they come from the servers.
- **Hiding:** movies are never deleted, but you can hide them if no server has a copy. A hidden movie comes back by itself when it appears on a server.

## Separating wrongly joined movies

If a server has a wrong ID in Jellyfin, its movie may end up in someone else's entry.

1. Open **Edit** at the movie and find **Copies on servers**.
2. At the right server choose **This is a different movie**.
3. Choose a movie from the catalogue or create a new one. Enter the IDs that belong to the new movie in the form, and they will be moved.

If the wrong server already changed the title, description or cover of the first movie, correct them manually.

## Watchlists

Watchlists are private. The portal does not show you who added a movie or how many people did.

- **A hidden movie** stays on lists with a note that it is temporarily missing, and comes back together with the movie.
- **After separating movies**, lists keep the original movie. Everyone must add the new one themselves.

**Their own lists** people show to whom they choose. In the portal you see the same ones as anyone else signed in, and private ones not at all. You cannot see another person's watching statistics either.

**Tracked titles and calendar addresses are just as private.** The portal does not show you who tracks what or how many people do. A calendar address never goes into the logs. If you run your own proxy in front of the portal, turn off logging of `/api/calendar/feed/` addresses there, because the address alone is enough to read someone's calendar.

## Title requests

Requests are in the **Administration** menu, under **Title requests**, with the number of new ones next to it. A server administrator sees requests to their own servers, and the main administrator sees all of them.

- **Accept** tells people that you will take care of it. It does not download anything.
- **Decline** needs a reason. Everyone who asked will see it. You can change your decision until the request is completed.
- **Completed is set by itself** when the title appears on that server, usually within a minute after synchronisation.
- **One title on one server is one entry** with a list of people. Those with the most people waiting come first.
- **The limit of open requests** per person is set by the main administrator at the bottom of this screen. It starts at 10.
- **The title, year and poster come from TMDB.** If data from TMDB is off, you see only the number and the link, which is worth opening before you decide.

The portal never opens the pasted address. It only takes the number from it.

## What is not in Jellyfin

The catalogue also has titles that are not on any server. The portal takes their title, description, genres, cast and poster from TMDB.

- **From a request:** a title goes into the catalogue when somebody requests it. Checking a link alone adds nothing. One person can add at most 20 new titles a day this way.
- **From a collection:** the portal adds all parts of a collection when at least one of its movies is in the catalogue. Parts before their premiere are announcements. An added part does not open further collections. When the last movie of a collection leaves the catalogue, its parts leave too, unless somebody has rated them, watched them or added them to a watchlist.
- **Adaptations and remakes:** when [Wikidata](#adaptations-and-remakes-from-wikidata) is on, the portal adds all films and series with a TMDB number that are based on the same book, play, comic or film as a title in the catalogue. The rules are the same as for a collection.
- **From the premiere search:** the portal adds the most popular upcoming titles by itself, see [Premiere search](#premiere-search).
- **When a title appears in Jellyfin**, its description and cover replace those from TMDB. It is still the same entry, so ratings, watchlists and requests stay.
- **An unwanted title** can be hidden under **Edit**. A hidden one does not come back after another request. It comes back when it appears on a server.
- **The home page, "Recently added", notifications and the newsletter** are only about titles on servers.

**How to find them:** choose **Administration**, then **Not in Jellyfin**. This is an ordinary search with a filter turned on, so you can add a genre, a year and other filters, or save the address. Under **More filters** there are three choices for administrators only:

| Filter | What it shows |
|---|---|
| Not in Jellyfin | what is not on your server, on any of your servers, or on any server in the portal. A series without a single episode counts as missing too. The main administrator can choose any server |
| Where a title without a file came from | a request, a film collection, or its file left the server |
| Only with an open request | what people request on your servers |

Next to a title you also see how many people request it on your servers. Choose the number to go to the request.

## Gaps and tidying

**Administration**, then **Gaps and tidying**. The main administrator sees all servers, a server administrator only their own. The portal only gives hints: it never deletes or changes anything in Jellyfin.

The three tiles at the top are three sections. For gaps and duplicates the large number says how many titles are on the list, the smaller one how many episodes or files that covers. For files the large number counts suspicious files, the smaller one those that are almost certainly faulty.

### Gaps in series

- The TVDB list is the most reliable, because it has episode numbers and dates. Without it the portal compares the number of episodes per season from TMDB, so it can say "2 of 10 missing", but not which ones. The source is shown under the result.
- **Unknown** means the portal has nothing to compare with. It is not the same as complete. A TVDB key, a correct series ID or refreshing its data usually helps.
- **Different numbering** means that numbers on the server clearly do not match the list, for example with DVD order. The portal does not guess what is missing then.
- Episodes that have not aired are not counted. Tick **Count specials too** to include specials.
- Numbers from TMDB appear with the next regular refresh of a series. The portal does not send extra requests for them.

### Duplicates

The portal compares files of the same movie or episode on one server, points to the best one and says why. What counts, in this order: resolution, HDR, Polish audio or subtitles, the number of channels and subtitles.

**Different versions** is a separate view. It holds files that differ on purpose: in length (such as a director's cut), 4K next to lower quality, in languages or in library. The same file in two libraries also lands here.

- **Before you delete a file, check it in Jellyfin.** The portal sees technical data only.
- Every file shows its size. The title and the tile show how much space the spare files take. The order **Most space first** shows where to start.
- The plugin sends size and length since version 0.7.0. Without them the portal cannot count the space and may not recognise a director's cut. It says so next to the files.

### Files

Every movie and episode file is here. At the top you pick a ready filter, such as **Suspicious files**, **No Polish audio** or **Low quality**. The sentence above the list says what you see.

- **Change the filter** opens the conditions. Each has three parts: what, comparison and value. You can require all conditions or any of them, and join several into a group. The list changes at once.
- **Unknown** is a separate comparison. When the portal does not know, for example, the language of a track, the file is not listed as "without Polish audio".
- **Save as my filter** keeps the conditions, order and columns under your own name. Only you see it. The main administrator can tick **Share with server administrators**. Everyone then sees results from their own servers only. A filter with a chosen server or library cannot be shared.
- **Hide this filter** puts away a ready filter you do not use. It disappears only for you.
- Choose **Columns** above the list. A column heading changes the order. A series opens into seasons and a season into episodes.
- **Low quality** means files below the threshold that have no better copy. The threshold starts at 720p. Change it for each server under **Thresholds**.

### Nobody watched

The ready filter for unwatched titles shows those that nobody has started on this server, largest first. Above the list you see their number and total size. You can add conditions: library, size, date added or type. Save the result with **Download the list (CSV)**.

**"Nobody" means only: nobody among accounts linked with the portal.** The portal does not know what people without a linked account watched, what someone removed from their history, or what was watched outside Jellyfin. Above the list and in the CSV file you see how many accounts are linked and how many have sent their history. Before you delete a file in Jellyfin, ask the people who use the server. The portal deletes nothing itself.

- A series counts as a whole: one started episode is enough to keep it off the list.
- Watching on another server and marks made in the portal do not count.
- When no account has sent its history, the portal says "unknown", not "nobody".
- The portal says only "nobody" or "someone". It does not say who, when or how many people. **When only one account is linked, "someone" still points to that person.**

### Suspicious files

The portal guesses from the numbers Jellyfin gives about a file. It does not open the file itself, so always check it in Jellyfin.

| Reason | When it appears |
|---|---|
| Empty file, no video, zero length | always almost certainly faulty |
| Jellyfin could not read this file | only the size is known and the file is more than a day old |
| No audio | worth checking, because a silent movie looks the same |
| Too short, too long | the length clearly differs from TMDB or TVDB. An episode without that data is compared with the rest of the season |
| Very short movie | under 20 minutes when TMDB does not know the length |
| Probably cut off | the whole file has a lower bit rate than its video alone, or much lower than the rest of the season. Jellyfin still gives the full length then, so the length does not show it |
| Bit rate too low, too high | very far from the usual for this resolution and codec |
| Same file under another title | two titles have identical size and length, so one probably has the wrong description |

- **Almost certainly faulty** and **Worth checking** are separate ratings. A director's cut, the 24 and 25 frame difference, a short film, animation and a file with two episodes usually raise no suspicion.
- Too many or too few results? Change the values under **Thresholds**. **Restore defaults** undoes the changes. Each server has its own thresholds.
- Lengths from TMDB and TVDB appear with the regular refresh of a title, without extra requests. The portal does not refresh an ended series in TVDB by itself, so use the refresh on its page or rely on the comparison with the rest of the season.
- When the plugin sends no file data, the screen says so. Update the plugin to version 0.7.0 and run a full synchronisation.

### Skipping and export

- **Skip** hides a title and **Skip season** a single season, only in that section. All administrators of the server see the same. Undo it after ticking **Show skipped**.
- In **Files** you can also skip a single file. It returns to the list when it changes. Suspicious files, low quality and no Polish are skipped separately; all other filters share one list.
- **Download the list (CSV)** saves the whole list with the chosen filters. It has no file paths. An apostrophe before a title that starts with "=" keeps the spreadsheet from treating it as a formula.

## Notifications

Under the bell you also get: new requests, titles waiting for moderation, a server that has not responded for a day, and failed backups. Everyone sees only what they have a right to see. The first import of a server sends no notifications. Neither does anything that piled up before a backup was restored, or while the portal or a server was down for more than a week: notifications about new files come back after the first full import.

Everyone, administrators included, chooses on their account page what to get by e-mail. A title never reaches someone who has lost access to the server, even if the e-mail was already waiting in the queue.

## Linked accounts and watch history

People link their accounts themselves, see the [user manual](USER.md#linking-your-account-with-jellyfin). It needs a plugin that supports it, a finished first import and the person being assigned to the server. The plugin learns about linking several minutes after the portal is updated.

- **The Jellyfin administrator can link an account for someone** on the plugin's settings page. It lists the display names of people assigned to that server, without addresses. The person gets a notice in the portal and can undo it.
- **Removing access to a server and revoking a server end the link.** The person keeps their history. Blocking a server only pauses it.
- **The portal does not show you who watches what or how they rated it.** A title shows the number of people and the names of those who agreed to it. The event log only has linking and unlinking, without titles.
- **“What to watch” suggestions are private too.** Everyone sees only their own and can turn them off. The portal works them out on this computer, with no new Internet connections.
- **Friends, groups, consents and votes are private.** You will not see them in the portal or in the event log. Blocking an account immediately hides that person from everyone in all groups and votes.
- **After a restore, consents to use history in groups do not come back**, because someone may have withdrawn them in the meantime. Everyone gives them again. Blocks between people do come back as they were on the day of the backup, without later ones.
- The data is in the database and in backups, so someone with access to those can read it.

## History and undo

**Change history** shows who changed what and when, including changes from imports. Use **Undo** to reverse a manual change. Other fields stay as they are. The portal refuses if the same thing was changed later. Undoing a decision also returns moved IDs, and the movie created with it becomes hidden.

## Covers

The portal asks plugins for missing covers, so they may appear some time after an import. It stores them reduced (at most 600 by 900 pixels), and the backup includes them. Only signed-in people see covers.

## Import scope

Title, year, cover, IDs and technical data are always imported. Descriptions, genres, countries, people, running time, age rating and ratings are off at first.

1. Open **Settings** and select the fields. The setting applies to all servers.
2. Wait. The plugin notices the change within 15 minutes and sends a full list with the new data.

**Turning a field off stops the import, but the data already collected stays in the catalogue.**

Descriptions and covers may be protected by law. Make sure you may show them to the portal's users.

## Default appearance

In **Settings**, under **Default appearance**, choose one of the three. It is shown to people who are not signed in and to those who have not chosen their own on the account screen. It starts as "Cinema". Only the main administrator can change it.

## Who sees a server

Everyone signed in sees the whole catalogue. Only people assigned to a server see which movies it has. **This applies to you too.**

1. Open **Servers** and choose **Who can see this server**.
2. Select people. The change works at once.

## Inviting people

1. Open **Users**, enter the person's address and choose **Create invitation**.
2. If e-mail is set up, the portal sends the link. If not, copy it from the screen and pass it on yourself. The portal shows it only once.

The link works once, for 7 days. Whoever has it can create the account for that address, so do not publish it. To open the link on another computer, the portal must be reachable from there.

## Roles

In **Users**, choose **Roles** at a person. The change works at once.

| Role | Can | Cannot |
|---|---|---|
| Main administrator | do everything | |
| Moderator | moderate, edit and refresh movies and see the history | see e-mail addresses, the Servers screen and settings |
| Server administrator | see their own server, answer title requests for it, see its gaps and duplicates, see its libraries and items for moderation, refresh movie data from it, assign a person to it by exact address | change the catalogue, the server's state or settings, see other servers or the account list |

The portal does not let you remove the role of the last main administrator or block them.

## Passwords, blocking and sessions

At a person in **Users** you can:

- **show or send a password link:** it works once, for 24 hours. After setting a new password the person is signed out everywhere,
- **sign them out everywhere:** this ends their sessions, but the account still works,
- **remove their avatar:** the person goes back to the default one. Use it when someone reports an offensive picture,
- **block them:** this signs them out at once and stops them signing in. You can unblock them.

You see **avatars** like everyone else: only those that someone shows to you or to everyone. The portal does not tell you whether a person has their own, not even when you remove it. The log records who removed whose avatar, without the picture. The pictures are in the database and in backups, so anyone with access to those can see them.

## Deleted accounts

Everyone can change their own e-mail address and delete their own account. Changing the address works only when e-mail is set up. The log records both events, but without addresses or the name of the deleted person.

The last main administrator cannot delete their account. They must first give this role to someone else.

**Deleted data stays in older backups** until those backups are gone.

## Someone lost their phone and recovery codes

Make sure it really is that person, ideally by talking to them. Then in **Users** choose **Turn off second step**. The portal may ask for your password and code.

The portal removes their codes and passkeys, signs them out everywhere, records it in the log and sends them a message if e-mail is set up. The person signs in with just the password and should turn the second step on again at once. A new password link does not turn off the second step.

**Is it you, and there is no other main administrator?** On the server, in the `filmodex-portal` folder, type this command with your address:

```
docker compose exec api dotnet Filmodex.Api.dll disable-mfa you@example.org
```

Anyone with access to Docker on the server can do this. The log entry has no author.

## Google sign-in

It is off until you enter the client details. The portal API then has no Internet access, so allow it first: add the line `FILMODEX_API_OFFLINE=false` to the `.env` file and type `docker compose up -d --wait`.

1. In the portal open **Settings**, then **Google sign-in**. Copy the return address.
2. In Google Cloud create an OAuth client of the "web application" type and paste this address as an authorised redirect address.
3. Enter the client ID and secret in the portal and choose **Save and turn on**.
4. Test signing in in a separate window before you sign out.

- **Google does not replace invitations.** A new account needs an invitation or public registration.
- **An existing account** is not connected automatically, even if the address is the same. Its owner signs in the usual way and connects Google on their account page.
- The second step also applies after signing in with Google.
- **Scope of consent:** when signing in, the portal asks Google only for the e-mail address. It asks for the name and picture only when someone chooses their Google picture as an avatar, and it saves only the picture. When Google Cloud asks about the app's scopes, select `openid`, `email` and `profile`.
- When you turn it off, people without a password or passkey cannot sign in. Send them a password link.

## Keys and connections

In **Settings** choose **Keys and connections**. You see whether e-mail, Google and the TMDB, TVDB and MDBList keys are set.

Only the last 4 characters of a saved key are shown. You can change or remove it. The TMDB key is needed for streaming services, ratings, people's pages, collections and trailers.

**Test the typed key** checks a key before you save it, and **Test the saved key** checks the one the portal uses. After a few seconds you see whether the key works, TMDB rejected it, the account is blocked, there is no connection, or you must wait after too many requests.

The TVDB key is needed for the list of series episodes, and the MDBList key for ratings from other sites. You do not have to enter them.

### Internet connections

The bottom of this screen shows what the portal connects to and what is on now. This is the full list:

| Where | What connects | When | What it sends |
|---|---|---|---|
| TMDB: `api.themoviedb.org`, `image.tmdb.org` | worker | when there is a key and streaming services are on, and when checking a key | the key and the title number in TMDB, IMDb or TVDB, or the number of a person, collection or requested title; when looking for premieres a range of dates, a country and a platform number; for logos, photos of people and posters of requested titles only the file name |
| TVDB: `api4.thetvdb.com` | worker | when there is a TVDB key and downloading is on, and when checking a key | the key, PIN, series number and language |
| IMDb: `datasets.imdbws.com` | worker | once a day, when you turn on IMDb ratings | nothing about the catalogue: it downloads the whole file with ratings |
| MDBList: `api.mdblist.com` | worker | when there is an MDBList key and a title is opened or added, and when checking a key | the key and the title numbers in TMDB or IMDb |
| Wikidata: `query.wikidata.org` | worker | when the main administrator turns on adaptations and remakes: about every 60 days for each title | TMDB and IMDb numbers of catalogue titles, and Wikidata numbers of works |
| Your mail server | worker | when there is something to send | mailbox login and password, recipient address, message |
| The S3 server from the `FILMODEX_S3_URL` setting | API, worker and backups | only when pictures are in S3 | pictures and a signature made with the key |
| Google: `accounts.google.com` and addresses given by Google | API | only when someone signs in with Google | client ID and secret, a one-time code |
| Google account pictures: `lh3.googleusercontent.com` | worker | when someone chooses their Google picture as an avatar, and later when they sign in with Google, at most once a day | only the address of the picture |
| Cloudflare | `cloudflared` | only with the tunnel on | all traffic between the Internet and the portal |

- **The database and web server never reach the Internet.** The API does so only after you add `FILMODEX_API_OFFLINE=false` (signing in with Google) or `FILMODEX_S3_OFFLINE=false` (pictures in S3), and backups only after the latter. Separate container networks enforce this, not just a setting in the panel.
- **The browser connects only to the portal.** Covers, logos and fonts come from it. The exceptions are links that someone clicks and signing in with Google, which opens the Google page.
- The portal does not check for updates or send statistics. During installation and updates, Docker on your computer downloads the components.
- Backups on a network share are sent by your computer, not by the portal.
- Jellyfin plugins connect to the portal, and the portal never connects to them.

## Data from TMDB

From TMDB the portal gets the streaming services that have a movie or series, their logos, and the rating with the number of votes. For a series also the number of seasons and episodes. It also gets the cast, the directors and the key crew (screenplay, cinematography, music, editing, production), the link to the trailer, collections, and biographies and photos of people. Descriptions and covers come from Jellyfin, and from TMDB only for titles that are not on any server (see **What is not in Jellyfin**). When TMDB has no cast for a title, the Jellyfin cast stays. The portal fetches a person's biography only when their page is opened and deletes it after a day. New backups do not contain it either. This is off until you enter a TMDB key. The key is free **for non-commercial use**. If the portal is to earn money, for example from fees or ads, you need a separate agreement with TMDB.

**Getting a key:**

1. Create an account at https://www.themoviedb.org and sign in, ideally on a computer.
2. Open https://www.themoviedb.org/settings/api, request a key and accept the terms.
3. Copy the **API Read Access Token**, the long one. The short **API Key** works too, and the portal recognises the type by itself. The long one is better, because it is not sent in a web address.

**Turning it on:**

1. In **Keys and connections**, paste the key into the **New TMDB key** field and save it.
2. Under **Data from TMDB** select **Download data from TMDB**, choose the **Country for streaming offers** and save.
3. **Downloading from TMDB** appears below, with progress that refreshes by itself.

### How fast the portal asks TMDB

The whole portal sends at most **10 requests per 5 seconds**, evenly spaced. A movie with only an IMDb ID needs two requests.

TMDB allows about 40 requests per second, may change this at any time, and requires a break after a "too many requests" reply. The old limit of 40 per 10 seconds was turned off on 16 December 2019. Checked on 26 December 2026 at https://developer.themoviedb.org/docs/rate-limiting.

**A new server** does not wait for TMDB: its movies and series are in the catalogue right after synchronisation. TMDB data arrives later, at the speed you chose when approving the server:

| Speed | Pace | 5000 movies take at least |
| --- | --- | --- |
| Normal | 10 requests per 5 seconds | 45 minutes |
| Slow | 1 request per second | 1.5 hours |
| Very slow | 1 request per 10 seconds | 14 hours |
| Not now | you start it later | |

You can also set the highest number of titles per day and the working hours. The portal asks only about titles it does not already know from another server.

- **A few new movies and series** are checked automatically. When there are more than 100 at once, the portal waits for your choice. You can change this number at the bottom of **Downloading from TMDB**.
- **Changing the country** means checking all movies again, so with more than 100 movies you also choose the speed.
- **While it runs** you can change the speed, pause, resume or stop. **Pause all downloading** stops everything. Restarting the portal loses nothing.
- **Refreshing:** each title about once every 30-40 days, little by little and only after other tasks. See [How old data can be](#how-old-data-can-be). A title that someone tracks and that still has a premiere ahead is refreshed every two days. With 500 such titles this is about 250 requests a day, and up to twice as many for titles known only by their IMDb number. The pace stays the same.
- **Premiere dates** come in the same answers. After updating to the version with the premiere search, the portal checks all known titles again once, spread evenly over a day. The calendar is complete the next day, or later with a slower speed or a daily limit.

### The 6-month limit

TMDB's terms do not allow data to be kept longer than 6 months. The box **Do not keep TMDB data longer than 6 months** is not ticked at first.

- **Not ticked:** the portal removes nothing because of its age. You are responsible for this as the administrator, and TMDB may block the key. A person's biography still disappears after a day.
- **Ticked:** the portal refreshes titles before 6 months pass, and removes older photos, posters and logos and fetches them again when somebody opens the page. Whatever cannot be refreshed disappears.
- **Turning it on with old data** does nothing all at once. Next to the box you see how many titles and pictures it concerns. The portal refreshes them over about 20 days, and after 30 days hides what could not be refreshed.
- The limit concerns only TMDB. The event log records every change.
- **After TMDB is turned off**, its data is hidden, and leaves the database after 180 days, whatever this box says.

### Premiere search

When data from TMDB is turned on, the portal looks for upcoming titles every day and adds the most popular ones to the catalogue and calendar. Set it up in **Keys and connections**, under **Premiere search**.

| Setting | At first | What it changes |
|---|---|---|
| Look for upcoming premieres | on | Turning it off stops the search but removes nothing |
| Premiere countries | the VOD offer country | Up to 10 countries. VOD offers and subscriptions still use one country |
| Platforms with series | Netflix | On which platforms to look for series |
| How far ahead | 6 months | From 1 to 12 |
| Most movies and series per month | 40 and 30 | From 0 to 100. The most popular ones in TMDB stay |

- **How many requests?** With the initial settings at most 41 a day for lists and 85 for found titles. Each further country adds about 17. The page counts this before you save. The shared limit of 10 requests per 5 seconds does not change.
- **How often?** The coming month every day, later ones once a week.
- **What is a premiere?** The first release in a country, in cinemas or on a platform. VOD after cinema is a later release. A movie released somewhere in the world more than a year earlier is a premiere only when TMDB knows its releases and this country is not among them. After three years it is always a re-release. Festivals do not count.
- **A found title** does not go into "Recently added", suggestions, statistics or the newsletter. It stays in the catalogue after its premiere. It leaves when the premiere is cancelled and nobody has rated it, tracks it or has it on a list.
- **A full month:** a new title takes the place of the weakest one only when it is clearly more popular and nobody uses the other one.

**What cannot be known:**

- TMDB often does not name the platform of a movie. The portal then says "VOD" instead of guessing.
- TMDB usually does not announce a licensed movie that comes, for example, to Netflix after cinemas. The portal sees it only once it is in the VOD offer.
- Series on SkyShowtime and Canal+ are not on the list of platforms, because we could not confirm their numbers in TMDB.
- A movie shown first at a festival may be missing from the worldwide list. The list of a chosen country then finds it, if it has a date there.

### People's subscriptions

Everyone can tick the services they pay for on their own account. The list of services comes from the VOD offer of the country in the TMDB settings. **In the portal you do not see what anyone ticked**, unless that person shows it to you too. The choice is in the database and in backups. After a backup is restored, everyone's subscriptions are visible only to themselves again.

### When downloading stops

Every screen shows a warning with a link to the details. Earlier data stays.

| Reason | What to do |
| --- | --- |
| TMDB did not accept the key | Enter a correct key and then choose **Resume**. Until then the portal asks for nothing |
| Account or key blocked | Sort it out with TMDB, choose **Test the saved key** and then **Resume** |
| Too many requests | Wait until the time shown and resume. The portal suggests a slower speed |
| No reply in three attempts | Check the internet connection and resume |

After a failure or too many requests, the portal finishes a few new movies by itself.

### Good to know

- **What leaves the portal:** only the ID of the movie, series, person or collection and the key, and the file name when a logo or photo is downloaded. TMDB gets no data about users, servers or files.
- **Service logos** are downloaded from TMDB and served from the portal's own address. Until they appear, you see names. At most 2 are downloaded per second.
- **A movie without a TMDB or IMDb ID** cannot be checked. A series can also have a TVDB ID. **Show titles without an ID** lists them with links to editing.
- **The country of production** comes from TMDB only when Jellyfin does not give it, which is usual for series. A country entered by hand always wins.
- **The rating** is labelled "TMDB". When TMDB has none, the Jellyfin rating stays, labelled "Jellyfin".
- **Upgrading the portal** does not download movies that were already checked again. The TMDB cast and crew and new trailer links arrive with their ordinary refresh.
- **Cast, crew and trailer** arrive together with the title, without extra requests.
- **Collections** cost 2 requests each, one in Polish and one in English. The portal refreshes them every 2–3 months.
- **People** are not downloaded in advance. The portal asks about a person only when someone opens their page for the first time: 1 request and 1 photo. One user can cause at most 60 such downloads per hour. Dates older than 30 days are refreshed when the page is opened again. The photo is fetched once.
- **Photos next to names:** when somebody opens a title, the portal fetches small photos of the people visible there, and of the others after the list is expanded. Each one once, without a request to the TMDB API. One user can order photos this way at most 120 times per hour, separately from the limit for person pages. One photo takes about 5-10 kB.
- **Wrong photo:** a moderator has a **Wrong photo** button on the person page. The photo disappears at once and the portal asks TMDB for the present one. When TMDB still has the same file, a drawing stays. The decision can be undone, and both are in the event log.
- **Trailers** are not downloaded. The portal only shows a link to YouTube or Vimeo, and only the browser of the person who clicks it connects there.
- **Titles that are not on any server** cost 1 request and 1 poster each. Parts of collections wait in the queue behind titles that somebody is viewing or requesting, and keep to the chosen speed. When more than 100 parts arrive at once, the portal asks you how to download them. It does not ask about adaptations, but downloads at most 100 an hour. **Downloading from TMDB** shows how many related titles are still waiting. The portal refreshes them like other titles.
- **When TMDB is turned off**, titles that are not on any server leave the catalogue. On watchlists they are marked as temporarily unavailable. Ratings and requests stay, and everything comes back when you turn it on again. Its data leaves the database 180 days after TMDB is turned off.
- **Removing the key** or turning TMDB off also hides streaming services, ratings, cast, people, collections and trailers from TMDB.

TMDB requires the "Data source: JustWatch" note and the **About the data sources** page.

### Titles in languages

The portal shows titles in the language a person uses it in, and everyone can set their own order in their account. It takes the Polish, English and original versions from TMDB, also for movies from Jellyfin. They come in the same request as the other data, so they cost no extra ones.

- **Sources:** first the title entered by a moderator, then TMDB. The Jellyfin name is the title only when TMDB does not know the movie or the portal has not asked about it yet.
- **A different name in Jellyfin** is shown next to the server icon under **Where to watch**. Only people with access to that server see it. Search finds the movie by that name for everyone, but shows the portal's title.
- **Fix a wrong title** by editing the movie. Only the language version you enter changes.
- **After the update** the portal fills in titles by itself: within hours for a small catalogue, within 3 days for 30,000 titles. This stays within the usual TMDB limit.
- **Without TMDB** the portal knows only the Jellyfin title and the original one. When you turn TMDB off, its versions disappear; when you turn it on, they come back.

### Titles waiting for data

A title the portal added by itself from a collection, an adaptation or the premiere calendar appears in the catalogue only with its TMDB data and poster. Until then you see it only by name on the page of its collection. It does not wait for ratings.

Titles from servers, and titles someone asked for or started tracking, appear at once. Titles visible before the update stay.

To see how many titles are waiting and why, open the **Downloading from TMDB** card:

- **Waiting for an answer from TMDB** or **for a poster**: the portal has not reached them yet. You do not need to do anything.
- **TMDB did not answer**: the portal will try again the next day.
- **The poster could not be downloaded**: the portal tries once a day. If the number grows, check that the server running the portal can reach `image.tmdb.org`.
- **TMDB does not know this number**: such a title will not appear. The portal removes titles from adaptations by itself after some time.

## Episode lists from TVDB

From TVDB the portal gets the list of seasons and episodes of series: numbers, air dates, and titles in Polish or, when there are none, in English. This lets the series page show which episodes are missing. Titles from Jellyfin come first. The portal does not download images from TVDB.

1. Create an account at https://www.thetvdb.com and request a key at https://www.thetvdb.com/dashboard/account/apikey.
2. In **Keys and connections** paste the key into the **New TVDB key** field and save it. Downloading starts by itself.
3. Enter a PIN only for a user-supported key. Save it under **PIN for the TVDB key** and then test the key.

Progress, the choice of speed for more than 100 new series, pausing and stopping after errors work the same way as for TMDB, but in a separate **Downloading from TVDB** section. The speed chosen when approving a server applies to both services.

- **Internet traffic:** at most 10 requests per 5 seconds, usually two per series. The portal does not refresh ended series by itself and asks about running ones about once every 30-40 days. It asks about tracked ones every 4-5 days, which adds about 150 requests a day with 500 tracked series. You can refresh any series manually on its page.
- **What leaves the portal:** only the series ID, the key and the PIN.
- **A series without a TVDB ID:** the portal uses the ID given by TMDB. When there is none, add the ID when editing the series.
- **Removing the key** hides missing episodes at once and ends connections to TVDB.

Naming TheTVDB.com as the source, with a link, is a condition of the free key.

## Ratings from IMDb and other sites

The portal has two more sources of ratings. Both are off at first and do not depend on TMDB. The ratings appear on the title page and in the **Ranking**. Tiles keep TMDB and the community.

### IMDb file

In **Keys and connections**, under **IMDb ratings**, tick **Download IMDb ratings** and save. No key is needed.

- **IMDb allows this file to be used only for personal and non-commercial purposes.**
- The portal downloads the file at most once a day, and only checks it when it has not changed. It saves the ratings of catalogue titles that have an IMDb ID.
- A damaged or cut file does not erase earlier ratings. The date and result of the last download are shown in the same section.
- When there is no connection, the portal tries again after an hour.

### MDBList

MDBList collects ratings from sites such as Trakt, Letterboxd, Rotten Tomatoes and Metacritic.

1. Create an account at https://mdblist.com and copy the API key from the account settings.
2. In **Keys and connections** paste it into the **New MDBList key** field and save it.

**Read the MDBList terms.** A free account is for its owner and their household. Showing the ratings publicly needs a paid plan.

A free account has 1000 requests a day. One request covers up to 200 titles. The portal splits them into two parts:

| Part | Default | What it is for |
|---|---|---|
| On demand | 200 | titles someone has opened, and titles just added |
| Queue | 0, which means off | ratings for the whole catalogue, without waiting for someone to open the page |

- **The queue is off because turning it on is not in line with [MDBList's recommendations](https://docs.mdblist.com/docs/api_usage.html).** They ask for fetching on demand, not on a schedule, and may limit or block the key. If you still want it, enter a number under **Request limits**. The portal keeps reminding you until you enter 0. About 30 requests a day are enough for 5000 titles, and about 250 for 50,000.
- The queue never uses the on-demand part. When that part runs out, an opened title waits at the front of the queue or until the limit renews.
- The portal asks about the same title at most once in 24 hours, also when MDBList has nothing about it. You can change this interval.
- The portal deletes ratings older than 7 days. It gets them again when someone opens the title page.
- The screen shows the use of both parts, the requests left on the account and the time the limit renews. The two limits together cannot exceed the account limit.
- A wrong key stops the downloading and you see a warning. After other errors the portal takes longer and longer breaks.
- Removing the key hides these ratings at once.

When two sources give the same rating, the direct one wins: the IMDb file over MDBList, and TMDB over MDBList.

### Rating signs

Every rating source has a sign drawn for the portal. Only TMDB and Jellyfin have their real logos. The main administrator can upload their own picture:

1. In **Keys and connections** find **Rating signs** and choose the **Source**.
2. Click **Choose a picture**: JPEG, PNG or WebP, up to 10 MB. It is saved right away and everyone sees it.

**The administrator is responsible for the right to use the picture.** The portal downloads nothing by itself. The picture can be wide, and a transparent background will be white. **Go back to the portal's sign** deletes the picture. The pictures are in the backup, and the changes are in the log.

## Adaptations and remakes from Wikidata

Wikidata says what a film or series is based on. The portal uses this to build **Adaptations and remakes** collections. The feature is labelled **beta**, because the links are sometimes incomplete or wrong. A [separate document](ADAPTATIONS.md) describes how they work.

**This source is off at the start, and the portal sends it no requests at all.** No key is needed. Only the main administrator can turn it on:

1. Open **Settings**, then **Keys and connections**.
2. Under **Adaptations and remakes from Wikidata**, select **Ask Wikidata about adaptations and remakes**.
3. Click **Save the Wikidata setting**.

- The first collections appear after a few minutes. For 5000 titles and 2000 works the whole run takes about an hour and a half, because the portal asks at most once every 10 seconds.
- The same section shows how many titles have been checked, how many collections there are and whether the service is answering.
- When Wikidata asks for a pause or does not answer, the portal tries again later by itself. When it refuses to answer, save the setting again to retry.
- The portal adds all titles of such a collection to the catalogue. This requires TMDB to be on.
- A collection is made only for a title that is on a server, was requested or comes from the premiere search. Collection parts and adaptations added by the portal itself do not open further ones.
- There are no collections of fictional worlds, games, brands or franchises, because they would join unrelated titles.
- When all the titles are already in one ordinary series, the portal does not show the collection. One additional title is enough for it to stay. A moderator can bring it back by changing anything under **Correct the collection**.
- After you turn it off, the portal stops asking. The collections stay, but within an hour the titles added for them that nobody uses leave the catalogue.

### Correcting collections

Moderators and the main administrator have a **Correct the collection** section at the bottom of a collection page. There they can change the description, hide the collection, add and remove a title, join two collections and split off a new one. Their changes take priority over Wikidata. Each one can be undone in the **Change history**.

After you hide a collection or remove a title from it, the portal removes from the catalogue, within an hour, the titles it added only for that collection, unless somebody uses them. When you undo the change, it adds them again.

## E-mail

The portal also works without e-mail. To turn it on:

1. Open **Settings**, then **E-mail and registration**.
2. Enter the SMTP details from your e-mail provider and save.
3. Send a test message and refresh the list of recent messages below to see the result.

- The saved password cannot be shown, only changed. After changing the server or login you must enter it again.
- The portal retries a failed message up to 6 times over about 13 hours, unless the link expires earlier. Then it marks it as failed.
- Account matters, such as password links, go out first, then notifications, and the newsletter last.
- **Skipped** means that a notification e-mail had nothing left to say, for example because the person turned e-mails off or lost access to the server. **Sending was interrupted** means it is not known whether it arrived. The portal does not send it again, and the notification is under the bell anyway.
- Links in messages start with `FILMODEX_PUBLIC_URL` from the `.env` file, or `http://localhost` without it, which works only on this computer. See [INSTALLATION.md](INSTALLATION.md) for changing the address.

**Public registration** lets anyone who can reach the page create an account. It is off by default and needs e-mail.

## Newsletter

**Administration**, then **Newsletter**. Only the main administrator sees it and sends it. It goes only to people who turned it on themselves on their account page and have a confirmed address. You cannot sign anyone up.

1. Choose **New newsletter**. The draft saves itself, and its state is shown at the top of the screen.
2. **Write the content** in Polish, English or both. People who use the other language get the content you wrote, with titles and fixed texts in their own language.
3. **Select new titles.** The list shows what arrived since the last newsletter or in a period you choose. **Select all** covers what you see after choosing a type and server. Change the order in **Chosen and order**.
4. **Check the preview** for computer and phone. **View as** shows the e-mail in that person's language with new titles from their servers.
5. **Send a test e-mail to yourself**, then **Send newsletter…**. The portal shows the number of recipients and sends it only after you confirm, right away or at a chosen time.

### Own HTML

The portal puts its data in these places:

| Marker | What appears |
|---|---|
| `{{news}}` | the list of new titles, different for each person |
| `{{count}}` | the number of new titles for this person |
| `{{portal}}` | the portal's address, also inside a link: `<a href="{{portal}}">` |

The Polish names `{{nowosci}}` and `{{liczba}}` work too.

- Headings, paragraphs, lists, tables, bold text, `https` and `mailto` links and styles written inside tags (`style="color:#a3283a"`) are allowed.
- The portal removes scripts, forms, frames, images, the `<style>` block and links that lead somewhere other than they show. A list of removed items appears under the content.
- The portal attaches posters for the listed titles by itself. If they are too large together, later titles have no poster.
- The unsubscribe link is always at the end and cannot be removed.

### Sending

- The list is made for each person **at the time of sending**, only from the servers they can access then. People who have none of the new titles get only the content or nothing, as you choose.
- **Pause** holds the sending and **Resume** continues it. Nobody gets the message twice. **End sending** ends it for good.
- One newsletter goes out at a time. A scheduled one waits until the previous one is finished.
- Set the **pace** under the list of newsletters. It starts at 30 messages per minute. E-mail providers have their own limits, so check yours before a larger mailing.
- **Skipped** means people who unsubscribed, lost their account or had no new titles in the meantime. **Failed** means messages refused by the e-mail server or interrupted halfway. The portal does not repeat interrupted ones, because they may have arrived.
- The history keeps the content, dates and numbers, without a list of addresses.
- After restoring a backup, a mailing in progress is paused and a scheduled one goes back to draft. A backup also restores consents from the day it was made. Anyone who unsubscribed later will be signed up again, so let people know before the next newsletter.

## Installing the portal as an app

Anyone can install the portal from their browser. The [user manual](USER.md#filmodex-as-an-app) describes how.

- **On this computer** it works at `http://localhost:8090`.
- **On a phone you need a domain with HTTPS.** Browsers do not install pages from plain `http://` or from a computer's address in the home network. The [installation guide](INSTALLATION.md#making-it-available-through-cloudflare-tunnel) describes how to make the portal available at a domain.
- This has not been checked on a real phone yet.
- The browser stores only the page “No connection to the portal”. After a portal update nobody has to clear their browser.

**If the “No connection” page causes trouble**, you can withdraw it. Add the lines `FILMODEX_SERVICE_WORKER=off`, `FILMODEX_IMAGES=filmodex-`, `FILMODEX_TAG=local` and `COMPOSE_FILE=compose.yaml:compose.build.yaml` to the `.env` file. The portal is then built on your computer instead of downloaded:

```
docker compose up -d --build --wait
```

It disappears from each browser when someone opens the portal there. Everything else works as before. To bring it back, delete these lines and run `docker compose up -d --wait`.

## Portal version

When you are signed in, the version number and release date are at the bottom of every page. Include them when you report a problem. The number changes after an update. If you still see the old one, reload the page.

## Backups

Open **Settings**, then **Backups**. The place for backups, with examples for a disk, NFS and SMB, is described in [INSTALLATION.md](INSTALLATION.md), **Backup**.

- **The folder must be confirmed once.** The portal leaves a hidden file `.filmodex-kopie` in it and uses it to recognise the same place. Do not delete it. Thanks to it, a backup never goes to an empty folder when the disk is disconnected.
- **Every backup is checked** from beginning to end. Only then does it get the state **Checked**, and only then does the portal delete old ones.
- **After restoring a backup**, each avatar is again visible only to its owner, because they may have hidden it in the meantime. An avatar removed after the day of the backup comes back, so remove an offensive one again.
- **After restoring a backup**, only the author sees each of their own lists again, for the same reason.
- **After restoring a backup**, calendar addresses stop working, because someone may have turned them off in the meantime. Everyone creates a new one.
- **Missed time:** if the computer was off, the portal makes one backup right after it starts. A failed one is repeated every hour.

### Which backups are kept

By default 7 daily, 4 weekly and 6 monthly. The portal keeps the newest backup of each of the last days, weeks and months. One backup can count in several groups. The panel immediately shows how many will be kept, how old the oldest will be and how much space they will take.

- Only days with a backup count. So after a long break the portal will not delete all old backups at once.
- **The portal does not keep a second backup from the same day.** The newer one stays, also when made with the button.
- The portal deletes only backups that it made itself in this installation. It does not touch other files or backups made by the script.

### Warnings

When backups are on but are not being made, the main administrator sees a warning on every screen. There is also a notification under the bell: after the first failed backup and then once a week while the problem lasts. An e-mail comes if you select **Backups are not being made** on your account page. **It is worth turning on.**

| What you see | What to do |
|---|---|
| The folder is unavailable | Connect the disk or share. The portal will notice it within about fifteen minutes. If not, type `docker compose up -d --force-recreate --wait backup` |
| Different folder | If you changed it on purpose, choose **Use this folder** |
| The backup got stuck or the folder does not respond | Check the NAS or disk. The portal stops a backup after 10 minutes without progress, and older backups stay |
| The backup is missing pictures | The databases are saved. Check **Pictures** at the bottom of this screen and make a backup again |
| Not writable | Correct the owner of the folder or `FILMODEX_BACKUP_USER` in `.env` |
| Out of space | Keep fewer backups or point to a larger disk. Old backups are safe, because the portal deletes them only after a new one succeeds |
| Backups are on the same disk as the database | Point to another disk. The portal recognises this only for disks in this computer, so no warning is not a guarantee |
| The backup process is not running | Type `docker compose up -d --wait`, then `docker compose logs --tail 50 backup` |

### Keys

A backup contains no keys, and without them it cannot be restored. The panel reminds you until you confirm that you have saved them separately. After the keys change, it reminds you again.

A backup cannot be downloaded or restored from the panel. This way someone who takes over the administrator account cannot take the whole database.

## Pictures

Covers, photos, logos and avatars are in a folder or on an S3 server. The place is chosen in `.env`, as described in [INSTALLATION.md](INSTALLATION.md#where-the-portal-keeps-pictures). Its state is at the bottom of the **Backups** screen.

- **When the storage does not work, the portal keeps working.** A placeholder is shown instead of covers, and the main administrator sees a warning on every screen. When the storage returns, everything comes back by itself within half a minute.
- **Do not delete the file `filmodex.txt`** from the place for pictures. The portal uses it to recognise its own storage, so it never writes to an empty folder left by a disconnected disk.
- **Unused pictures disappear after a day.** This includes a removed avatar: nobody sees it any more, but the file exists until the next day, and longer in backups.
- **Lost files** are found once a day. The portal downloads covers, posters, photos and logos again. Avatars, server icons and your own rating signs cannot be downloaded, so the default ones return.

| What you see | What to do |
|---|---|
| The storage does not respond | Check the disk, NAS or S3 server |
| No permission | Correct the owner of the folder, `FILMODEX_PICTURES_USER` or the S3 keys |
| No bucket | Create it on the S3 server |
| Empty place | Connect the disk or share. If the pictures are really lost, restore them from a backup: `sh scripts/pictures.sh restore backup/filmodex-20261226-030000` |
| Storage of another portal | Correct the folder or bucket in `.env` |

### Moving pictures to S3 or back

1. Make a backup.
2. Enter the S3 keys and settings as described in [INSTALLATION.md](INSTALLATION.md#where-the-portal-keeps-pictures), but **not yet the line `FILMODEX_PICTURES=s3`**. Then:

   ```
   docker compose up -d --wait
   sh scripts/pictures.sh copy folder s3
   ```

   The portal works normally in the meantime. If the command is interrupted, run it again and it continues from where it stopped.
3. Add `FILMODEX_PICTURES=s3` and switch the portal. The second command copies what was added in the meantime:

   ```
   docker compose up -d --wait
   sh scripts/pictures.sh copy folder s3
   ```

4. When everything has worked for a few days, delete the old files: `sh scripts/pictures.sh delete folder`. The command refuses if anything is missing in the new place.

Going back works the same way: `copy s3 folder`, change to `FILMODEX_PICTURES=folder`, and finally `delete s3`.

### Changing to another folder

Create a new, empty folder as described in [INSTALLATION.md](INSTALLATION.md#where-the-portal-keeps-pictures), then copy the pictures to it:

```
docker compose cp api:/pictures/. /mnt/disk/filmodex-pictures
```

Add `FILMODEX_PICTURES_DIR` and `FILMODEX_PICTURES_USER` to `.env`, then type `docker compose up -d --wait`. The portal downloads pictures added during copying again by itself. Avatars changed during that time return to the default ones.

## Statistics

**Administration → Statistics** shows numbers only. The portal counts them when you open the screen and does not connect to the Internet for them.

| Part | What it contains | Who sees it |
|---|---|---|
| Catalog | movies, series and episodes on servers, titles repeated on several of them, moderation; also titles added by the portal with the reason, and the quarantine | the last two only the main administrator |
| Jellyfin servers | content, disk space, quality, Polish audio, state, last synchronisation and plugin version | every administrator, own servers |
| Data | what share of titles has a description, poster, ratings, cast, streaming services and an episode list, separately for each source, and also the data age and the queue | every administrator, own titles |
| New titles over time | the last 12 weeks and 12 months | every administrator, own servers |
| Accounts | active people, sign-ins, how they sign in, last activity and e-mails | main administrator |
| Portal | size of the databases and pictures, last successful backup and version | main administrator |

- **A server administrator sees numbers counted only from their own servers.** They do not see the queue time or anything that would reveal what other servers contain.
- **Data age** follows the settings in [How old data can be](#how-old-data-can-be).
- **An active person** is one who opened the portal in the given time. The portal remembers only the last activity, with no history.
- **Sign-ins come from the event log**, which keeps them for a year.
- **Nothing here says who watches, rates, follows or searches for what.**

## Privacy, cookies and terms of use

At the bottom of every page there are three links: **Privacy policy**, **Cookies** and **Terms of use**. Anyone can open them without signing in. The portal has ready texts in Polish and English. You can change them in **Settings → Privacy and terms**.

**What you must fill in:** the name, address and contact of whoever runs the portal. While any of these is missing, you see a reminder on every screen. These details are public.

**The default texts are not legal advice.** They describe how the portal works, but they do not know your situation. Check above all:

- which mail server you use and where you keep backups,
- whether you make the portal available through Cloudflare and have Google sign-in turned on,
- how long backups are kept,
- whether children use the portal.

### Changing a text

1. Choose the page and the language. You change each language separately.
2. Edit the HTML. The portal replaces the markers `{{portal}}`, `{{operator}}`, `{{address}}` and `{{contact}}` with your details.
3. Choose **Preview**. You see the text and what the portal removed from it: styles, images and scripts.
4. Save. **Restore default** deletes your text.

The portal does not keep previous versions. Save a copy before you make a change.

### Accepting the terms

- **A new person** accepts the terms when creating an account. The portal stores the date and version. Someone who creates an account through Google sees the question right after returning to the portal.
- **Existing accounts** are asked the next time they open the portal. Without accepting, a person can open only these three pages and their account, sign out or delete the account.
- **After a significant change** choose **The change is significant, ask again**. Saving a text alone does not ask anyone.
- **Main administrators are never asked**, so they cannot lock themselves out. Neither is the test account.
- The question covers the portal's screens, but does not block the API or e-mails.

### Cookies

The portal stores in the browser only what it needs to work, so there is no consent bar. The full list is on the **Cookies** page. If another service in front of the portal adds its own cookies, add them to the text.

## Event log

In **Users** choose **Event log**. You see sign-ins and their method, security changes, invitations, role changes, blocks, and changes to servers and settings. Entries disappear after a year, including those with invited people's addresses. Movie changes are in **Change history**.

## Test administrator

This is an extra account for trying things out on your own computer. It is off by default. It may have a simple password, so **do not turn it on when others can reach the portal**. The portal refuses to start if this account is on and a public address is set.

To turn it on:

1. In the `secrets/test_admin` file put the login on the first line and the password on the second.
2. In the `.env` file in the `filmodex-portal` folder add this line:

   ```
   FILMODEX_TEST_ADMIN=1
   ```

3. Apply the change:

   ```
   docker compose up -d --force-recreate --wait
   ```

If there is no first administrator yet, choose **I already have an account** on the page. After signing in you see a warning that the account is on.

The test account has only a password: it cannot use a second step or Google.

### Moving to your own account

1. Sign out of the test account. You see the **First administrator** screen.
2. Create your account as described at the beginning of this manual. Read the setup code with `cat secrets/setup_code`.
3. Check that you can sign in to the new account and that **Users** shows it as a main administrator.
4. In the `.env` file change `FILMODEX_TEST_ADMIN=1` to `FILMODEX_TEST_ADMIN=0` and apply the change:

   ```
   docker compose up -d --force-recreate --wait
   ```

Movies, servers, decisions and settings stay. You only need to assign yourself to servers (**Who can see this server**), because the assignments and watchlist belonged to the test account. That account is blocked and anyone using it is signed out.
