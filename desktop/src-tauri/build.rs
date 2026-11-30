fn main() {
    tauri_build::try_build(
        tauri_build::Attributes::new().app_manifest(tauri_build::AppManifest::new().commands(&[
            // The local setup page.
            "connect_server",
            "current_server",
            // The Kept server's own pages, allowed at runtime for that server's origin only (see lib.rs).
            "desktop_state",
            "desktop_paired",
        ])),
    )
    .expect("failed to run tauri-build");
}
