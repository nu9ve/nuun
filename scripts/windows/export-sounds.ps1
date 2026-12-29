# Los sonidos de nüün, hechos con el motor de la suite (nu9ve-sound-v1 §4, camino A): compila `nu9ve-sound-export`, de la
# copia fijada del core, y deja en build\sounds, fuera de git, sólo las voces y los gestos que nüün usa. Nuun.csproj los
# lleva como Assets\sounds\<voz>\<gesto>-<n>.wav, y package-msix.ps1 no empaqueta sin ellos.
#
# Compila una copia de los dos crates en build\sound-exporter: hacerlo en vendor\ dejaría ahí un Cargo.lock que no es de la
# copia fijada. Parte del Cargo.lock del motor, así que usa las versiones que ya están en este equipo (--offline).
#
# Uso: powershell -NoProfile -File scripts\windows\export-sounds.ps1 [-Out build\sounds]
param([string]$Out = 'build\sounds')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
# rustup deja cargo en ~\.cargo\bin, que una terminal nueva no siempre tiene en el PATH.
$cargoBin = Join-Path $env:USERPROFILE '.cargo\bin'
if (-not (Get-Command cargo -ErrorAction SilentlyContinue) -and (Test-Path (Join-Path $cargoBin 'cargo.exe'))) { $env:PATH = "$cargoBin;$env:PATH" }

# Una voz por skin (SoundVoices.ForSkin): Cristal claro y oscuro, Macintosh, Windows 9x, Terminal y Gótico.
$voices = 'light', 'dark', 'pixel', 'win99', 'matrix', 'sangre'
# Un gesto por señal de Nuun\Platform\Sounds.cs: Tab, WindowOpen, SpaceEntered, JobFailed y JobSucceeded.
$gestures = 'tab', 'open', 'shift', 'error', 'success'

Push-Location $repo
try {
    $crates = 'vendor\nu9ve-core\rust'
    foreach ($crate in 'nu9ve-sound', 'nu9ve-json') {
        if (-not (Test-Path "$crates\$crate\Cargo.toml")) { throw "Falta $crates\$crate en la copia fijada del core" }
        # Copia las fechas también: sin cambios en el core, cargo no compila otra vez.
        robocopy "$crates\$crate" "build\sound-exporter\$crate" /MIR /XF Cargo.lock /XD target /NJH /NJS /NFL /NDL /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "No se pudo copiar $crate" }
    }
    Copy-Item 'engine\Cargo.lock' 'build\sound-exporter\nu9ve-sound\Cargo.lock' -Force
    # Con el Rust del motor: fuera de engine\ mandaría el de omisión del equipo, que puede ser otro o no estar completo.
    $previousToolchain = $env:RUSTUP_TOOLCHAIN
    $env:RUSTUP_TOOLCHAIN = [regex]::Match((Get-Content 'engine\rust-toolchain.toml' -Raw), 'channel\s*=\s*"([^"]+)"').Groups[1].Value
    try {
        cargo build --release --offline --manifest-path 'build\sound-exporter\nu9ve-sound\Cargo.toml' --target-dir 'build\sound-exporter\target' --bin nu9ve-sound-export
        if ($LASTEXITCODE -ne 0) { throw 'cargo build del exportador de sonidos falló' }
    } finally { $env:RUSTUP_TOOLCHAIN = $previousToolchain }

    # El exportador nunca borra: una voz o un gesto que nüün dejó de usar se iría en el paquete. Sólo se vacía una carpeta suya.
    if (Test-Path $Out) {
        $previous = Join-Path $Out 'manifest.json'
        if ((Test-Path $previous) -and (Get-Content $previous -Raw -Encoding UTF8 | ConvertFrom-Json).source.engine -eq 'nu9ve-sound') { Remove-Item $Out -Recurse -Force }
        elseif (Get-ChildItem $Out -Force | Select-Object -First 1) { throw "$Out tiene algo que no es de este script; elige otra carpeta con -Out" }
    }
    $commit = (Select-String -Path 'vendor\nu9ve-core\SOURCE' -Pattern '^commit=(\S+)').Matches[0].Groups[1].Value
    & 'build\sound-exporter\target\release\nu9ve-sound-export.exe' $Out --voices ($voices -join ',') --gestures ($gestures -join ',') --commit $commit
    if ($LASTEXITCODE -ne 0) { throw 'La exportación de los sonidos falló' }

    foreach ($voice in $voices) {
        foreach ($gesture in $gestures) {
            if (-not (Test-Path (Join-Path $Out "$voice\$gesture-0.wav"))) { throw "Falta el sonido $voice\$gesture-0.wav en $Out" }
        }
    }
} finally { Pop-Location }
