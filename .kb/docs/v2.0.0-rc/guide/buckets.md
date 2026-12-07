---
title: Buckets
description: "Create a bucket, add permissions and set double opt-in and the UTM campaign alias"
---

# Buckets

Use buckets to organize your customer permissions by campaign or audience. For instance, you can group `newsletter` and `offers` under one bucket, like `newsletter_en`, so every consent record for that audience stays in one place.

## Create a bucket

1. Open **Add bucket** in the admin panel.
2. Give the bucket a name, e.g. `newsletter_en`.
3. Add the permissions your subscribers can choose, e.g. `newsletter` and `offers`.
4. Select **Create bucket**.

Prefer to work from code? Request a token for a bucket that does not exist yet, and Beacon creates the bucket for you. See [API](/guide/api).

| Name | Rule |
|---|---|
| Bucket name | Starts with a letter. Letters, digits, `_` and `-`. At most 100 characters. |
| Permission | Starts with a letter. Letters, digits, `_` and `-`. At most 50 characters. |

## Tune the bucket

Open the bucket and select **Options** to adjust how the bucket behaves.

| Setting | What it does |
|---|---|
| **Double opt-in** | Ask subscribers to confirm by email before their subscription counts. Turn it off to exempt this bucket from the global setting. Requires email notifications in Settings. |
| **UTM campaign alias** | Set the default `utm_campaign` value for tracked unsubscribe links in this bucket. |
| **Unsubscribe survey** | Ask subscribers why they opt out. See [Unsubscribe surveys](/guide/surveys). |
| **Brand identity** | Show your logo, colours and copy on the opt-out page and in emails. See [Brand identities](/guide/brand-identities). |
| **Archive bucket** | Freeze a bucket you no longer use. Archived buckets accept no consent changes, and their preference links show an archived page. |

## Import subscribers

Moving from another tool? Import its subscribers and opt-outs from a CSV file.

1. Open **Subscribers** and select **Import subscribers** (the upload icon).
2. Pick the bucket. For a global opt-out list, turn on **Suppression list** instead.
3. Choose the CSV file and select **Import**.

```csv
email,name,newsletter,offers
jane@example.com,Jane Doe,opted_in,opted_out
john@example.com,,opted_out,opted_out
```

- The first row names the columns. `email` is required. `name` is optional. Every other column is a permission.
- Permission values: `opted_in` or `opted_out`. `true`/`false`, `yes`/`no` and `1`/`0` also work. An empty cell leaves the permission unchanged.
- A suppression list import reads only the `email` column.
- Beacon saves the file in parts of 1000 consents. If a row fails, the status names the row, and the rows before it are saved. Fix the file and import it again: saved rows do not change twice.
- **Send webhooks** is off by default. Leave it off when you import from the tool your webhooks update.

## Track bucket changes

Every bucket change appears in **Audit** as a configuration change: archived, unarchived, deleted, and permissions added or removed. Each entry shows the admin who made the change. Filter on **Configuration changes** to list them, or use `GET /api/admin/audit?type=Configuration`.

Deleting a bucket removes its records. Its consent history stays in the audit log, so you keep proof of every opt-out.

## What's next?

- [Ask for opt-out reasons](/guide/surveys)
- [Brand your opt-out page](/guide/brand-identities)
