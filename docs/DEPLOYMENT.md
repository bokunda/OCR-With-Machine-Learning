# Running and Deploying DocuMind Studio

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
    Web -->|"/api, /hubs"| Api["core-api<br/>.NET 9"]
    Api --> Ai["ai-engine<br/>FastAPI"]
    Api --> Db[("postgres")]
```

| Service | Role | Internal port | Persistent volume |
| --- | --- | --- | --- |
| `web` | Serves the React app, proxies `/api` and `/hubs` (WebSockets) | 80 | none |
| `core-api` | Accounts, folders, documents, edit locks, exports | 8080 | `docstorage`: uploaded files and page images |
| `ai-engine` | OCR, face detection, classification, retraining | 8000 | `aimodels`: trained models and confirmed samples |
| `postgres` | Users, folders, documents, recognized text | 5432 | `pgdata` |
| `caddy` | HTTPS certificates and reverse proxy (production only) | 80, 443 | `caddydata`: certificates |

Only `web` (locally) or `caddy` (in production) is reachable from outside. The other services talk over the private Compose network.

## Run locally

You need Docker with Compose, and nothing else.

```bash
docker compose up -d --build --wait
```

Open <http://localhost:8080> and click **Continue with 1-Click Demo Account**. If port 8080 is taken, set `WEB_PORT=9090` in `.env`.

```bash
docker compose down      # stop, keep data
docker compose down -v   # stop and permanently delete all data
```

## Deploy to a server

You need a Linux server (4 GB RAM recommended, since images are built on it), Docker with Compose 2.24 or newer, a domain, and ports 80 and 443 open.

1. **Point the domain at the server** with a DNS `A` record. Caddy cannot get a certificate until it resolves.

2. **Get the code** (add `-b <branch>` if the release is not on the default branch):

   ```bash
   git clone https://github.com/bokunda/OCR-With-Machine-Learning.git documind
   cd documind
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
| `POSTGRES_DB`, `POSTGRES_USER` | `documind` | Database name and user |
| `DEMO_SEED_ENABLED` | `true` | Production overlay only: creates the demo account and samples when there are no users yet |
| `WEB_PORT` | `8080` | Local only: published port |

Compose passes these on to the containers. Outside Compose, set the `core-api` variables directly: `Database__Provider=Postgres`, `Database__ConnectionString`, `AiEngine__BaseUrl`, `Jwt__SigningKey`, `Storage__RootPath`, `DemoSeed__Enabled`.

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

Copy `backup/` and `.env` off the server.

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

Back up first. The database schema is created on first start but **not migrated** afterwards: a release that changes the entity classes needs a manual schema change or a fresh database.

## Before you make it public

- **The demo account is public.** Its password is in this repository, and folders are shared by all users, so any visitor can see, edit and delete documents. For a public demo that may be fine; for real documents set `DEMO_SEED_ENABLED=false` before the first start.
- **Anyone can register**, and nothing limits login attempts or uploads. OCR is CPU-heavy, so a few busy visitors can saturate a small server. For private use, put the site behind access control such as Cloudflare Access or a VPN.
- **Do not upload real identity documents** to an instance other people can reach.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `Set JWT_SIGNING_KEY in .env` (or another variable) | The production overlay requires it. Fill it in and start again |
| Certificate error in the browser | DNS does not point here yet, or port 80/443 is closed. See `docker compose logs caddy` |
| `core-api` fails with `password authentication failed` | `POSTGRES_PASSWORD` changed after the volume was created. Restore the old value or change it in PostgreSQL with `ALTER USER` |
| "Continue with 1-Click Demo Account" fails | Demo data was disabled on the first start, so the account does not exist |
| Build stops with exit code 137 | The server ran out of memory. Add swap or RAM |
