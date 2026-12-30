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
    Invoke-WorkbenchDotnet @('build','XBRCommunicationDemo.slnx','-v:q','-m:1','-nr:false','-p:UseSharedCompilation=false')
    Invoke-WorkbenchDotnet @('build','probes/ClassicCatalog','-v:q','-m:1','-nr:false','-p:UseSharedCompilation=false')
    foreach ($name in @('ClassicCatalog','ModbusMatrix','MonitoringIntegration','ServerSimulationIntegration',
        'RobotIntegration','FanucCncIntegration','MessagingIntegration','OpenProtocolIntegration','SecsIntegration','HttpIntegration','SignalIntegration','FieldIntegration','LogIntegration','MotorIntegration','SerialPlcIntegration','S7PlusIntegration','KnxIntegration','RedisIntegration','CipBrowserIntegration','SiemensApiIntegration','MeterIntegration','Iec104Integration','UtilityIntegration','TerminalIntegration','FreedomIntegration','CjtMeterIntegration','ClientTrafficIntegration')) {
        $run = @('run','--no-build','--project',("probes/" + $name))
        if ($Baseline -and $name -in @('MotorIntegration','SerialPlcIntegration','S7PlusIntegration','KnxIntegration','RedisIntegration','CipBrowserIntegration','SiemensApiIntegration')) { $run += @('--','--baseline') }
        if ($Baseline -and $name -eq 'RedisIntegration') { $run += '--lifetime' }
        Invoke-WorkbenchDotnet $run
    }
    Invoke-WorkbenchDotnet @('build','probes/RegisterExamples','-v:q','-m:1','-nr:false','-p:UseSharedCompilation=false')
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
    Invoke-WorkbenchDotnet ($smoke + '--hsl-home')
    Invoke-WorkbenchDotnet ($smoke + '--help-ui')
    Invoke-WorkbenchDotnet ($smoke + '--curve-ui')
    Invoke-WorkbenchDotnet ($smoke + '--curve-visibility')
    Invoke-WorkbenchDotnet ($smoke + '--explorer')
    Invoke-WorkbenchDotnet ($smoke + '--sheet')
    Invoke-WorkbenchDotnet ($smoke + '--mpi')
    Invoke-WorkbenchDotnet ($smoke + '--ls-cpu')
    Invoke-WorkbenchDotnet ($smoke + '--s7-plus')
    Invoke-WorkbenchDotnet ($smoke + '--recent')
    Invoke-WorkbenchDotnet ($smoke + '--documents')
    Invoke-WorkbenchDotnet ($smoke + '--bytes')
    if ($SkipPublished) {
        Invoke-WorkbenchDotnet ($smoke + '--point-io')
        Invoke-WorkbenchDotnet ($smoke + '--initial')
        Invoke-WorkbenchDotnet ($smoke + '--activity')
        Invoke-WorkbenchDotnet ($smoke + '--log-net')
        Invoke-WorkbenchDotnet ($smoke + '--motor')
        Invoke-WorkbenchDotnet ($smoke + '--knx')
        Invoke-WorkbenchDotnet ($smoke + '--cip-browser')
        Invoke-WorkbenchDotnet ($smoke + '--redis')
        Invoke-WorkbenchDotnet ($smoke + '--siemens-api')
        Invoke-WorkbenchDotnet ($smoke + '--kuka')
        Invoke-WorkbenchDotnet ($smoke + '--preferences')
        Invoke-WorkbenchDotnet ($smoke + '--register')
        Invoke-WorkbenchDotnet ($smoke + '--repeat')
        Invoke-WorkbenchDotnet ($smoke + '--power')
        Invoke-WorkbenchDotnet ($smoke + '--dam')
        Invoke-WorkbenchDotnet ($smoke + '--field')
        Invoke-WorkbenchDotnet ($smoke + '--open-protocol')
        Invoke-WorkbenchDotnet ($smoke + '--secs')
        Invoke-WorkbenchDotnet ($smoke + '--http')
        Invoke-WorkbenchDotnet ($smoke + '--signals')
        Invoke-WorkbenchDotnet ($smoke + '--readers')
        Invoke-WorkbenchDotnet ($smoke + '--input-devices')
        Invoke-WorkbenchDotnet ($smoke + '--device-xml')
    }
    if (-not $SkipPublished) {
        Invoke-WorkbenchDotnet ($smoke + '--point-io' + '--classic-points')
        Invoke-WorkbenchDotnet ($smoke + '--initial' + '--classic-points')
        Invoke-WorkbenchDotnet ($smoke + '--activity' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--log-net' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--motor' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--knx' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--cip-browser' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--redis' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--siemens-api' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--kuka' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--preferences' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--register' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--repeat' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--power' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--dam' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--field' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--open-protocol' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--secs' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--http' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--signals' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--readers' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--input-devices' + '--classic-io')
        Invoke-WorkbenchDotnet ($smoke + '--device-xml' + '--classic-xml')
        Invoke-WorkbenchDotnet ($smoke + '--defaults')
        Invoke-WorkbenchDotnet ($smoke + '--published')
        Invoke-WorkbenchDotnet ($smoke + '--plc')
    }
    if ($Timings) {
        Invoke-WorkbenchDotnet @('build','probes/DesktopSmoke','-c','Release','-v:q','-m:1','-nr:false','-p:UseSharedCompilation=false')
        $measure = @('run','--no-build','-c','Release','--project','probes/DesktopSmoke','--','--timings')
        if ($Baseline) { $measure += '--baseline' }
        Invoke-WorkbenchDotnet $measure
        $measure[$measure.IndexOf('--timings')] = '--render-profile'
        Invoke-WorkbenchDotnet $measure
    }
}
finally { Pop-Location }
