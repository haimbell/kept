# Security policy

## Reporting a vulnerability

Please report security problems privately through GitHub: **[Report a vulnerability](https://github.com/haimbell/kept/security/advisories/new)** (the repository's Security tab → Advisories). Don't open a public issue, pull request or discussion for it.

Include what you found, how to reproduce it, the version or image tag, and the impact you see. We'll acknowledge the report, keep you updated while we fix it, and credit you in the advisory unless you'd rather not be named.

## Supported versions

Kept is in beta. Fixes land on `main` (image `ghcr.io/haimbell/kept:main`) and in the next release tag; older releases are not patched. Run a recent image.

## In scope

- The Kept server and web app in this repository: authentication and sessions, single sign-on, roles (member, manager, admin) and access between organisations and people.
- Data exposure: anything that shows a person's connected-source content, private items or tokens to someone who shouldn't see it, including managers and other members.
- Connectors and webhooks: OAuth flows, token storage, webhook and Slack/GitHub signature checks, the inbound webhook endpoint.
- The MCP endpoint (`/mcp`), its OAuth server and personal access tokens.
- Secrets at rest (Data Protection, connector secrets, Web Push keys) and what gets logged.
- The Docker image, Compose file and Helm chart as shipped.

## Out of scope

- Vulnerabilities in third-party services Kept connects to (Google, Slack, GitHub, Atlassian, Twenty, AI providers); report those to the vendor.
- Issues that need a compromised server, database or admin account, or a misconfigured deployment (for example running without TLS in production).
- Denial of service by volume, missing hardening headers without a demonstrated impact, and reports from automated scanners without a working proof.
