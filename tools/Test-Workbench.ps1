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
    $smoke = @('run','--no-build','--project','probes/DesktopSmoke','--')
    if ($Baseline) { $smoke += '--baseline' }
    Invoke-WorkbenchDotnet $smoke
    Invoke-WorkbenchDotnet ($smoke + '--matrix')
    Invoke-WorkbenchDotnet ($smoke + '--udp')
    if (-not $SkipPublished) { Invoke-WorkbenchDotnet ($smoke + '--published') }
    if ($Timings) {
        $measure = @('run','-c','Release','--project','probes/DesktopSmoke','--','--timings')
        if ($Baseline) { $measure += '--baseline' }
        Invoke-WorkbenchDotnet $measure
    }
}
finally { Pop-Location }
