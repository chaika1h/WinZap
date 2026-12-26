fn main() {
    println!("cargo:rerun-if-changed=setup.manifest");
    println!("cargo:rerun-if-changed=../app/Assets/WinZap.ico");

    // The libraries it is linked with are looked for in Windows' own folder
    // only (LOAD_LIBRARY_SEARCH_SYSTEM32), never beside the setup file.
    let target = |what: &str| std::env::var(format!("CARGO_CFG_TARGET_{what}")).unwrap_or_default();
    if target("OS") == "windows" && target("ENV") == "msvc" {
        println!("cargo:rustc-link-arg-bin=winzap-setup=/DEPENDENTLOADFLAG:0x800");
    }

    #[cfg(windows)]
    {
        if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("windows") {
            let mut res = winresource::WindowsResource::new();
            res.set_icon("../app/Assets/WinZap.ico");
            res.set_manifest_file("setup.manifest");
            res.set("ProductName", "WinZap Setup");
            res.set("FileDescription", "WinZap Installer");
            res.compile().expect("failed to compile Windows resources");
        }
    }
}
