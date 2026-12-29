[CmdletBinding()]
param([switch]$Baseline, [switch]$SkipPublished, [switch]$Timings)
$ErrorActionPreference = 'Stop'
function Invoke-WorkbenchDotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw ("dotnet " + ($Arguments -join ' ') + " failed: " + $LASTEXITCODE) }
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    Invoke-WorkbenchDotnet @('build','XBRCommunicationDemo.slnx','-v:q')
    Invoke-WorkbenchDotnet @('build','probes/ClassicCatalog','-v:q')
    foreach ($name in @('ClassicCatalog','ModbusMatrix','MonitoringIntegration','ServerSimulationIntegration',
        'RobotIntegration','FanucCncIntegration','MessagingIntegration','MeterIntegration','Iec104Integration','UtilityIntegration','TerminalIntegration','FreedomIntegration','CjtMeterIntegration','ClientTrafficIntegration')) {
        Invoke-WorkbenchDotnet @('run','--no-build','--project',("probes/" + $name))
    }
    # Emulate a dual-core host so blocking all worker threads cannot go unnoticed.
    $priorCpuCount = $env:DOTNET_PROCESSOR_COUNT
    try {
        $env:DOTNET_PROCESSOR_COUNT = '2'
        $soakReport = if ($Baseline) { 'docs/baseline/monitoring-dual-core.json' } else { 'artifacts/monitoring-dual-core.json' }
        Invoke-WorkbenchDotnet @('run','--no-build','--project','probes/MonitoringSoak','--','20','10','20','500',$soakReport)
        $summary = Get-Content -Raw -Encoding UTF8 -LiteralPath $soakReport | ConvertFrom-Json
        if (-not $summary.passed -or @($summary.rounds | Where-Object { $_ -lt 32 }).Count -gt 0) { throw 'Dual-core scan fell short of 32 rounds per connection.' }
    }
    finally { $env:DOTNET_PROCESSOR_COUNT = $priorCpuCount }
    $smoke = @('run','--no-build','--project','probes/DesktopSmoke','--')
    if ($Baseline) { $smoke += '--baseline' }
    Invoke-WorkbenchDotnet $smoke
    Invoke-WorkbenchDotnet ($smoke + '--matrix')
    Invoke-WorkbenchDotnet ($smoke + '--udp')
    Invoke-WorkbenchDotnet ($smoke + '--server-matrix')
    Invoke-WorkbenchDotnet ($smoke + '--bookmarks')
    if ($SkipPublished) { Invoke-WorkbenchDotnet ($smoke + '--device-xml') }
    if (-not $SkipPublished) {
        Invoke-WorkbenchDotnet ($smoke + '--device-xml' + '--classic-xml')
        Invoke-WorkbenchDotnet ($smoke + '--defaults')
        Invoke-WorkbenchDotnet ($smoke + '--published')
        Invoke-WorkbenchDotnet ($smoke + '--plc')
    }
    if ($Timings) {
        $measure = @('run','-c','Release','--project','probes/DesktopSmoke','--','--timings')
        if ($Baseline) { $measure += '--baseline' }
        Invoke-WorkbenchDotnet $measure
    }
}
finally { Pop-Location }
