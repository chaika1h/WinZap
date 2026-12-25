//! Runs the engine without the Windows app and prints its events, to check
//! the engine on any platform: `cargo run --example console -- <data folder>`.

use std::ffi::CString;

extern "C" fn on_event(json: *const u8, len: usize) {
    let bytes = unsafe { std::slice::from_raw_parts(json, len) };
    let text = String::from_utf8_lossy(bytes);
    let shown: String = text.chars().take(300).collect();
    println!("{shown}");
}

fn main() {
    let dir = std::env::args()
        .nth(1)
        .unwrap_or_else(|| "winzap-data".into());
    let dir = CString::new(dir).unwrap();
    let started = unsafe { winzap_core::wz_start(dir.as_ptr(), on_event) };
    assert_eq!(started, 0, "the engine did not start");
    let seconds = std::env::args()
        .nth(2)
        .and_then(|s| s.parse().ok())
        .unwrap_or(u64::MAX);
    std::thread::sleep(std::time::Duration::from_secs(seconds));
}
