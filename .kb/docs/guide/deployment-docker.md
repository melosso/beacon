---
title: Deploying with Docker
description: "Run Beacon with Docker Compose"
---

# Deploying with Docker

Use Docker Compose to get Beacon running in a few minutes.

## Prerequisites

- [Docker Engine](https://www.docker.com/get-started) with Compose support

## Installation

### 1. Generate the keys

Create a `.env` file with fresh keys. Docker Compose reads it at startup. Don't worry: the command leaves an existing `.env` untouched.

```bash
if [ -f .env ]; then echo ".env already exists. Aborting."; else ADMIN_KEY=$(openssl rand -base64 48 | tr -d '\n'); printf "SIGNING_KEY=%s\nENCRYPTION_KEY=%s\nPEPPER=%s\nADMIN_API_KEY=%s\nCONNECTION_STRING=Data Source=/app/data/Beacon.db\nPUBLIC_URL=http://localhost:5000\n" "$(openssl rand -base64 32)" "$(openssl rand -base64 32)" "$(openssl rand -base64 32)" "$ADMIN_KEY" > .env && chmod 600 .env && echo "Your API key is: $ADMIN_KEY"; fi
```

### 2. Create the compose file

```yaml [docker-compose.yml]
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

Prefer a fixed version? Every release includes a `docker-compose.yml` pinned to that release.

### 3. Start the container

```bash
docker compose up -d
```

### 4. Verify

```bash
curl http://localhost:5000/health
```

Signing in from another machine? Set up [HTTPS](/guide/configuration#https) before you open the admin panel.

Open the admin panel at `http://localhost:5001` and sign in with your `ADMIN_API_KEY`. Next, [set up your first bucket](/guide/buckets).
