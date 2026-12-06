---
title: Integration recipes
description: "Connect Beacon to your sending tool: send, sync opt-outs back, and migrate"
---

# Integration recipes

Beacon stores consent. Your sending tool sends mail. Connect them with three recipes: send with Beacon links, sync opt-outs back, and migrate an existing list. Each recipe uses the [API](/guide/api) and [webhooks](/guide/webhooks) only.

## Send

Run these steps for every mailing.

1. Request preference links for the recipients with `POST /api/tokens/generate`. Up to 1000 recipients per request.
2. Add the headers and the footer link from each token to the mail:

```text
List-Unsubscribe: <listUnsubscribe>
List-Unsubscribe-Post: List-Unsubscribe=One-Click
```

```html
<a href="{url}">Manage your email preferences</a>
```

3. Screen the send list with `POST /api/consent/check/batch` just before the send. Skip every recipient with `opted_out`.

Gmail and Yahoo require the two headers for bulk mail. Sign them with DKIM in your sending tool.

## Sync opt-outs back

Keep the suppression list of your sending tool in step with Beacon.

1. Add a webhook to the bucket. See [Webhooks](/guide/webhooks).
2. Verify the signature on every request.
3. For each permission with status `OptedOut`, add the email to the suppression list of your sending tool. For `OptedIn`, remove it.

Low-code tools work too. Set up their HTTP steps like this:

| Step | n8n | Make | Zapier |
|---|---|---|---|
| Receive the webhook | Webhook node, method `POST` | Webhooks > Custom webhook | Webhooks by Zapier > Catch Hook |
| Check consent | HTTP Request node, `POST /api/consent/check/batch` | HTTP > Make a request | Webhooks by Zapier > POST |
| Authentication | Header `Authorization: Bearer <api-key>` | Same | Same |

Low-code tools cannot send `QUERY`. Use `POST`: it returns the same result.

## Migrate

1. Export the subscribers and the suppression list of your current tool as CSV.
2. Import the subscribers per bucket and the suppression list in **Subscribers** > **Import**. See [Import subscribers](/guide/buckets#import-subscribers).
3. Leave **Send webhooks** off: the import comes from the tool your webhooks update.

Prefer the API? Send the rows to `POST /api/consent/override/batch` and `POST /api/suppressions` with `"notify": false`.

## Generate a client

The OpenAPI document at `/openapi/v1.json` on the admin port (`ADMIN_PORT`) describes every endpoint. Generate a typed client from it:

::: code-group

```bash [TypeScript icon:typescript]
npx openapi-typescript http://localhost:5001/openapi/v1.json -o beacon.d.ts
```

```bash [.NET icon:dotnet]
dotnet tool install --global Microsoft.OpenApi.Kiota
kiota generate -l CSharp -d http://localhost:5001/openapi/v1.json -o ./Beacon.Client -n Beacon.Client
```

:::

## What's next?

- [API reference](/guide/api)
- [Webhooks](/guide/webhooks)
