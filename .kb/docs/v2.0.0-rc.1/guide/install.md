---
title: Install
description: "Install Beacon with Docker, on Linux or on Windows Server"
---

# Install

Run Beacon wherever suits you: as a container image, a Linux package, or a Linux, macOS or Windows archive. Every release supports x64 and arm64.

::: cards 3
- [Docker](/guide/deployment-docker)
  Docker Compose file, keys and volumes.
- [Linux](/guide/deployment-linux)
  `.deb` or `.rpm` package as a systemd service.
- [Windows Server](/guide/deployment-windows)
  Release archive as a Windows service.
:::

Beacon needs four keys: `SIGNING_KEY`, `ENCRYPTION_KEY`, `PEPPER` and `ADMIN_API_KEY`. You keep them in the `.env` file.

> [!IMPORTANT]
> Keep your `ADMIN_API_KEY` to yourself: by default, it grants full access to both the API and the admin panel. Store it in a secret store.

## Ports

Beacon listens on all interfaces, on two ports:

| Port | Purpose |
|---|---|
| `5000` | Public API and preference pages (`API_PORT`) |
| `5001` | Admin panel and OpenAPI docs (`ADMIN_PORT`) |

Keep port `5001` on a private network with a firewall rule. For HTTPS, put a reverse proxy in front of Beacon: see [Configuration](/guide/configuration#host-based-routing).

## What's next?

Create your first preference link and check consent in three steps: [API quick start](/guide/api#quick-start).
