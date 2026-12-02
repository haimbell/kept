# Twenty CRM

The CRM: clients, account owners, the client tier and open tasks. Org-level; an admin connects it.

1. In Twenty, go to **Settings → APIs & Webhooks → Create API key**.
2. In Kept, open **Admin → Connector apps → Company (admin) → Twenty CRM** (its panel links to Twenty's API settings), enter the workspace address (`https://api.twenty.com` or your self-hosted URL) and the API key. If Kept reaches Twenty at a different address than people do (an in-cluster service such as `http://twenty-server.twenty.svc.cluster.local:3000`), put that in the workspace address and the public URL in **Link address**: Kept calls the API at the first, and every link to a Twenty record opens at the second. The tier field is optional: leave it empty and Kept looks for a likely one (`tier`, `clientTier`, `segment`…); with none, every client counts the same until you mark some as Key in **Admin → Clients**.
   - Or call `PUT /api/connections/twenty {baseUrl, apiKey, linkUrl?, tierField?, tierMap?}`. `tierMap` is optional (`{"KEY_ACCOUNT": "Key account"}`); values missing from it fall back to the domain rules in **Admin → Clients**.
3. Kept syncs the clients in the background: right after connecting, then every `Sources__CrmSyncIntervalMinutes` (30 by default). It keeps a small local client→tier cache so ranking never waits on the CRM; **Sync now** in Clients or Connector apps runs it at once.
4. Account owners are matched to Kept users by the Twenty workspace member's email.

## Tasks

With tasks on (the default), each open Twenty task (to do, in progress or no status) assigned to a workspace member whose email is a Kept user's becomes that person's work, through the same intake as every other source: the due date is the deadline, the linked company (directly, or through a linked person) names the client and its tier, and the link opens the task in Twenty. When a task is done, deleted, reassigned or unassigned in Twenty, Kept suggests done.

While tasks are on, Kept reads open tasks on every sync (`Sources__SyncIntervalMinutes`); companies and people stay on the slower CRM interval. A failed tasks read never stops the clients sync. The Twenty tile shows "Tasks: on" with the open and assigned counts, and an admin can turn tasks off for the org; work already in Kept stays as it is.

**Support tickets.** A workspace that keeps support tickets in Twenty as a `zendeskTickets` object (synced from Zendesk, with `ownerId`, `status`, `waitingOn`, `waitingSince` and `triage`) gets them as work too, read with the tasks. Each ticket waiting on us (`waitingOn` is `US`, not solved or closed) is a reply for its owner, if the owner is in Kept: titled "Reply on #5718 …", linked to Zendesk, high urgency when triaged `CRITICAL`. When it waits on the customer, is solved or changes hands, Kept suggests done. The customer's next message joins that work while it's still open, and is new work once it was marked done. A ticket waiting on us that nobody owns for two working days (the company's week, from when it opened) is a task for whoever connected Twenty: "Assign #5720 …", linked to the ticket in Twenty, where its owner is set. Once it has an owner, or stops waiting on us, Kept suggests that task done. A workspace without the object reads no tickets.

Kept never writes to Twenty. When someone opens a task about a company, Kept shows that company's record live, without storing it.
