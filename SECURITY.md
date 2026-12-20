# Security policy

Beacon is self-hosted. The API port (`5000`) is built for public access. Keep the admin port (`5001`) on a private network.

## Supported versions

Security fixes are released for the latest version only.

## Report a vulnerability

Do not open a public issue. Use [private vulnerability reporting](https://github.com/melosso/beacon/security/advisories/new) or email [security@melosso.com](mailto:security@melosso.com). Include the version, the steps to reproduce, the impact and the relevant settings without secrets.

Reports are answered on a best-effort basis. Researchers who keep the details private until a fix is released are credited in the release notes.

## In scope

- Access to consent records, buckets or the admin panel without the required sign-in or permission
- Forged, altered or expired opt-out links that Beacon accepts
- Exposure of email addresses, API keys, signing keys or webhook secrets
- Injection through submission forms, API requests or webhook settings
- Malicious code in the repository, a release or the container image

## Out of scope

- Attacks that require access to the server, the database or the encryption key
- Preference changes by a person who received the link from the recipient
- Admin panels exposed to the internet
- Malware or extensions in the browser of a user
