# libsqlite3-sys, vendored for WinZap

libsqlite3-sys 0.40.0 from crates.io, used through `[patch.crates-io]` in
`core/Cargo.toml`, with two changes:

- `build.rs`: with `bundled-sqlcipher`, SQLCipher's crypto is WinZap's own
  (`-DSQLCIPHER_CRYPTO_CUSTOM=winzap_sqlcipher_setup`, implemented in Rust in
  `core/src/cipher.rs`) instead of OpenSSL. Nothing is looked up, linked or
  built for OpenSSL on any platform, so building on Windows needs no Perl or
  OpenSSL install.
- The plain SQLite amalgamation (`sqlite3/`) is left out: only SQLCipher is
  built. Its source is not here: since 0.40 it comes from the sqlcipher-src
  crate (`=420.0.0`: SQLCipher 4.20.0 on SQLite 3.54.1, with its BSD-style
  licence in `sqlcipher/LICENSE-sqlcipher` there). `sqlcipher/` here holds
  only the bindings made from its header.

SQLite before 3.54.0 has RUSTSEC-2026-0459 and memory bugs in FTS5, which
chat search uses; the WhatsApp library asks for 3.54.0 or newer.

To update: copy the new crate version here, remove `sqlite3/`, and make the
same change to the OpenSSL part of `build.rs`. When SQLCipher changes,
compare its `struct sqlcipher_provider` (in sqlcipher-src's `sqlcipher.c`)
with `core/src/cipher.rs`, which fills it in field for field: a difference
there is not a build error. The test
`a_database_an_older_sqlcipher_wrote_still_reads` (`core/src/vault.rs`)
must still pass.

The OpenSSL helpers that change left unused in `build.rs` (`env`,
`find_openssl_dir`, and their imports) are removed too, and the
`rerun-if-changed` for `sqlite3/wasm32-wasi-vfs.c` only names it when it is
there (a missing file would rebuild SQLCipher every time).
