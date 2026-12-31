# Installing Filmodex

After this installation the portal runs on your computer. Making it available on the Internet is a separate, optional step at the end.

*Wersja polska: [pl/INSTALACJA.md](pl/INSTALACJA.md). Messages from the scripts are in Polish.*

**Starting with an empty computer?** [NEW-SERVER.md](NEW-SERVER.md) goes step by step, from installing Debian.

## What you need

- a Linux computer with at least 4 GB of memory,
- Docker with the Docker Compose plugin (instructions: https://docs.docker.com/engine/install/),
- Git.

The computer must have an Intel or AMD processor (amd64). Ready images for ARM do not exist yet.

Download the portal and go to its folder. Type every command from this manual there:

```
git clone https://github.com/0jarek/filmodex-portal.git
cd filmodex-portal
```

Check that Docker works. You should see version 2 or higher:

```
docker compose version
```

If Docker answers `permission denied`, your account has no access to it. See https://docs.docker.com/engine/install/linux-postinstall/

## First start

1. Create the passwords and keys. They are generated at random in the `secrets` folder:

   ```
   sh scripts/init-secrets.sh
   ```

2. Start the portal. The first time takes longest, because Docker downloads the images:

   ```
   docker compose up -d --wait
   ```

   Error `port is already allocated`? See **Different port**. Error `Pool overlaps`? See **Network address in use**.

3. On the same computer, open http://localhost:8090 in a browser.
4. Create the administrator account, as described in [ADMINISTRATOR.md](ADMINISTRATOR.md).
5. Copy the keys and set up a daily backup, as described in **Backup** below.

The portal is available only from this computer. This is intentional.

## Everyday use

| What you want to do | Command |
|---|---|
| Check that it works (you should see `healthy`) | `docker compose ps` |
| See recent messages | `docker compose logs --tail 50` |
| Stop it, keeping the data | `docker compose down` |
| Start it again | `docker compose up -d --wait` |

**Warning:** `docker compose down -v` also deletes the whole database.

## Settings in the `.env` file

Settings go into a file named `.env` in the `filmodex-portal` folder, one per line. It does not exist at first, so create it in any text editor. After each change run `docker compose up -d --wait`.

### Different port

```
FILMODEX_PORT=8095
```

The portal will then be at http://localhost:8095

### Network address in use

If you see `Pool overlaps with other one on this address space` at start, choose other address prefixes. They must differ from each other:

```
FILMODEX_FRONT_PREFIX=172.30.93
FILMODEX_EDGE_PREFIX=172.30.94
```

### Portal address

The portal must know the address people use to open it. Links in e-mails, passkeys and Google sign-in depend on it. Without a setting it is `http://localhost` with the portal's port.

**Use `localhost`, not `127.0.0.1`.** The password works in both places, but browsers do not allow passkeys on an IP number.

You change it with the `FILMODEX_PUBLIC_URL` line, usually when making the portal available on the Internet. **If people already use the portal, remember:**

- **Passkeys stop working** if the name changes (the part between `://` and the port). Everyone must sign in with a password and an app code or recovery code, remove the old passkey and add a new one. Going back to the old name brings the old passkeys back.
- **Google:** add the new return address in Google Cloud. You will find it in **Settings**, under **Google sign-in**.
- **Links** in earlier e-mails lead to the old address, and everyone has to sign in again.

## Where the portal keeps pictures

Covers, posters, photos of people, logos and avatars are kept in files, not in the database. **Without any settings** they go to a Docker volume on this computer and there is nothing to do. With 10,000 covers they take about 1 GB.

It is best to choose the place before the first start. Changing it on a working portal is described in [ADMINISTRATOR.md](ADMINISTRATOR.md), **Pictures**.

**Your own folder**, for example on another disk. Create it and make yourself the owner:

```
sudo mkdir -p /mnt/disk/filmodex-pictures
sudo chown "$(id -u):$(id -g)" /mnt/disk/filmodex-pictures
chmod 750 /mnt/disk/filmodex-pictures
```

In the `.env` file enter the folder and the numbers shown by `id -u` and `id -g`. `FILMODEX_BACKUP_USER` must have the same numbers, otherwise backups cannot read the pictures:

```
FILMODEX_PICTURES_DIR=/mnt/disk/filmodex-pictures
FILMODEX_PICTURES_USER=1000:1000
```

**An NFS share** works the same way. Mount it as described in **Where to keep backups**, with the options `nofail` and `softerr`. When the share disappears, the portal keeps working and shows a placeholder instead of covers. **Containers cannot be started, however, while the mounted share does not respond.** If the NAS stays off for long, detach the share with `sudo umount -l /mnt/folder` and type `docker compose up -d --wait`.

**An S3 server**, also one in your home network. Create a private bucket only for the portal, and keys that may list, read, write and delete in that bucket. Then:

1. Put the keys in the files `secrets/s3_access_key` and `secrets/s3_secret_key`. `sh scripts/init-secrets.sh` creates the files.
2. Add to `.env`:

   ```
   FILMODEX_PICTURES=s3
   FILMODEX_S3_URL=http://192.168.1.20:9000
   FILMODEX_S3_BUCKET=filmodex
   FILMODEX_S3_OFFLINE=false
   ```

   If the server uses a region other than `us-east-1`, also add `FILMODEX_S3_REGION`.

- **`FILMODEX_S3_OFFLINE=false` lets the API and backups leave the container networks.** Without it they cannot reach the S3 server.
- An address with `http://` is not encrypted. Use it only in your home network.
- The browser never connects to S3. The portal serves the pictures, only to signed-in people.

If something is entered incorrectly, the portal does not start. `docker compose logs --tail 20 api` shows the reason, in Polish.

## Backup

**You need two things, kept separately.** Guard the database backup too: it contains users' e-mail addresses and watchlists. Together with the keys it also reveals the saved mail password and server secrets.

1. **Keys and settings, once.** Copy these files to a safe place outside this computer, for example a password manager:

   - `secrets/api_encryption_keys`
   - `secrets/worker_encryption_key`
   - `.env`, if it exists

   Without the first two **a database backup cannot be restored**. You do not need the rest of the `secrets` folder, because it can be created again.

2. **Databases and pictures, automatically.** The portal makes backups, checks them and deletes old ones by itself. Point it to a place, then turn backups on in the panel.

### Where to keep backups

Best on a different disk than the portal. Without any settings backups go to the `backup` folder inside the `filmodex-portal` folder. That protects against mistakes, but not against a disk failure.

The place is set in the `.env` file, not in the panel. The commands `id -u` and `id -g` show the numbers for the second line:

```
FILMODEX_BACKUP_DIR=/mnt/backups
FILMODEX_BACKUP_USER=1000:1000
```

Then type `docker compose up -d --wait`.

The examples below use the folder `/mnt/backups`. Create it once: `sudo mkdir -p /mnt/backups`. Add the lines for `/etc/fstab` with `sudo nano /etc/fstab`, then type `sudo systemctl daemon-reload` and `sudo mount /mnt/backups`.

**Ordinary folder.** It must belong to you:

```
sudo chown "$(id -u):$(id -g)" /mnt/backups
chmod 700 /mnt/backups
```

**Another disk.** The command `lsblk -f` shows the UUID of the disk. A disk with ext4:

```
UUID=enter-the-number  /mnt/backups  ext4  defaults,nofail  0  2
```

After mounting, run the two commands from **Ordinary folder**. A Windows disk (exFAT or NTFS) does not know Linux permissions, so the owner is given right away. For NTFS write `ntfs3` instead of `exfat`:

```
UUID=enter-the-number  /mnt/backups  exfat  nofail,uid=1000,gid=1000,umask=077  0  0
```

**NFS share**, for example from a NAS. On the NAS, give this computer write access and make the user number from `FILMODEX_BACKUP_USER` the owner of the folder:

```
192.168.1.20:/volume1/filmodex  /mnt/backups  nfs  nofail,_netdev,softerr,timeo=100,retrans=3  0  0
```

With `softerr`, a backup quickly ends with an error when the network is lost. Without it, the portal stops a backup after 10 minutes without progress.

**SMB share (Windows, Samba, NAS).** Install the `cifs-utils` package. Keep the password in a file outside the `filmodex-portal` folder, so that it does not end up in Git or in a copy. Create it with `sudo nano /etc/filmodex-smb`:

```
username=backups
password=share-password
```

```
sudo chmod 600 /etc/filmodex-smb
```

The line for `/etc/fstab`:

```
//192.168.1.20/filmodex  /mnt/backups  cifs  nofail,_netdev,soft,credentials=/etc/filmodex-smb,uid=1000,gid=1000,file_mode=0600,dir_mode=0700  0  0
```

An SMB share does not know Linux permissions, so this line gives the owner and the access rights. Who can see the backups on the NAS itself depends on the NAS settings.

### Turning it on in the panel

1. Open **Settings**, then **Backups**.
2. Compare the free space with what your disk has and choose **Use this folder**.
3. Choose **Make a backup now** and wait for the state **Checked**.
4. Set the schedule, tick **Make backups automatically** and save.

The rules and warnings are described in [ADMINISTRATOR.md](ADMINISTRATOR.md), **Backups**.

### What is in the backup folder

- `filmodex-YYYYMMDD-HHMMSS`: one backup of both databases, with the list of its pictures in the file `obrazki.sha256`.
- `obrazki` (pictures): the pictures of all backups, each saved once. The next backup only adds new ones. The portal deletes those that no backup needs any more.

**When you move a backup elsewhere, take the `obrazki` folder too** and put it next to it. The database backup alone is enough to restore the data, but without pictures.

### Manual backup

This command makes a backup right away, even when the panel does not work:

```
sh scripts/backup.sh
```

The script keeps its 14 newest backups. Set another number with the line `FILMODEX_BACKUP_KEEP=30`. It does not delete backups made by the panel, and the panel does not delete backups made by the script. Both are restored the same way.

## Restoring a backup

**On the same computer:** choose a backup folder and type its name. The portal asks you to confirm by typing `TAK` (yes) and first saves a backup of the current data:

```
sh scripts/restore.sh backup/filmodex-20261226-030000
```

**On a new computer:**

1. Follow **What you need**, but do not start the portal yet.
2. Create the folder and put your saved `api_encryption_keys` and `worker_encryption_key` files in it:

   ```
   mkdir secrets
   ```

3. Add your `.env` file, the backup folder and the `obrazki` folder that lies next to it, then type:

   ```
   sh scripts/init-secrets.sh
   docker compose pull
   sh scripts/restore.sh backup/filmodex-20261226-030000
   ```

After restoring:

- Pictures return to the place set in `.env`, also when it differs from the one the backup was made from. Backups from earlier versions of the portal work too: their pictures are in the database, and the portal moves them to files by itself.
- If the script says that the pictures were not restored ("obrazki nie"), check the place for pictures and run the `scripts/pictures.sh restore` command it shows. The data does not need to be restored again.
- Everyone signs in again. Passwords and second steps are as they were on the day of the backup.
- Jellyfin servers connect by themselves and send all movies again. Only a server connected or reconnected after the backup must be connected once more.
- **Accounts deleted after the backup come back.** Delete them again.
- If the current database is damaged and the backup before restoring fails, add `--bez-kopii` (without backup) at the end of the command.
- If the script (its messages are in Polish) says that the database did not answer ("nie odpowiedziała") or that it is not known whether there is data ("nie wiadomo"), it has not changed anything yet. Run it again. Use `--bez-kopii` only when you are sure you do not need the current data.

## Updating

Read the [changelog](../CHANGELOG.md) first. Then make a backup, download the new version and start it:

```
sh scripts/backup.sh
git describe --tags
git pull
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Write down the version shown by `git describe`. You can return to it. `init-secrets.sh` only adds missing keys. Your `secrets` and `backup` folders and the `.env` file stay as they are.

When moving to the version that keeps pictures outside the database:

- **Run `sh scripts/init-secrets.sh` first.** Without the new, empty files for S3 keys the portal will not start.
- Pictures move by themselves in the background. With 10,000 covers it takes a few minutes and the portal works normally. **Backups** shows the progress, and the database shrinks at the end.
- During the move you need as much free space as the pictures take.

Changes to the database structure happen by themselves.

### Disk space after an update

Every update leaves the images of the previous version behind. Once the new version works, list them and remove the old ones by name:

```
docker images 'ghcr.io/0jarek/filmodex-portal-*'
docker image rm ghcr.io/0jarek/filmodex-portal-api:old-version
```

Docker refuses to remove an image that is in use. Check free space with `df -h /`.

**Do not use `docker system prune`.** That command also removes stopped containers and images of other programs on this computer.

### The message "network has active endpoints"

It appears when a container from outside this project, for example your own proxy server, is connected to the portal's network. Docker then cannot replace the network.

1. Find the name of that container: `docker network inspect filmodex_front` lists it under `Containers`.
2. Disconnect it, using its name: `docker network disconnect filmodex_front container-name`
3. Start the portal again:

   ```
   docker compose down
   docker compose up -d --wait
   ```

4. If the container should keep working with the portal, connect it again: `docker network connect filmodex_front container-name`

The `docker compose down` command does not delete any data. Do not add `-v` to it, because that would delete the database. If the message names a different network, use that name instead of `filmodex_front`.

### The update failed

Go back to the previous version, and to the data from before the update. Use the backup name shown by `backup.sh`:

```
git checkout v0.10.0-beta
docker compose pull
sh scripts/restore.sh backup/filmodex-20261226-030000
```

Instead of `v0.10.0-beta` type the version you wrote down. Changes made in the portal after the backup are lost. Before the next update run `git checkout main`.

## Making it available through Cloudflare Tunnel

With a tunnel the portal gets an `https://` address and you do not open any ports on your router. You need a Cloudflare account and a domain managed there.

**Before you start:**

- Create your own main administrator account and turn off the test account. See [ADMINISTRATOR.md](ADMINISTRATOR.md), **Test administrator**.
- Turn on the second sign-in step on your account.
- Make a backup.

**Steps:**

1. In the Cloudflare dashboard open **Networking**, **Tunnels**, choose **Create a tunnel** and copy its token (the long string in the install command). Do not run that command.
2. Paste the token into the `secrets/tunnel_token` file. Put nothing else in it.
3. In this tunnel open **Routes**, **Add route**, **Published application**. Enter the public name, for example `movies.example.org`, and in **Service URL** type `http://web:8080`.
4. In the `.env` file enter your address and turn the tunnel on:

   ```
   FILMODEX_PUBLIC_URL=https://movies.example.org
   COMPOSE_PROFILES=tunnel
   ```

5. Start it:

   ```
   docker compose up -d --wait
   ```

6. Open your address in a browser, ideally on a phone without Wi-Fi.

If you see error 503, the `FILMODEX_PUBLIC_URL` line is missing or the address does not start with `https://`. For other errors, see `docker compose logs cloudflared`.

**Jellyfin plugins** can use this address too. Do not turn on extra Cloudflare sign-in or browser checks for it, because the plugin cannot pass them.

**Turning it off:** run `docker compose stop cloudflared`, then remove both lines from `.env` and run `docker compose up -d --wait`.

## The `secrets` folder

- Do not send it to anyone or put it on the Internet.
- Do not change the folder's permissions. The files are readable by everyone because the containers must read them, but only the owner can enter the folder.
- **`api_encryption_keys`:** without it every Jellyfin server must be connected again, and app codes and Google sign-in stop working. Recovery codes and passkeys still work.
- **`worker_encryption_key`:** without it you must enter the mail password and the TMDB, TVDB and MDBList keys again.
- **`db_superuser`:** do not delete it. This is the database administrator's password, set only at the first start.

To replace the password of one of the other database roles (example for `db_catalog`):

```
rm secrets/db_catalog
sh scripts/init-secrets.sh
docker compose up -d --force-recreate --wait
```
