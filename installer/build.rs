fn main() {
    println!("cargo:rerun-if-changed=setup.manifest");
    println!("cargo:rerun-if-changed=../app/Assets/WinZap.ico");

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
