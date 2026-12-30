#Requires -Version 7.2
[CmdletBinding()]
param(
    [string] $Destination = '',
    [string] $PackageSource = 'https://api.nuget.org/v3/index.json',
    [string] $WorkingDirectory = '',
    [switch] $FrameworkDependent,
    [switch] $UseDevelopmentCache,
    [switch] $VectorsOnly
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$nativeRoot = Join-Path $repoRoot 'standalone'
$old = Join-Path $repoRoot 'docs/baseline'
$fixtures = Join-Path $nativeRoot 'tests/Xbr.Checks/Fixtures'
$forbidden = '(?i)Hsl|Xbr\.(Classic|Desktop)(\b|$)|Xbr\.Communication\.(dll|csproj)|HslReferenceDirectory'
function Confirm-XbrVector($A, $B, [string]$Label) {
    if ((ConvertTo-Json -InputObject $A -Depth 10 -Compress) -cne (ConvertTo-Json -InputObject $B -Depth 10 -Compress)) {
        throw "Reference differs: $Label"
    }
}
$published = (Get-Content "$old/published-plc.json" -Raw | ConvertFrom-Json).results
$subset = @(Get-Content "$fixtures/plc.json" -Raw | ConvertFrom-Json)
if (@($subset.form | Sort-Object -Unique).Count -ne $subset.Count) { throw 'Duplicate case in PLC fixtures' }
foreach ($c in $subset) {
    $r = @($published | Where-Object form -CEQ $c.form)
    if ($r.Count -ne 1) { throw "Unknown PLC reference: $($c.form)" }
    Confirm-XbrVector $c.actions $r[0].actions $c.form
    Confirm-XbrVector $c.expected $r[0].published.Values $c.form
    Confirm-XbrVector $c.requests $r[0].published.Requests $c.form
    Confirm-XbrVector $c.responses $r[0].published.Responses $c.form
}
$modbus = @(Get-Content "$fixtures/modbus.json" -Raw | ConvertFrom-Json)
$mb = (Get-Content "$old/published-modbus.json" -Raw | ConvertFrom-Json).results
if ($modbus.Count -ne $mb.Count -or $mb.Count -ne 58) { throw 'Modbus reference count differs' }
for ($i=0; $i -lt $mb.Count; $i++) {
    $r=$mb[$i]
    $value = [ordered]@{ order=$r.format; action=$r.Operation; address=$r.Address; count=$r.Length; encoding=$r.encoding; input=$r.Value;
        expected=$r.published.value; requests=$r.published.requests; responses=$r.published.responses }
    Confirm-XbrVector $modbus[$i] $value "Modbus $i"
}
$rows = foreach ($r in $published) {
    [pscustomobject]@{ form=$r.form; operations=$r.actions.Count; requests=$r.published.Requests.Count; responses=$r.published.Responses.Count
        included=$r.form -cin $subset.form; physicalDevice=$false }
}
Write-Host "Baseline verified. PLC $($subset.Count) of $($published.Count) forms. Modbus $($mb.Count) actions."
if ($VectorsOnly) { return }
if (!$Destination) { $Destination=Join-Path $repoRoot ("artifacts/Xbr-Independent-" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')) }
$Destination=[IO.Path]::GetFullPath($Destination)
& "$nativeRoot/eng/Verify.ps1" -Destination $Destination -PackageSource $PackageSource -WorkingDirectory $WorkingDirectory -ForbiddenPattern $forbidden -FrameworkDependent:$FrameworkDependent -UseDevelopmentCache:$UseDevelopmentCache
$rows | Export-Csv -LiteralPath "$Destination/reports/plc-coverage.csv" -Encoding utf8BOM -NoTypeInformation
