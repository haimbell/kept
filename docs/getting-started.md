# Getting started with Kept

You were invited to Kept, or you're about to be. This page covers your first ten minutes and your first week.

Kept plans your working day from the work you already have: your calendar, your email, and the tools your team uses (Slack, GitHub, Confluence, the CRM, meeting notes). It places that work into your day around your meetings, so you can see what fits today and what doesn't. Your manager sees how loaded each person is, never the titles of your private work.

## 1. Open your invite

Your admin adds you in **People and teams**, and you get an email: *"Dana invited you to join Halden Group on Kept"*.

1. Click **Sign in to Kept** in the email.
2. Choose a password (at least 10 characters; a few words together work well), or click **Continue with…** if your company signs in with Google, Microsoft or another single sign-on.
3. You're in. From now on, sign in at the same address with your email and password.

The link works once, for 7 days. If it has expired, or you can't find the email, ask your admin to click **Resend invite** next to your name.

## 2. Turn on notifications

Kept asks for notifications before anything else. It uses them to tell you when something needs you: a client waiting, work someone gave you, a block about to start. They only arrive during your working hours and stay quiet while you're on leave.

- **On a computer**, choose **Turn on notifications** and then **Allow** when the browser asks. If you'd rather not keep a browser tab open, use **Get the desktop app** (Mac or Windows). It shows Kept's notifications like any other app.
- **On an iPhone or iPad**, open Kept in Safari, tap **Share → Add to Home Screen**, then open Kept from the new icon and turn notifications on there. This needs iOS 16.4 or later.
- **On Android**, Chrome asks as on a computer.

Do this on each device you want Kept on. If you clicked Block by mistake, Kept shows the steps to allow notifications again for your browser.

## 3. Set up your week (about 5 minutes)

A short setup comes next. You can leave it with **Finish later** and come back from Today at any time.

1. **Your week.** Set your working days, hours, time zone and language. Kept only plans inside these hours. Add your main recurring work with a rough range ("client email, 3 to 6 hours a week"). A rough range is enough.
2. **Connect.** Connect at least your calendar and email. Google Calendar and Gmail come first for most people; your team may suggest others. Kept reads them and never sends, deletes or changes anything there. Some tools have to be set up once by your admin first; if so, Kept says so.
3. **Your chatbot** (optional). If you use Claude, ChatGPT or another chatbot that supports MCP, connect it. You can then ask it "what's on my plate today?", "do I have room for a two-hour task this week?" or "add a task to call Acme on Thursday".
4. **Start.** A summary of what's set up. Click **Go to Today**.

For your first two weeks Kept watches and learns: it plans and tracks, and only sends urgent alerts. Then it suggests better time estimates from what actually happened.

## 4. Read Today and All work

**Today** is the main page. The top bar also has **All work** and, for managers, **Team**.

- **The day view** shows your meetings and the work Kept placed between them. Short tasks back to back are drawn as one block; open it to see each one. **Week** shows the same plan for the whole week.
- **Now** shows what you should be doing at the moment and how long is left.
- **Needs you** is the strip at the top. It lists what Kept can't place until you answer: work someone gave you (**Accept**, **Pick a time**, or **Can't by then** with a reason), a team task nobody owns yet (**Claim**), anything you missed (**Reschedule**), and work you gave someone that can't be done in time (**Choose** another date or person). While you decide, Kept holds a time for the task and draws it dashed.
- **Actual time** compares how the day looks with how long it really takes, including the time between meetings for switching, preparing and wrapping up.
- **Add** puts in a task by hand. Most work should arrive from your connected tools instead.
- **Live** next to the date means the page keeps itself up to date: new work glows in and moved blocks slide to their new time, with no reload. It waits while you drag, type or have something open.

**All work** lists everything you have as a table, by status: who's on it (you or your coding agent), when it's planned, when it's due, and where it came from. Start from a saved filter (**Everything open**, **Overdue**, **Waiting on someone**, **Agents working**), or search, filter and sort. Clicking a row opens the same details as on Today. To change the order or the time, use Today.

## 5. Your day with Kept

- **In the morning**, when your working day starts, you get one message about what changed since yesterday, or when your first block is.
- **During the day**, Kept checks in on your planned blocks: "starting now?" at the start, and "done?" at the end. One tap answers, and Kept records the real time. You can turn check-ins off in **My settings → Notifications**.
- **When something new arrives** (a client email, a ticket, an action item from a meeting), Kept estimates it and places it, and notifies you if it needs you.
- **When you can't do something in time**, say so with **Can't by then** and one line about why. Your manager sees the reason, and the work goes back to whoever gave it to you.

## 6. Settings worth a look

All of these are in the menu under your initials, top right:

- **Hours and working days**: change your week, or set your own first day of the week.
- **Constants**: the time you always need every day or week that isn't a task (lunch, the school run, a daily stand-up). Kept never counts it against you.
- **My connections**: add or remove sources.
- **Notifications**: what Kept sends, where (push, Slack, or both), and your devices.
- **Language**: English or Hebrew.
- **Change password**.

## Questions people ask

**Can my manager see my email?** No. Kept reads your mail to find work for you. Your manager sees how loaded you are and the work they gave you, not the titles of your own work.

**Something is planned at a bad time.** Drag it on Today, or open it and pick a time. It stays pinned there and Kept plans everything else around it. Your chatbot can move it too.

**A change moved other work and I want it back.** Choose **Undo** in the message at the bottom of the page, or tell your chatbot to undo it, within 24 hours. The change and everything it pushed aside go back. Work you've since moved, pinned or started stays where it is, and Kept names anything whose old time is taken or has passed. If you've already moved the task somewhere better, choose **Put back only what it pushed**.

**I forgot my password.** Ask your admin to reset it from People and teams. You then sign in with a one-time password and choose a new one.

**I'm off tomorrow.** Put it in your calendar as an all-day event called “OOO”, “Vacation” or “Annual leave” (or the same in Hebrew), or as Google's out-of-office event. Kept plans nothing that day, even if the event is marked free. If you work that day after all, open the event on Today and choose **Doesn't block**. An all-day event with any other title is shown as a note; if Kept still plans work that day, open the event on Today and choose **Blocks my day**. You don't need to add public holidays: Kept gives everyone their country's holidays (the country comes from your time zone, or your admin sets it).

---

For admins: invite people from **Admin → People and teams**. Invite emails need SMTP set up for your install ([configuration](configuration.md#email)). Until it is, Kept gives you each invite link to send yourself. Check **Admin → Public holidays** once: it lists the days off coming up for each country your people work from. Untick the ones the company works, and add any others by hand.
