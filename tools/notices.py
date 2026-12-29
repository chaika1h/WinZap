"""Writes app/Assets/THIRD-PARTY-NOTICES.txt: the licenses of all that comes
with WinZap, word for word, as they ask of whoever hands it on. Taken from the
packages themselves: Cargo's (the engine's and the installer's) and NuGet's
(the app's), so both have to be here, as they are after a build.

    python tools/notices.py

To be run again when a dependency is added, removed or updated.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "app/Assets/THIRD-PARTY-NOTICES.txt"
TARGET = "x86_64-pc-windows-msvc"
LINE = "#" * 78

# What a license is called, wherever it is in a package; not what only its
# tests or examples come with.
TEXTS = re.compile(r"(licen[sc]e|copying|copyright|notice|unlicense|patents|third-party-notices)", re.I)
CODE = {".rs", ".toml", ".py", ".sh", ".c", ".h", ".html", ".json", ".yml", ".yaml", ".js", ".spdx", ".adoc"}
APART = {"tests", "test", "testdata", "benches", "examples", "docs", "doc", "fuzz", "target", ".git", ".github"}

# These name their license, but don't come with its words.
WRAPPER = """Copyright (c) Ralf Biedert and the openh264-rs contributors

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice, this
   list of conditions and the following disclaimer in the documentation and/or
   other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS
OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN
IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE."""
WORDS = {"openh264": [WRAPPER], "openh264-sys2": [WRAPPER]}

# What people know it by, where the crate's name doesn't say.
KNOWN_AS = {
    "sqlcipher-src": "SQLCipher, with SQLite and LibTomCrypt",
    "opusic-sys": "libopus, the Opus codec",
    "libwebp-sys2": "libwebp",
    "openh264-sys2": "how OpenH264 is spoken to; not OpenH264 itself",
    "libsqlite3-sys": "changed: core/vendor/libsqlite3-sys/WINZAP.md",
}

# The app's packages whose files come with it: name, what it is, its license,
# where it is from, and the files of it that say so. Win2D's own only names an
# address; what is there now is its repository's, the MIT License.
MICROSOFT_MIT = """MIT License

Copyright (c) Microsoft Corporation. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE."""
NUGET = [
    ("microsoft.netcore.app.runtime.nativeaot.win-x64", ".NET", "MIT", "https://github.com/dotnet/runtime",
     ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"]),
    ("microsoft.windowsappsdk.winui", "Windows App SDK (WinUI 3)", "Microsoft's license terms",
     "https://github.com/microsoft/WindowsAppSDK", ["license.txt", "NOTICE.txt"]),
    ("microsoft.windowsappsdk.base", "Windows App SDK (what it is made with)", "each its own",
     "https://github.com/microsoft/WindowsAppSDK", ["NOTICE.txt"]),
    ("microsoft.web.webview2", "WebView2 (comes with WinUI 3; WinZap doesn't use it)", "BSD-3-Clause",
     "https://aka.ms/webview", ["LICENSE.txt", "NOTICE.txt"]),
    ("microsoft.graphics.win2d", "Win2D", "MIT", "https://github.com/microsoft/Win2D", [MICROSOFT_MIT]),
    ("microsoft.windows.sdk.net.ref", "C#/WinRT", "MIT", "https://github.com/microsoft/CsWinRT", [MICROSOFT_MIT]),
    ("libphonenumber-csharp", "libphonenumber-csharp", "Apache-2.0",
     "https://github.com/twcclegg/libphonenumber-csharp", ["Apache-2.0"]),
]

# What is among the app's own files, with its license beside it.
ASSETS = [
    ("PDFium, and what is in it", "BSD-3-Clause, Apache-2.0 and others", "https://pdfium.googlesource.com/pdfium", "PDFium-LICENSE.txt"),
    ("Fluent UI System Icons", "MIT", "https://github.com/microsoft/fluentui-system-icons", "Fonts/FluentIcons-LICENSE.txt"),
    ("Noto Emoji (3D)", "OFL-1.1", "https://github.com/googlefonts/noto-emoji", "Fonts/Noto3DEmoji-LICENSE.txt"),
    ("Unicode CLDR (the emoji's names)", "Unicode-3.0", "https://cldr.unicode.org", "Emoji/LICENSE.txt"),
    ("The doodles behind a chat (ZapFast, Lucide)", "MIT, ISC", "https://github.com/crmne/zapfast", "Wallpaper/LICENSE.txt"),
]

HEAD = f"""WinZap: licenses

WinZap is made with the work of many others. What comes with it is listed here,
and after the list the words of each license, as they were written.
This file is made by tools/notices.py.

WinZap itself:

{{own}}

Not in WinZap, but downloaded by it, each from who makes it:

  OpenH264 Video Codec provided by Cisco Systems, Inc.
      For video calls; Settings can turn it off. Its terms: OpenH264-LICENSE.txt
  sherpa-onnx (Apache-2.0), https://github.com/k2-fsa/sherpa-onnx
      with ONNX Runtime (MIT), https://github.com/microsoft/onnxruntime
  turkish-stt-66m-v2 (mihu Community License), Powered by mihu
      https://huggingface.co/mihuai/turkish-stt-66m-v2
  Kroko-ASR, community models (CC BY-SA), https://huggingface.co/Banafo/Kroko-ASR
  Telegram's TinyASR (GPL-3.0), https://huggingface.co/TelegramMessenger/TinyASR
      ONNX files from https://huggingface.co/istupakov/tinyasr-onnx and
      https://huggingface.co/chaikas/tinyasr-winzap, run with onnx-asr (MIT),
      https://github.com/istupakov/onnx-asr
      The last four only once transcription is turned on.
"""


def read(path):
    raw = path.read_bytes()
    try:
        words = raw.decode("utf-8-sig")
    except UnicodeDecodeError:
        words = raw.decode("cp1252")
    words = words.replace("\r\n", "\n").replace("\r", "\n").replace("\f", "\n")
    return "\n".join(line.rstrip() for line in words.split("\n")).strip("\n")


def crates(manifest):
    """The crates that are in what is built: not those that only build it (but
    those that bring the C code for it, "-src"), nor those that only write code
    for it, and what they need."""
    told = subprocess.run(
        ["cargo", "metadata", "--locked", "--format-version", "1", "--filter-platform", TARGET,
         "--manifest-path", str(ROOT / manifest)],
        check=True, capture_output=True, text=True, encoding="utf-8").stdout
    told = json.loads(told)
    packages = {one["id"]: one for one in told["packages"]}
    nodes = {one["id"]: one for one in told["resolve"]["nodes"]}
    root = told["resolve"]["root"]
    found, next_ones = {}, [root]
    while next_ones:
        one = next_ones.pop()
        package = packages[one]
        if one in found or any("proc-macro" in target["kind"] for target in package["targets"]):
            continue
        found[one] = package
        next_ones += [dep["pkg"] for dep in nodes[one]["deps"]
                      if any(kind["kind"] is None for kind in dep["dep_kinds"]) or packages[dep["pkg"]]["name"].endswith("-src")]
    del found[root]
    return list(found.values())


def texts_in(folder):
    """The licenses at the top of a package, and those further in (of code it
    took from others)."""
    top, within = [], []
    for at, folders, files in os.walk(folder):
        folders[:] = sorted(one for one in folders if one.lower() not in APART)
        for file in sorted(files):
            path = Path(at) / file
            if TEXTS.match(file) and path.suffix.lower() not in CODE or Path(at).name.lower() in ("licenses", "license"):
                (top if Path(at) == Path(folder) else within).append(path)
    return top, within


def chosen(license, top):
    """Of a package that may be had under one license or another, the words of
    one: MIT's, as it is the shortest."""
    if not re.search(r"\bOR\b|/", license or ""):
        return top
    notices = [one for one in top if re.match("notice", one.name, re.I)]
    others = [one for one in top if one not in notices]
    mit = [one for one in others if "mit" in one.name.lower()]
    plain = [one for one in others if "apache" not in one.name.lower()]
    return notices + (mit or plain or others)[:1 if mit else None]


def above(folder):
    """A workspace's license, for one of its crates that has none."""
    for one in list(Path(folder).parents)[:4]:
        top = [path for path in sorted(one.glob("LICEN*")) if path.is_file()]
        if top:
            return top
        if (one / ".git").exists():
            break
    return []


def main():
    packages = {}
    for manifest in ("core/Cargo.toml", "installer/Cargo.toml"):
        for one in crates(manifest):
            packages[(one["name"], one["version"])] = one
    folder = {key: Path(one["manifest_path"]).parent for key, one in packages.items()}
    has = {key: texts_in(folder[key]) for key in packages}
    apache = next(read(path) for key in sorted(has) for path in has[key][0]
                  if "apache" in path.name.lower() and "END OF TERMS AND CONDITIONS" in read(path))

    listed, texts, without = [], {}, []

    def add(name, words):
        # The same words but for spaces and line ends are the same.
        texts.setdefault(re.sub(r"\s+", " ", words).strip().lower(), (words, []))[1].append(name)

    nuget = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    for package, name, license, link, files in NUGET:
        versions = sorted((nuget / package).glob("*"), key=lambda one: [int(n) for n in re.findall(r"\d+", one.name)])
        if not versions:
            sys.exit(f"{package} isn't in {nuget}: build the app first (build.ps1 -Aot)")
        listed.append((f"{name} {versions[-1].name}", license, link))
        for file in files:
            words = apache if file == "Apache-2.0" else file if "\n" in file else read(versions[-1] / file)
            add(f"{name} {versions[-1].name}", words)
    for name, license, link, file in ASSETS:
        listed.append((name, license, link))
        add(name, read(ROOT / "app/Assets" / file))

    listed.append(("The Rust standard library", "MIT OR Apache-2.0", "https://github.com/rust-lang/rust"))
    add("The Rust standard library (Copyright The Rust Project Contributors)", apache)

    for key in sorted(packages):
        one, (top, within) = packages[key], has[key]
        name, license = " ".join(key), one["license"] or ""
        words = [read(path) for path in chosen(license, top)] + WORDS.get(key[0], [])
        if not words:
            words = [read(path) for path in above(folder[key]) if one["source"] and one["source"].startswith("git+")]
        if not words:
            # Another crate of the same project says it for both.
            same = [other for other in sorted(packages) if packages[other]["repository"] and one["repository"]
                    and packages[other]["repository"].removesuffix(".git") == one["repository"].removesuffix(".git") and has[other][0]]
            words = [read(path) for path in chosen(license, has[same[0]][0])] if same else []
        if not words and "Apache-2.0" in license:
            words = [apache]
        if not words:
            without.append(f"{name} ({license})")
        note = f" ({KNOWN_AS[key[0]]})" if key[0] in KNOWN_AS else ""
        listed.append((name + note, license, one["repository"] or f"https://crates.io/crates/{key[0]}"))
        for text in words + [read(path) for path in within]:
            add(name, text)
    if without:
        sys.exit("No license text for: " + ", ".join(without))

    out = [HEAD.format(own="\n".join("  " + line if line else "" for line in read(ROOT / "LICENSE").split("\n"))),
           "In WinZap:\n"]
    out += [f"  {name}\n      {license}, {link}" for name, license, link in listed]
    for words, names in texts.values():
        out.append(f"\n{LINE}\n" + ",\n".join(dict.fromkeys(names)) + f"\n{LINE}\n\n{words}")
    OUT.write_text("\n".join(out) + "\n", encoding="utf-8", newline="\n")
    print(f"{OUT.relative_to(ROOT)}: {len(listed)} listed, {len(texts)} licenses, {OUT.stat().st_size // 1024} KB")


if __name__ == "__main__":
    main()
