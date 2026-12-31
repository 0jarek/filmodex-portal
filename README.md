<p align="center"><img src="web/src/assets/icon.svg" width="96" alt=""></p>

# Filmodex Portal

A self-hosted catalogue of movies and series for one or many [Jellyfin](https://jellyfin.org) servers. It shows what is on the servers you have access to, in what quality and with which audio, and which streaming services offer the title.

*[Wersja polska](README.pl.md)*

> **0.10 beta.** The portal works and is tested automatically, but it is young. Make backups, and please [report problems](https://github.com/0jarek/filmodex-portal/issues).

<p align="center">
<img src="docs/images/movies.webp" width="38%" alt="Movie list">
<img src="docs/images/title.webp" width="42%" alt="Title page">
<img src="docs/images/phone.webp" width="16%" alt="Phone">
</p>

*Screenshots show an invented library.*

## What it does

- **One catalogue for many servers.** Each person sees only the servers assigned to them. Copies of the same title are shown together, with resolution, HDR, audio tracks and subtitles.
- **Search in your own words,** for example “French comedy after 2010”, and filters by country, genre, year, language, quality, streaming service and more.
- **Where to watch:** on your servers and in streaming services in your country.
- **Ratings** from TMDB, IMDb and other sites, a ranking, and ratings from people in your portal.
- **Watch history and favourites** from Jellyfin, for people who link their account.
- **Suggestions** with a reason, groups, choosing a movie together and voting.
- **Premiere calendar,** tracking, title requests, your own lists and notifications.
- **For administrators:** statistics, moderation, missing episodes, duplicates, suspicious files, automatic backups with rotation, invitations, roles, passkeys and a second sign-in step.
- **Three looks,** Polish and English, and installation as an app from the browser.

The portal needs the [Filmodex plugin](https://github.com/0jarek/filmodex-plugin) in Jellyfin. The plugin connects to the portal, never the other way round, so Jellyfin does not have to be reachable from the Internet.

## Installation

You need a Linux computer (amd64) with at least 4 GB of memory, [Docker](https://docs.docker.com/engine/install/) with Docker Compose, and Git. Ready images are downloaded, so nothing is built.

```
git clone https://github.com/0jarek/filmodex-portal.git
cd filmodex-portal
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Then open http://localhost:8090 on the same computer. The code for creating the first administrator is in `secrets/setup_code`.

`init-secrets.sh` creates random passwords and keys. The portal does not start without them, so copying `compose.yaml` alone into a container panel is not enough. **Copy the keys to a safe place right away**: without them no backup can be restored.

Next steps:

1. [Set up backups](docs/INSTALLATION.md#backup).
2. [Give the portal an `https://` address](docs/INSTALLATION.md#making-it-available-through-cloudflare-tunnel). Without it the plugin connects from another computer only after you accept the risk in its settings.
3. [Install the plugin](https://github.com/0jarek/filmodex-plugin) and [connect the server](docs/ADMINISTRATOR.md#connecting-a-jellyfin-server).

Starting with an empty computer? [This manual](docs/NEW-SERVER.md) goes step by step, from installing Debian.

### Updating

```
sh scripts/backup.sh
git pull
sh scripts/init-secrets.sh
docker compose up -d --wait
```

How to go back to the previous version is described in [the installation guide](docs/INSTALLATION.md#updating).

## Documentation

| | |
|---|---|
| [Installation](docs/INSTALLATION.md) | first start, settings, backups, updates, Cloudflare Tunnel |
| [A new computer, step by step](docs/NEW-SERVER.md) | Debian, Docker, a share for backups, the tunnel |
| [Administrator manual](docs/ADMINISTRATOR.md) | servers, people, moderation, data sources, e-mail |
| [User manual](docs/USER.md) | searching, lists, calendar, groups, linking an account |
| [Development](docs/DEVELOPMENT.md) | architecture, rules in the code, building and tests |
| [Plugin API](openapi/plugin-v1.yaml) | OpenAPI description |
| [Changelog](CHANGELOG.md) | what changed |

## Privacy and security

- Everything stays on your computer. There is no telemetry.
- By default only one container, the worker, connects to the Internet. [The full list of addresses](docs/ADMINISTRATOR.md#internet-connections) is in the manual.
- The database has no access to the Internet, and every container has only the passwords it needs.
- A privacy policy, cookie information and terms of use are ready to edit. There are no advertising or tracking cookies.
- Watch history, watchlists and suggestions are private, also from administrators.

Found a security problem? See [SECURITY.md](SECURITY.md).

## Data sources

This product uses the TMDB API but is not endorsed or certified by TMDB. Streaming availability comes from JustWatch through TMDB. Other optional sources are TheTVDB, IMDb, MDBList and Wikidata. You enter your own keys and accept the terms of these services. Filmodex is not affiliated with Jellyfin or any of them.

## License

[AGPL-3.0](LICENSE). Licences of fonts and logos are listed in [THIRD-PARTY.md](THIRD-PARTY.md).
