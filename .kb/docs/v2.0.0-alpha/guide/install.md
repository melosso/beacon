---
title: Install
description: "Install Beacon with Docker, on Linux or on Windows Server"
---

# Install

Beacon is distributed as a container image, as Linux packages, and as Linux, macOS and Windows archives. Each release targets x64 and arm64.

::: cards 3
- [Docker](/guide/deployment-docker)
  Docker Compose file, keys and volumes.
- [Linux](/guide/deployment-linux)
  `.deb` or `.rpm` package as a systemd service.
- [Windows Server](/guide/deployment-windows)
  Release archive as a Windows service.
:::

Beacon requires four keys: `SIGNING_KEY`, `ENCRYPTION_KEY`, `PEPPER` and `ADMIN_API_KEY`. The `.env` file contains the keys.

> [!IMPORTANT]
> Don't share the `ADMIN_API_KEY` as it grants full access to both the API and admin panel by default. Store the key in a secret store.

## Ports

Beacon listens on all interfaces and exposes the following ports:

| Port | Purpose |
|---|---|
| `5000` | Public API and preference pages (`API_PORT`) |
| `5001` | Admin panel and OpenAPI docs (`ADMIN_PORT`) |

Restrict port `5001` to a private network with a firewall rule. HTTPS requires a reverse proxy: [Configuration](/guide/configuration#host-based-routing).

## What's next?

Create your first preference link and check consent in three steps: [API quick start](/guide/api#quick-start).
