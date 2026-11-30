//! What the app remembers between runs, as JSON in the app's config folder
//! (macOS: ~/Library/Application Support/app.kept.desktop, Windows: %APPDATA%\app.kept.desktop).

use std::{fs, path::PathBuf};

use serde::{Deserialize, Serialize};
use url::Url;

/// The app's device on the Kept server (see Kept.Api/Desktop). The token is the credential for the inbox.
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Device {
    pub id: String,
    pub user_id: String,
    pub endpoint: String,
    pub token: String,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Config {
    /// The Kept server's origin ("https://kept.example.com"), once checked.
    pub server: Option<String>,
    pub device: Option<Device>,
    /// The previous device's token after the server dropped it, so pairing again cleans it up.
    pub replaces: Option<String>,
    /// The inbox cursor the server gave last.
    pub cursor: Option<String>,
    /// Start at login was turned on once on the first run; after that it is the person's choice.
    pub autostart_offered: bool,
}

impl Config {
    pub fn load(path: &PathBuf) -> Config {
        fs::read_to_string(path)
            .ok()
            .and_then(|s| serde_json::from_str(&s).ok())
            .unwrap_or_default()
    }

    pub fn save(&self, path: &PathBuf) {
        if let Some(dir) = path.parent() {
            let _ = fs::create_dir_all(dir);
        }
        if let Ok(json) = serde_json::to_string_pretty(self) {
            let _ = fs::write(path, json);
        }
    }

    /// A new server: the old device and cursor belong to the old one.
    pub fn set_server(&mut self, origin: String) {
        if self.server.as_deref() != Some(origin.as_str()) {
            self.server = Some(origin);
            self.device = None;
            self.replaces = None;
            self.cursor = None;
        }
    }
}

/// What someone typed ("kept.example.com", "https://kept.example.com/today") as an origin to check.
/// No scheme means https. Only the origin is kept: Kept is served from the root of its address.
pub fn normalize(address: &str) -> Result<Url, String> {
    let trimmed = address.trim();
    if trimmed.is_empty() {
        return Err("Type your Kept address, e.g. https://kept.example.com".into());
    }
    let with_scheme = if trimmed.contains("://") {
        trimmed.to_string()
    } else {
        format!("https://{trimmed}")
    };
    let url = Url::parse(&with_scheme).map_err(|_| "That isn't a web address.".to_string())?;
    if url.scheme() != "https" && url.scheme() != "http" {
        return Err("Use an https:// (or http://) address.".into());
    }
    if url.host_str().is_none() {
        return Err("That isn't a web address.".into());
    }
    Url::parse(&url.origin().ascii_serialization()).map_err(|e| e.to_string())
}

/// "https://kept.example.com" without the trailing slash Url adds.
pub fn origin_of(url: &Url) -> String {
    url.origin().ascii_serialization()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn addresses_become_origins() {
        assert_eq!(origin_of(&normalize("kept.example.com").unwrap()), "https://kept.example.com");
        assert_eq!(
            origin_of(&normalize(" https://kept.example.com/today?x=1 ").unwrap()),
            "https://kept.example.com"
        );
        assert_eq!(
            origin_of(&normalize("http://192.168.1.5:8080/").unwrap()),
            "http://192.168.1.5:8080"
        );
        assert!(normalize("").is_err());
        assert!(normalize("ftp://kept.example.com").is_err());
    }

    #[test]
    fn a_new_server_forgets_the_old_device() {
        let mut c = Config {
            server: Some("https://a.example".into()),
            cursor: Some("x".into()),
            ..Default::default()
        };
        c.device = Some(Device {
            id: "1".into(),
            user_id: "u".into(),
            endpoint: "e".into(),
            token: "t".into(),
        });
        c.set_server("https://a.example".into());
        assert!(c.device.is_some());
        c.set_server("https://b.example".into());
        assert!(c.device.is_none() && c.cursor.is_none());
    }
}
