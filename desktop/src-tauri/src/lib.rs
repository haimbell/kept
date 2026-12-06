//! Kept for the desktop: the Kept web app in its own window, a tray icon, start at login, and Kept's notifications
//! as native ones.
//!
//! Notifications: Web Push doesn't work inside the window's web view (WKWebView on macOS, WebView2 on Windows), so
//! the page pairs the app as one of the signed-in person's devices (page.js), and the app asks the server every few
//! seconds for what the notify job sent it (`GET /api/desktop/inbox`, see Kept.Api/Desktop). Each becomes a native
//! notification; a click opens its page in the window.

mod config;

use std::{
    collections::{HashMap, HashSet},
    path::PathBuf,
    sync::{
        atomic::{AtomicI32, Ordering},
        Mutex,
    },
    time::Duration,
};

use config::{Config, Device};
use serde::{Deserialize, Serialize};
use tauri::{
    ipc::CapabilityBuilder,
    menu::{CheckMenuItem, Menu, MenuItem, PredefinedMenuItem},
    tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent},
    AppHandle, Manager, RunEvent, Url, WebviewUrl, WebviewWindow, WebviewWindowBuilder, WindowEvent,
};
use tauri_plugin_autostart::ManagerExt as _;
use tauri_plugin_notification::NotificationExt;
use tauri_plugin_opener::OpenerExt;

const MAIN: &str = "main";
const SETUP: &str = "setup";
/// How often the app asks the server for new notifications. The notify job itself runs every few seconds and waits
/// out a burst, so this adds at most this much to a push's delay.
const POLL: Duration = Duration::from_secs(15);
/// Passed by the login item: start in the tray without showing the window.
const HIDDEN: &str = "--hidden";

struct State {
    path: PathBuf,
    config: Mutex<Config>,
    /// Notification id → the page it opens.
    clicks: Mutex<HashMap<i32, String>>,
    next_id: AtomicI32,
    /// Server origins the Kept window may call the app from (see `allow_server`).
    allowed: Mutex<HashSet<String>>,
    /// The server the Kept window was made for (its page script names it).
    window_server: Mutex<Option<String>>,
    http: reqwest::Client,
}

impl State {
    fn config(&self) -> Config {
        self.config.lock().unwrap().clone()
    }

    fn update(&self, change: impl FnOnce(&mut Config)) {
        let mut config = self.config.lock().unwrap();
        change(&mut config);
        config.save(&self.path);
    }
}

fn platform() -> &'static str {
    if cfg!(target_os = "macos") {
        "macos"
    } else if cfg!(windows) {
        "windows"
    } else {
        "linux"
    }
}

fn device_label() -> String {
    let os = match platform() {
        "macos" => "macOS",
        "windows" => "Windows",
        _ => "Linux",
    };
    format!("Kept desktop on {os}")
}

// ---------- the setup page (local) ----------

#[derive(Deserialize)]
struct Hello {
    app: String,
    #[serde(default)]
    desktop: i32,
}

/// Checks the address is a Kept server that knows the desktop app, saves it and opens Kept there.
#[tauri::command]
async fn connect_server(app: AppHandle, address: String) -> Result<String, String> {
    let url = config::normalize(&address)?;
    let origin = config::origin_of(&url);
    let state = app.state::<State>();
    let hello = state
        .http
        .get(format!("{origin}/api/desktop/hello"))
        .send()
        .await
        .map_err(|e| format!("Couldn't reach {origin}: {}.", short_error(&e)))?;
    if !hello.status().is_success() {
        return Err(format!(
            "{origin} answered, but not as a Kept server that knows the desktop app (HTTP {}). Check the address, or update Kept.",
            hello.status().as_u16()
        ));
    }
    // Where the server actually is: http://kept.example.com usually redirects to https://. Kept's pages load from
    // there, and the app only pairs with pages of the saved origin, so save that one.
    let origin = config::origin_of(hello.url());
    match hello.json::<Hello>().await {
        Ok(h) if h.app == "kept" && h.desktop >= 1 => {}
        _ => return Err(format!("{origin} isn't a Kept server.")),
    }

    state.update(|c| c.set_server(origin.clone()));
    let handle = app.clone();
    // Windows are made on the main thread.
    app.run_on_main_thread(move || {
        if let Err(e) = open_main(&handle, true) {
            eprintln!("kept: open: {e}");
        }
        if let Some(setup) = handle.get_webview_window(SETUP) {
            let _ = setup.close();
        }
    })
    .map_err(|e| e.to_string())?;
    Ok(origin)
}

#[tauri::command]
fn current_server(app: AppHandle) -> Option<String> {
    app.state::<State>().config().server
}

fn short_error(e: &reqwest::Error) -> String {
    if e.is_timeout() {
        "it didn't answer in time".into()
    } else if e.is_connect() {
        "no connection (check the address and that you're online)".into()
    } else {
        e.to_string()
    }
}

// ---------- the Kept window (remote, the server's origin only) ----------

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct DesktopState {
    paired: bool,
    user_id: Option<String>,
    endpoint: Option<String>,
    /// The token of the device to remove when pairing again.
    replaces: Option<String>,
}

/// The page may only be the configured server's (the capability allows only that origin too).
fn from_server(webview: &tauri::Webview, state: &State) -> Result<(), String> {
    let server = state.config().server.ok_or("No server")?;
    let url = webview.url().map_err(|e| e.to_string())?;
    if config::origin_of(&url) == server {
        Ok(())
    } else {
        Err("Not the Kept server".into())
    }
}

#[tauri::command]
fn desktop_state(webview: tauri::Webview, app: AppHandle) -> Result<DesktopState, String> {
    let state = app.state::<State>();
    from_server(&webview, &state)?;
    let config = state.config();
    Ok(DesktopState {
        paired: config.device.is_some(),
        user_id: config.device.as_ref().map(|d| d.user_id.clone()),
        endpoint: config.device.as_ref().map(|d| d.endpoint.clone()),
        replaces: config.device.as_ref().map(|d| d.token.clone()).or(config.replaces),
    })
}

#[tauri::command]
fn desktop_paired(
    webview: tauri::Webview,
    app: AppHandle,
    id: String,
    user_id: String,
    endpoint: String,
    token: String,
) -> Result<(), String> {
    let state = app.state::<State>();
    from_server(&webview, &state)?;
    state.update(|c| {
        c.device = Some(Device {
            id,
            user_id,
            endpoint,
            token,
        });
        c.replaces = None;
        c.cursor = None;
    });
    Ok(())
}

/// Lets pages of `origin` call desktop_state and desktop_paired. Added at runtime because the origin is the person's.
fn allow_server(app: &AppHandle, origin: &str) -> Result<(), String> {
    let state = app.state::<State>();
    let mut allowed = state.allowed.lock().unwrap();
    if allowed.contains(origin) {
        return Ok(());
    }
    let capability = CapabilityBuilder::new(format!("server-{}", allowed.len()))
        .remote(format!("{origin}/*"))
        .local(false)
        .window(MAIN)
        .permission("allow-desktop-state")
        .permission("allow-desktop-paired");
    app.add_capability(capability).map_err(|e| e.to_string())?;
    allowed.insert(origin.to_string());
    Ok(())
}

fn page_script(origin: &str) -> String {
    let js = |s: &str| serde_json::to_string(s).unwrap();
    include_str!("page.js")
        .replace("__SERVER__", &js(origin))
        .replace("__LABEL__", &js(&device_label()))
        .replace("__VERSION__", &js(env!("CARGO_PKG_VERSION")))
        .replace("__PLATFORM__", &js(platform()))
}

/// Opens (or, after the server changed, rebuilds) the Kept window on the server.
fn open_main(app: &AppHandle, visible: bool) -> Result<(), String> {
    let server = app.state::<State>().config().server.ok_or("No server yet")?;
    if let Some(window) = app.get_webview_window(MAIN) {
        let current = app.state::<State>().window_server.lock().unwrap().as_deref() == Some(server.as_str());
        if current {
            if visible {
                show(&window);
            }
            return Ok(());
        }
        // Its page script names the old server: start over.
        let _ = window.destroy();
    }

    allow_server(app, &server)?;
    let url: Url = server.parse().map_err(|e: url::ParseError| e.to_string())?;
    let opener = app.clone();
    let window = WebviewWindowBuilder::new(app, MAIN, WebviewUrl::External(url))
        .title("Kept")
        .inner_size(1280.0, 860.0)
        .min_inner_size(400.0, 500.0)
        .visible(visible)
        .initialization_script(page_script(&server))
        // Links that open a new window (a task's source in Gmail, GitHub…) go to the default browser, and
        // "Add to Cursor / VS Code" install links to those apps.
        .on_new_window(move |url, _| {
            if matches!(url.scheme(), "http" | "https" | "cursor" | "vscode") {
                let _ = opener.opener().open_url(url.as_str(), None::<&str>);
            }
            tauri::webview::NewWindowResponse::Deny
        })
        .build()
        .map_err(|e| e.to_string())?;
    *app.state::<State>().window_server.lock().unwrap() = Some(server);
    if visible {
        show(&window);
    }
    Ok(())
}

fn show(window: &WebviewWindow) {
    let _ = window.unminimize();
    let _ = window.show();
    let _ = window.set_focus();
}

/// The setup page: first launch, and "Change server…" in the tray.
fn open_setup(app: &AppHandle) {
    if let Some(window) = app.get_webview_window(SETUP) {
        show(&window);
        return;
    }
    if let Ok(window) = WebviewWindowBuilder::new(app, SETUP, WebviewUrl::App("index.html".into()))
        .title("Connect to Kept")
        .inner_size(520.0, 440.0)
        .resizable(false)
        .center()
        .build()
    {
        show(&window);
    }
}

/// The window, or the setup page when there is no server yet.
fn open_kept(app: &AppHandle) {
    if open_main(app, true).is_err() {
        open_setup(app);
    }
}

/// Opens a path of the app ("/today?task=…") in the Kept window.
fn open_path(app: &AppHandle, path: &str) {
    let Some(server) = app.state::<State>().config().server else {
        return;
    };
    // Only paths on the server; never somewhere else.
    let target = if path.starts_with('/') && !path.starts_with("//") {
        format!("{server}{path}")
    } else {
        server.clone()
    };
    if open_main(app, true).is_ok() {
        if let (Some(window), Ok(url)) = (app.get_webview_window(MAIN), target.parse::<Url>()) {
            let _ = window.navigate(url);
            show(&window);
        }
    }
}

/// Opens the page the Kept window shows (or the server, with no window yet) in the default browser.
fn open_in_browser(app: &AppHandle) {
    let Some(server) = app.state::<State>().config().server else {
        open_setup(app);
        return;
    };
    // Only a page of the server; never somewhere else.
    let url = app
        .get_webview_window(MAIN)
        .and_then(|w| w.url().ok())
        .filter(|u| config::origin_of(u) == server)
        .map(|u| u.to_string())
        .unwrap_or(server);
    if let Err(e) = app.opener().open_url(url, None::<&str>) {
        eprintln!("kept: open in browser: {e}");
    }
}

// ---------- notifications ----------

#[derive(Deserialize)]
struct Inbox {
    cursor: String,
    items: Vec<InboxItem>,
}

#[derive(Deserialize)]
struct InboxItem {
    title: String,
    body: String,
    url: String,
}

/// Asks the server for what was sent to this device since last time, forever, and shows each as a notification.
async fn poll(app: AppHandle) {
    loop {
        if let Err(e) = poll_once(&app).await {
            eprintln!("kept: inbox: {e}");
        }
        tokio::time::sleep(POLL).await;
    }
}

async fn poll_once(app: &AppHandle) -> Result<(), String> {
    let state = app.state::<State>();
    let config = state.config();
    let (Some(server), Some(device)) = (config.server, config.device) else {
        return Ok(());
    };
    let mut request = state
        .http
        .get(format!("{server}/api/desktop/inbox"))
        .header("X-Kept-Device", &device.token);
    if let Some(cursor) = &config.cursor {
        request = request.query(&[("after", cursor)]);
    }
    let response = request.send().await.map_err(|e| e.to_string())?;
    if response.status() == reqwest::StatusCode::UNAUTHORIZED {
        // Removed in My settings (or replaced): forget it, and pair again if someone is signed in.
        state.update(|c| {
            if c.device.as_ref().map(|d| &d.token) == Some(&device.token) {
                c.replaces = Some(device.token.clone());
                c.device = None;
                c.cursor = None;
            }
        });
        if let Some(window) = app.get_webview_window(MAIN) {
            let _ = window.eval("window.__keptDesktopPair && window.__keptDesktopPair()");
        }
        return Ok(());
    }
    if !response.status().is_success() {
        return Err(format!("HTTP {}", response.status()));
    }
    let inbox: Inbox = response.json().await.map_err(|e| e.to_string())?;
    for item in &inbox.items {
        notify(app, &item.title, &item.body, &item.url);
    }
    state.update(|c| {
        // Unless the device changed meanwhile.
        if c.device.as_ref().map(|d| &d.token) == Some(&device.token) {
            c.cursor = Some(inbox.cursor.clone());
        }
    });
    Ok(())
}

fn notify(app: &AppHandle, title: &str, body: &str, url: &str) {
    let state = app.state::<State>();
    let id = state.next_id.fetch_add(1, Ordering::Relaxed);
    {
        let mut clicks = state.clicks.lock().unwrap();
        // Keep the recent ones only.
        if clicks.len() > 200 {
            clicks.retain(|k, _| *k > id - 100);
        }
        clicks.insert(id, url.to_string());
    }
    if let Err(e) = app.notification().builder().id(id).title(title).body(body).sound("default").show() {
        eprintln!("kept: notification: {e}");
    }
}

fn on_notification_action(app: &AppHandle, performed: &tauri_plugin_notification::ActionPerformed) {
    if performed.action_id() != "tap" {
        return;
    }
    let state = app.state::<State>();
    let path = performed
        .notification()
        .and_then(|n| state.clicks.lock().unwrap().get(&n.id()).cloned())
        .unwrap_or_else(|| "/today".into());
    // The handler runs on the notification's thread; windows are the main thread's.
    let handle = app.clone();
    let _ = app.run_on_main_thread(move || open_path(&handle, &path));
}

// ---------- tray ----------

fn build_tray(app: &AppHandle) -> tauri::Result<()> {
    let open = MenuItem::with_id(app, "open", "Open Kept", true, None::<&str>)?;
    let reload = MenuItem::with_id(app, "reload", "Reload", true, None::<&str>)?;
    let web = MenuItem::with_id(app, "web", "Show in web version", true, None::<&str>)?;
    let server = MenuItem::with_id(app, "server", "Change server…", true, None::<&str>)?;
    let login = CheckMenuItem::with_id(
        app,
        "login",
        "Start at login",
        true,
        app.autolaunch().is_enabled().unwrap_or(false),
        None::<&str>,
    )?;
    let quit = MenuItem::with_id(app, "quit", "Quit Kept", true, None::<&str>)?;
    let menu = Menu::with_items(
        app,
        &[
            &open,
            &reload,
            &web,
            &PredefinedMenuItem::separator(app)?,
            &server,
            &login,
            &PredefinedMenuItem::separator(app)?,
            &quit,
        ],
    )?;

    let mut tray = TrayIconBuilder::with_id("kept").tooltip("Kept").menu(&menu);
    // macOS: the white glyph as a template image, so the menu bar tints it. Elsewhere: the app icon.
    if cfg!(target_os = "macos") {
        tray = tray.icon_templated(tauri::image::Image::from_bytes(include_bytes!("../icons/tray.png"))?);
    } else if let Some(icon) = app.default_window_icon() {
        tray = tray.icon(icon.clone());
    }
    // Windows: a left click opens Kept, the right click shows the menu. macOS: any click shows the menu.
    tray.show_menu_on_left_click(cfg!(target_os = "macos"))
        .on_menu_event(move |app, event| match event.id().as_ref() {
            "open" => open_kept(app),
            "reload" => {
                if let Some(window) = app.get_webview_window(MAIN) {
                    let _ = window.reload();
                    show(&window);
                } else {
                    open_kept(app);
                }
            }
            "web" => open_in_browser(app),
            "server" => open_setup(app),
            "login" => {
                let autolaunch = app.autolaunch();
                let on = autolaunch.is_enabled().unwrap_or(false);
                let _ = if on { autolaunch.disable() } else { autolaunch.enable() };
                let _ = login.set_checked(autolaunch.is_enabled().unwrap_or(!on));
            }
            "quit" => app.exit(0),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            if let TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            } = event
            {
                if !cfg!(target_os = "macos") {
                    open_kept(tray.app_handle());
                }
            }
        })
        .build(app)?;
    Ok(())
}

// ---------- the app ----------

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let app = tauri::Builder::default()
        // A second launch (a click on the app while it runs in the tray) opens the window instead.
        .plugin(tauri_plugin_single_instance::init(|app, _args, _cwd| open_kept(app)))
        .plugin(
            // macOS: a LaunchAgent (the builder's default). Windows: the Run key of the user.
            tauri_plugin_autostart::Builder::new().arg(HIDDEN).build(),
        )
        .plugin(tauri_plugin_notification::init())
        // Without its own link script: it would open target=_blank links by calling the app, which the server's pages
        // may not do, so the click did nothing. on_new_window (open_main) opens them instead.
        .plugin(tauri_plugin_opener::Builder::new().open_js_links_on_click(false).build())
        .invoke_handler(tauri::generate_handler![
            connect_server,
            current_server,
            desktop_state,
            desktop_paired
        ])
        .setup(|app| {
            let handle = app.handle().clone();
            let path = app.path().app_config_dir()?.join("config.json");
            let config = Config::load(&path);
            let http = reqwest::Client::builder()
                .timeout(Duration::from_secs(20))
                .user_agent(format!("KeptDesktop/{}", env!("CARGO_PKG_VERSION")))
                .build()?;
            app.manage(State {
                path,
                config: Mutex::new(config.clone()),
                clicks: Mutex::new(HashMap::new()),
                next_id: AtomicI32::new(1),
                allowed: Mutex::new(HashSet::new()),
                window_server: Mutex::new(None),
                http,
            });

            // Start at login is on from the first run (Kept is meant to be running); the tray turns it off.
            if !config.autostart_offered {
                let _ = handle.autolaunch().enable();
                handle.state::<State>().update(|c| c.autostart_offered = true);
            }

            let click = handle.clone();
            app.notification()
                .on_action(move |performed| on_notification_action(&click, performed))?;
            build_tray(&handle)?;

            let hidden = std::env::args().any(|a| a == HIDDEN);
            if config.server.is_some() {
                open_main(&handle, !hidden)?;
            } else {
                open_setup(&handle);
            }
            tauri::async_runtime::spawn(poll(handle));
            Ok(())
        })
        .on_window_event(|window, event| {
            // Closing the Kept window keeps Kept running in the tray.
            if let WindowEvent::CloseRequested { api, .. } = event {
                if window.label() == MAIN {
                    api.prevent_close();
                    let _ = window.hide();
                }
            }
        })
        .build(tauri::generate_context!())
        .expect("error while building Kept");

    app.run(|app, event| match event {
        // Every window closed (e.g. the setup page): stay in the tray. Quit is in the tray menu.
        RunEvent::ExitRequested { api, code: None, .. } => api.prevent_exit(),
        // macOS: a click on the Dock icon.
        #[cfg(target_os = "macos")]
        RunEvent::Reopen { .. } => open_kept(app),
        _ => {
            let _ = app;
        }
    });
}
