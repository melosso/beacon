![Beacon](.identity/banner.webp)

<p align="center">
  <a href="LICENSE"><img src="https://shieldcn.dev/badge/license-EUPL--1.2-003399.svg?logo=europeanunion&logoColor=fff&variant=branded" alt="License: EUPL-1.2"></a>
  <a href="https://github.com/melosso/beacon/commits/main"><img src="https://shieldcn.dev/github/last-commit/melosso/beacon.svg?label=last%20commit&variant=branded" alt="Last commit"></a>
  <a href="https://github.com/melosso/beacon/releases/latest"><img src="https://shieldcn.dev/github/release/melosso/beacon.svg?label=release&variant=branded" alt="Latest release"></a>
  <a href="https://github.com/melosso/beacon/stargazers"><img src="https://shieldcn.dev/github/stars/melosso/beacon.svg?label=stars&variant=branded" alt="GitHub stars"></a>
</p>

Beacon is a lightweight service for email consent and opt-out management.

- Documentation: [Github Pages](https://melosso.github.io/beacon)
- Deploy: [Install Beacon](#getting-started)

Store your consent and communication preferences independently of any CRM, ERP, and marketing automation tools. Beacon generates signed, expiring opt-out links, validates them, and exposes consent status through a REST API.

## What is Beacon?

Beacon serves as a **single source of truth** for consent and communication preferences, decoupling user choices from your sending tools. Permissions are grouped in **Buckets** (for example, newsletters or campaigns). Recipients manage preferences through signed, embeddable links.

#### **How it works**
- Generates cryptographically signed opt-out URLs.
- Validates opt-out links by signature. The preference page shows the stored consent.
- Requires no consent logic in sending systems.

#### **Key features**

- Databases: **SQLite, SQL Server, PostgreSQL** and **MySQL**
- Admin panel for consent buckets and records
- Optional double opt-in confirmation
- Form builder for submission forms
- Signed webhooks for consent and bucket changes
- Granular permissions, encrypted data, hashed email addresses and rate limiting

## Getting Started

Beacon runs as a container, a Linux package or a Windows service. Releases support x64 and arm64.

### Docker Compose (Recommended)

Generate the keys. Docker Compose reads `.env` at startup:

```bash
# Create the .env file
if [ -f .env ]; then echo ".env already exists. Aborting."; else ADMIN_KEY=$(openssl rand -base64 48 | tr -d '\n'); printf "SIGNING_KEY=%s\nENCRYPTION_KEY=%s\nPEPPER=%s\nADMIN_API_KEY=%s\nCONNECTION_STRING=Data Source=/app/data/Beacon.db\nPUBLIC_URL=http://localhost:5000\n" "$(openssl rand -base64 32)" "$(openssl rand -base64 32)" "$(openssl rand -base64 32)" "$ADMIN_KEY" > .env && chmod 600 .env && echo "Your API key is: $ADMIN_KEY"; fi
```

Create `docker-compose.yml`:

```yaml
services:
  beacon:
    image: ghcr.io/melosso/beacon:latest
    ports:
      - "5000:5000"  # Public API
      - "5001:5001"  # Admin panel
    volumes:
      - beacon_data:/app/data    # Database storage
      - beacon_core:/app/.core   # Encryption keys
    env_file: .env
    restart: unless-stopped

volumes:
  beacon_data:
  beacon_core:
```

Start the container:

```bash
docker compose up -d
```

Sign-in from another machine requires HTTPS. Set up [HTTPS](#https) before you open the admin panel.

### Linux

Download the `.deb` or `.rpm` package from [Releases](https://github.com/melosso/beacon/releases). The package includes the .NET runtime and generates the keys.

```bash
sudo apt install ./beacon_<version>_amd64.deb        # Debian, Ubuntu
sudo dnf install ./beacon-<version>-1.x86_64.rpm     # RHEL, Fedora

sudo grep ADMIN_API_KEY /opt/beacon/.env
sudo systemctl enable --now beacon
```

Sign-in from another machine requires HTTPS. Set up [HTTPS](#https) before you open the admin panel.

### Windows Server

1. Download `Beacon-<tag>-win-x64.zip` from [Releases](https://github.com/melosso/beacon/releases) and extract it.
2. Install the ASP.NET Core 11 runtime:

```powershell
winget install --id Microsoft.DotNet.AspNetCore.11 -e
```

3. Generate the keys in the Beacon folder:

```powershell
if (Test-Path .env) { throw ".env already exists" }
function New-Key { $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b) }
$adminKey = New-Key
"SIGNING_KEY=$(New-Key)", "ENCRYPTION_KEY=$(New-Key)", "PEPPER=$(New-Key)", "ADMIN_API_KEY=$adminKey", "PUBLIC_URL=http://localhost:5000" | Set-Content .env
Write-Host "Your API key is: $adminKey"
```

4. Install and start the service as Administrator:

```powershell
.\Beacon.bat install
.\Beacon.bat start
```

Sign-in from another machine requires HTTPS. Set up [HTTPS](#https) before you open the admin panel.

### HTTPS

The admin session cookie is `Secure`. Browsers accept the cookie on `http://localhost` and refuse it on a plain-HTTP LAN address. Plain HTTP also exposes passwords and API keys to the network.

Serve both ports through a reverse proxy that terminates TLS, then add to `.env`:

```bash
PUBLIC_URL=https://beacon-api.example.com
API_HOSTS=beacon-api.example.com
ADMIN_HOSTS=beacon-admin.example.com
TRUST_FORWARDED_HEADERS=true
KNOWN_PROXIES=<address of your proxy>
```

Block direct access to ports `5000` and `5001` while `TRUST_FORWARDED_HEADERS` is on: a trusted address sets the client IP that the rate limits use.

### Sign in

Open the admin panel at **http://localhost:5001** and sign in with your `ADMIN_API_KEY`. The public API and preference pages use **http://localhost:5000**.

Store the API key in a secret store: it grants full access to the API and the admin panel. Keep port `5001` on a private network.

See the [Configuration guide](https://melosso.github.io/beacon/guide/configuration) for host names, HTTPS and other production settings.

## How to Use

The REST API stores permissions for an email address in a bucket. The API is not customizable. A token request creates the permission state and returns a signed token. The token contains the encrypted consent data. Opt-out link validation checks the signature without a database lookup:

```bash
https://beacon.acme-corporation.com/u/v2.kT9fQ2xWb0ZrN1pHc3...
```

Opt-out links are for use in newsletters, system notifications, and other messages. Recipients manage permissions in Beacon. Consent data is stored outside the sending system's data source.

## API-first

Integrations call the API from automated workflows. The web UI supports manual operations. A token request for a bucket that does not exist creates the bucket.

Requests authenticate with an API key as a Bearer token (`Authorization: Bearer <api-key>`). The `X-Api-Key` header is accepted as an alternative.

#### Generate Token
Creates consent records and returns signed opt-out tokens.

```bash
curl -X POST https://beacon.acme-corporation.com/api/tokens/generate \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '[{
    "bucket": "q1-campaign",
    "email": "user@example.com",
    "name": "Jane Doe",
    "permissions": {
      "newsletter": true,
      "marketing": false
    }
  }]'
```

The response lists one token per request item, in request order: `{"success":true,"tokens":[{"token":"<signed_token>","doubleOptIn":false}]}`.

If `skipPermissionUpdate` is `true`: existing permissions, including recipient updates, are not overwritten.

#### Process Opt-Out
The token link opens the preference page.

```
GET /u/{token}
```

#### Check Consent
Returns the consent status of a permission. Call before sending email.

```bash
curl -X POST https://beacon.acme-corporation.com/api/consent/check \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '{"bucket": "q1-campaign", "email": "user@example.com", "permission": "newsletter"}'
```

#### Override Consent
Sets the consent status of a permission.

```bash
curl -X POST https://beacon.acme-corporation.com/api/consent/override \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '{"bucket": "q1-campaign", "email": "user@example.com", "permission": "newsletter", "status": "opted_in"}'
```

#### Delete Bucket
Deletes a bucket.

```bash
curl -X DELETE https://beacon.acme-corporation.com/api/admin/buckets/q1-campaign \
  -H "Authorization: Bearer your-api-key"
```

#### Generate Token with Optional Features
```bash
# Supported languages: en (default), de, fr, nl, pl, es, it, pt, ja
curl -X POST https://beacon.acme-corporation.com/api/tokens/generate \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '[{
    "bucket": "q1-campaign",
    "email": "beige@example.com",
    "name": "Beige le Brown",
    "permissions": {
      "newsletter": true,
      "marketing": false
    },
    "customFields": {
      "externalId": "external-reference"
    },
    "allowReplay": false,
    "expiryDays": 30,
    "language": "nl",
    "skipPermissionUpdate": true
  }]'
```

## Documentation

The [documentation](https://melosso.github.io/beacon/) covers installation, configuration, buckets, webhooks and submission forms.

Every instance also includes an API reference on the API port. It requires no API key.

![A brief preview of Beacon](.github/images/beacon.gif)

## License

Beacon is licensed under the **EUPL 1.2**. Commercial use, modification and distribution are permitted, as long as distributed modifications are released under EUPL-compatible terms. See [LICENSE](LICENSE).

## Contributing

Submit issues and pull requests with the provided templates.
