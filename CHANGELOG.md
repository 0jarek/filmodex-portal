# Changelog

## 0.10.2 beta

- **Statistics for administrators:** the catalogue, servers, how complete and how old the data is, new titles over time. A server administrator sees only their own servers. The main administrator also sees sign-ins and last activity.
- **Privacy policy, cookies and terms of use** in English and Polish, with texts you can change. Fill in who runs the portal in **Settings → Privacy and terms**.
- **After the update everybody except main administrators is asked to accept the terms.** Read the default texts first and correct them if needed.
- Fixed: a backup could, very rarely, be reported as failed when one of its steps ended at the moment of a progress check.

## 0.10.1 beta

- Covers and photos are kept in files, not in the database: in a Docker volume, your own folder or on an S3 server. The database is much smaller and backups are several times faster.
- Backups keep every picture once, in a shared folder next to the copies. When you move a backup, take the `obrazki` folder too.
- A backup that makes no progress for 10 minutes is stopped, and the panel shows a warning.
- **Before updating run `sh scripts/init-secrets.sh`.** Pictures move by themselves in the background. You need as much free space as they take.

## 0.10.0 beta

First public version.

- Ready Docker images. Installation no longer builds anything.
- Titles always come from TMDB, in the language of the page or in the order you choose in your profile. A different title in Jellyfin is shown next to the server icon.
- Titles added by the portal appear only once their data and poster are complete.
- Works with the Filmodex plugin 0.10.0 for Jellyfin 12.4.
