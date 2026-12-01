# Fireflies

Meeting action items, for each person to accept. Org-level; an admin connects it with one API key.

1. In Fireflies, sign in as a **team admin** and open **Integrations → Fireflies API**. Copy the API key. An admin's key reads every meeting on the team, whoever organised it.
2. In Kept, open **Admin → Connector apps → Company (admin) → Fireflies** and paste the key. Kept checks it with Fireflies before saving it, and shows whose key it is.
   - Or call `PUT /api/connections/fireflies {apiKey}`.
3. Kept reads the team's meetings in the background: right after connecting, then every `Sources__SyncIntervalMinutes` (5 by default). Each read looks back 3 days before the last one, because Fireflies writes a summary some time after the meeting ends, and it can be edited afterwards.

## Who gets an action item

Fireflies groups a meeting's action items under the name of the person it heard take them on ("Brendon Spiteri", "Dave", "Blexr Team"). Attendees often join from another address, so Kept goes by the name:

- the full name is someone's name in Kept; or
- the first name is one person's first name (or the start of their email) and nothing says otherwise. A different surname rules them out, and a first name on its own only counts for someone who was in the meeting.

Items for anyone else (clients, groups such as "Blexr Team", names Kept can't tell apart) are skipped. So each person's name in Kept should be their real full name, the one used in meetings, not their email.

## Waiting for Accept

Fireflies is guessing who does each item, so it never goes straight into someone's plan. Each item becomes a task in the person's **Needs attention**, marked "Fireflies · meeting title", with its time held in their plan (drawn dashed) until they answer:

- **Accept**: it becomes a firm commitment at the held time.
- **Pick a time**: it moves to when they'll do it.
- **Not relevant**: it is dropped. *And things like this* also ignores future items from the same meeting (by its title, so a recurring meeting counts as one).

When an item disappears from a meeting's summary (someone edited it in Fireflies), Kept suggests done.

## What Kept reads and never does

Kept reads each meeting's title, date, attendees, link and the action items in its summary. It never reads or stores transcripts or recordings, and never changes anything in Fireflies.

## Webhooks

Not used yet. Fireflies sends webhooks only for meetings the key's owner organised (a whole team's only to a Super Admin on its Enterprise plan), and they need Kept on a public HTTPS address. Polling every few minutes covers every meeting. See the follow-up issue for webhooks.
