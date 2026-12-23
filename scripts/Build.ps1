param(
    [string]$SptRoot = $env:SPT_ROOT,
    [string]$FikaCore = $env:FIKA_CORE,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release'
)
# Builds and tests the client plugin, its Fika co-op layer and the server mod against an SPT 4.1.6 install
# (read-only) and writes the installation ZIP to dist\. Fika.Core is only referenced, never packaged.
$ErrorActionPreference = 'Stop'
if (!$SptRoot) { throw 'Supply -SptRoot (the SPT 4.1.6 folder) or set SPT_ROOT.' }
$SptRoot = [IO.Path]::GetFullPath($SptRoot).TrimEnd('\')
if (!(Test-Path -LiteralPath (Join-Path $SptRoot 'EscapeFromTarkov_Data\Managed\Assembly-CSharp.dll'))) { throw "Not an SPT install: $SptRoot" }
if (!$FikaCore) { $FikaCore = Join-Path $SptRoot 'BepInEx\plugins\Fika\Fika.Core.dll' }
if (!(Test-Path -LiteralPath $FikaCore)) { throw "Fika.Core.dll not found at $FikaCore. Supply -FikaCore (Fika 2.4) or set FIKA_CORE." }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

function Invoke-Step([string]$name, [scriptblock]$command) {
    Write-Host "== $name"
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$name failed (exit code $LASTEXITCODE)." }
}

Invoke-Step 'tests' { dotnet run --project "$root\tests\DynamicDestruction.Tests" -c Release -nologo }
Invoke-Step 'server' { dotnet build "$root\src\DynamicDestruction.Server" -c $Configuration "-p:SptRoot=$SptRoot" -nologo }
Invoke-Step 'server-tests' { dotnet run --project "$root\tests\DynamicDestruction.Server.Tests" -c $Configuration "-p:SptRoot=$SptRoot" -- "$SptRoot\SPT_Runtime\SPT_Data\database" }
Invoke-Step 'client' { dotnet build "$root\src\DynamicDestruction" -c $Configuration "-p:SptRoot=$SptRoot" -nologo }
Invoke-Step 'fika' { dotnet build "$root\src\DynamicDestruction.Fika" -c $Configuration "-p:SptRoot=$SptRoot" "-p:FikaCore=$FikaCore" -nologo }
Invoke-Step 'fika-tests' { dotnet run --project "$root\tests\DynamicDestruction.Fika.Tests" -c $Configuration "-p:SptRoot=$SptRoot" "-p:FikaCore=$FikaCore" -nologo }

$dist = Join-Path $root 'dist'
if (Test-Path -LiteralPath $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
$layout = Join-Path $dist 'layout'
$plugin = Join-Path $layout 'BepInEx\plugins\DynamicDestruction'
$server = Join-Path $layout 'SPT_Runtime\user\mods\DynamicDestruction'
New-Item -ItemType Directory -Force $plugin, "$server\bundles\dynamicdestruction" | Out-Null
Copy-Item "$root\src\DynamicDestruction\bin\$Configuration\DynamicDestruction.dll", "$root\src\DynamicDestruction.Fika\bin\$Configuration\DynamicDestruction.Fika.dll", "$root\assets\sledge.ddmesh", "$root\assets\torch.ddmesh" $plugin
Copy-Item "$root\src\DynamicDestruction.Server\bin\$Configuration\DynamicDestruction.Server.dll", "$root\src\DynamicDestruction.Server\bundles.json" $server
Copy-Item "$root\assets\dd_c4.bundle" "$server\bundles\dynamicdestruction"
$version = (Get-Item "$plugin\DynamicDestruction.dll").VersionInfo.ProductVersion
$zip = Join-Path $dist "DynamicDestruction-$version-SPT4.1.zip"
Compress-Archive -Path "$layout\*" -DestinationPath $zip
Write-Host "OK  $zip"
