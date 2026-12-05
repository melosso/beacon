---
title: Unsubscribe surveys
description: "Ask subscribers for an opt-out reason and read the answers in the audit log"
---

# Unsubscribe surveys

Use unsubscribe surveys to learn why subscribers leave. After an opt-out on the preference page, Beacon asks for an optional reason, e.g. "Too many emails". You find every answer in the audit log, next to the opt-out it belongs to.

## Set up

1. Turn on **Enable unsubscribe surveys** in Settings → Modules.
2. Open the bucket, select **Options** and open **Unsubscribe survey**.
3. Enter a reason and select **Add**. Add at least two reasons.

The survey section shows whether the survey is active and how many subscribers answered.

## How it works

| Rule | Value |
|---|---|
| Reasons per bucket | 2 to 8 |
| Reason length | 1 to 80 characters, unique per bucket |
| Time limit | 30 minutes after the opt-out |
| Answers per opt-out | 1. A second answer keeps the first. |

Subscribers get a survey after every opt-out, also when they reuse their link. Opt-ins show no survey.

The survey will remain invisible when either of these conditions is met:

- **Enable unsubscribe surveys** is off,
- the bucket is archived,
- the bucket has fewer than two reasons,
- an admin opts out on behalf of a subscriber through an admin preference link.

## Collecting answers

1. Open **Audit**.
2. Set the activity filter to **Feedback**.

Each answer shows the reason as the subscriber picked it. For totals per reason, open the **Unsubscribe survey** section in the bucket options.

Working from code? `GET /api/admin/audit?type=Feedback` returns the same answers. See [API](/guide/api).

## Delete a reason

No longer need a reason? You can remove it anytime. Don't worry: any responses already collected remain safely stored in your audit log.
