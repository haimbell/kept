# Kept desktop (macOS and Windows)

A small [Tauri](https://tauri.app) app around your Kept server's web app. Kept opens in its own window and stays in the tray, starts when you log in, and shows Kept's notifications as native ones.

## Install

People signed in to Kept in a Mac or Windows browser are offered the app on the notifications page, in **My settings → Notifications** and in the profile menu (**Get the desktop app**). The links are the latest [release](https://github.com/haimbell/kept/releases/latest) (`Kept-mac.dmg`, `Kept-windows-setup.exe`); a server can point them elsewhere, or hide them, with `Desktop__MacDownload` and `Desktop__WindowsDownload` (empty hides it). You can also build it yourself (below).

To publish a release, push a tag: `git tag desktop-v0.1.0 && git push origin desktop-v0.1.0`. The **Desktop** workflow builds both installers and publishes them under those fixed names. Every other run keeps them only as run artifacts (`kept-desktop-macos`, `kept-desktop-windows`).

**macOS** (Apple silicon and Intel)

1. Open `Kept_…_universal.dmg` and drag **Kept** to Applications.
2. The first time, open it from Applications. The build isn't signed by Apple yet, so macOS says it can't check it: open **System Settings → Privacy & Security**, scroll down and click **Open Anyway** next to Kept. (Or in Terminal: `xattr -dr com.apple.quarantine /Applications/Kept.app`.)

**Windows** (10 and 11)

1. Run `Kept_…_x64-setup.exe`. It installs for your user only, no admin rights needed.
2. The installer isn't code-signed, so Windows SmartScreen may stop it: click **More info → Run anyway**.

## First launch

1. Type the address you open Kept at (for example `https://kept.example.com`) and click **Connect**. The app checks that it is a Kept server before it saves it.
2. Sign in as you do in the browser. The app then registers itself as one of your notification devices; you see it in **My settings → Notifications** as "Kept desktop on macOS" or "Kept desktop on Windows".

The tray menu has **Open Kept**, **Reload**, **Show in web version** (the page the window shows, in your browser), **Change server…**, **Start at login** (on from the first run) and **Quit Kept**. Closing the window keeps Kept running in the tray. On Windows a left click on the tray icon opens Kept.

## How notifications reach the app

Web Push, which the browser uses, does not work inside the app's window: neither WKWebView (macOS) nor WebView2 (Windows) gives an embedding app the Push API. So the app is its own push service:

- When you sign in, the page pairs the app as a device of yours (`POST /api/desktop/devices`). It is a normal row in your devices, so the notify job treats it like a browser: the same kinds, working hours, leave, burst handling and Slack/push choice.
- The app asks the server every 15 seconds for what went out to you (`GET /api/desktop/inbox`, with the device's own token) and shows each as a native notification with the system sound. Missed while the computer was off: shown when the app comes back, up to 12 hours later.
- Sending to the app counts as delivered while it has asked in the last 10 minutes, and as failed otherwise. So, as for a browser, a few sends during your working hours while the app is closed or the computer asleep show you as "not arriving" on Team; the app's next check makes you reachable again.
- Inside the app, Kept's "turn on notifications" page says "Connecting the desktop app…" until the app has paired, instead of the browser steps.
- A click opens the notification's page in the Kept window. Check-ins have no answer buttons on the desktop; a click opens the question in Kept.
- Removing the device in My settings stops it; the app pairs again the next time someone is signed in.

The server side is `src/Kept.Api/Desktop`. The web app knows it runs inside the desktop app from `window.keptDesktop` (`web/src/lib/desktop.ts`), and counts this window as able to receive notifications when its device is in your devices list.

Notes:

- macOS shows notifications only after the first one is allowed: if none appear, check **System Settings → Notifications → Kept**.
- On Windows, a click goes to the page only while the toast is on screen; a click on it later in the Action Center may just open Kept.
- **Send a test notification** in My settings counts the desktop app as delivered but doesn't show anything on it (the test isn't kept in the server's outbox).

## Build

Needs [Rust](https://rustup.rs), Node 20+ and, on Windows, the [WebView2 runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (built into Windows 11) and the MSVC build tools.

```sh
cd desktop
npm ci
npx tauri dev          # run it
npx tauri build        # macOS: .app and .dmg; Windows: npx tauri build --bundles nsis
```

Its settings live in `~/Library/Application Support/app.kept.desktop/config.json` (macOS) or `%APPDATA%\app.kept.desktop\config.json` (Windows). Delete that file to start over.

## Signing

- **macOS**: signing and notarisation need an Apple Developer account ($99/year). With the `APPLE_*` secrets set (see `.github/workflows/desktop.yml`), CI signs and notarises the build. Without them the app is only ad-hoc signed and needs **Open Anyway** once.
- **Windows**: unsigned for the team, so the SmartScreen step above. Buy a code-signing certificate before Kept goes beyond the team.
