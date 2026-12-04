---
title: What is Beacon?
description: "Beacon is a self-hosted service for email consent and opt-out management, independent of CRM, ERP and marketing platforms"
keywords: [Consent, Opt-Out, GDPR, Email, REST, .NET]
---

# What is Beacon?

Use Beacon to manage email consent and opt-outs in one place, on your own servers. For instance, your CRM sends the newsletter and Beacon keeps track of who opted out, so your CRM, ERP or marketing platform needs no consent logic of its own.

## Building blocks

- **Buckets**: group your permissions by campaign or audience, e.g. `newsletter` and `marketing` for a `q1-campaign`. Request a token for a bucket that does not exist yet, and Beacon creates it for you. See [Buckets](/guide/buckets).
- **Tokens**: signed, expiring JWTs with the bucket, the email address and the permissions. Add the token link (`/u/{token}`) to your emails, and recipients open their own preference page.
- **Consent records**: the permission state per email address and bucket. Check it through the API before every send.

## Features

Beacon includes:

- Databases: SQLite, SQL Server, PostgreSQL and MySQL.
- Admin panel for buckets and consent records.
- Optional double opt-in confirmation email.
- Form builder for submission forms.
- Preference pages in `en`, `de`, `fr`, `nl`, `pl`, `es`, `it`, `pt` and `ja`.

## Ready to try it out?

Install Beacon, then create your first preference link with the API.

::: cards 3
- [Install Beacon](/guide/install)
  Docker, Linux or Windows Server.
- [Call the API](/guide/api)
  Generate tokens and check consent.
- [Live demo](https://beacon-demo.melosso.com/)
  Access token: `Beacon-Api-Key`.
:::

If you run into any issues in the mean time, please submit an issue on our [GitHub](https://github.com/melosso/beacon) repository.