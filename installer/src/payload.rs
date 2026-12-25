use serde::{Deserialize, Serialize};
use std::fs::{self, File};
use std::io::{self, Read, Seek, SeekFrom, Write};
use std::path::{Component, Path, PathBuf};

/// Magic trailer appended to the end of a packed `WinZap-Setup-<ver>.exe`.
/// Binary layout at EOF:
///   [stub_exe_bytes]
///   [brotli_tar_payload (payload_len bytes)]
///   [manifest_json (manifest_len bytes)]
///   [manifest_len: u32 LE]
///   [payload_len: u64 LE]
///   [MAGIC: 8 bytes ("WZPK0001")]
pub const MAGIC: &[u8; 8] = b"WZPK0001";
const FOOTER_LEN: u64 = 4 + 8 + 8;

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
pub struct PayloadManifest {
    pub version: String,
    pub total_bytes: u64,
    pub file_count: u64,
}

#[derive(Debug, Clone)]
pub struct PayloadInfo {
    pub stub_size: u64,
    pub payload_offset: u64,
    pub payload_len: u64,
    pub manifest: PayloadManifest,
}

/// Inspects an executable to see whether a packed WinZap payload is appended.
pub fn inspect_exe(exe_path: &Path) -> io::Result<Option<PayloadInfo>> {
    let mut file = File::open(exe_path)?;
    let file_len = file.metadata()?.len();
    if file_len < FOOTER_LEN {
        return Ok(None);
    }

    file.seek(SeekFrom::End(-(FOOTER_LEN as i64)))?;
    let mut footer = [0u8; FOOTER_LEN as usize];
    file.read_exact(&mut footer)?;

    if &footer[12..20] != MAGIC {
        return Ok(None);
    }

    let manifest_len = u32::from_le_bytes(footer[0..4].try_into().unwrap()) as u64;
    let payload_len = u64::from_le_bytes(footer[4..12].try_into().unwrap());
    let total_trailer = payload_len
        .checked_add(manifest_len)
        .and_then(|v| v.checked_add(FOOTER_LEN))
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "corrupt payload size"))?;

    if total_trailer > file_len {
        return Ok(None);
    }

    let stub_size = file_len - total_trailer;
    let payload_offset = stub_size;
    let manifest_offset = payload_offset + payload_len;

    file.seek(SeekFrom::Start(manifest_offset))?;
    let mut manifest_bytes = vec![0u8; manifest_len as usize];
    file.read_exact(&mut manifest_bytes)?;
    let manifest: PayloadManifest = serde_json::from_slice(&manifest_bytes)
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?;

    Ok(Some(PayloadInfo {
        stub_size,
        payload_offset,
        payload_len,
        manifest,
    }))
}

/// Packs `stub_exe` + brotli-compressed tar of `dist_dir` into `out_exe`.
pub fn pack_installer(
    stub_exe: &Path,
    dist_dir: &Path,
    out_exe: &Path,
    version: &str,
    quality: u32,
) -> io::Result<PayloadManifest> {
    if let Some(parent) = out_exe.parent() {
        fs::create_dir_all(parent)?;
    }

    let mut files = Vec::new();
    collect_files(dist_dir, dist_dir, &mut files)?;
    files.sort_by(|a, b| a.1.cmp(&b.1));

    let mut total_bytes = 0u64;
    for (abs, _) in &files {
        total_bytes += fs::metadata(abs)?.len();
    }
    let manifest = PayloadManifest {
        version: version.to_string(),
        total_bytes,
        file_count: files.len() as u64,
    };

    let mut out = File::create(out_exe)?;
    let mut stub = File::open(stub_exe)?;
    io::copy(&mut stub, &mut out)?;

    let payload_start = out.stream_position()?;
    {
        let mut compressor = brotli::CompressorWriter::new(&mut out, 64 * 1024, quality, 22);
        {
            let mut archive = tar::Builder::new(&mut compressor);
            for (abs, rel) in &files {
                archive.append_path_with_name(abs, rel)?;
            }
            archive.finish()?;
        }
        compressor.flush()?;
    }
    let payload_end = out.stream_position()?;
    let payload_len = payload_end - payload_start;

    let manifest_json =
        serde_json::to_vec(&manifest).map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?;
    let manifest_len = u32::try_from(manifest_json.len())
        .map_err(|_| io::Error::new(io::ErrorKind::InvalidData, "manifest too large"))?;

    out.write_all(&manifest_json)?;
    out.write_all(&manifest_len.to_le_bytes())?;
    out.write_all(&payload_len.to_le_bytes())?;
    out.write_all(MAGIC)?;
    out.flush()?;

    Ok(manifest)
}

/// Copies only the lightweight installer stub (without the payload) to `dest`
/// so `<InstallDir>\Uninstall.exe` stays ~500 KB while providing the full Fluent UI.
pub fn write_stripped_stub(exe_path: &Path, info: &PayloadInfo, dest: &Path) -> io::Result<()> {
    if let Some(parent) = dest.parent() {
        fs::create_dir_all(parent)?;
    }
    let mut src = File::open(exe_path)?.take(info.stub_size);
    let mut dst = File::create(dest)?;
    io::copy(&mut src, &mut dst)?;
    dst.sync_all()
}

/// Writes a small file, on the disk itself when this returns.
fn write_synced(path: &Path, text: &str) -> io::Result<()> {
    let mut file = File::create(path)?;
    file.write_all(text.as_bytes())?;
    file.sync_all()
}

/// Extracts the packed payload into `dest_dir`, invoking `on_progress(extracted_bytes, total_bytes)`,
/// and returns the relative paths of all extracted files (for the uninstall manifest).
/// Fails unless every file that was packed came out whole.
pub fn extract_payload<F>(
    exe_path: &Path,
    info: &PayloadInfo,
    dest_dir: &Path,
    mut on_progress: F,
) -> io::Result<Vec<PathBuf>>
where
    F: FnMut(u64, u64),
{
    fs::create_dir_all(dest_dir)?;

    let mut file = File::open(exe_path)?;
    file.seek(SeekFrom::Start(info.payload_offset))?;
    let limited = file.take(info.payload_len);
    let decompressor = brotli::Decompressor::new(limited, 64 * 1024);
    let mut archive = tar::Archive::new(decompressor);

    let total = info.manifest.total_bytes.max(1);
    let mut extracted = 0u64;
    let mut buf = vec![0u8; 64 * 1024];
    let mut installed_files = Vec::new();

    for entry_res in archive.entries()? {
        let mut entry = entry_res?;
        let rel = entry.path()?.into_owned();
        let target = safe_join(dest_dir, &rel)?;

        if entry.header().entry_type().is_dir() {
            fs::create_dir_all(&target)?;
            continue;
        }
        if !entry.header().entry_type().is_file() {
            continue;
        }
        if let Some(parent) = target.parent() {
            fs::create_dir_all(parent)?;
        }

        let mut out = File::create(&target)?;
        loop {
            let n = entry.read(&mut buf)?;
            if n == 0 {
                break;
            }
            out.write_all(&buf[..n])?;
            extracted = extracted.saturating_add(n as u64);
            on_progress(extracted.min(total), total);
        }
        // On the disk itself before it takes an old file's place: a power
        // cut soon after would leave it empty.
        out.sync_all()?;
        installed_files.push(rel);
    }

    if extracted != info.manifest.total_bytes
        || installed_files.len() as u64 != info.manifest.file_count
    {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "the setup file is damaged",
        ));
    }
    on_progress(total, total);
    Ok(installed_files)
}

fn collect_files(root: &Path, current: &Path, out: &mut Vec<(PathBuf, PathBuf)>) -> io::Result<()> {
    for entry in fs::read_dir(current)? {
        let entry = entry?;
        let path = entry.path();
        let meta = entry.metadata()?;
        if meta.is_dir() {
            collect_files(root, &path, out)?;
        } else if meta.is_file() {
            let rel = path
                .strip_prefix(root)
                .map_err(|e| io::Error::new(io::ErrorKind::InvalidInput, e))?
                .to_path_buf();
            out.push((path, rel));
        }
    }
    Ok(())
}

pub fn safe_join(base: &Path, rel: &Path) -> io::Result<PathBuf> {
    let mut clean = PathBuf::from(base);
    for comp in rel.components() {
        match comp {
            Component::Normal(part) => clean.push(part),
            Component::CurDir => {}
            _ => {
                return Err(io::Error::new(
                    io::ErrorKind::InvalidData,
                    format!("unsafe archive path: {}", rel.display()),
                ));
            }
        }
    }
    Ok(clean)
}

pub const INSTALL_MANIFEST: &str = "installed-files.txt";

/// Where an install does its work: inside the install folder, so that a
/// file gets to its place by a rename. In it: `new` (the new version), `old`
/// (what it replaced) and, while files change places, [`SWAPPING`], which
/// lists the files the version before doesn't have: undone, they go.
const WORK_DIR: &str = ".winzap-update";
const SWAPPING: &str = "swapping";

/// Puts the packed files in `install_dir`, all of them or none. They are
/// unpacked beside the old ones first; only when they are all there do they
/// change places with them. If one can't (it is in use, say), everything
/// goes back as it was, so what is there is always one whole version.
/// Files of the version before that this one doesn't have go away.
///
/// `uninstaller` is the name the setup's own stub is kept under.
pub fn install_payload<F>(
    exe_path: &Path,
    info: &PayloadInfo,
    install_dir: &Path,
    uninstaller: &str,
    on_progress: F,
) -> io::Result<()>
where
    F: FnMut(u64, u64),
{
    fs::create_dir_all(install_dir)?;
    undo_interrupted(install_dir)?;
    let work = free_work_dir(install_dir);
    let result = unpack_and_swap(exe_path, info, install_dir, &work, uninstaller, on_progress);
    // Left alone while the old files are still in it.
    if !work.join(SWAPPING).exists() {
        let _ = fs::remove_dir_all(&work);
    }
    result
}

fn unpack_and_swap<F>(
    exe_path: &Path,
    info: &PayloadInfo,
    install_dir: &Path,
    work: &Path,
    uninstaller: &str,
    on_progress: F,
) -> io::Result<()>
where
    F: FnMut(u64, u64),
{
    let fresh = work.join("new");
    let mut files = extract_payload(exe_path, info, &fresh, on_progress)?;
    write_stripped_stub(exe_path, info, &fresh.join(uninstaller))?;
    files.push(PathBuf::from(uninstaller));
    files.push(PathBuf::from(INSTALL_MANIFEST));
    // Every file WinZap installed, so that uninstalling deletes our own files
    // alone, and never one of the user's in a folder they chose.
    let list: String = files.iter().map(|rel| listed(rel) + "\n").collect();
    write_synced(&fresh.join(INSTALL_MANIFEST), &list)?;

    let kept: std::collections::HashSet<String> =
        files.iter().map(|rel| listed(rel).to_lowercase()).collect();
    let gone: Vec<PathBuf> = fs::read_to_string(install_dir.join(INSTALL_MANIFEST))
        .unwrap_or_default()
        .lines()
        .map(str::trim)
        .filter(|line| !line.is_empty() && !kept.contains(&line.replace('\\', "/").to_lowercase()))
        .map(PathBuf::from)
        // Never anything outside the folder.
        .filter(|rel| safe_join(install_dir, rel).is_ok())
        .collect();

    swap(install_dir, work, &files, &gone)?;
    prune_dirs(install_dir, &gone);
    Ok(())
}

/// A file as the list of installed files has it.
fn listed(rel: &Path) -> String {
    rel.to_string_lossy().replace('\\', "/")
}

/// The new files take the old ones' places. Undone if any of it fails.
fn swap(install_dir: &Path, work: &Path, files: &[PathBuf], gone: &[PathBuf]) -> io::Result<()> {
    let (fresh, old) = (work.join("new"), work.join("old"));
    let marker = work.join(SWAPPING);
    let added: String = files
        .iter()
        .filter(|rel| !is_file(&install_dir.join(rel)))
        .map(|rel| listed(rel) + "\n")
        .collect();
    write_synced(&marker, &added)?;

    let (mut away, mut placed) = (Vec::new(), Vec::new());
    let result = (|| {
        for rel in gone.iter().chain(files) {
            let target = install_dir.join(rel);
            if is_file(&target) {
                move_file(&target, &old.join(rel))?;
                away.push(rel.clone());
            }
        }
        // A file can take the name of a folder the version before had.
        prune_dirs(install_dir, &away);
        for rel in files {
            move_file(&fresh.join(rel), &install_dir.join(rel))?;
            placed.push(rel.clone());
        }
        // The last step: while it is there, the next install puts the old
        // version back. Not to be rid of it is to have failed.
        patiently(|| fs::remove_file(&marker))
    })();
    let Err(error) = result else {
        return Ok(());
    };

    let mut undone = Ok(());
    for rel in placed.iter().rev() {
        undone = undone.and(move_file(&install_dir.join(rel), &fresh.join(rel)));
    }
    prune_dirs(install_dir, &placed);
    for rel in away.iter().rev() {
        undone = undone.and(move_file(&old.join(rel), &install_dir.join(rel)));
    }
    // Still marked if something is stuck: the next install tries again.
    if undone.is_ok() {
        let _ = patiently(|| fs::remove_file(&marker));
    }
    Err(error)
}

fn is_file(path: &Path) -> bool {
    fs::symlink_metadata(path).is_ok_and(|found| !found.is_dir())
}

/// Whether an install was cut off (a power cut) as files changed places:
/// some of the version before is still in its work folder.
pub fn was_interrupted(install_dir: &Path) -> bool {
    work_dirs(install_dir)
        .iter()
        .any(|work| work.join(SWAPPING).exists())
}

/// Puts back the version an install that was cut off had begun to replace.
fn undo_interrupted(install_dir: &Path) -> io::Result<()> {
    for work in work_dirs(install_dir) {
        let marker = work.join(SWAPPING);
        if marker.exists() {
            // The new version's own files first: nothing else would ever
            // remove them.
            let added: Vec<PathBuf> = fs::read_to_string(&marker)
                .unwrap_or_default()
                .lines()
                .map(PathBuf::from)
                .filter(|rel| !rel.as_os_str().is_empty() && safe_join(install_dir, rel).is_ok())
                .collect();
            for rel in &added {
                let target = install_dir.join(rel);
                if is_file(&target) {
                    patiently(|| fs::remove_file(&target))?;
                }
            }
            prune_dirs(install_dir, &added);
            let old = work.join("old");
            let mut files = Vec::new();
            if old.exists() {
                collect_files(&old, &old, &mut files)?;
            }
            for (from, rel) in files {
                move_file(&from, &install_dir.join(rel))?;
            }
            patiently(|| fs::remove_file(&marker))?;
        }
        let _ = fs::remove_dir_all(&work);
    }
    Ok(())
}

fn work_dirs(install_dir: &Path) -> Vec<PathBuf> {
    fs::read_dir(install_dir)
        .into_iter()
        .flatten()
        .flatten()
        .filter(|entry| entry.file_name().to_string_lossy().starts_with(WORK_DIR))
        .map(|entry| entry.path())
        .filter(|path| path.is_dir())
        .collect()
}

/// A work folder that isn't there yet: an earlier one stays when a file in
/// it is still in use.
fn free_work_dir(install_dir: &Path) -> PathBuf {
    let first = install_dir.join(WORK_DIR);
    if !first.exists() {
        return first;
    }
    (2..)
        .map(|number| install_dir.join(format!("{WORK_DIR}-{number}")))
        .find(|path| !path.exists())
        .unwrap_or(first)
}

fn move_file(from: &Path, to: &Path) -> io::Result<()> {
    let moved = match to.parent() {
        Some(parent) => fs::create_dir_all(parent),
        None => Ok(()),
    }
    .and_then(|()| patiently(|| fs::rename(from, to)));
    let name = to.file_name().unwrap_or_default().to_string_lossy();
    moved.map_err(|error| io::Error::new(error.kind(), format!("{name}: {error}")))
}

/// Tries again for a few seconds: an antivirus or the search index can have
/// a file open for a moment. (Only Windows refuses a file in use.)
fn patiently(mut action: impl FnMut() -> io::Result<()>) -> io::Result<()> {
    let mut tries = if cfg!(windows) { 25 } else { 0 };
    loop {
        match action() {
            Err(error) if tries > 0 && error.kind() != io::ErrorKind::NotFound => {
                tries -= 1;
                std::thread::sleep(std::time::Duration::from_millis(200));
            }
            result => return result,
        }
    }
}

/// Removes the folders these files were in, those left empty.
fn prune_dirs(install_dir: &Path, files: &[PathBuf]) {
    let mut dirs: Vec<&Path> = files
        .iter()
        .flat_map(|rel| rel.ancestors().skip(1))
        .filter(|dir| !dir.as_os_str().is_empty())
        .collect();
    // The deepest first; remove_dir only removes empty ones.
    dirs.sort_by_key(|dir| std::cmp::Reverse(dir.components().count()));
    dirs.dedup();
    for dir in dirs {
        let _ = fs::remove_dir(install_dir.join(dir));
    }
}

/// Removes only the files listed in `<install_dir>/installed-files.txt` (except
/// `skip_file`) and prunes any subdirectories that become empty. Returns `true`
/// if a manifest was found and processed.
pub fn remove_manifest_files(install_dir: &Path, skip_file: Option<&Path>) -> bool {
    let manifest_path = install_dir.join(INSTALL_MANIFEST);
    let Ok(content) = fs::read_to_string(&manifest_path) else {
        return false;
    };
    let same = |a: &Path, b: &Path| {
        a.to_string_lossy()
            .eq_ignore_ascii_case(&b.to_string_lossy())
    };
    let mut removed = Vec::new();
    for line in content.lines().map(str::trim).filter(|l| !l.is_empty()) {
        let rel = Path::new(line);
        let Ok(target) = safe_join(install_dir, rel) else {
            continue;
        };
        if skip_file.is_some_and(|skip| same(&target, skip)) {
            continue;
        }
        let _ = fs::remove_file(&target);
        removed.push(rel.to_path_buf());
    }
    let _ = fs::remove_file(&manifest_path);
    for work in work_dirs(install_dir) {
        let _ = fs::remove_dir_all(work);
    }
    prune_dirs(install_dir, &removed);
    let _ = fs::remove_dir(install_dir);
    true
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn temp_dir(name: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let dir = std::env::temp_dir().join(format!("winzap_pack_test_{name}_{nanos}"));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    #[test]
    fn roundtrip_pack_inspect_extract_and_strip_stub() {
        let root = temp_dir("roundtrip");
        let stub = root.join("stub.exe");
        let dist = root.join("dist");
        let packed = root.join("WinZap-Setup.exe");
        let out_dir = root.join("installed");
        let stripped = root.join("Uninstall.exe");

        let stub_bytes = b"MZ_FAKE_STUB_HEADER_1234567890";
        fs::write(&stub, stub_bytes).unwrap();
        fs::create_dir_all(dist.join("Assets")).unwrap();
        fs::write(dist.join("WinZap.exe"), vec![42u8; 4096]).unwrap();
        fs::write(dist.join("Assets").join("readme.txt"), b"Merhaba WinZap!").unwrap();

        let manifest = pack_installer(&stub, &dist, &packed, "0.9.0", 4).unwrap();
        assert_eq!(manifest.version, "0.9.0");
        assert_eq!(manifest.file_count, 2);
        assert_eq!(manifest.total_bytes, 4096 + 15);

        let info = inspect_exe(&packed)
            .unwrap()
            .expect("payload should be found");
        assert_eq!(info.stub_size, stub_bytes.len() as u64);
        assert_eq!(info.manifest, manifest);

        // Unpacked stub must return None
        assert!(inspect_exe(&stub).unwrap().is_none());

        let mut last = 0u64;
        let extracted_files = extract_payload(&packed, &info, &out_dir, |done, total| {
            assert!(done <= total);
            last = done;
        })
        .unwrap();
        assert_eq!(last, manifest.total_bytes);
        assert_eq!(extracted_files.len(), 2);
        assert_eq!(
            fs::read(out_dir.join("WinZap.exe")).unwrap(),
            vec![42u8; 4096]
        );
        assert_eq!(
            fs::read(out_dir.join("Assets").join("readme.txt")).unwrap(),
            b"Merhaba WinZap!"
        );

        // Verify manifest-based uninstall deletes only installed files and preserves user files.
        fs::write(out_dir.join("user-notes.txt"), b"keep me").unwrap();
        let list: Vec<String> = extracted_files.iter().map(|rel| listed(rel)).collect();
        fs::write(out_dir.join(INSTALL_MANIFEST), list.join("\n")).unwrap();
        assert!(remove_manifest_files(&out_dir, None));
        assert!(!out_dir.join("WinZap.exe").exists());
        assert!(!out_dir.join("Assets").join("readme.txt").exists());
        assert!(!out_dir.join("Assets").exists());
        assert_eq!(
            fs::read(out_dir.join("user-notes.txt")).unwrap(),
            b"keep me"
        );

        write_stripped_stub(&packed, &info, &stripped).unwrap();
        assert_eq!(fs::read(&stripped).unwrap(), stub_bytes);
        assert!(inspect_exe(&stripped).unwrap().is_none());

        let _ = fs::remove_dir_all(&root);
    }

    /// A setup with these files (their text is their version).
    fn setup(root: &Path, version: &str, files: &[&str]) -> (PathBuf, PayloadInfo) {
        let (stub, dist) = (root.join("stub.exe"), root.join(format!("dist-{version}")));
        fs::write(&stub, format!("stub {version}")).unwrap();
        for rel in files {
            let path = dist.join(rel);
            fs::create_dir_all(path.parent().unwrap()).unwrap();
            fs::write(path, version).unwrap();
        }
        let packed = root.join(format!("setup-{version}.exe"));
        pack_installer(&stub, &dist, &packed, version, 4).unwrap();
        let info = inspect_exe(&packed).unwrap().unwrap();
        (packed, info)
    }

    fn install(root: &Path, version: &str, files: &[&str]) -> io::Result<()> {
        let (packed, info) = setup(root, version, files);
        install_payload(
            &packed,
            &info,
            &root.join("app"),
            "Uninstall.exe",
            |_, _| {},
        )
    }

    /// Everything in the folder: name and text, but for the list of files.
    fn inside(dir: &Path) -> Vec<(String, String)> {
        let mut files = Vec::new();
        collect_files(dir, dir, &mut files).unwrap();
        let mut found: Vec<_> = files
            .iter()
            .filter(|(_, rel)| rel != Path::new(INSTALL_MANIFEST))
            .map(|(path, rel)| (listed(rel), fs::read_to_string(path).unwrap()))
            .collect();
        found.sort();
        found
    }

    fn all(version: &str, files: &[&str]) -> Vec<(String, String)> {
        let mut all: Vec<_> = files
            .iter()
            .map(|name| ((*name).to_owned(), version.to_owned()))
            .collect();
        all.push(("Uninstall.exe".to_owned(), format!("stub {version}")));
        all.sort();
        all
    }

    #[test]
    fn an_update_leaves_the_new_version_alone() {
        let root = temp_dir("update");
        let app = root.join("app");
        install(&root, "1", &["WinZap.exe", "Old/gone.dll", "Assets/a.png"]).unwrap();
        assert_eq!(
            inside(&app),
            all("1", &["WinZap.exe", "Old/gone.dll", "Assets/a.png"])
        );
        fs::write(app.join("mine.txt"), "mine").unwrap();
        install(&root, "2", &["WinZap.exe", "Assets/a.png", "new.dll"]).unwrap();
        let mut now = all("2", &["WinZap.exe", "Assets/a.png", "new.dll"]);
        now.push(("mine.txt".to_owned(), "mine".to_owned()));
        now.sort();
        assert_eq!(inside(&app), now, "no old file, and the user's own kept");
        assert!(!app.join("Old").exists());
        assert!(work_dirs(&app).is_empty());
        // The list is this version's.
        assert!(remove_manifest_files(&app, None));
        assert_eq!(inside(&app), [("mine.txt".to_owned(), "mine".to_owned())]);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn an_update_that_fails_leaves_the_old_version_whole() {
        let root = temp_dir("fails");
        let app = root.join("app");
        let first = ["WinZap.exe", "Old/gone.dll", "a.dll"];
        install(&root, "1", &first).unwrap();
        let before = inside(&app);
        let list = fs::read_to_string(app.join(INSTALL_MANIFEST)).unwrap();
        // Something in the way of one of the last files: the rest is in place.
        fs::create_dir(app.join("z.dll")).unwrap();
        assert!(install(&root, "2", &["WinZap.exe", "a.dll", "b.dll", "z.dll"]).is_err());
        assert_eq!(inside(&app), before);
        assert_eq!(
            fs::read_to_string(app.join(INSTALL_MANIFEST)).unwrap(),
            list
        );
        assert!(work_dirs(&app).is_empty());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn a_damaged_setup_touches_nothing() {
        let root = temp_dir("damaged");
        let app = root.join("app");
        install(&root, "1", &["WinZap.exe", "a.dll"]).unwrap();
        let before = inside(&app);
        let (packed, mut info) = setup(&root, "2", &["WinZap.exe", "a.dll"]);
        info.manifest.file_count += 1;
        assert!(install_payload(&packed, &info, &app, "Uninstall.exe", |_, _| {}).is_err());
        assert_eq!(inside(&app), before);
        info.manifest.file_count -= 1;
        info.payload_len /= 2;
        assert!(install_payload(&packed, &info, &app, "Uninstall.exe", |_, _| {}).is_err());
        assert_eq!(inside(&app), before);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn an_update_that_was_cut_off_is_undone_first() {
        let root = temp_dir("cut");
        let app = root.join("app");
        install(&root, "1", &["WinZap.exe", "a.dll", "b.dll"]).unwrap();
        let before = inside(&app);
        // As a power cut leaves it: two old files away, one new one in place.
        let old = app.join(WORK_DIR).join("old");
        fs::create_dir_all(&old).unwrap();
        fs::rename(app.join("WinZap.exe"), old.join("WinZap.exe")).unwrap();
        fs::rename(app.join("a.dll"), old.join("a.dll")).unwrap();
        fs::write(app.join("a.dll"), "2").unwrap();
        fs::write(app.join(WORK_DIR).join(SWAPPING), "").unwrap();
        assert!(was_interrupted(&app));
        // Even when the install that finds it so fails.
        let (packed, mut info) = setup(&root, "3", &["WinZap.exe", "a.dll"]);
        info.manifest.file_count += 1;
        assert!(install_payload(&packed, &info, &app, "Uninstall.exe", |_, _| {}).is_err());
        assert!(!was_interrupted(&app));
        assert_eq!(inside(&app), before);
        info.manifest.file_count -= 1;
        install_payload(&packed, &info, &app, "Uninstall.exe", |_, _| {}).unwrap();
        assert_eq!(inside(&app), all("3", &["WinZap.exe", "a.dll"]));
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn a_cut_off_update_leaves_none_of_its_own_files() {
        let root = temp_dir("orphans");
        let app = root.join("app");
        install(&root, "1", &["WinZap.exe", "Data"]).unwrap();
        let before = inside(&app);
        // The power went just before the end: all of it in place, "Data" a
        // folder now, but the update not said to be done.
        let (packed, info) = setup(&root, "2", &["WinZap.exe", "Data/a.bin", "New/b.dll"]);
        let work = app.join(WORK_DIR);
        let (fresh, old) = (work.join("new"), work.join("old"));
        extract_payload(&packed, &info, &fresh, |_, _| {}).unwrap();
        fs::write(work.join(SWAPPING), "Data/a.bin\nNew/b.dll\n").unwrap();
        for rel in ["WinZap.exe", "Data"] {
            move_file(&app.join(rel), &old.join(rel)).unwrap();
        }
        for rel in ["WinZap.exe", "Data/a.bin", "New/b.dll"] {
            move_file(&fresh.join(rel), &app.join(rel)).unwrap();
        }
        undo_interrupted(&app).unwrap();
        assert_eq!(inside(&app), before);
        assert!(!app.join("New").exists());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn a_file_and_a_folder_can_change_places() {
        let root = temp_dir("kinds");
        let app = root.join("app");
        install(&root, "1", &["WinZap.exe", "Data", "Lib/x.dll"]).unwrap();
        let before = inside(&app);
        // First one that fails half way, and is undone.
        fs::create_dir(app.join("z.dll")).unwrap();
        let next = ["WinZap.exe", "Data/a.bin", "Lib", "z.dll"];
        assert!(install(&root, "2", &next).is_err());
        assert_eq!(inside(&app), before);
        assert!(work_dirs(&app).is_empty());
        fs::remove_dir(app.join("z.dll")).unwrap();
        install(&root, "3", &next).unwrap();
        assert_eq!(inside(&app), all("3", &next));
        install(&root, "4", &["WinZap.exe", "Data", "Lib/x.dll"]).unwrap();
        assert_eq!(inside(&app), all("4", &["WinZap.exe", "Data", "Lib/x.dll"]));
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn what_an_earlier_update_left_is_not_put_back() {
        let root = temp_dir("left");
        let app = root.join("app");
        install(&root, "1", &["WinZap.exe"]).unwrap();
        // A file in use kept its work folder there; its update was done.
        let old = app.join(WORK_DIR).join("old");
        fs::create_dir_all(&old).unwrap();
        fs::write(old.join("WinZap.exe"), "0").unwrap();
        assert!(!was_interrupted(&app));
        install(&root, "2", &["WinZap.exe"]).unwrap();
        assert_eq!(inside(&app), all("2", &["WinZap.exe"]));
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn safe_join_blocks_traversal() {
        let base = Path::new("/tmp/install");
        assert!(safe_join(base, Path::new("../evil.dll")).is_err());
        assert!(safe_join(base, Path::new("sub/../../evil.dll")).is_err());
        assert_eq!(
            safe_join(base, Path::new("Assets/WinZap.ico")).unwrap(),
            PathBuf::from("/tmp/install/Assets/WinZap.ico")
        );
    }
}
