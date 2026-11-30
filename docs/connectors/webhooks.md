# Inbound webhooks

Any system that can send an HTTP POST can hand Kept "someone must act" work: a product signup, a form, a trial request. Each webhook belongs to a **response policy** that decides who owns the work and how fast it must be handled. Org-level; an admin sets it up.

1. In **Admin → Policies** (Response policies), create a policy with the source **Inbound webhook**. Kept generates its key and a shared secret, and shows the secret once: copy it then. **Rotate secret** issues a new one; the sending system must use the new one from then on.
2. Point the sending system at the policy's path, shown on the policy and in **Admin → Connector apps → Company**:

   ```
   POST https://<your Kept host>/api/hooks/signup/<policy key>
   Content-Type: application/json

   {"id": "signup-1234", "name": "Ada Example", "email": "ada@example.com", "company": "Example Ltd",
    "url": "https://app.example.com/admin/accounts/1234", "ownerEmail": "maya@example.com", "occurredAt": "2026-11-30T09:12:00Z"}
   ```

   Only `id` is required. `ownerEmail` hands the work to that Kept user; without it the policy picks the owner. `url` (http or https) becomes the link back. The body is at most 64 KB, and text is treated as data, never instructions.

3. Authenticate each request with the policy's secret, either way:
   - `X-Kept-Signature: sha256=<hex HMAC-SHA256 of the raw body, keyed with the secret>` (preferred), or
   - `X-Kept-Secret: <the secret>`.

## Responses

| Status | Meaning |
|---|---|
| `202 Accepted` | A new task was created; the body has `triggerId`, `taskId`, `ownerId`, `targetAt` and `deadlineAt`. |
| `200 OK` | A repeat of an `id` Kept already has; nothing new is created. |
| `400` | No `id` in the body. |
| `401` | Unknown key or bad secret (the same answer for both, so keys can't be probed). |
| `409` | The policy is off. |
| `413` | The body is larger than 64 KB. |
