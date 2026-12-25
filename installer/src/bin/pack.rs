#[allow(dead_code)]
#[path = "../payload.rs"]
mod payload;

use std::env;
use std::path::PathBuf;
use std::process;

fn main() {
    let args: Vec<String> = env::args().collect();
    if args.len() < 5 {
        eprintln!("Usage: winzap-pack <stub.exe> <dist_dir> <output.exe> <version> [quality]");
        process::exit(2);
    }

    let stub = PathBuf::from(&args[1]);
    let dist = PathBuf::from(&args[2]);
    let output = PathBuf::from(&args[3]);
    let version = &args[4];
    let quality: u32 = args.get(5).and_then(|s| s.parse().ok()).unwrap_or(6);

    match payload::pack_installer(&stub, &dist, &output, version, quality) {
        Ok(manifest) => {
            let out_size = std::fs::metadata(&output).map(|m| m.len()).unwrap_or(0);
            println!(
                "Packed WinZap {} ({} files, {:.1} MB -> {:.1} MB): {}",
                manifest.version,
                manifest.file_count,
                manifest.total_bytes as f64 / (1024.0 * 1024.0),
                out_size as f64 / (1024.0 * 1024.0),
                output.display()
            );
        }
        Err(err) => {
            eprintln!("Failed to pack installer: {err}");
            process::exit(1);
        }
    }
}
