# Running and Deploying GlyphLedger

The whole application runs in Docker. One Compose file starts it locally; a small production overlay adds HTTPS and refuses to start without your own secrets.

- [What runs](#what-runs)
- [Run locally](#run-locally)
- [Deploy to a server](#deploy-to-a-server)
- [Configuration](#configuration)
- [Operations](#operations)
- [Before you make it public](#before-you-make-it-public)
- [Troubleshooting](#troubleshooting)

## What runs

```mermaid
flowchart LR
    Browser -->|"HTTPS :443 (production)"| Caddy
    Browser -.->|"HTTP :8080 (local)"| Web
    Caddy --> Web["web<br/>Nginx + React"]
    Web -->|"/api, /hubs"| Api["core-api<br/>.NET 10"]
    Api --> Ai["ai-engine<br/>FastAPI"]
    Api --> Db[("postgres")]
```

| Service | Role | Internal port | Persistent volume |
| --- | --- | --- | --- |
| `web` | Serves the React app, proxies `/api` and `/hubs` (WebSockets) | 80 | none |
| `core-api` | Accounts, folders, documents, edit locks, exports | 8080 | `docstorage`: uploaded files and page images, unless they go to [object storage](#object-storage) |
| `ai-engine` | OCR, face detection, classification, retraining | 8000 | `aimodels`: trained models and confirmed samples |
| `postgres` | Users, folders, documents, recognized text | 5432 | `pgdata` |
| `caddy` | HTTPS certificates and reverse proxy (production only) | 80, 443 | `caddydata`: certificates |

Only `web` (locally) or `caddy` (in production) is reachable from outside. The other services talk over the private Compose network.

## Run locally

You need Docker with Compose, and nothing else.

```bash
docker compose up -d --build --wait
```

Open <http://localhost:8080> and click **Open the demo account**. If port 8080 is taken, set `WEB_PORT=9090` in `.env`.

```bash
docker compose down      # stop, keep data
docker compose down -v   # stop and permanently delete all data
```

## Deploy to a server

You need a Linux server (4 GB RAM recommended, since images are built on it), Docker with Compose 2.24 or newer, a domain, and ports 80 and 443 open.

1. **Point the domain at the server** with a DNS `A` record. Caddy cannot get a certificate until it resolves.

2. **Get the code** (add `-b <branch>` if the release is not on the default branch):

   ```bash
   git clone https://github.com/bokunda/glyphledger.git glyphledger
   cd glyphledger
   ```

3. **Create `.env`** with your domain and fresh secrets:

   ```bash
   cp .env.example .env
   sed -i "s|^DOMAIN=.*|DOMAIN=your.domain.com|" .env
   sed -i "s|^JWT_SIGNING_KEY=.*|JWT_SIGNING_KEY=$(openssl rand -hex 32)|" .env
   sed -i "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=$(openssl rand -hex 24)|" .env
   chmod 600 .env
   ```

4. **Start it:**

   ```bash
   docker compose up -d --build --wait
   ```

   `COMPOSE_FILE` in `.env` includes the production overlay, so every later `docker compose` command works without `-f` flags.

5. **Check it:** `docker compose ps` should list five running services, and `https://your.domain.com` should show the sign-in page.

### Automatic deployment

Every push to `master` that passes CI is deployed to glyphledger.bitcrafta.com by the `deploy` job in `.github/workflows/ci.yml`. The images are built on the server, and the running version is replaced only after the build succeeds. In a fork, change the repository, host and host key in that job.

GitHub's SSH key can do one thing on the server: run [`scripts/server-deploy.sh`](../scripts/server-deploy.sh) for a commit that is already on `master`. To set it up:

1. Install the script as root. Repeat this when the script changes; deployments do not update it:

   ```bash
   install -m 755 scripts/server-deploy.sh /usr/local/bin/glyphledger-deploy
   ```

2. Create a key pair for GitHub, and put its public half in `/root/.ssh/authorized_keys` on one line, after `command="/usr/local/bin/glyphledger-deploy",restrict`.

3. In the GitHub repository, create the environment `production`, limit it to the `master` branch, and add these environment secrets:

   | Secret | Value |
   | --- | --- |
   | `DEPLOY_SSH_KEY` | The private half of that key |
   | `S3_ACCESS_KEY`, `S3_SECRET_KEY` | Optional: turn on [object storage](#object-storage), once `S3_ENDPOINT`, `S3_REGION` and `S3_BUCKET` are in `.env` |

The first deployment with S3 keys saves a copy of the database and files in `/var/backups/glyphledger`. Details of each deployment are in `/var/log/glyphledger-deploy.log` on the server, because GitHub's logs are public.

### Managed container platforms

On Render, Railway, Fly.io and similar, create the services separately instead of using Compose:

- `ai-engine`: build `services/ai-engine`, private, port 8000, disk at `/app/data/models`.
- `core-api`: build `services/core-api/Dockerfile` with the **repository root** as context, private, port 8080, disk at `/app/storage`, and the `core-api` variables below.
- `web`: build `web`, public, port 80. Change `core-api:8080` in `web/nginx.conf` to the platform's internal host name.
- A managed PostgreSQL 16 database.

Run exactly one instance of `core-api` and `ai-engine`: edit locks live in memory and files on a local disk.

## Configuration

Set in `.env`:

| Variable | Default | Purpose |
| --- | --- | --- |
| `COMPOSE_FILE` | base file only | Includes the production overlay |
| `DOMAIN` | required in production | Host name Caddy serves and gets a certificate for |
| `JWT_SIGNING_KEY` | public dev value; required in production | Signs access tokens, at least 32 characters. Changing it invalidates issued access tokens |
| `POSTGRES_PASSWORD` | public dev value; required in production | Applied only when `pgdata` is first created |
| `POSTGRES_DB`, `POSTGRES_USER` | `glyphledger` | Database name and user |
| `DEMO_SEED_ENABLED` | `true` | Production overlay only: creates the demo account and samples when there are no users yet |
| `DEMO_RESET_HOURS` | `24` | Production overlay only: how often the demo account goes back to its starting state. `0` turns it off |
| `STORAGE_PROVIDER` | `Local` | `S3` keeps uploaded files in a bucket, see [Object storage](#object-storage) |
| `S3_ENDPOINT`, `S3_REGION`, `S3_BUCKET`, `S3_ACCESS_KEY`, `S3_SECRET_KEY` | none | All required when `STORAGE_PROVIDER` is `S3` |
| `WEB_PORT` | `8080` | Local only: published port |

Compose passes these on to the containers. Outside Compose, set the `core-api` variables directly: `Database__Provider=Postgres`, `Database__ConnectionString`, `AiEngine__BaseUrl`, `Jwt__SigningKey`, `Storage__RootPath`, `Storage__Provider`, `Storage__S3__Endpoint` (and `Region`, `Bucket`, `AccessKey`, `SecretKey`), `DemoSeed__Enabled`, `DemoSeed__ResetHours`.

Request limits can be changed on `core-api` with `RateLimits__<name>`:

| Name | Default | Counted per |
| --- | --- | --- |
| `Login` | 10 a minute | address |
| `Register` | 10 an hour | address |
| `Upload` (also "Read again") | 60 in 10 minutes | account |
| `Retrain` | 5 in 10 minutes | account |
| `Sharing` | 20 in 10 minutes | account |

The address limits count by the address that connects to nginx, and ignore any `X-Forwarded-For` a visitor sends. The production overlay sets `VISITOR_ADDRESS` on `web` so that nginx uses the header Caddy writes instead. Behind another proxy, set it to `$http_x_forwarded_for` as well, and make sure that proxy overwrites the header and is the only way to reach nginx; without it, all visitors share one limit.

Search engines may index only the landing page at `/`; the app's own pages are marked `noindex`. Its canonical link, link preview, `robots.txt` and `sitemap.xml` use the host name of the request, so a proxy in front has to pass on `Host` and `X-Forwarded-Proto`.

### Object storage

Uploaded files and page images can live in a bucket on any S3-compatible service instead of the server's disk. For Hetzner Object Storage:

1. In the Hetzner Console, create a **private** bucket and S3 credentials for it.
2. Add to `.env`:

   ```bash
   STORAGE_PROVIDER=S3
   S3_ENDPOINT=https://fsn1.your-objectstorage.com
   S3_REGION=fsn1
   S3_BUCKET=<bucket name>
   S3_ACCESS_KEY=<access key>
   S3_SECRET_KEY=<secret key>
   ```

3. Run `docker compose up -d --wait`.

The first start moves the files of existing documents from the `docstorage` volume to the bucket and then deletes them from the volume. Back up first: switching back to `Local` does not bring them back. Visitors never reach the bucket; `core-api` checks access and passes the files on.

## Operations

**Logs and status**

```bash
docker compose ps
docker compose logs -f --tail 100 core-api ai-engine
```

**Back up** the database, uploaded files and trained models. Pausing `web` keeps the three consistent:

```bash
mkdir -p backup
docker compose stop web
docker compose exec -T postgres sh -c 'pg_dump --clean --if-exists -U "$POSTGRES_USER" "$POSTGRES_DB"' > backup/db.sql
docker compose exec -T core-api tar -C /app -czf - storage > backup/storage.tgz
docker compose exec -T ai-engine tar -C /app/data -czf - models > backup/models.tgz
docker compose start web
```

Copy `backup/` and `.env` off the server. With object storage, `storage.tgz` holds no documents: copy the bucket as well, or use the [daily backup](#daily-backup).

**Restore** into a running stack. This replaces the current database contents:

```bash
docker compose stop web core-api
docker compose exec -T postgres sh -c 'psql -q -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" "$POSTGRES_DB"' < backup/db.sql
docker compose run --rm --no-deps -T --entrypoint tar core-api -C /app -xzf - < backup/storage.tgz
docker compose exec -T ai-engine tar -C /app/data -xzf - < backup/models.tgz
docker compose restart ai-engine
docker compose up -d --wait
```

**Update**

```bash
git pull
docker compose up -d --build --wait
```

Back up first. `core-api` applies database migrations when it starts, including on databases created before migrations existed. An older version does not run on a migrated database, so going back means restoring the backup.

Folders used to be visible to everyone. After the update each one belongs to the account that created it, which can share it again from the Documents page.

**Change the schema** (for developers): after editing the entities, build and add the migration for both providers from `services/core-api/src/GlyphLedger.Infrastructure`:

```bash
dotnet ef migrations add <Name> -c SqliteGlyphLedgerDbContext -o Persistence/Migrations/Sqlite
dotnet ef migrations add <Name> -c PostgresGlyphLedgerDbContext -o Persistence/Migrations/Postgres
```

### Daily backup

With [object storage](#object-storage) on, [`scripts/server-backup.sh`](../scripts/server-backup.sh) copies the database, the trained models and the bucket to another machine over SFTP, for example a Hetzner Storage Box. It keeps 30 days of database copies and of files deleted from the bucket, plus 7 days of database copies on the server.

1. On the Storage Box, create a subaccount with its own base directory, SSH on and read-only off.
2. On the server, as root, install the script. Repeat this when it changes; deployments do not update it:

   ```bash
   install -m 755 scripts/server-backup.sh /usr/local/bin/glyphledger-backup
   ```

3. Create a key, install it on the subaccount (this asks for its password), and save the host key after comparing it with the one Hetzner publishes:

   ```bash
   ssh-keygen -t ed25519 -N '' -C glyphledger-backup -f /root/.ssh/glyphledger-backup
   ssh -p 23 <user>@<host> install-ssh-key < /root/.ssh/glyphledger-backup.pub
   ssh-keyscan -p 23 -t ed25519 <host> > /root/.ssh/glyphledger-backup-known-hosts
   ```

4. Add `BACKUP_SFTP_HOST` and `BACKUP_SFTP_USER` to `.env` (and `BACKUP_SFTP_PORT` if it is not 23), then run `glyphledger-backup` once.
5. Schedule it in `/etc/cron.d/glyphledger-backup`:

   ```
   30 1 * * * root /usr/local/bin/glyphledger-backup >> /var/log/glyphledger-backup.log 2>&1
   ```

Each run ends with `Backup ok` or `BACKUP FAILED` in the log. Nothing sends an alert, so look at it from time to time.

**Restore** with `daily/<time>/` downloaded to the current directory. This replaces the current database contents:

```bash
docker compose stop web core-api
docker compose exec -T postgres sh -c 'pg_restore --clean --if-exists --no-owner -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < db.dump
docker compose exec -T ai-engine tar -C /app/data -xzf - < models.tgz
docker compose restart ai-engine
docker compose up -d --wait
```

Copy missing files from `files/`, or from `deleted/` if they were removed since, back to the same paths in the bucket.

## Before you make it public

- **The demo account is public.** Its password is in this repository, so any visitor can see, edit and delete what is in it until the next reset. The reset deletes everything in that account and what it taught the model. Other accounts see only their own folders and those shared with them. To run without a demo, set `DEMO_SEED_ENABLED=false` before the first start.
- **Anyone can register.** Rate limits slow down password guessing and upload floods, but documents are read one at a time, so many uploads mean a longer wait for everyone. All accounts also share one classification model. For private use, put the site behind access control such as Cloudflare Access or a VPN.
- **Do not upload real identity documents** to an instance other people can reach.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `Set JWT_SIGNING_KEY in .env` (or another variable) | The production overlay requires it. Fill it in and start again |
| Certificate error in the browser | DNS does not point here yet, or port 80/443 is closed. See `docker compose logs caddy` |
| `core-api` fails with `password authentication failed` | `POSTGRES_PASSWORD` changed after the volume was created. Restore the old value or change it in PostgreSQL with `ALTER USER` |
| "Open the demo account" fails | Demo data was disabled on the first start, so the account does not exist |
| Build stops with exit code 137 | The server ran out of memory. Add swap or RAM |
