---
title: Submission forms
description: "Collect signups from your website with a Beacon submission form"
---

# Submission forms

A submission form adds an email address to a bucket from a public website. Submission forms require no API key. The form settings define the bucket, the permissions, the allowed websites and the rate limit.

## Set up

Forms are created and configured in the admin panel.

1. Create a form in the admin panel (Submission forms).
2. Add the website to **Allowed origins**.
3. Copy the embed code or the form ID.

## Embed

The embed code adds the form with the title, fields and styling from the form settings. Use the script or the iframe.

::: code-group

```html [Script icon:html5]
<div id="beacon-nl-{id}"></div>
<script src="https://beacon.example.com/api/submission/{id}/embed.js"></script>
```

```html [iframe icon:html5]
<iframe src="https://beacon.example.com/api/submission/{id}/embed"
        style="border:none;width:100%;max-width:480px;min-height:235px;"
        loading="lazy" title="Submission form"></iframe>
```

:::

## Own form

`POST /api/submission/{id}/subscribe` accepts JSON or a form post.

::: code-group

```html [HTML form icon:html5]
<form method="post" action="https://beacon.example.com/api/submission/{id}/subscribe">
  <input type="email" name="email" required>
  <label><input type="checkbox" name="consent" required> Send me the newsletter</label>
  <input type="text" name="website" hidden tabindex="-1" autocomplete="off">
  <input type="hidden" name="redirect_success" value="https://example.com/thanks">
  <input type="hidden" name="redirect_error" value="https://example.com/error">
  <button type="submit">Subscribe</button>
</form>
```

```js [fetch icon:javascript]
const response = await fetch("https://beacon.example.com/api/submission/{id}/subscribe", {
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "user@example.com", consent: "true" }),
});
const data = await response.json();
// data.success: true or false. Errors are in data.errors[0].message.
```

:::

The endpoint accepts the following fields.

| Field | Purpose |
|---|---|
| `email` | Required |
| `name` | Name of the recipient. Stored if the form collects names |
| `consent` | `true` or `on`. Required if the form requires consent |
| `website` | Honeypot. Leave empty. A filled value returns success and stores nothing |
| `redirect_success`, `redirect_error` | Redirect URLs for form posts. Must match an allowed origin |

## Responses

The response format depends on the `Content-Type` of the request.

| Request | Response |
|---|---|
| `application/json` | `{"success":true,"message":"..."}` or `{"success":false,"errors":[...]}` |
| `application/x-www-form-urlencoded` | 303 redirect to the success or error URL. Without redirect URLs: an HTML result page |

The error redirect appends `?error=<code>`. The codes are the same for JSON and form posts.

| Code | Status | Cause |
|---|---|---|
| `invalid_email` | 400 | Email address is missing or invalid |
| `consent_required` | 400 | `consent` is missing |
| `origin_not_allowed` | 403 | The website is not an allowed origin |
| `rate_limited` | 429 | Too many submissions from one IP address |
| `not_found` | 404 | The form does not exist or is disabled |
| `bucket_archived` | 409 | The bucket of the form is archived |

If double opt-in is on: Beacon sends a confirmation email. The permissions are `opted_out` until the recipient confirms.
