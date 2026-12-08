# Collects everything Forge Runtime compiles against into one folder (FORGE_REFS) for CI:
# game + Unity + BepInEx DLLs from the Pfhoenix reference package; Harmony from BepInExPack if Pfhoenix lacks it.
# Forge Runtime doesn't use Jotunn.
$ErrorActionPreference = 'Stop'

$temp = $env:RUNNER_TEMP
if (-not $temp) { $temp = [IO.Path]::GetTempPath() }
$refs = Join-Path $temp 'forge_refs'
New-Item -ItemType Directory -Force $refs | Out-Null

$pfhoenix = $env:PFHOENIX_VERSION
if (-not $pfhoenix) { $pfhoenix = '1.0.23' }

Invoke-WebRequest "https://www.nuget.org/api/v2/package/Pfhoenix.Valheim.ModProjectReferences/$pfhoenix" -OutFile (Join-Path $temp 'pfhoenix.zip')
Expand-Archive (Join-Path $temp 'pfhoenix.zip') (Join-Path $temp 'pfhoenix') -Force
Copy-Item (Join-Path $temp 'pfhoenix/lib/net46/*.dll') $refs

if (-not (Test-Path (Join-Path $refs '0Harmony.dll'))) {
    $pack = $env:BEPINEXPACK
    if (-not $pack) { $pack = 'denikson-BepInExPack_Valheim-5.4.2351' }
    $parts = $pack.Split('-')
    Invoke-WebRequest "https://thunderstore.io/package/download/$($parts[0])/$($parts[1])/$($parts[2])/" -OutFile (Join-Path $temp 'bepinexpack.zip')
    Expand-Archive (Join-Path $temp 'bepinexpack.zip') (Join-Path $temp 'bepinexpack') -Force
    Copy-Item (Get-ChildItem (Join-Path $temp 'bepinexpack') -Recurse -Filter 0Harmony.dll | Select-Object -First 1).FullName $refs
}

foreach ($dll in 'BepInEx.dll', '0Harmony.dll', 'assembly_valheim.dll', 'assembly_utils.dll', 'SoftReferenceableAssets.dll', 'UnityEngine.CoreModule.dll', 'UnityEngine.AnimationModule.dll', 'netstandard.dll') {
    if (-not (Test-Path (Join-Path $refs $dll))) { throw "Missing $dll in staged references" }
}

if ($env:GITHUB_ENV) { "FORGE_REFS=$refs" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8 }
Write-Host "Staged references in $refs"
