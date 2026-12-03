# Installing Tome Foundry on TrueNAS SCALE

These steps apply to TrueNAS SCALE 24.10 (Electric Eel) and later, where apps run on Docker Compose. Requirements:

- An x86-64 system. SQL Server has no ARM build, so ARM devices can't run TomeFoundry.
- 4 GB of free RAM is recommended; SQL Server needs at least 2 GB.

There are two ways to install: with the installer script, or by hand.

## Option A: installer script (recommended)

1. Copy the release archive `tomefoundry-docker-<version>.tar.gz` to the NAS and extract it.
2. In **System > Shell**, or over SSH as root, run:
   ```sh
   cd tomefoundry-docker-<version>
   sudo ./deploy/linux/install.sh
   ```
   The script:
   - detects TrueNAS and suggests `/mnt/<pool>/apps/tomefoundry`;
   - creates the folders with the right ownership;
   - generates a strong SQL Server password;
   - writes a completed YAML file to `<data root>/tomefoundry-truenas.yaml` (readable by root only).
3. Open **Apps > Discover Apps > ⋮ > Install via YAML**, name the app `tomefoundry`, paste the contents of that file, and save.

   Alternatively, run `install.sh --truenas-api` to create the app through the TrueNAS middleware (`midclt call app.create`). This option is experimental: check it against your TrueNAS version, and fall back to pasting the YAML if it fails.

## Option B: by hand

1. Create a dataset, e.g. `tank/apps/tomefoundry`, and inside it the folders `mssql`, `media`, `index`, `keys` and `backups`.
2. Set ownership from the shell:
   ```sh
   cd /mnt/tank/apps/tomefoundry
   chown -R 10001:0 mssql
   chown -R 1654:1654 media index keys backups
   chmod 700 keys
   ```
3. Copy `tomefoundry.yaml` and replace every `CHANGE_ME_*` value. The SQL password appears twice, and both copies must match. The password needs at least 8 characters including upper case, lower case and digits. Use only letters, digits and `- _ . @ % +`.
4. Paste the result into **Install via YAML**.

## After installing

- Open `http://<nas-address>:<port>` (8080 by default).
- **Image file share:** the `media` folder can also be shared over SMB or NFS from **Shares**, so writers can browse cover art and images on the network.
  - Treat the share as read-only, or point it at a copy. Tome Foundry tracks every file in its database.
  - Don't share or replicate `index` over the network. The search index must stay on local disk.
- **Backups:** run `deploy/linux/backup.sh --data-root /mnt/tank/apps/tomefoundry`, or snapshot the dataset with TrueNAS periodic snapshots. A snapshot taken while SQL Server is running is crash-consistent; `backup.sh` produces a proper SQL backup.
- **Upgrades:** edit the app (**Apps > tomefoundry > Edit**), change the version in the `image:` line, and save. Database migrations run automatically when the new version starts. Take a backup first.
- **HTTPS:** remove the `#HTTPS# ` prefix from the Caddy block and set your domain, or put Tome Foundry behind an existing reverse proxy. Don't expose plain HTTP to the internet.
