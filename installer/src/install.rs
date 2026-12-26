#[cfg(windows)]
use std::ffi::OsStr;
#[cfg(windows)]
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};

use crate::payload::{self, PayloadInfo};

pub const APP_NAME: &str = "WinZap";
pub const APP_EXE: &str = "WinZap.exe";
pub const UNINSTALL_EXE: &str = "Uninstall.exe";

#[derive(Debug, Clone)]
pub struct ExistingInstall {
    pub version: String,
    pub install_dir: PathBuf,
    pub has_desktop_shortcut: bool,
    pub start_with_windows: bool,
}

#[derive(Debug, Clone)]
pub struct InstallOptions {
    pub install_dir: PathBuf,
    pub desktop_shortcut: bool,
    pub start_with_windows: bool,
}

#[derive(Debug, Clone)]
pub enum ProgressEvent {
    Closing,
    Extracting(f32),
    Finishing,
    Removing(f32),
    Done,
    Failed(String),
}

/// One of the user's own folders, as Windows says it: moved (a desktop kept in
/// OneDrive), it isn't where the environment's variables lead. With neither
/// there is nowhere to install to, and nothing is put anywhere others can
/// write.
fn user_folder(id: &windows::core::GUID, variable: &str, under: &str) -> PathBuf {
    use windows::Win32::System::Com::CoTaskMemFree;
    use windows::Win32::UI::Shell::{KF_FLAG_DEFAULT, SHGetKnownFolderPath};
    // SAFETY: Windows' own string, read once and freed.
    let known = unsafe {
        SHGetKnownFolderPath(id, KF_FLAG_DEFAULT, None)
            .ok()
            .and_then(|found| {
                let path = found.to_string().ok();
                CoTaskMemFree(Some(found.0 as *const _));
                path
            })
    };
    let folder = known
        .map(PathBuf::from)
        .or_else(|| std::env::var_os(variable).map(|base| PathBuf::from(base).join(under)))
        .filter(|folder| folder.is_absolute());
    folder.unwrap_or_else(|| std::process::exit(1))
}

fn local_app_data() -> PathBuf {
    user_folder(
        &windows::Win32::UI::Shell::FOLDERID_LocalAppData,
        "LOCALAPPDATA",
        "",
    )
}

pub fn default_install_dir() -> PathBuf {
    local_app_data().join("Programs").join(APP_NAME)
}

pub fn app_data_dir() -> PathBuf {
    local_app_data().join(APP_NAME)
}

pub fn start_menu_shortcut_path() -> PathBuf {
    user_folder(
        &windows::Win32::UI::Shell::FOLDERID_Programs,
        "APPDATA",
        r"Microsoft\Windows\Start Menu\Programs",
    )
    .join(format!("{APP_NAME}.lnk"))
}

pub fn desktop_shortcut_path() -> PathBuf {
    user_folder(
        &windows::Win32::UI::Shell::FOLDERID_Desktop,
        "USERPROFILE",
        "Desktop",
    )
    .join(format!("{APP_NAME}.lnk"))
}

/// Where the desktop's shortcut was put before it was asked where that is.
fn old_desktop_shortcut_path() -> Option<PathBuf> {
    let profile = std::env::var_os("USERPROFILE")?;
    let path = PathBuf::from(profile)
        .join("Desktop")
        .join(format!("{APP_NAME}.lnk"));
    (!paths_equal(&path, &desktop_shortcut_path())).then_some(path)
}

fn has_desktop_shortcut() -> bool {
    desktop_shortcut_path().exists() || old_desktop_shortcut_path().is_some_and(|old| old.exists())
}

pub fn send_to_shortcut_path() -> PathBuf {
    user_folder(
        &windows::Win32::UI::Shell::FOLDERID_SendTo,
        "APPDATA",
        r"Microsoft\Windows\SendTo",
    )
    .join(format!("{APP_NAME}.lnk"))
}

#[cfg(windows)]
fn to_wide(s: impl AsRef<OsStr>) -> Vec<u16> {
    s.as_ref().encode_wide().chain(std::iter::once(0)).collect()
}

#[cfg(windows)]
pub fn detect_existing() -> Option<ExistingInstall> {
    let candidates = [
        r"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinZap",
        // Legacy Inno Setup AppId so upgrading seamlessly migrates settings & folder.
        r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1B3C52-8E4D-4A57-9C1E-2B7D5A90E4F3}_is1",
    ];

    for key in candidates {
        if let Some(dir_str) = reg_get_string(key, "InstallLocation") {
            let dir = PathBuf::from(dir_str.trim_end_matches('\\'));
            // WinZap.exe itself can be away when an update was cut off.
            if dir.join(APP_EXE).exists() || payload::was_interrupted(&dir) {
                let version = reg_get_string(key, "DisplayVersion").unwrap_or_default();
                let has_desktop = has_desktop_shortcut();
                let start_win =
                    reg_get_string(r"Software\Microsoft\Windows\CurrentVersion\Run", APP_NAME)
                        .is_some();
                return Some(ExistingInstall {
                    version,
                    install_dir: dir,
                    has_desktop_shortcut: has_desktop,
                    start_with_windows: start_win,
                });
            }
        }
    }

    // Fallback: check default install directory even if registry entry is missing.
    let def = default_install_dir();
    if def.join(APP_EXE).exists() || payload::was_interrupted(&def) {
        return Some(ExistingInstall {
            version: String::new(),
            install_dir: def,
            has_desktop_shortcut: has_desktop_shortcut(),
            start_with_windows: reg_get_string(
                r"Software\Microsoft\Windows\CurrentVersion\Run",
                APP_NAME,
            )
            .is_some(),
        });
    }
    None
}

#[cfg(not(windows))]
pub fn detect_existing() -> Option<ExistingInstall> {
    None
}

/// Where a quiet update that failed says so, for WinZap to tell of when it
/// is open again (app/Updater.cs): the version, then what went wrong.
fn failure_note() -> PathBuf {
    app_data_dir().join("update").join("failed.txt")
}

pub fn note_failure(version: &str, error: &str) {
    let note = failure_note();
    if let Some(folder) = note.parent() {
        let _ = std::fs::create_dir_all(folder);
    }
    let _ = std::fs::write(note, format!("{version}\n{error}\n"));
}

/// Installs, or updates, all of it or nothing (see payload.rs). What goes
/// wrong is told to `notify` and returned.
#[cfg(windows)]
pub fn run_install<F>(
    exe_path: &Path,
    info: &PayloadInfo,
    opts: &InstallOptions,
    mut notify: F,
) -> Result<(), String>
where
    F: FnMut(ProgressEvent),
{
    notify(ProgressEvent::Closing);
    close_running_winzap();

    notify(ProgressEvent::Extracting(0.0));
    let mut last_pct = -1i32;
    // With the lightweight stub as Uninstall.exe, so Installed Apps opens the Fluent uninstaller.
    let installed = payload::install_payload(
        exe_path,
        info,
        &opts.install_dir,
        UNINSTALL_EXE,
        |done, total| {
            let frac = (done as f32 / total.max(1) as f32).clamp(0.0, 1.0);
            let pct = (frac * 100.0) as i32;
            if pct != last_pct {
                last_pct = pct;
                notify(ProgressEvent::Extracting(frac));
            }
        },
    );
    if let Err(err) = installed {
        let err = err.to_string();
        notify(ProgressEvent::Failed(err.clone()));
        return Err(err);
    }
    // One that failed before isn't news any more.
    let _ = std::fs::remove_file(failure_note());

    notify(ProgressEvent::Finishing);

    let uninst_path = opts.install_dir.join(UNINSTALL_EXE);
    let target_exe = opts.install_dir.join(APP_EXE);

    // Initialize COM for shortcut creation on this worker thread.
    let _com = ComGuard::new();
    let _ = create_shortcut(&start_menu_shortcut_path(), &target_exe, &opts.install_dir);

    let desktop_lnk = desktop_shortcut_path();
    if opts.desktop_shortcut {
        let _ = create_shortcut(&desktop_lnk, &target_exe, &opts.install_dir);
    } else if desktop_lnk.exists() {
        let _ = std::fs::remove_file(&desktop_lnk);
    }

    // Start with Windows registry entry (matches MainWindow.Settings.cs Startup.Enabled).
    let run_key = r"Software\Microsoft\Windows\CurrentVersion\Run";
    if opts.start_with_windows {
        let keep_tray = reg_get_string(run_key, APP_NAME)
            .map(|existing| existing.to_ascii_lowercase().contains("--tray"))
            .unwrap_or(false);
        let cmd = if keep_tray {
            format!("\"{}\" --tray", target_exe.display())
        } else {
            format!("\"{}\"", target_exe.display())
        };
        let _ = reg_set_string(run_key, APP_NAME, &cmd);
    } else {
        let _ = reg_delete_value(run_key, APP_NAME);
    }

    // Register in Windows Installed Apps (Add/Remove Programs).
    let uninst_key = r"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinZap";
    let uninst_cmd = format!("\"{}\" --uninstall", uninst_path.display());
    let quiet_cmd = format!("\"{}\" --uninstall --silent", uninst_path.display());
    let size_kb = (info.manifest.total_bytes / 1024).max(1) as u32;
    let _ = reg_set_string(uninst_key, "DisplayName", APP_NAME);
    let _ = reg_set_string(uninst_key, "DisplayVersion", &info.manifest.version);
    let _ = reg_set_string(uninst_key, "Publisher", "WinZap");
    let _ = reg_set_string(uninst_key, "DisplayIcon", &target_exe.display().to_string());
    let _ = reg_set_string(
        uninst_key,
        "InstallLocation",
        &opts.install_dir.display().to_string(),
    );
    let _ = reg_set_string(uninst_key, "UninstallString", &uninst_cmd);
    let _ = reg_set_string(uninst_key, "QuietUninstallString", &quiet_cmd);
    let _ = reg_set_dword(uninst_key, "EstimatedSize", size_kb);
    let _ = reg_set_dword(uninst_key, "NoModify", 1);
    let _ = reg_set_dword(uninst_key, "NoRepair", 1);

    // Clean up legacy Inno Setup uninstall entry & unins000 files if upgrading from Inno.
    let _ = reg_delete_tree(
        r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1B3C52-8E4D-4A57-9C1E-2B7D5A90E4F3}_is1",
    );
    let _ = std::fs::remove_file(opts.install_dir.join("unins000.exe"));
    let _ = std::fs::remove_file(opts.install_dir.join("unins000.dat"));

    notify(ProgressEvent::Done);
    Ok(())
}

#[cfg(windows)]
pub fn run_uninstall<F>(install_dir: &Path, keep_data: bool, mut notify: F)
where
    F: FnMut(ProgressEvent),
{
    notify(ProgressEvent::Closing);
    close_running_winzap();

    notify(ProgressEvent::Removing(0.2));

    // Remove shortcuts.
    let _ = std::fs::remove_file(start_menu_shortcut_path());
    let _ = std::fs::remove_file(desktop_shortcut_path());
    if let Some(old) = old_desktop_shortcut_path() {
        let _ = std::fs::remove_file(old);
    }
    let _ = std::fs::remove_file(send_to_shortcut_path());

    // Clean up registry keys (matching WinZap.iss).
    let _ = reg_delete_value(r"Software\Microsoft\Windows\CurrentVersion\Run", APP_NAME);
    let _ = reg_delete_tree(r"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinZap");
    let _ = reg_delete_tree(
        r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1B3C52-8E4D-4A57-9C1E-2B7D5A90E4F3}_is1",
    );
    let _ = reg_delete_tree(r"Software\Classes\WinZap.whatsapp");
    let _ = reg_delete_tree(r"Software\WinZap");
    let _ = reg_delete_value(r"Software\RegisteredApplications", APP_NAME);

    if let Some(cmd) = reg_get_string(r"Software\Classes\whatsapp\shell\open\command", "") {
        if cmd.to_ascii_lowercase().contains("winzap.exe") {
            let _ = reg_delete_tree(r"Software\Classes\whatsapp");
        }
    }

    notify(ProgressEvent::Removing(0.55));

    // Remove installed files (skip our currently executing Uninstall.exe; scheduled below).
    // When an install manifest exists, only delete files WinZap installed and prune empty
    // directories so unrelated files in a shared folder are preserved.
    let self_exe = std::env::current_exe().ok();
    if install_dir.exists() {
        if !payload::remove_manifest_files(install_dir, self_exe.as_deref()) {
            // Legacy pre-manifest install: only recursively clear the dedicated default folder.
            if paths_equal(install_dir, &default_install_dir()) {
                remove_dir_except(install_dir, self_exe.as_deref());
            } else {
                let _ = std::fs::remove_file(install_dir.join(APP_EXE));
                let _ = std::fs::remove_file(install_dir.join("winzap_core.dll"));
            }
        }
    }

    notify(ProgressEvent::Removing(0.85));

    if !keep_data {
        let data = app_data_dir();
        if data.exists() {
            let _ = std::fs::remove_dir_all(&data);
        }
    }

    // Schedule removal of Uninstall.exe and the install directory (only if empty) after exit.
    if install_dir.exists() {
        schedule_self_delete(install_dir, self_exe.as_deref());
    }

    notify(ProgressEvent::Removing(1.0));
    notify(ProgressEvent::Done);
}

#[cfg(windows)]
fn remove_dir_except(dir: &Path, skip_file: Option<&Path>) {
    let Ok(entries) = std::fs::read_dir(dir) else {
        return;
    };
    for entry in entries.flatten() {
        let path = entry.path();
        if let Some(skip) = skip_file {
            if paths_equal(&path, skip) {
                continue;
            }
        }
        // What it is itself: a link to a folder elsewhere goes, not what is in
        // that folder.
        let Ok(kind) = entry.file_type() else {
            continue;
        };
        if kind.is_symlink() {
            let _ = std::fs::remove_dir(&path).or_else(|_| std::fs::remove_file(&path));
        } else if kind.is_dir() {
            remove_dir_except(&path, skip_file);
            let _ = std::fs::remove_dir(&path);
        } else {
            let _ = std::fs::remove_file(&path);
        }
    }
    let _ = std::fs::remove_dir(dir);
}

fn paths_equal(a: &Path, b: &Path) -> bool {
    a.to_string_lossy()
        .eq_ignore_ascii_case(&b.to_string_lossy())
}

#[cfg(windows)]
fn schedule_self_delete(dir: &Path, self_exe: Option<&Path>) {
    use std::os::windows::process::CommandExt;
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    // Windows' own, by their whole paths: a bare name is looked for beside
    // this program and in the current folder first.
    let system = user_folder(
        &windows::Win32::UI::Shell::FOLDERID_System,
        "SystemRoot",
        "System32",
    );
    let exe_path = self_exe
        .map(PathBuf::from)
        .unwrap_or_else(|| dir.join(UNINSTALL_EXE));
    // Only delete Uninstall.exe and remove the install dir if it is now empty (no /s).
    // The paths are handed over as they are, in variables: nothing in them is
    // read as part of the command.
    let _ = std::process::Command::new(system.join("cmd.exe"))
        .raw_arg(
            r#"/D /S /C ""%WZ_PING%" 127.0.0.1 -n 3 >nul & del /f /q "%WZ_EXE%" 2>nul & rd "%WZ_DIR%" 2>nul""#,
        )
        .env("WZ_PING", system.join("ping.exe"))
        .env("WZ_EXE", &exe_path)
        .env("WZ_DIR", dir)
        .current_dir(&system)
        .creation_flags(CREATE_NO_WINDOW)
        .spawn();
}

#[cfg(windows)]
pub fn launch_winzap(install_dir: &Path) {
    use windows::Win32::UI::Shell::ShellExecuteW;
    use windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;
    use windows::core::PCWSTR;

    let exe = install_dir.join(APP_EXE);
    let verb = to_wide("open");
    let file = to_wide(&exe);
    let dir = to_wide(install_dir);
    unsafe {
        ShellExecuteW(
            None,
            PCWSTR(verb.as_ptr()),
            PCWSTR(file.as_ptr()),
            PCWSTR::null(),
            PCWSTR(dir.as_ptr()),
            SW_SHOWNORMAL,
        );
    }
}

#[cfg(windows)]
pub fn pick_folder(owner: windows::Win32::Foundation::HWND, current: &Path) -> Option<PathBuf> {
    use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance, CoTaskMemFree};
    use windows::Win32::UI::Shell::{
        FOS_FORCEFILESYSTEM, FOS_PICKFOLDERS, FileOpenDialog, IFileOpenDialog, IShellItem,
        SHCreateItemFromParsingName, SIGDN_FILESYSPATH,
    };
    use windows::core::PCWSTR;

    let _com = ComGuard::new();
    unsafe {
        let dialog: IFileOpenDialog =
            CoCreateInstance(&FileOpenDialog, None, CLSCTX_INPROC_SERVER).ok()?;
        let opts = dialog.GetOptions().ok()?;
        dialog
            .SetOptions(opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM)
            .ok()?;

        if current.exists() {
            let cur_w = to_wide(current);
            if let Ok(item) =
                SHCreateItemFromParsingName::<_, _, IShellItem>(PCWSTR(cur_w.as_ptr()), None)
            {
                let _ = dialog.SetFolder(&item);
            }
        }

        if dialog.Show(Some(owner)).is_err() {
            return None;
        }
        let item = dialog.GetResult().ok()?;
        let pwstr = item.GetDisplayName(SIGDN_FILESYSPATH).ok()?;
        let path_str = pwstr.to_string().ok();
        CoTaskMemFree(Some(pwstr.0 as *const _));
        path_str.map(PathBuf::from)
    }
}

/// Waits up to `timeout_ms` for a process to end (WinZap closing itself to
/// be updated); returns at once if it has already gone.
#[cfg(windows)]
pub fn wait_for_exit(pid: u32, timeout_ms: u32) {
    use windows::Win32::Foundation::CloseHandle;
    use windows::Win32::System::Threading::{
        OpenProcess, PROCESS_NAME_FORMAT, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE,
        QueryFullProcessImageNameW, WaitForSingleObject,
    };

    if pid == 0 || pid == std::process::id() {
        return;
    }
    unsafe {
        if let Ok(process) = OpenProcess(
            PROCESS_SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            pid,
        ) {
            let mut buf = [0u16; 512];
            let mut len = buf.len() as u32;
            let same_app = QueryFullProcessImageNameW(
                process,
                PROCESS_NAME_FORMAT(0),
                windows::core::PWSTR(buf.as_mut_ptr()),
                &mut len,
            )
            .is_ok()
                && String::from_utf16_lossy(&buf[..len as usize])
                    .to_ascii_lowercase()
                    .ends_with("\\winzap.exe");
            if same_app {
                let _ = WaitForSingleObject(process, timeout_ms);
            }
            let _ = CloseHandle(process);
        }
    }
}

#[cfg(windows)]
pub fn close_running_winzap() {
    use windows::Win32::Foundation::{CloseHandle, HWND, LPARAM, WAIT_OBJECT_0, WPARAM};
    use windows::Win32::System::Diagnostics::ToolHelp::{
        CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW,
        TH32CS_SNAPPROCESS,
    };
    use windows::Win32::System::Threading::{
        OpenProcess, PROCESS_SYNCHRONIZE, PROCESS_TERMINATE, TerminateProcess, WaitForSingleObject,
    };
    use windows::Win32::UI::WindowsAndMessaging::{
        EnumWindows, GetWindowThreadProcessId, PostMessageW, RegisterWindowMessageW, WM_CLOSE,
    };
    use windows::core::{BOOL, w};

    unsafe extern "system" fn close_pid_windows(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let target_pid = lparam.0 as u32;
        let mut pid = 0u32;
        unsafe {
            GetWindowThreadProcessId(hwnd, Some(&mut pid));
            if pid == target_pid {
                // As Quit in its tray menu (app/Tray.cs): closing the window
                // alone only hides it when it is set to close to the tray.
                let quit = RegisterWindowMessageW(w!("WinZap.Quit"));
                if quit != 0 {
                    let _ = PostMessageW(Some(hwnd), quit, WPARAM(0), LPARAM(0));
                }
                let _ = PostMessageW(Some(hwnd), WM_CLOSE, WPARAM(0), LPARAM(0));
            }
        }
        BOOL(1)
    }

    unsafe {
        let Ok(snap) = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) else {
            return;
        };
        let mut entry = PROCESSENTRY32W {
            dwSize: std::mem::size_of::<PROCESSENTRY32W>() as u32,
            ..Default::default()
        };
        if Process32FirstW(snap, &mut entry).is_ok() {
            loop {
                let len = entry
                    .szExeFile
                    .iter()
                    .position(|&c| c == 0)
                    .unwrap_or(entry.szExeFile.len());
                let name = String::from_utf16_lossy(&entry.szExeFile[..len]);
                if name.eq_ignore_ascii_case(APP_EXE) {
                    if let Ok(proc) = OpenProcess(
                        PROCESS_TERMINATE | PROCESS_SYNCHRONIZE,
                        false,
                        entry.th32ProcessID,
                    ) {
                        // Ask WinZap to close gracefully first so DB/backups finish cleanly.
                        let _ = EnumWindows(
                            Some(close_pid_windows),
                            LPARAM(entry.th32ProcessID as isize),
                        );
                        if WaitForSingleObject(proc, 4000) != WAIT_OBJECT_0 {
                            let _ = TerminateProcess(proc, 0);
                            let _ = WaitForSingleObject(proc, 3000);
                        }
                        let _ = CloseHandle(proc);
                    }
                }
                if Process32NextW(snap, &mut entry).is_err() {
                    break;
                }
            }
        }
        let _ = CloseHandle(snap);
    }
    std::thread::sleep(std::time::Duration::from_millis(250));
}

#[cfg(windows)]
fn create_shortcut(lnk_path: &Path, target: &Path, work_dir: &Path) -> windows::core::Result<()> {
    use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance, IPersistFile};
    use windows::Win32::UI::Shell::{IShellLinkW, ShellLink};
    use windows::core::{Interface, PCWSTR};

    if let Some(parent) = lnk_path.parent() {
        let _ = std::fs::create_dir_all(parent);
    }

    let target_w = to_wide(target);
    let dir_w = to_wide(work_dir);
    let lnk_w = to_wide(lnk_path);
    let desc_w = to_wide("WinZap — Native WhatsApp client");

    unsafe {
        let link: IShellLinkW = CoCreateInstance(&ShellLink, None, CLSCTX_INPROC_SERVER)?;
        link.SetPath(PCWSTR(target_w.as_ptr()))?;
        link.SetWorkingDirectory(PCWSTR(dir_w.as_ptr()))?;
        link.SetIconLocation(PCWSTR(target_w.as_ptr()), 0)?;
        link.SetDescription(PCWSTR(desc_w.as_ptr()))?;

        let persist: IPersistFile = link.cast()?;
        persist.Save(PCWSTR(lnk_w.as_ptr()), true)?;
    }
    Ok(())
}

#[cfg(windows)]
struct ComGuard(bool);

#[cfg(windows)]
impl ComGuard {
    fn new() -> Self {
        use windows::Win32::System::Com::{COINIT_APARTMENTTHREADED, CoInitializeEx};
        let ok = unsafe { CoInitializeEx(None, COINIT_APARTMENTTHREADED).is_ok() };
        Self(ok)
    }
}

#[cfg(windows)]
impl Drop for ComGuard {
    fn drop(&mut self) {
        if self.0 {
            unsafe { windows::Win32::System::Com::CoUninitialize() };
        }
    }
}

#[cfg(windows)]
pub fn is_system_dark_mode() -> bool {
    reg_get_dword(
        r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        "AppsUseLightTheme",
    )
    .map(|v| v == 0)
    .unwrap_or(true)
}

#[cfg(windows)]
fn reg_get_string(subkey: &str, value: &str) -> Option<String> {
    use windows::Win32::System::Registry::{
        HKEY, HKEY_CURRENT_USER, KEY_READ, REG_SZ, RegCloseKey, RegOpenKeyExW, RegQueryValueExW,
    };
    use windows::core::PCWSTR;

    let sub_w = to_wide(subkey);
    let val_w = to_wide(value);
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_CURRENT_USER,
            PCWSTR(sub_w.as_ptr()),
            None,
            KEY_READ,
            &mut hkey,
        )
        .is_err()
        {
            return None;
        }
        let mut reg_type = REG_SZ;
        let mut byte_len = 0u32;
        let query = RegQueryValueExW(
            hkey,
            PCWSTR(val_w.as_ptr()),
            None,
            Some(&mut reg_type),
            None,
            Some(&mut byte_len),
        );
        if query.is_err() || byte_len < 2 {
            let _ = RegCloseKey(hkey);
            return None;
        }
        let mut buf = vec![0u16; (byte_len as usize).div_ceil(2)];
        let res = RegQueryValueExW(
            hkey,
            PCWSTR(val_w.as_ptr()),
            None,
            Some(&mut reg_type),
            Some(buf.as_mut_ptr() as *mut u8),
            Some(&mut byte_len),
        );
        let _ = RegCloseKey(hkey);
        if res.is_err() {
            return None;
        }
        let nul = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
        Some(String::from_utf16_lossy(&buf[..nul]))
    }
}

#[cfg(windows)]
fn reg_get_dword(subkey: &str, value: &str) -> Option<u32> {
    use windows::Win32::System::Registry::{
        HKEY, HKEY_CURRENT_USER, KEY_READ, REG_DWORD, RegCloseKey, RegOpenKeyExW, RegQueryValueExW,
    };
    use windows::core::PCWSTR;

    let sub_w = to_wide(subkey);
    let val_w = to_wide(value);
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_CURRENT_USER,
            PCWSTR(sub_w.as_ptr()),
            None,
            KEY_READ,
            &mut hkey,
        )
        .is_err()
        {
            return None;
        }
        let mut data = 0u32;
        let mut byte_len = 4u32;
        let mut reg_type = REG_DWORD;
        let res = RegQueryValueExW(
            hkey,
            PCWSTR(val_w.as_ptr()),
            None,
            Some(&mut reg_type),
            Some(&mut data as *mut u32 as *mut u8),
            Some(&mut byte_len),
        );
        let _ = RegCloseKey(hkey);
        res.is_ok().then_some(data)
    }
}

#[cfg(windows)]
fn reg_set_string(subkey: &str, value: &str, data: &str) -> bool {
    use windows::Win32::System::Registry::{
        HKEY, HKEY_CURRENT_USER, KEY_WRITE, REG_OPTION_NON_VOLATILE, REG_SZ, RegCloseKey,
        RegCreateKeyExW, RegSetValueExW,
    };
    use windows::core::PCWSTR;

    let sub_w = to_wide(subkey);
    let val_w = to_wide(value);
    let data_w = to_wide(data);
    unsafe {
        let mut hkey = HKEY::default();
        if RegCreateKeyExW(
            HKEY_CURRENT_USER,
            PCWSTR(sub_w.as_ptr()),
            None,
            None,
            REG_OPTION_NON_VOLATILE,
            KEY_WRITE,
            None,
            &mut hkey,
            None,
        )
        .is_err()
        {
            return false;
        }
        let bytes = std::slice::from_raw_parts(data_w.as_ptr() as *const u8, data_w.len() * 2);
        let ok = RegSetValueExW(hkey, PCWSTR(val_w.as_ptr()), None, REG_SZ, Some(bytes)).is_ok();
        let _ = RegCloseKey(hkey);
        ok
    }
}

#[cfg(windows)]
fn reg_set_dword(subkey: &str, value: &str, data: u32) -> bool {
    use windows::Win32::System::Registry::{
        HKEY, HKEY_CURRENT_USER, KEY_WRITE, REG_DWORD, REG_OPTION_NON_VOLATILE, RegCloseKey,
        RegCreateKeyExW, RegSetValueExW,
    };
    use windows::core::PCWSTR;

    let sub_w = to_wide(subkey);
    let val_w = to_wide(value);
    unsafe {
        let mut hkey = HKEY::default();
        if RegCreateKeyExW(
            HKEY_CURRENT_USER,
            PCWSTR(sub_w.as_ptr()),
            None,
            None,
            REG_OPTION_NON_VOLATILE,
            KEY_WRITE,
            None,
            &mut hkey,
            None,
        )
        .is_err()
        {
            return false;
        }
        let bytes = data.to_le_bytes();
        let ok =
            RegSetValueExW(hkey, PCWSTR(val_w.as_ptr()), None, REG_DWORD, Some(&bytes)).is_ok();
        let _ = RegCloseKey(hkey);
        ok
    }
}

#[cfg(windows)]
fn reg_delete_value(subkey: &str, value: &str) -> bool {
    use windows::Win32::System::Registry::{
        HKEY, HKEY_CURRENT_USER, KEY_WRITE, RegCloseKey, RegDeleteValueW, RegOpenKeyExW,
    };
    use windows::core::PCWSTR;

    let sub_w = to_wide(subkey);
    let val_w = to_wide(value);
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_CURRENT_USER,
            PCWSTR(sub_w.as_ptr()),
            None,
            KEY_WRITE,
            &mut hkey,
        )
        .is_err()
        {
            return false;
        }
        let ok = RegDeleteValueW(hkey, PCWSTR(val_w.as_ptr())).is_ok();
        let _ = RegCloseKey(hkey);
        ok
    }
}

#[cfg(windows)]
fn reg_delete_tree(subkey: &str) -> bool {
    use windows::Win32::System::Registry::{HKEY_CURRENT_USER, RegDeleteTreeW};
    use windows::core::PCWSTR;

    let sub_w = to_wide(subkey);
    unsafe { RegDeleteTreeW(HKEY_CURRENT_USER, PCWSTR(sub_w.as_ptr())).is_ok() }
}
