---
title: API
description: "Send preference links and check consent before a send through the Beacon REST API"
---

# API

Use the Beacon API to keep email consent out of your CRM, ERP or marketing platform. For instance, your CRM creates a preference link per recipient and checks consent before each send.

## Quick start

You need a running Beacon instance ([Install](/guide/install)) and an API key. The installer prints your `ADMIN_API_KEY`. Create more keys in the admin panel or with `apikeys` (see [Command line](/guide/cli)).

### 1. Create a preference link

Register a recipient and get a signed token for their preference link:

::: code-group

```bash [Request icon:bash]
curl -X POST http://localhost:5000/api/tokens/generate \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '[{
    "bucket": "newsletter",
    "email": "user@example.com",
    "permissions": { "weekly": true, "offers": false }
  }]'
```

```json [Response icon:json5]
{
  "success": true,
  "tokens": [{ "token": "v1.eyJiIjoibmV3c2xl...", "doubleOptIn": false }]
}
```

:::

The request creates the bucket `newsletter`, its permissions and the consent record. Add the link `https://beacon.example.com/u/{token}` to every email, and your recipients open their own preference page.

### 2. Check consent before a send

Check the current status of one permission for one email address:

::: code-group

```bash [Request icon:bash]
curl -X POST http://localhost:5000/api/consent/check \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '{ "bucket": "newsletter", "email": "user@example.com", "permission": "offers" }'
```

```json [Response icon:json5]
{ "success": true, "status": "opted_out" }
```

:::

Send the email if `status` is `opted_in`. Unknown email addresses return `opted_in`. Unconfirmed double opt-ins return `opted_out`.

### 3. Next steps

Want consent changes in your own system? Use webhooks. Collecting signups on your website? Use submission forms.

::: cards 3
- [Webhooks](/guide/webhooks)
  Receive consent and bucket changes.
- [Submission forms](/guide/submission-forms)
  Collect signups from your website.
- [OpenAPI reference](#requests-and-responses)
  Every endpoint and schema, on the API port.
:::

## Requests and responses

All endpoints accept and return JSON, with the same authentication.

| Item | Value |
|---|---|
| Authentication | `Authorization: Bearer <api-key>` or `X-Api-Key: <api-key>` |
| Compatibility | Within a major version, the API only grows: new fields and endpoints, no breaking changes |
| Reference | `/openapi` (reference) and `/openapi/v1.json` (document) on the API port (`API_PORT`). No API key required |

Every JSON response starts with `success`. Error responses contain `errors`. Each error has a stable `code` and a `message`. Batch errors include the `index` of the failing item. Server errors include a `traceId` from the server log.

::: code-group

```json [Success icon:json5]
{ "success": true, "updatedConsents": 3 }
```

```json [Error icon:json5]
{
  "success": false,
  "errors": [{ "code": "invalid_email", "message": "Invalid email format.", "index": 2 }]
}
```

:::

| Status | Codes |
|---|---|
| 400 | `invalid_request`, `invalid_<field>`, `too_many_items` |
| 401 | `unauthorized` |
| 403 | `forbidden` |
| 404 | `not_found` |
| 409 | `bucket_archived`, `write_conflict` (safe to retry) |
| 429 | `rate_limited` |
| 500 | `server_error` |

Minor versions can add codes. Unknown code? Fall back on the HTTP status.

Rate limits apply per client IP (`RATE_LIMIT_PER_MINUTE`, [Configuration](/guide/configuration)). Responses include `RateLimit` (requests left) and `RateLimit-Policy` (budget). A 429 response includes `Retry-After` in seconds.

## Endpoints

Each API key has its own permissions (admin panel, API keys). A request without the permission of the endpoint returns 403 `forbidden`. `_all` grants every permission.

| Endpoint | Purpose | Permission |
|---|---|---|
| `POST /api/tokens/generate` | Creates consent records and preference links | `tokens:write` |
| `POST /api/consent/check` | Returns the status of one permission. `QUERY` accepts the same body | `consent:read` |
| `POST /api/consent/check/batch` | Returns the status of several email and permission pairs | `consent:read` |
| `POST /api/consent/override` | Sets the status of one permission | `consent:write` |
| `POST /api/consent/override/batch` | Sets several permissions. Returns `updatedConsents` | `consent:write` |
| `POST /api/suppressions` | Suppresses or lifts emails in every bucket. Returns `changed` | `consent:write` |
| `GET /api/buckets` | Returns buckets with permissions and counts | `buckets:read` |
| `GET /api/bucket/{bucket}/records` | Returns the records of a bucket | `consent:export` |

### Preference links

`POST /api/tokens/generate` accepts up to 1000 items and returns one token per item, in request order.

| Field | Purpose |
|---|---|
| `bucket`, `email`, `permissions` | Required. `permissions` maps each permission to `true` (opted in) or `false` (opted out) |
| `name` | Name of the recipient |
| `customFields` | Key-value pairs stored with the record, e.g. `externalId` |
| `allowReplay` | If `false`: the link is single-use |
| `expiryDays` | Link validity in days. Defaults to `TOKEN_EXPIRY_DAYS` (30) |
| `language` | Preference page language: `en` (default), `de`, `fr`, `nl`, `pl`, `es`, `it`, `pt`, `ja` |
| `skipPermissionUpdate` | If `true`: existing permissions are not overwritten |
| `skipConfirmationEmail` | If `true`: Beacon sends no confirmation email and opted-in permissions are `opted_in` |

Double opt-in on for the bucket? Beacon sends a confirmation email and `doubleOptIn` is `true`. Opted-in permissions return `opted_out` until the recipient confirms.

Each token in the response includes ready-to-use values for your mail:

| Field | Use |
|---|---|
| `url` | Preference page link for the mail footer |
| `listUnsubscribe` | Value of the `List-Unsubscribe` header |
| `listUnsubscribePost` | Value of the `List-Unsubscribe-Post` header: `List-Unsubscribe=One-Click` |

### One-click unsubscribe

Gmail and Yahoo require one-click unsubscribe (RFC 8058) for bulk mail. Add both headers to every mail and sign them with DKIM:

```text
List-Unsubscribe: <https://beacon.example.com/u/{token}/one-click>
List-Unsubscribe-Post: List-Unsubscribe=One-Click
```

- The mailbox provider sends `POST /u/{token}/one-click` with the body `List-Unsubscribe=One-Click`. Beacon opts out every permission in the link and returns 200.
- The request needs no cookie or API key. The signed token proves which email and bucket it covers.
- Expired links still work. A single-use link stays usable for the preference page.
- `GET /u/{token}/one-click` redirects to the preference page and changes nothing. Link scanners cannot unsubscribe anyone.
- The audit log shows the source `One-click`.

### Override consent

Set a status directly with an override request, `opted_in` or `opted_out`:

```bash
curl -X POST http://localhost:5000/api/consent/override \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '{ "bucket": "newsletter", "email": "user@example.com", "permission": "offers", "status": "opted_in" }'
```

### Suppress everywhere

A suppression opts an email out of every bucket, including buckets you create later. Use it for a global unsubscribe, a complaint or a bounce list.

```bash
curl -X POST http://localhost:5000/api/suppressions \
  -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" \
  -d '{ "items": [{ "email": "user@example.com", "suppressed": true }] }'
```

- `suppressed` is required: `true` suppresses, `false` lifts. Up to 1000 items per request, all saved together or not at all.
- Consent checks return `opted_out` for a suppressed email. Stored consents are kept and return again when you lift the suppression.
- Only this endpoint and the admin panel lift a suppression. An override to `opted_in` and a confirmed double opt-in do not.
- Deleting a subscriber, or the last record of an email, in the admin panel suppresses the email hash. Deleted subscribers check as opted out.
- Webhooks for a suppressed email report every permission as `OptedOut`.

Both `override/batch` and `suppressions` accept `"notify": false` next to `items`. Beacon then sends no consent webhooks for the request. Use it to import from the system your webhooks update.

### Buckets and records

A record is one contact in a bucket. A consent is the status of one permission for one record.

| Field | Value |
|---|---|
| `totalRecords` | Records in the bucket |
| `totalConsents` | Consents in the bucket |
| `optedInConsents` | Consents with status `opted_in` |
| `optedOutConsents` | Consents with status `opted_out`, including unconfirmed double opt-ins |

The records endpoint returns one page of contacts with email, name and consent per permission. Set the page size with `limit` (1 to 1000, default 100). For the next page, pass the `next` value of the previous page as `after`. `next` is null on the last page. Need the record count? Use `totalRecords` from the buckets endpoint.

```bash
curl "http://localhost:5000/api/bucket/newsletter/records?limit=100" \
  -H "Authorization: Bearer your-api-key"
```
