---
title: Webhooks
description: "Receive signed consent and bucket change requests from Beacon"
---

# Webhooks

Use webhooks to keep your own system in sync. For every consent change in a bucket, Beacon sends a signed HTTP request to your URL. Each bucket has one webhook.

## Set up

Set up the webhook from the bucket options in the admin panel:

1. Open the bucket options in the admin panel.
2. Enter the endpoint URL. Method, headers and body template are under **Method, headers and body**.
3. Save, and copy the signing secret: Beacon displays it once.
4. Optional: turn on **Send bucket changes**.

Delivery failed? Beacon retries after 2, 10 and 30 seconds, and the admin panel displays failed deliveries per bucket. Don't worry about restarts: Beacon stores pending deliveries and sends them again at startup, with the same `webhook-id`.

## Verify requests

Every request includes signature headers. Verify the signature before you process the body.

| Header | Value |
|---|---|
| `webhook-id` | Message ID. Identical on every retry: use it to skip duplicates |
| `webhook-timestamp` | Unix seconds. Reject requests older than 5 minutes |
| `webhook-signature` | `v1,<base64>`: HMAC-SHA256 of `{webhook-id}.{webhook-timestamp}.{body}`. Present if the bucket has a secret |
| `X-Beacon-Signature` | `sha256=<hex>`: HMAC-SHA256 of the body. Present if the bucket has a secret |

The [Standard Webhooks libraries](https://www.standardwebhooks.com/) verify `webhook-signature`, `webhook-id` and `webhook-timestamp` for you. Pass the signing secret prefixed by `whsec_` and the raw request body.

::: code-group

```js [Node.js icon:nodedotjs]
import { Webhook } from "standardwebhooks";

const wh = new Webhook("whsec_" + process.env.BEACON_WEBHOOK_SECRET);
const event = wh.verify(rawBody, request.headers); // Throws if the signature is invalid.
```

```python [Python icon:python]
from standardwebhooks.webhooks import Webhook

wh = Webhook("whsec_" + os.environ["BEACON_WEBHOOK_SECRET"])
event = wh.verify(raw_body, request.headers)  # Raises if the signature is invalid.
```

:::

## Consent changes

Shape the request body with the body template of the bucket. Use the placeholders `{{bucket}}`, `{{email}}`, `{{emailHash}}`, `{{timestamp}}`, `{{permissions}}` and `{{customFields}}`.

```json
{
  "bucket": "newsletter",
  "emailHash": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
  "permissions": [{ "permission": "offers", "status": "OptedOut" }],
  "timestamp": "2026-01-15T09:30:00.0000000Z"
}
```

Webhook statuses are `OptedIn`, `OptedOut` and `PendingConfirmation`. API statuses are `opted_in` and `opted_out`.

:::warning
`{{email}}` sends the plaintext email address. Make sure you have a Data Processing Agreement with the recipient and a privacy policy disclosure. Prefer to send no personal data? Use `{{emailHash}}`.
:::

Deleting a record in the admin panel sends an erasure notice: a consent change with every permission `OptedOut` ([Data protection](/guide/configuration#data-protection)).

Suppressing or lifting an email ([Suppress everywhere](/guide/api#suppress-everywhere)) sends one consent change per bucket of the subscriber. A suppressed email has every permission `OptedOut`.

## Bucket changes

Turn on **Send bucket changes** in the webhook settings to receive bucket changes. The body has a fixed format:

```json
{
  "type": "bucket.permission_added",
  "bucket": "newsletter",
  "permissions": ["offers", "weekly"],
  "isArchived": false,
  "timestamp": "2026-01-15T09:30:00.0000000Z",
  "permission": "offers"
}
```

| `type` | Event |
|---|---|
| `bucket.archived` | Bucket archived |
| `bucket.unarchived` | Bucket unarchived |
| `bucket.deleted` | Bucket deleted |
| `bucket.permission_added` | Permission added. `permission` is the added permission |
| `bucket.permission_removed` | Permission removed. `permission` is the removed permission |

`permissions` and `isArchived` contain the bucket state after the change. Minor versions can add types, so ignore types you don't recognise.
