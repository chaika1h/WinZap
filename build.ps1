# Builds WinZap into the dist folder.
#
#   .\build.ps1            uses the ready-made engine in prebuilt\ when there is one
#   .\build.ps1 -Engine    builds the engine from source first (needs Rust and the
#                          Visual Studio C++ build tools)
#   .\build.ps1 -Installer also makes the native Fluent installer,
#                          installer\Output\WinZap-Setup-<version>.exe (needs Rust)
#   .\build.ps1 -ReadyToRun publishes it precompiled (starts faster, less memory;
#                          on trial: if WinZap won't start, build without it)
#   .\build.ps1 -Aot       publishes it as Native AOT: all machine code, no JIT
#                          (needs the Visual Studio C++ build tools, as the
#                          engine does; on trial: if it won't start, build without)
#
# Updates (WinZap's updater, app\Updater.cs), from the releases of
# chaika1h/WinZap on GitHub:
#   .\build.ps1 -NewSigningKey
#                          once, ever: makes the key that signs updates, in
#                          %USERPROFILE%\.winzap-release. Keep a copy of that
#                          folder somewhere safe: without signing-private.txt
#                          no update can reach the WinZaps already installed.
#   .\build.ps1 -Aot -Publish [-Notes "What's new"]
#                          builds the installer (as -Installer) and publishes
#                          it there as a release, signed, for every WinZap to
#                          find: from main, as it is on GitHub. Raise <Version>
#                          in app\WinZap.csproj first.
#   ... -Publish -AlsoOld  puts it in chaika1h/WinZap-releases too, the private
#                          repository where the WinZaps up to 0.14.0 look. This
#                          version looks here, so once is enough for them.
param(
    [switch]$Engine, [switch]$Installer, [switch]$ReadyToRun, [switch]$Aot,
    [switch]$Publish, [switch]$AlsoOld, [string]$Notes = '', [switch]$NewSigningKey)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$releaseDir = Join-Path $env:USERPROFILE '.winzap-release'
$releaseRepo = 'chaika1h/WinZap'
$oldReleaseRepo = 'chaika1h/WinZap-releases'
$signingPrivate = Join-Path $releaseDir 'signing-private.txt'
$signingPublic = Join-Path $releaseDir 'signing-public.txt'

# The signing key: ECDSA on P-256, kept as base64 (private: D, X, Y; public:
# X, Y), the form app\Updater.cs reads.
function New-UpdateSigningKey {
    if (Test-Path $signingPrivate) {
        throw "There is a signing key already ($signingPrivate). A new one would make every WinZap already installed refuse updates: keep that one."
    }
    New-Item -ItemType Directory -Force $releaseDir | Out-Null
    $ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try {
        $key = $ecdsa.ExportParameters($true)
        [IO.File]::WriteAllText($signingPrivate, [Convert]::ToBase64String([byte[]]($key.D + $key.Q.X + $key.Q.Y)))
        [IO.File]::WriteAllText($signingPublic, [Convert]::ToBase64String([byte[]]($key.Q.X + $key.Q.Y)))
    } finally {
        $ecdsa.Dispose()
    }
}

function Get-UpdateSigningKey([bool]$withPrivate) {
    $raw = [Convert]::FromBase64String([IO.File]::ReadAllText($signingPrivate).Trim())
    if ($raw.Length -ne 96) { throw "$signingPrivate is not a WinZap signing key." }
    $key = New-Object System.Security.Cryptography.ECParameters
    $key.Curve = [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256
    if ($withPrivate) { $key.D = [byte[]]$raw[0..31] }
    $point = New-Object System.Security.Cryptography.ECPoint
    $point.X = [byte[]]$raw[32..63]
    $point.Y = [byte[]]$raw[64..95]
    $key.Q = $point
    return [System.Security.Cryptography.ECDsa]::Create($key)
}

# The signature of exactly these bytes, as base64 (r and s, 64 bytes).
function Get-UpdateSignature([byte[]]$data) {
    $ecdsa = Get-UpdateSigningKey $true
    try {
        return [Convert]::ToBase64String($ecdsa.SignData($data, [System.Security.Cryptography.HashAlgorithmName]::SHA256))
    } finally {
        $ecdsa.Dispose()
    }
}

if ($NewSigningKey) {
    New-UpdateSigningKey
    Write-Host "Made the signing key in $releaseDir."
    Write-Host 'Keep a copy of that folder somewhere safe.'
    return
}

# Before a long build, all that publishing needs: the key, GitHub's gh, signed
# in, and the source as everyone can read it.
if ($Publish) {
    $Installer = $true
    foreach ($needed in $signingPrivate, $signingPublic) {
        if (-not (Test-Path $needed)) {
            throw "Publishing needs $needed (see -NewSigningKey at the top of build.ps1)."
        }
    }
    $check = Get-UpdateSigningKey $false
    try {
        $point = $check.ExportParameters($false).Q
        if ([Convert]::ToBase64String([byte[]]($point.X + $point.Y)) -ne [IO.File]::ReadAllText($signingPublic).Trim()) {
            throw "$signingPublic is not the public half of $signingPrivate."
        }
    } finally {
        $check.Dispose()
    }
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw 'Publishing uses GitHub CLI: winget install GitHub.cli, then gh auth login.'
    }
    $publisher = gh api user --jq .login
    if ($LASTEXITCODE -ne 0) { throw 'GitHub CLI is not signed in: gh auth login.' }
    # What is given out is what the source says: main, as it is on GitHub.
    $changes = @(git status --porcelain)
    if ($changes.Count -gt 0) { throw "These are not committed: $($changes -join ', ')" }
    git fetch --quiet origin main
    if ($LASTEXITCODE -ne 0) { throw 'GitHub could not be asked for main.' }
    $releaseCommit = "$(git rev-parse HEAD)".Trim()
    if ($releaseCommit -ne "$(git rev-parse FETCH_HEAD)".Trim()) {
        throw 'Publishing is done from main as it is on GitHub: git checkout main, then git pull.'
    }
    if ((gh api "repos/$releaseRepo" --jq .private) -eq 'true') {
        Write-Warning "$releaseRepo is private: no WinZap can find what is published there until it is public."
    }
    if ($AlsoOld -and (gh api "repos/$oldReleaseRepo" --jq .permissions.push) -ne 'true') {
        throw "$publisher can't publish to $oldReleaseRepo."
    }
    Write-Host "Will publish to $releaseRepo as $publisher."
}

# Compilers write where they were run into what they make (Rust and C for their
# errors, the linker for the symbols), so the name of whoever builds, that of
# their folder in C:\Users, would be in every copy given out. It is written over
# with x's, as many as it has letters: nothing else in the file moves.
function Hide-UserFolder([string[]]$files) {
    $latin = [Text.Encoding]::GetEncoding(28591)
    $folderName = $env:USERPROFILE.TrimEnd('\')
    $kept = $folderName.LastIndexOf('\') + 1
    $folders = foreach ($folder in $folderName, $folderName.Replace('\', '/')) {
        foreach ($letters in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
            , @($latin.GetString($letters.GetBytes($folder)), $letters.GetByteCount($folder.Substring(0, $kept)), $letters.GetByteCount('x'))
        }
    }
    foreach ($file in $files) {
        $bytes = [IO.File]::ReadAllBytes($file)
        $text = $latin.GetString($bytes)
        $found = 0
        foreach ($folder in $folders) {
            $written, $from, $step = $folder
            $at = $text.IndexOf($written, [StringComparison]::OrdinalIgnoreCase)
            while ($at -ge 0) {
                for ($i = $at + $from; $i -lt $at + $written.Length; $i += $step) {
                    $bytes[$i] = 0x78
                    if ($step -eq 2) { $bytes[$i + 1] = 0 }
                }
                $found++
                $at = $text.IndexOf($written, $at + $written.Length, [StringComparison]::OrdinalIgnoreCase)
            }
        }
        if ($found -gt 0) {
            [IO.File]::WriteAllBytes($file, $bytes)
            Write-Host "Took your folder's name out of $(Split-Path $file -Leaf) ($found times)."
        }
    }
}

$builtEngine = 'core\target\release\winzap_core.dll'
$prebuiltEngine = 'prebuilt\winzap_core.dll'
$hasEngine = (Test-Path $builtEngine) -or (Test-Path $prebuiltEngine)
$engineStale = $false
if (-not $Engine -and (Test-Path $builtEngine)) {
    $dllTime = (Get-Item $builtEngine).LastWriteTimeUtc
    $newestSrc = Get-ChildItem -Path 'core\src', 'core\Cargo.toml', 'core\Cargo.lock', 'core\vendor' -Recurse -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
    if ($newestSrc -and $newestSrc.LastWriteTimeUtc -gt $dllTime) {
        Write-Host "Engine sources changed ($($newestSrc.Name)); rebuilding winzap_core.dll..." -ForegroundColor Cyan
        $engineStale = $true
    }
}
if ($Engine -or -not $hasEngine -or $engineStale) {
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
        throw 'Rust is not installed (https://rustup.rs) and there is no winzap_core.dll.'
    }
    # libopus (voice messages) is built with CMake. Visual Studio installs
    # one without putting it on PATH: use that when there's no other.
    if (-not (Get-Command cmake -ErrorAction SilentlyContinue)) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (Test-Path $vswhere) {
            foreach ($vs in & $vswhere -all -prerelease -products * -property installationPath) {
                $bin = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin'
                if (Test-Path (Join-Path $bin 'cmake.exe')) { $env:PATH = "$bin;$env:PATH"; break }
            }
        }
        if (-not (Get-Command cmake -ErrorAction SilentlyContinue)) {
            throw 'The engine needs CMake to build its voice encoder: winget install Kitware.CMake, then open a new terminal.'
        }
    }
    cargo build --release --locked --manifest-path core\Cargo.toml
    if ($LASTEXITCODE -ne 0) { throw 'The engine did not build. (If it says that Cargo.lock needs to be updated: cargo update --workspace --manifest-path core\Cargo.toml)' }
}

$built = 'app\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64'
if ($Aot) {
    $output = 'app\bin\aot'
    if (Test-Path $output) { Remove-Item $output -Recurse -Force }
    dotnet publish app\WinZap.csproj -c Release -p:PublishAot=true -p:PublishReadyToRun=false -o $output
} elseif ($ReadyToRun) {
    # Published, which precompiles it (ReadyToRun, see app\WinZap.csproj),
    # into a clean folder, so nothing from an older build stays.
    $output = 'app\bin\publish'
    if (Test-Path $output) { Remove-Item $output -Recurse -Force }
    dotnet publish app\WinZap.csproj -c Release -o $output
} else {
    $output = $built
    dotnet build app\WinZap.csproj -c Release
}
if ($LASTEXITCODE -ne 0) { throw 'The app did not build.' }

# The window's compiled XAML and resource index (App.xbf, MainWindow.xbf,
# WinZap.pri) are what publishing used to leave out: the project now copies
# them (app\WinZap.csproj, PublishCompiledXaml). Checked here all the same,
# and put in from the build if one is still missing or differs, by name.
# (The build's other files the publish lacks are .NET's JIT runtime, which
# a Native AOT exe doesn't use.)
if (($Aot -or $ReadyToRun) -and (Test-Path $built)) {
    $root = (Resolve-Path $built).Path.TrimEnd('\') + '\'
    $fixed = @()
    foreach ($file in Get-ChildItem $built -Recurse -File -Include *.xbf, *.pri, *.xaml) {
        $relative = $file.FullName.Substring($root.Length)
        if ($relative -like 'native\*') { continue }
        $target = Join-Path $output $relative
        if (-not (Test-Path $target)) {
            New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
            Copy-Item $file.FullName $target
            $fixed += "$relative (missing)"
        } elseif ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash $target).Hash) {
            Copy-Item $file.FullName $target -Force
            $fixed += "$relative (differed)"
        }
    }
    if ($fixed.Count -gt 0) {
        Write-Host ''
        Write-Host 'Put in from the build:'
        $fixed | ForEach-Object { Write-Host "  $_" }
    }
}

# A WinZap still running from dist (closing the window only hides it in the
# tray) keeps its files locked: it is closed first so they can be replaced.
$dist = Join-Path (Get-Location) 'dist'
$running = Get-Process WinZap -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($dist, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    Write-Host 'Closing the WinZap running from dist...'
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}
# Windows can hold a file for a moment after its program exits (or an
# antivirus scan can): a few tries before giving up.
for ($try = 1; (Test-Path dist) -and $try -le 10; $try++) {
    try {
        Remove-Item dist -Recurse -Force -ErrorAction Stop
    } catch {
        if ($try -eq 10) {
            $holders = Get-Process -ErrorAction SilentlyContinue | Where-Object {
                try { $_.Modules | Where-Object { $_.FileName -and $_.FileName.StartsWith($dist, [StringComparison]::OrdinalIgnoreCase) } } catch { $null }
            }
            if ($holders) {
                Write-Host 'These programs still use files in dist:'
                $holders | ForEach-Object { Write-Host "  $($_.ProcessName) (process $($_.Id))" }
            }
            throw "dist could not be replaced: close whatever uses it and build again. ($($_.Exception.Message))"
        }
        Start-Sleep -Milliseconds 500
    }
}
Copy-Item $output dist -Recurse
# Debug symbols aren't needed to run it.
Get-ChildItem dist -Recurse -Filter *.pdb | Remove-Item -Force
Hide-UserFolder (Get-ChildItem dist -Recurse -File -Include *.exe, *.dll).FullName

if ($Installer) {
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
        throw 'Rust is not installed (https://rustup.rs) — required to build the Fluent installer.'
    }
    $csproj = Get-Content 'app\WinZap.csproj' -Raw
    if ($csproj -match '<Version>([^<]+)</Version>') {
        $version = $Matches[1].Trim()
    } else {
        $version = (Get-Item 'dist\WinZap.exe').VersionInfo.ProductVersion
    }

    Write-Host ''
    Write-Host "Building native Fluent installer (v$version)..."
    cargo build --release --locked --manifest-path installer\Cargo.toml
    if ($LASTEXITCODE -ne 0) { throw 'The Fluent installer did not build. (If it says that Cargo.lock needs to be updated: cargo update --workspace --manifest-path installer\Cargo.toml)' }

    $outDir = 'installer\Output'
    New-Item -ItemType Directory -Force $outDir | Out-Null
    $setupPath = Join-Path $outDir "WinZap-Setup-$version.exe"
    # A copy, so what cargo made stays as it made it.
    $stub = Join-Path $outDir 'winzap-setup.exe'
    Copy-Item 'installer\target\release\winzap-setup.exe' $stub -Force
    Hide-UserFolder (Get-Item $stub).FullName
    & 'installer\target\release\winzap-pack.exe' $stub 'dist' $setupPath $version
    $packed = $LASTEXITCODE
    Remove-Item $stub
    if ($packed -ne 0) { throw 'Failed to pack the Fluent installer.' }

    $setup = Get-Item $setupPath
    Write-Host ''
    Write-Host "Done. The installer is $($setup.FullName)"

    if ($Publish) {
        # latest.json names the installer and its checksum, and is signed:
        # WinZap runs only an installer that matches a signed latest.json.
        $stage = Join-Path $outDir 'publish'
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
        New-Item -ItemType Directory -Force $stage | Out-Null
        $manifest = [ordered]@{
            version = $version
            file = $setup.Name
            size = $setup.Length
            sha256 = (Get-FileHash $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            notes = $Notes
        }
        $manifestBytes = (New-Object System.Text.UTF8Encoding($false)).GetBytes(($manifest | ConvertTo-Json))
        $manifestPath = Join-Path $stage 'latest.json'
        $signaturePath = Join-Path $stage 'latest.json.sig'
        [IO.File]::WriteAllBytes($manifestPath, $manifestBytes)
        [IO.File]::WriteAllText($signaturePath, (Get-UpdateSignature $manifestBytes))
        $notesPath = Join-Path $stage 'notes.md'
        $releaseNotes = if ($Notes) { $Notes } else { "WinZap $version" }
        [IO.File]::WriteAllText($notesPath, $releaseNotes, (New-Object System.Text.UTF8Encoding($false)))

        Write-Host ''
        Write-Host "Publishing WinZap $version to $releaseRepo..."
        gh release create "v$version" --repo $releaseRepo --target $releaseCommit --title "WinZap $version" --notes-file $notesPath $setup.FullName $manifestPath $signaturePath
        if ($LASTEXITCODE -ne 0) {
            throw "Publishing failed (is there a v$version release already? Raise <Version> in app\WinZap.csproj)."
        }
        if ($AlsoOld) {
            # The same files: the key that signs them is the one those check with.
            gh release create "v$version" --repo $oldReleaseRepo --title "WinZap $version" --notes-file $notesPath $setup.FullName $manifestPath $signaturePath
            if ($LASTEXITCODE -ne 0) {
                throw "It is in $releaseRepo, but not in ${oldReleaseRepo}: make a v$version release there by hand, with $($setup.FullName) and the two latest.json files of $stage."
            }
            Write-Host "In $oldReleaseRepo too, for the WinZaps that still look there."
        }
        Write-Host "Published. Every WinZap with the updater finds $version within a few hours, or at once from Settings, About WinZap, Check for updates."
    }
    return
}
Write-Host ''
Write-Host "Done. Start dist\WinZap.exe"
