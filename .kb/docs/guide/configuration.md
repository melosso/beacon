---
title: Configuration
description: "Beacon settings: sources, naming, core keys, host-based and port-based routing"
---

# Configuration

Use the configuration to connect Beacon to your database, set your keys and decide how traffic reaches Beacon. Beacon reads settings from environment variables, `.env` and `appsettings.json`.

## Sources

Set a value in more than one place, and the highest source wins:

1. Environment variables
2. `.env` in the binary folder, then `.env` in the working directory. Beacon skips a `.env` line if the variable is already set
3. .NET user secrets (Development)
4. `appsettings.{Environment}.json`
5. `appsettings.json`

Each setting accepts four names. Set more than one, and the lowest number applies. Empty values are ignored.

| Style | Example | Precedence |
|---|---|---|
| Canonical | `Beacon__SigningKey` | 1 |
| Prefixed screaming snake | `BEACON_SIGNING_KEY` | 2 |
| Screaming snake | `SIGNING_KEY` | 3 |
| Bare | `SigningKey` | 4 |

Beacon rejects unprefixed names that clash with a .NET host name (`URLS`, `PORT`, `HTTP_PORTS`, `HTTPS_PORTS`, `ASPNETCORE_*`, `DOTNET_*`). On hosts with such a clash, use a prefixed name.

> [!WARNING]
> Pick one name per setting. Beacon merges all sources first and then applies the name precedence. For instance, `SIGNING_KEY` in `.env` overrides `SigningKey` in `appsettings.json`.


## Core settings

| Variable | Purpose | Default |
|---|---|---|
| `DATABASE_PROVIDER` | `sqlite`, `sqlserver`, `postgres`, `mysql` | `sqlite` |
| `CONNECTION_STRING` | Database connection string | `Data Source=Beacon.db` |
| `SIGNING_KEY` | HMAC signing key (base64, 32 bytes) | Required |
| `ENCRYPTION_KEY` | AES-256 encryption key (base64, 32 bytes) | Required |
| `PEPPER` | Email hashing pepper | Required |
| `ADMIN_API_KEY` | API key for authenticated endpoints | Required |
| `TOKEN_EXPIRY_DAYS` | Default token validity in days | `30` |

In Production, Beacon encrypts the required keys and `CONNECTION_STRING` in `appsettings.json` at first start. Don't worry: values from environment variables or `.env` are never written to `appsettings.json`.

SQLite runs in WAL mode, so your database consists of three files: `Beacon.db`, `Beacon.db-wal` and `Beacon.db-shm`. Back up all three together, or use `sqlite3 Beacon.db ".backup copy.db"`.

Turn on database optimization (Settings > Maintenance > **Optimization**) to run `VACUUM` and `ANALYZE` on the schedule in `optimizationCron` (default `0 3 * * 0`, UTC). Make sure you have free disk space equal to the database size, as `VACUUM` needs it. Writes wait until `VACUUM` completes. Other providers maintain storage and statistics themselves.

## Host-based routing

Use host-based routing to separate public API and admin traffic by subdomain, behind a reverse proxy such as nginx, Traefik or Caddy.

| Variable | Purpose | Example |
|---|---|---|
| `API_HOSTS` | Hosts for the public API | `beacon-api.example.com` |
| `ADMIN_HOSTS` | Hosts for the admin panel | `beacon-admin.example.com` |
| `ALLOWED_ORIGINS` | Additional CORS origins. `API_HOSTS` and `ADMIN_HOSTS` add `https://` origins. Outside Development, plain-http origins require an entry | `https://app.example.com` |
| `TRUST_FORWARDED_HEADERS` | Trust `X-Forwarded-*` headers | `true` |
| `KNOWN_PROXIES` | Trusted proxy IPs or CIDRs. Defaults to private and loopback ranges | `10.0.0.0/8` |
| `RATE_LIMIT_PER_MINUTE` | Requests per client IP per minute. Sign-in and export endpoints keep a limit of 10. Default: `1500` | `6000` |
| `PUBLIC_URL` | Base URL of preference links, embed code and confirmation email links. Defaults to `https://` plus the first `API_HOSTS` entry | `https://beacon-api.example.com` |

## HTTPS

Serve the admin panel over HTTPS. The admin session cookie is `Secure`: browsers accept it on `http://localhost` and refuse it on a plain-HTTP LAN address. Plain HTTP also exposes passwords and API keys to the network.

1. Terminate TLS in a reverse proxy in front of `API_PORT` and `ADMIN_PORT`.
2. Set `PUBLIC_URL`, `API_HOSTS` and `ADMIN_HOSTS` to your public host names.
3. Set `TRUST_FORWARDED_HEADERS=true` and set `KNOWN_PROXIES` to the address of your proxy.
4. Block direct access to `API_PORT` and `ADMIN_PORT`. A trusted address sets the client IP that the rate limits use.

Beacon logs a warning at startup if `TRUST_FORWARDED_HEADERS` is on and `KNOWN_PROXIES` is empty. In Docker, your proxy connects from its container or network gateway address, not from `127.0.0.1`.

## Port-based routing

No `API_HOSTS` or `ADMIN_HOSTS` set? Beacon routes by port.

| Variable | Purpose | Default |
|---|---|---|
| `API_PORT` | Public API and OpenAPI docs | `5000` |
| `ADMIN_PORT` | Admin panel | `5001` |

## Other settings

| Variable | Purpose | Default |
|---|---|---|
| `USER_AUTHENTICATION` | `user`, `api` or `both`. Empty: `ADMIN_API_KEY` is the sole credential | `both` |
| `ENFORCE_HTTPS` | Redirect HTTP to HTTPS and send HSTS headers. Set if Beacon terminates TLS | `false` |
| `DISABLE_EMAIL_NOTIFICATIONS` | Disable all outgoing email. Not editable in the admin panel | `false` |
| `ALLOW_PRIVATE_NETWORK` | Allow sign-in providers and object storage on private, loopback or link-local addresses. Off: Beacon refuses to contact a provider or storage endpoint that resolves to such an address | `false` |

Beacon pauses email after 10 failed emails in a row and keeps the queue. Fix the email settings, then select **Resume sending** in the admin panel. Change the limit under Settings > Connections > **Error limit**; `0` never pauses.

## Admin sessions

An admin session is a signed cookie. Sign out, or close the browser, to end it.

| Sign-in | Cookie | Idle time limit | Maximum length |
|---|---|---|---|
| Default | Deleted when the browser closes | 1 hour | 8 hours |
| **Remember me** on | Kept on this device | 1 day | 30 days |

Good to know:

- The cookie name contains a hash of `SIGNING_KEY`. Two Beacon instances on one host name keep separate sessions.
- Outside Development, the cookie is `Secure` and uses the `__Host-` prefix. Serve the admin panel over HTTPS.
- A new `SIGNING_KEY` ends every session.

## Roles

Use roles to decide who can change how Beacon works. For instance, give your marketing team the `user` role: they look up subscribers and update consent, while settings stay with you.

| Role | Can do |
|---|---|
| `admin` | Everything, including settings, users, API keys, webhooks, workflow approvals, exports and bucket removal |
| `user` | Look up and update subscribers and consent, archive buckets, edit permissions and forms, and read the audit log |

Admin-only controls stay visible for a `user`, but disabled. Hover a control to see "Admins only". Change a role under Settings > Access, or with `accounts promote` and `accounts demote` (see [Command line](/guide/cli)).

## Object storage

Use object storage to keep uploaded logos and exports in an S3-compatible bucket, such as AWS S3, Cloudflare R2 or MinIO.

1. Open Settings > Connections > **Object storage**.
2. Select a provider and enter the bucket name, access key ID and secret access key.
3. For Cloudflare R2 and MinIO, enter the endpoint URL. For AWS S3, enter the region.
4. Enter the public URL that serves the files.
5. Select **Test connection**, then save.

The test uses your saved keys, so you don't need to enter them again. If the test fails, the message tells you what to fix: a missing field, an unknown bucket, a wrong key or region, or an endpoint that does not respond within 10 seconds.

Good to know:

- Storage on your own network needs `ALLOW_PRIVATE_NETWORK=true`.
- With object storage on, logo uploads accept PNG, JPEG, WebP and GIF.

## Data protection

Manage data protection in the admin panel (Settings > Maintenance and Settings > Connections). Beacon stores these values in the database.

| Setting | Behavior | Default |
|---|---|---|
| Data policies | Runs enabled policies on the schedule (`dataPolicyCron`) | on, daily at 00:00 UTC |
| Opted-out anonymisation | Wipes personal data from opted-out records older than `retentionPurgeDays` | on, 1095 days, approval required |
| Pending confirmation cleanup | Opts out and wipes unconfirmed opt-ins older than `pendingConfirmationPurgeDays` | on, 30 days, approval required |
| Erasure notices | Sends a deleted subscriber to the bucket webhook with every permission as opted out | on |
| Include email address | Adds the plaintext email to erasure notices. Off: the notice contains the Beacon ID (`{{emailHash}}`) | off |

Upgrading from a version before 1.9.0 with every policy off? Beacon reads that configuration with every policy on and approval required.

Good to know:

- Anonymisation keeps the email hash and status. An anonymised record stays opted out until the subscriber subscribes again.
- Beacon sends an erasure notice when you delete a record in the admin panel. Purges and bucket deletion send no erasure notice.
- Deleting a subscriber stores a suppression that contains the email hash. The subscriber checks as opted out in every bucket.
- Deleting a record in one bucket resets that bucket to the default: opted in. If the record is the last one of the email: Beacon stores a suppression. To opt an email out of every bucket, use **Suppress everywhere** or delete the subscriber. Keep `PEPPER` unchanged: a new pepper produces new hashes, and existing suppressions stop matching.
- Handling an access request? Export the subscriber with Contents set to Full copy.

## Run several instances

Beacon runs as one instance by default. To run several instances behind a load balancer, meet these rules:

| Rule | Reason |
|---|---|
| Use SQL Server, PostgreSQL or MySQL | SQLite allows one writer process |
| Share the `.core` volume between instances | It contains the encryption keys and the keys for preference page forms |
| Leave **Enable caching** off (Settings) | Each instance caches separately: an opt-out on one instance is not visible on another until the cache expires |
| Run `migrate` once before you start the new version | Schema changes apply once. See [Command line](/guide/cli) |
| Use the same `SIGNING_KEY` on every instance | Admin sessions are signed with it |
| Use sticky sessions for the admin port | Live updates in the admin panel come from the instance you are connected to |
| Divide `RateLimitPerMinute` by the instance count | Each instance counts requests separately |
| Skip duplicates with `webhook-id` in your webhook receiver | At startup, each instance sends pending deliveries again |

## What's next?

Before you expose your instance to the internet, double-check your settings. Then you're all set! Next, [set up your first bucket](/guide/buckets).