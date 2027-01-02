# Arma el MSIX de nüün y NuunSetup.exe, el instalador de un solo archivo que lo lleva dentro, con el script común de la
# suite (vendor\nu9ve-core\scripts\windows\package-msix.ps1).
#   1. Íconos (el generador del core, en build\icons\nuun) y motor (cargo build --release, engine\nuun-engine.exe),
#      con el agente de la suite que nüün lleva (nu9ve.exe, del core): se instala sólo si la persona lo pide.
#      Y los sonidos (export-sounds.ps1, en build\sounds): sin ellos no hay paquete.
#      Y las licencias de terceros (nu9ve_notices.py del core, en build\ThirdParty.txt), que Acerca de abre: tampoco.
#   2. El script común: publica la app, llena el manifiesto, registra los logos, empaqueta y firma en
#      dist\windows\nuun-<versión>.<revisión>-x64.msix. La versión sale de native\windows\Directory.Build.props; la
#      revisión sólo sube, también sobre la instalada.
#   3. El mismo script publica el Setup en dist\windows\setup: un solo .exe con el paquete, su SHA-256 y la parte pública
#      del certificado, que la persona puede confiar desde el Setup.
# Firma con el certificado de desarrollo de la suite, CN=nu9ve dev (local), que el script común crea en CurrentUser\My si no
# existe, o con el de -Subject, que ya debe estar ahí (release.ps1 usa CN=nu9ve.xyz). Para Windows, otra firma es otra app:
# el Setup quita la anterior al terminar. No pide administrador: confiar en él es otro paso (el Setup lo ofrece, o el trust-dev-cert.ps1 del core).
#
# Uso: powershell -NoProfile -File scripts\windows\package-msix.ps1 [-NoSign] [-Revision N] [-SkipEngine] [-SkipBuild] [-SkipSetup] [-Subject 'CN=…']
#   -SkipEngine empaqueta el motor que ya está en engine\target\release; -SkipBuild, todo dist\windows\stage.
#   -NoSign sólo valida el manifiesto, en dist\windows\unsigned: Windows no instala ese paquete, y no hay Setup.
param([switch]$NoSign, [int]$Revision = 0, [switch]$SkipEngine, [switch]$SkipBuild, [switch]$SkipSetup, [string]$Subject = '')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
# rustup deja cargo en ~\.cargo\bin, que una terminal nueva no siempre tiene en el PATH.
$cargoBin = Join-Path $env:USERPROFILE '.cargo\bin'
if (-not (Get-Command cargo -ErrorAction SilentlyContinue) -and (Test-Path (Join-Path $cargoBin 'cargo.exe'))) { $env:PATH = "$cargoBin;$env:PATH" }

# Uno que se pide por su nombre no se inventa.
if ($Subject -ne '' -and -not $NoSign -and -not (Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $Subject -and $_.NotAfter -gt (Get-Date) })) {
    throw "No hay un certificado vigente «$Subject» en CurrentUser\My."
}
# Lo que se compila aquí se reparte: no debe llevar la carpeta de quien lo compiló.
. (Join-Path $repo 'vendor\nu9ve-core\scripts\windows\private-paths.ps1')
Set-PrivatePaths $repo 'nuun'

Push-Location $repo
try {
    if (-not $SkipBuild) {
        & 'vendor\nu9ve-core\scripts\windows\make-icons.ps1' -App nuun -Out build\icons
        if (-not $SkipEngine) {
            Push-Location engine
            try {
                cargo build --release --offline; if ($LASTEXITCODE -ne 0) { throw 'cargo build falló' }
                cargo build --release --offline -p nu9ve-mcp --bin nu9ve; if ($LASTEXITCODE -ne 0) { throw 'cargo build del agente falló' }
            } finally { Pop-Location }
        }
        # Sin motor la ventana abre la maqueta: eso no se instala.
        if (-not (Test-Path 'engine\target\release\nuun-engine.exe')) { throw 'Falta el motor: engine\target\release\nuun-engine.exe' }
        # Sin él, Ajustes → Suite no podría instalar ni actualizar el agente.
        if (-not (Test-Path 'engine\target\release\nu9ve.exe')) { throw 'Falta el agente: engine\target\release\nu9ve.exe' }
        & (Join-Path $PSScriptRoot 'export-sounds.ps1')
        # Sin ellos nüün calla: eso no se instala.
        if (-not (Test-Path 'build\sounds\manifest.json')) { throw 'Faltan los sonidos: build\sounds' }
        # MIT, BSD e ISC piden su texto en cada copia. También las del Setup, que lleva Win2D. Lee lo que cargo y NuGet ya
        # bajaron; desde native\windows, para que mande su global.json.
        $projects = 'Nuun', 'Nuun.Setup'
        Push-Location native\windows
        try {
            foreach ($project in $projects) {
                dotnet restore "$project\$project.csproj" -r win-x64 --nologo -v quiet; if ($LASTEXITCODE -ne 0) { throw "dotnet restore de $project falló" }
            }
        } finally { Pop-Location }
        Remove-Item 'build\ThirdParty.txt' -ErrorAction SilentlyContinue
        $assets = $projects | ForEach-Object { '--assets', "native\windows\$_\obj\project.assets.json" }
        py -3 -I 'vendor\nu9ve-core\scripts\nu9ve_notices.py' 'build\ThirdParty.txt' --app 'nüün' --target x86_64-pc-windows-msvc --workspace 'engine\Cargo.toml' @assets
        if ($LASTEXITCODE -ne 0) { throw 'Las licencias de terceros no quedaron completas' }
    }
    elseif (-not (Test-Path 'dist\windows\stage\ThirdParty.txt')) { throw 'dist\windows\stage no lleva las licencias de terceros: corre sin -SkipBuild.' }
    $package = @{
        Name = 'nuun'; Executable = 'Nuun'; Project = Join-Path $repo 'native\windows\Nuun\Nuun.csproj'; Identity = 'app.nu9ve.media'
        Manifest = Join-Path $repo 'native\windows\Package\AppxManifest.template.xml'
        VersionFile = Join-Path $repo 'native\windows\Directory.Build.props'
        Assets = Join-Path $repo 'build\icons\nuun\bender\msix'; Revision = $Revision; SkipBuild = $SkipBuild; Dist = Join-Path $repo 'dist\windows'
    }
    if ($Subject -ne '') { $package.Subject = $Subject }
    if ($NoSign) { $package.NoSign = $true } else { $package.Sign = $true }
    if (-not $NoSign -and -not $SkipSetup) { $package.SetupProject = Join-Path $repo 'native\windows\Nuun.Setup\Nuun.Setup.csproj' }
    # Desde aquí manda native\windows\global.json: en la raíz, dotnet usaría el SDK más nuevo del equipo.
    Push-Location native\windows
    try { & (Join-Path $repo 'vendor\nu9ve-core\scripts\windows\package-msix.ps1') @package } finally { Pop-Location }
} finally { Pop-Location }
