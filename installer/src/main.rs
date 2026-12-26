#![cfg_attr(windows, windows_subsystem = "windows")]

#[cfg(windows)]
mod i18n;
#[cfg(windows)]
mod install;
#[allow(dead_code)]
mod payload;
#[cfg(windows)]
mod ui;

fn main() {
    #[cfg(windows)]
    windows_main();

    #[cfg(not(windows))]
    {
        eprintln!("winzap-setup is a Windows installer. Use winzap-pack to bundle releases.");
    }
}

/// Windows' own libraries come from its own folder. This runs from wherever it
/// was downloaded to, and by default a library of the right name lying there
/// (dropped by a web page, say) would be taken first. Those it is linked with
/// are loaded before it runs: build.rs says the same of them.
#[cfg(windows)]
fn only_windows_libraries() {
    use windows::Win32::System::LibraryLoader::{
        LOAD_LIBRARY_SEARCH_SYSTEM32, SetDefaultDllDirectories, SetDllDirectoryW,
    };
    // SAFETY: plain settings of this process, before it loads anything.
    unsafe {
        let _ = SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
        let _ = SetDllDirectoryW(windows::core::w!(""));
    }
}

#[cfg(windows)]
fn windows_main() {
    only_windows_libraries();
    let args: Vec<String> = std::env::args().skip(1).collect();
    let silent = args.iter().any(|a| {
        a.eq_ignore_ascii_case("--silent")
            || a.eq_ignore_ascii_case("/S")
            || a.eq_ignore_ascii_case("/SILENT")
            || a.eq_ignore_ascii_case("/VERYSILENT")
    });
    let force_uninstall = args
        .iter()
        .any(|a| a.eq_ignore_ascii_case("--uninstall") || a.eq_ignore_ascii_case("/UNINSTALL"));
    // WinZap's own updater: "--wait-pid <its pid>" lets it close by itself
    // (saving as it goes) before anything is replaced, and "--relaunch"
    // opens the new version when done.
    let relaunch = args.iter().any(|a| a.eq_ignore_ascii_case("--relaunch"));
    let wait_pid = args
        .iter()
        .position(|a| a.eq_ignore_ascii_case("--wait-pid"))
        .and_then(|at| args.get(at + 1))
        .and_then(|pid| pid.parse::<u32>().ok());

    let exe_path = std::env::current_exe().unwrap_or_default();
    let payload_info = payload::inspect_exe(&exe_path).ok().flatten();
    let existing = install::detect_existing();

    // If invoked with --uninstall OR running as Uninstall.exe (stripped stub with no payload), open Uninstall mode.
    let exe_name = exe_path
        .file_name()
        .map(|n| n.to_string_lossy().to_string())
        .unwrap_or_default();
    let is_uninstall = force_uninstall
        || (payload_info.is_none() && exe_name.eq_ignore_ascii_case(install::UNINSTALL_EXE));

    if silent {
        if is_uninstall {
            let dir = existing
                .as_ref()
                .map(|e| e.install_dir.clone())
                .or_else(|| exe_path.parent().map(|p| p.to_path_buf()))
                .unwrap_or_else(install::default_install_dir);
            install::run_uninstall(&dir, true, |_| {});
        } else {
            if let Some(pid) = wait_pid {
                install::wait_for_exit(pid, 30_000);
            }
            let opts = install::InstallOptions {
                install_dir: existing
                    .as_ref()
                    .map(|e| e.install_dir.clone())
                    .unwrap_or_else(install::default_install_dir),
                desktop_shortcut: existing
                    .as_ref()
                    .map(|e| e.has_desktop_shortcut)
                    .unwrap_or(false),
                start_with_windows: existing
                    .as_ref()
                    .map(|e| e.start_with_windows)
                    .unwrap_or(false),
            };
            let (version, installed) = match payload_info {
                Some(info) => {
                    let installed = install::run_install(&exe_path, &info, &opts, |_| {});
                    (info.manifest.version, installed)
                }
                None => (
                    String::new(),
                    Err("there is nothing to install in it".to_owned()),
                ),
            };
            // For WinZap to tell of when it is open again.
            if let Err(error) = &installed {
                install::note_failure(&version, error);
            }
            // Even after a failed install: the version before is still
            // whole, and better than WinZap quietly gone after "Restart to
            // update".
            if relaunch && opts.install_dir.join(install::APP_EXE).exists() {
                install::launch_winzap(&opts.install_dir);
            }
            if installed.is_err() {
                std::process::exit(1);
            }
        }
        return;
    }

    let mode = if is_uninstall {
        ui::Mode::Uninstall
    } else if existing.is_some() {
        ui::Mode::Update
    } else {
        ui::Mode::Install
    };

    let cfg = ui::AppConfig {
        mode,
        exe_path,
        payload: payload_info,
        existing,
        strings: i18n::detect(),
    };

    let _ = ui::run(cfg);
}
