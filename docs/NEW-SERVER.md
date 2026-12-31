# A new computer for the portal, step by step

From an empty disk to a working portal on a separate computer with Debian 13. Jellyfin can run on another machine, for example in TrueNAS.

*Wersja polska: [pl/NOWY-SERWER.md](pl/NOWY-SERWER.md). Messages from the scripts are in Polish.*

It takes an hour or two, most of it waiting. You need:

- a computer with at least 4 GB of memory and an SSD (64 GB is enough for about 10,000 titles),
- a USB stick, and a monitor and keyboard during the installation,
- a second computer in the same network, on which you will type the commands,
- a domain managed by Cloudflare, because without an `https://` address the plugin cannot connect from another machine.

In the examples the new computer has the address `192.168.1.30`, TrueNAS has `192.168.1.20`, and your account is called `jan`. Type your own.

## 1. Debian

1. At https://www.debian.org/distrib/netinst, under **Small CDs or USB sticks**, choose **amd64** and write the downloaded file to the USB stick.
2. Start the new computer from the USB stick and go through the installation. **The whole disk will be erased.** Three screens matter:
   - **Administrator (root) password: leave it empty.** Your account then gets the `sudo` command.
   - **Partitioning:** the whole disk, everything in one partition.
   - **Software selection:** tick only **SSH server** and **standard system utilities**. Untick the desktop environment.
3. In your router, give this computer a fixed address. **Do not open any ports in the router.** The tunnel does not need them.
4. If the BIOS has such an option, make the computer turn on when power returns.

From now on you do not need the monitor. On the second computer open a terminal (in Windows: PowerShell) and sign in:

```
ssh jan@192.168.1.30
```

Type all further commands in this window, unless the text says otherwise. Update the system and install the programs you need:

```
sudo apt update
sudo apt full-upgrade
sudo apt install git curl ca-certificates nfs-common
```

Check the clock. The output of `timedatectl` should say `System clock synchronized: yes`. The portal rejects data from the plugin when the clocks of the two machines differ by more than 5 minutes.

## 2. Docker

Use Docker's official repository, because the version in Debian is older. Paste the whole block:

```
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc
sudo tee /etc/apt/sources.list.d/docker.sources <<EOF
Types: deb
URIs: https://download.docker.com/linux/debian
Suites: $(. /etc/os-release && echo "$VERSION_CODENAME")
Components: stable
Architectures: $(dpkg --print-architecture)
Signed-By: /etc/apt/keyrings/docker.asc
EOF
sudo apt update
sudo apt install docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
```

Let your account use Docker. **From then on this account has full control of the computer**, like an administrator:

```
sudo usermod -aG docker $USER
exit
```

Sign in again with `ssh` and check. The first command should show version 2 or higher, the second one `Hello from Docker!`:

```
docker compose version
docker run --rm hello-world
```

Docker starts together with the computer.

**The `ufw` firewall does not protect ports opened by Docker.** The portal opens its port only for this computer, so there is nothing to do. Remember this with other programs in Docker.

## 3. Downloading Filmodex

```
sudo mkdir -p /opt/filmodex-portal
sudo chown $USER: /opt/filmodex-portal
git clone https://github.com/0jarek/filmodex-portal.git /opt/filmodex-portal
cd /opt/filmodex-portal
```

## 4. A place for backups in TrueNAS

You can also do this later. **Do not put it off for long**, because backups on the same disk do not protect you when that disk fails.

**In TrueNAS:**

1. Create a separate dataset, for example `filmodex-backup`. Do not share the whole pool.
2. Open **Shares**, choose **Add** next to **Unix (NFS) Shares** and pick this dataset.
3. In **Hosts** type the address of the new computer, `192.168.1.30`. An empty field lets everyone in.
4. In **Advanced Options** set **Mapall User** and **Mapall Group** to the account that owns the dataset and can write to it.
5. In **System**, **Services** turn on **NFS** and its automatic start.

The names come from the TrueNAS documentation and may differ slightly in your version.

**On the new computer** open `sudo nano /etc/fstab` and add one line at the end (address and path from TrueNAS):

```
192.168.1.20:/mnt/pool/filmodex-backup  /mnt/kopie  nfs  nofail,_netdev,softerr,timeo=100,retrans=3  0  0
```

Save (Ctrl+O, Enter, Ctrl+X) and check that you can write there:

```
sudo mkdir -p /mnt/kopie
sudo systemctl daemon-reload
sudo mount /mnt/kopie
touch /mnt/kopie/test && rm /mnt/kopie/test && echo works
```

`Permission denied` means that point 4 or the permissions of the dataset need fixing in TrueNAS.

Finally, tell the portal about this folder. In `/opt/filmodex-portal` create a file with `nano .env`:

```
FILMODEX_BACKUP_DIR=/mnt/kopie
FILMODEX_BACKUP_USER=1000:1000
```

The commands `id -u` and `id -g` show the numbers for the second line.

**When TrueNAS disappears during a backup**, for example because it restarts, the portal keeps working and the backup ends with an error after the share returns. If the share does not return, the portal stops the backup after 10 minutes without progress and shows a warning in the panel.

**Pictures** (covers, photos) are on the disk of this computer by default and are included in backups. You can also keep them in TrueNAS, through NFS or S3. See [INSTALLATION.md](INSTALLATION.md#where-the-portal-keeps-pictures). The portal then reads them over the network, and TrueNAS must be running for them to be visible.

## 5. First start

```
cd /opt/filmodex-portal
sh scripts/init-secrets.sh
docker compose up -d --wait
```

The first start takes a few minutes, because Docker downloads the images. **Moving the portal from an old computer?** Instead of this step follow **Restoring a backup**, **On a new computer** in [INSTALLATION.md](INSTALLATION.md#restoring-a-backup).

For now the portal answers only on the new computer itself. To see it on yours, open a new terminal window **on the second computer** and leave it open:

```
ssh -L 8090:localhost:8090 jan@192.168.1.30
```

Now http://localhost:8090 works in a browser on the second computer.

1. Create the main administrator account. `cat secrets/setup_code` shows the code you need.
2. Turn on the second sign-in step on your account page.
3. Copy the files `secrets/api_encryption_keys`, `secrets/worker_encryption_key` and `.env` off this computer, ideally to a password manager. **Without the first two you cannot restore any backup.**
4. In **Settings**, **Backups** confirm the folder, choose **Make a backup now**, wait for the **Checked** state and turn on the schedule.

## 6. Cloudflare Tunnel

1. In the Cloudflare dashboard open **Networking**, **Tunnels** and choose **Create a tunnel**. Type a name and confirm.
2. Cloudflare shows an install command. **Do not run it.** Copy only the token from it, which is the long string.
3. Paste the token into a file with `nano secrets/tunnel_token`. Put nothing else in it.
4. Add your address to `.env`:

   ```
   FILMODEX_PUBLIC_URL=https://movies.example.org
   COMPOSE_PROFILES=tunnel
   ```

5. Start it: `docker compose up -d --wait`
6. In Cloudflare open this tunnel, then **Routes**, **Add route**, **Published application**. Choose the domain and the name, and in **Service URL** type `http://web:8080`.
7. Open your address on a phone without Wi-Fi.

The tunnel reaches Cloudflare through port 7844. If your network blocks outgoing traffic, let it through. Do not turn on extra sign-in or browser checks for this address, because the plugin cannot pass them. For errors see [INSTALLATION.md](INSTALLATION.md#making-it-available-through-cloudflare-tunnel).

## 7. Jellyfin

Install the plugin as described in its [manual](https://github.com/0jarek/filmodex-plugin#readme) and give it the `https://` address.

### A large library: what to expect

A trial on made-up data: 9,000 movies and 1,000 series with 40 episodes each. Your times will differ, because they depend on the computer and the connection.

| Stage | How long it took |
|---|---|
| List of movies and episodes in the catalogue | 1 minute |
| Covers | 42 minutes, longer when Jellyfin sends them over a slow connection |
| TMDB data for the whole catalogue | at least 1.5–2 hours (calculated from the rate limit, in the **Normal** mode) |
| Disk space | database 0.35 GB and pictures 1 GB |
| First backup | 20 seconds to a disk, 45 seconds over NFS; 1 GB |
| Each next one | 10 seconds, 35 MB and new pictures |

When you approve a large server, the portal asks how fast to fetch data from TMDB. The modes are described in [ADMINISTRATOR.md](ADMINISTRATOR.md).

You can use the portal from the start. Titles without TMDB data show what Jellyfin sent.

## 8. Dockge, if you want a panel for containers

The portal does not need it. Dockge shows the state and logs of containers in a browser.

**Warning: whoever gets into Dockge has full control of all containers and of the whole computer.** Use it only in your home network, with a strong password, and never add it to the Cloudflare tunnel.

```
sudo mkdir -p /opt/stacks /opt/dockge
sudo chown $USER: /opt/stacks /opt/dockge
cd /opt/dockge
curl https://raw.githubusercontent.com/louislam/dockge/master/compose.yaml --output compose.yaml
nano compose.yaml
```

In the file change the line `- 5001:5001` to this computer's address at home:

```
      - 192.168.1.30:5001:5001
```

Start it and create an account **right away**, because the first person to open this page becomes the administrator:

```
docker compose up -d
```

The panel is at http://192.168.1.30:5001. **Always install and update Filmodex with the commands from this manual**, because an update also changes files next to `compose.yaml`.

## 9. Updating

**Filmodex.** First a backup, then the new version:

```
cd /opt/filmodex-portal
sh scripts/backup.sh
git describe --tags
git pull
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Write down the version shown by `git describe`. This is the version you can return to. If the new one does not work, type that version and the name of the backup shown by `backup.sh`:

```
git checkout v0.10.0-beta
docker compose pull
sh scripts/restore.sh /mnt/kopie/filmodex-20261226-030000
```

Changes made in the portal after that backup are lost. Before the next update run `git checkout main`. Cleaning up after an update is described in [INSTALLATION.md](INSTALLATION.md#disk-space-after-an-update).

**Debian and Docker**, for example once a month. The portal is unavailable for a moment and comes back by itself:

```
sudo apt update
sudo apt full-upgrade
sudo reboot
```

After the restart look at **Backups** in the portal. If the folder is unavailable although TrueNAS works, the computer mounted the share after Docker had started:

```
sudo mount -a
cd /opt/filmodex-portal
docker compose up -d --force-recreate --wait backup
```

## What has not been checked

Checked in a container with Debian 13: the commands that install Docker and the creation of keys. On a local NFS share in a container: a backup from the panel with the Mapall setting, and losing and regaining the share during a backup, and also pictures on that share. On two S3 servers in containers: moving pictures, and on one of them also a backup and a restore.

**Not checked:**

- installing Debian on a real computer, or restarting it,
- a share or S3 from a real TrueNAS and the line in `/etc/fstab`,
- a real Cloudflare Tunnel and the plugin connecting through it,
- Dockge together with Filmodex.
