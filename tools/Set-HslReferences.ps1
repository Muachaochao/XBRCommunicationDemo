[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$SourceDirectory,
    [switch]$NativeOnly
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).ProviderPath
$root = Split-Path -Parent $PSScriptRoot
$destination = Join-Path $root 'lib\hsl'
$required = @('HslCommunication.dll', 'Newtonsoft.Json.dll')
$classic = @(
    'HslControls.dll', 'DynamicExpresso.Core.dll', 'zxing.dll',
    'WeifenLuo.WinFormsUI.Docking.dll', 'WeifenLuo.WinFormsUI.Docking.ThemeVS2015.dll'
)
$demo = 'HslCommunicationDemo.exe'
foreach ($name in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) { throw "Missing dependency: $name" }
}

# Never copy settings, logs, keys or a complete installation directory.
$files = $required
$missing = @($classic | Where-Object { -not (Test-Path -LiteralPath (Join-Path $source $_) -PathType Leaf) })
if (-not $NativeOnly) {
    if ($missing.Count -eq 0) { $files += $classic }
    else { Write-Warning ("Classic windows unavailable. Missing: " + ($missing -join ', ')) }
    if (Test-Path -LiteralPath (Join-Path $source $demo) -PathType Leaf) { $files += $demo }
}
$stale = @($classic + $demo | Where-Object {
    $_ -notin $files -and (Test-Path -LiteralPath (Join-Path $destination $_) -PathType Leaf)
})
if ($stale.Count -gt 0) {
    throw "Different optional binaries are already present in lib/hsl. Use -p:HslReferenceDirectory=<source> or move the old set aside first."
}
New-Item -ItemType Directory -Force -Path $destination | Out-Null
foreach ($name in $files) {
    $from = Join-Path $source $name
    $to = Join-Path $destination $name
    if ($from -ne $to) { Copy-Item -LiteralPath $from -Destination $to }
}
if (Test-Path -LiteralPath (Join-Path $root 'Directory.Build.local.props')) {
    Write-Warning 'Directory.Build.local.props may override lib/hsl. Check HslReferenceDirectory if versions differ.'
}
$version = [System.Reflection.AssemblyName]::GetAssemblyName((Join-Path $destination 'HslCommunication.dll')).Version
Write-Output "HSL $version prepared locally in lib/hsl ($($files.Count) files, excluded from Git). Keep the original authorization."
