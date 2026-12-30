#Requires -Version 7.2
[CmdletBinding()]
param(
    [string] $Destination = '',
    [string] $PackageSource = 'https://api.nuget.org/v3/index.json',
    [string] $WorkingDirectory = '',
    [string] $ForbiddenPattern = '',
    [switch] $FrameworkDependent,
    [switch] $UseDevelopmentCache
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $IsWindows) { throw 'This acceptance run starts a native Windows desktop. Build Xbr.slnx directly on other systems.' }
$original = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
if (!$Destination) { $Destination = Join-Path ([IO.Path]::GetTempPath()) "Xbr-Delivery-$stamp" }
if (!$WorkingDirectory) { $WorkingDirectory = Join-Path ([IO.Path]::GetTempPath()) "Xbr-Verification-$stamp" }
$delivery = [IO.Path]::GetFullPath($Destination)
$work = [IO.Path]::GetFullPath($WorkingDirectory)
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
$dotnetRoot = Split-Path -Parent $dotnet
if ($PackageSource -notmatch '^https://') { $PackageSource = (Resolve-Path -LiteralPath $PackageSource).Path }
function Confirm-XbrCheck([bool]$Ok, [string]$Message) {
    if (!$Ok) { throw $Message }
}
function Test-XbrUnder([string]$Path, [string]$Root) {
    $relative = [IO.Path]::GetRelativePath([IO.Path]::GetFullPath($Root), [IO.Path]::GetFullPath($Path))
    return ![IO.Path]::IsPathRooted($relative) -and $relative -notmatch '^\.\.([\\/]|$)'
}
function Initialize-XbrDirectory([string]$Path) {
    [IO.Directory]::CreateDirectory($Path) | Out-Null
    return $Path
}
function Confirm-XbrAllowed([string]$Text, [string]$Where) {
    if ($ForbiddenPattern -and $Text -match $ForbiddenPattern) { throw "Forbidden dependency in $Where" }
}
function Invoke-XbrDotNet([string[]]$Arguments, [string]$Log) {
    $file = Join-Path $logs "$Log.txt"
    Write-Host "[$Log] dotnet $($Arguments[0])"
    & $dotnet @Arguments *> $file
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $file -Tail 25 | Write-Host
        throw "$Log failed ($LASTEXITCODE). Log: $file"
    }
}
function Read-XbrManagedFile([string]$Path) {
    $s = [IO.File]::OpenRead($Path)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($s)
        if (!$pe.HasMetadata) { return }
        $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $name = $md.GetString($md.GetAssemblyDefinition().Name)
        $refs = @($md.AssemblyReferences | ForEach-Object { $md.GetString($md.GetAssemblyReference($_).Name) })
        Confirm-XbrAllowed ($name + ' ' + ($refs -join ' ')) $Path
        if ($name -like 'Xbr.*') {
            foreach ($h in $md.TypeReferences) {
                $t = $md.GetTypeReference($h)
                Confirm-XbrAllowed ($md.GetString($t.Namespace) + '.' + $md.GetString($t.Name)) $Path
            }
            foreach ($h in $md.TypeDefinitions) {
                $t = $md.GetTypeDefinition($h)
                $ns = $md.GetString($t.Namespace)
                Confirm-XbrAllowed ($ns + '.' + $md.GetString($t.Name)) $Path
                if ($name -eq 'Xbr.Sdk' -and (($t.Attributes -band [Reflection.TypeAttributes]::VisibilityMask) -eq [Reflection.TypeAttributes]::Public)) {
                    Confirm-XbrCheck ($ns -match '^Xbr\.') "Unexpected public SDK namespace $ns"
                    $publicTypes.Add($ns + '.' + $md.GetString($t.Name))
                }
            }
        }
        return [ordered]@{ name = $name; references = $refs; sha256 = (Get-FileHash -LiteralPath $Path).Hash }
    }
    finally {
        if ($null -ne $pe) { $pe.Dispose() }
        $s.Dispose()
    }
}

foreach ($base in $work, $delivery) {
    Confirm-XbrCheck (!(Test-XbrUnder $base $original)) 'Run outside the source tree.'
    Confirm-XbrCheck (!(Test-Path -LiteralPath $base)) "A new, empty path is required: $base"
}
Confirm-XbrCheck (!(Test-XbrUnder $work $delivery) -and !(Test-XbrUnder $delivery $work)) 'Work and delivery directories must not overlap.'
$stage = Initialize-XbrDirectory (Join-Path $work 'clean')
$logs = Initialize-XbrDirectory (Join-Path $work 'logs')
$empty = Initialize-XbrDirectory (Join-Path $work 'empty')
$reports = Initialize-XbrDirectory (Join-Path $delivery 'reports')
$feed = Initialize-XbrDirectory (Join-Path $delivery 'packages')
$release = Initialize-XbrDirectory (Join-Path $delivery 'win-x64')
$consumer = Initialize-XbrDirectory (Join-Path $work 'consumer')
$packageCache = if ($UseDevelopmentCache) { Join-Path $HOME '.nuget/packages' } else { Initialize-XbrDirectory (Join-Path $work 'package-cache') }
$publicTypes = [Collections.Generic.List[string]]::new()
$start = [DateTimeOffset]::UtcNow
Write-Host "Verification workspace: $work"
Write-Host "Delivery: $delivery"
$allowedProjects = @('Xbr.Sdk','Xbr.Cli','Xbr.Serial','Xbr.Studio','Xbr.Checks','Xbr.Studio.Checks','Consumer')
$allowedPackages = @('Avalonia','Avalonia.Desktop','Avalonia.Fonts.Inter','Avalonia.Headless','Semi.Avalonia','System.IO.Ports','Xbr.Sdk')
$files = [Collections.Generic.List[object]]::new()
$sourceItems = Get-ChildItem -LiteralPath $original -File -Recurse -Force | Where-Object {
    [IO.Path]::GetRelativePath($original, $_.FullName) -notmatch '(^|[\\/])(\.git|bin|obj|\.vs|\.idea|artifacts)([\\/]|$)'
}
foreach ($item in $sourceItems) {
    $rel = [IO.Path]::GetRelativePath($original, $item.FullName).Replace('\','/')
    if ($rel -match '\.(user|suo|tmp)$') { continue }
    Confirm-XbrCheck ($item.Extension -in '.cs','.axaml','.md','.props','.slnx','.json','.csproj','.ico','.ps1','.txt') "Unapproved source input: $rel"
    Confirm-XbrCheck (!($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) "Unexpected link: $rel"
    Confirm-XbrAllowed $rel $rel
    if ($item.Extension -ne '.ico') { Confirm-XbrAllowed ([IO.File]::ReadAllText($item.FullName)) $rel }
    if ($item.Extension -in '.csproj','.props') {
        [xml]$doc = [IO.File]::ReadAllText($item.FullName)
        Confirm-XbrCheck ($doc.SelectNodes('//Import|//Reference|//Target|//UsingTask|//HintPath|//Compile|//*[@Link]').Count -eq 0) "Non-standard build input in $rel"
        if ($item.Extension -eq '.csproj') {
            Confirm-XbrCheck ($item.BaseName -in $allowedProjects) "Unexpected project: $rel"
            foreach ($ref in $doc.SelectNodes('//ProjectReference')) {
                $full = [IO.Path]::GetFullPath((Join-Path $item.DirectoryName $ref.Include))
                Confirm-XbrCheck ((Test-XbrUnder $full $original) -and [IO.Path]::GetFileNameWithoutExtension($full) -in $allowedProjects) "External project in $rel"
            }
            foreach ($ref in $doc.SelectNodes('//PackageReference')) {
                Confirm-XbrCheck ($ref.Include -in $allowedPackages) "Unapproved direct package in $rel"
            }
            if ($item.BaseName -eq 'Xbr.Sdk') {
                Confirm-XbrCheck ($doc.SelectNodes('//ProjectReference|//PackageReference').Count -eq 0) 'SDK must use only the framework'
            }
            if ($item.BaseName -eq 'Consumer') {
                Confirm-XbrCheck ($doc.SelectNodes('//ProjectReference').Count -eq 0 -and $doc.SelectNodes('//PackageReference').Count -eq 1 -and
                    $doc.SelectSingleNode('//PackageReference').Include -eq 'Xbr.Sdk') 'Consumer must use only the SDK package'
            }
        }
    }
    $dest = Join-Path $stage $rel
    Initialize-XbrDirectory (Split-Path -Parent $dest) | Out-Null
    Copy-Item -LiteralPath $item.FullName -Destination $dest
    $files.Add([ordered]@{ file=$rel; sha256=(Get-FileHash -LiteralPath $dest).Hash })
}
$files | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$reports/source-manifest.json" -Encoding utf8
[IO.Compression.ZipFile]::CreateFromDirectory($stage, "$delivery/XBR-Source.zip")
Copy-Item -LiteralPath "$stage/samples/Consumer/Consumer.csproj","$stage/samples/Consumer/Program.cs" -Destination $consumer
$hook = Join-Path $work 'verify-inputs.targets'
@'
<Project>
  <Target Name="RecordXbrBuildInputs" BeforeTargets="CoreCompile">
    <ItemGroup>
      <_SourceInput Include="@(Compile);@(AvaloniaResource);@(EmbeddedResource);@(ProjectReference);@(ApplicationIcon);@(AdditionalFiles);@(Content)" />
      <_ReferenceInput Include="@(ReferencePath);@(Analyzer)" />
    </ItemGroup>
    <WriteLinesToFile File="$(MSBuildProjectDirectory)/obj/source-inputs.txt" Lines="@(_SourceInput->'%(FullPath)')" Overwrite="true" />
    <WriteLinesToFile File="$(MSBuildProjectDirectory)/obj/reference-inputs.txt" Lines="@(_ReferenceInput->'%(FullPath)')" Overwrite="true" />
  </Target>
</Project>
'@ | Set-Content -LiteralPath $hook -Encoding utf8
$vars = @('DOTNET_CLI_HOME','DOTNET_NOLOGO','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_PROCESSOR_COUNT','DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE',
    'NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','DOTNET_ADDITIONAL_DEPS','DOTNET_SHARED_STORE','DOTNET_STARTUP_HOOKS',
    'MSBuildUserExtensionsPath','NUGET_FALLBACK_PACKAGES','DOTNET_ROOT','MSBUILDDISABLENODEREUSE','NUGET_PLUGIN_PATHS')
$previous = @{}
foreach ($name in $vars) { $previous[$name] = [Environment]::GetEnvironmentVariable($name); [Environment]::SetEnvironmentVariable($name, $null) }
Push-Location -LiteralPath $stage
try {
    $env:DOTNET_CLI_HOME = Initialize-XbrDirectory (Join-Path $work 'cli-home')
    $env:NUGET_PACKAGES = $packageCache
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $work 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $work 'plugins-cache'
    $env:DOTNET_NOLOGO = 'true'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
    $env:DOTNET_PROCESSOR_COUNT = '4'
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:DOTNET_ROOT = $dotnetRoot
    $flags = @('-p:NuGetAudit=false','-p:ImportDirectoryBuildTargets=false','-p:ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets=false',
        '-p:ImportUserLocationsByWildcardAfterMicrosoftCommonTargets=false',"-p:CustomAfterMicrosoftCommonTargets=$hook",'-v:q')
    $cfg = Join-Path $work 'NuGet.Config'
    '<configuration><packageSources><clear/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>' |
        Set-Content -LiteralPath $cfg -Encoding utf8
    $restore = @('--configfile',$cfg,'--no-http-cache')
    $sdkVersion = & $dotnet --version
    $sdkCache = Initialize-XbrDirectory (Join-Path $work 'sdk-empty-cache')
    Invoke-XbrDotNet (@('restore','tests/Xbr.Checks','--locked-mode','--source',$empty,'--packages',$sdkCache) + $restore + $flags) 'sdk-no-feed'
    Invoke-XbrDotNet (@('build','tests/Xbr.Checks','-c','Release','--no-restore',"-p:RestorePackagesPath=$sdkCache") + $flags) 'sdk-isolated'
    Confirm-XbrCheck (@(Get-ChildItem -LiteralPath $sdkCache).Count -eq 0) 'Unexpected SDK packages'
    $sdkDll = "$stage/src/Xbr.Sdk/bin/Release/net8.0/Xbr.Sdk.dll"
    $sdkHash = (Get-FileHash -LiteralPath $sdkDll).Hash
    Invoke-XbrDotNet @('tests/Xbr.Checks/bin/Release/net10.0/Xbr.Checks.dll','--report',"$reports/sdk.json") 'protocol-checks'
    Invoke-XbrDotNet (@('pack','src/Xbr.Sdk','--no-build','--no-restore','-c','Release','-o',$feed) + $flags) 'package-sdk'
    $sdkPackage = Get-ChildItem -LiteralPath $feed -Filter 'Xbr.Sdk.*.nupkg' | Select-Object -First 1
    $expanded = Join-Path $work 'unpacked'
    [IO.Compression.ZipFile]::ExtractToDirectory($sdkPackage.FullName, $expanded)
    [xml]$metadata = Get-Content "$expanded/Xbr.Sdk.nuspec" -Raw
    Confirm-XbrCheck ($metadata.SelectNodes("//*[local-name()='dependency']").Count -eq 0) 'Non-empty SDK dependency list'
    Confirm-XbrCheck (@(Get-ChildItem $expanded -Filter *.dll -File -Recurse).Count -eq 1 -and
        (Get-FileHash "$expanded/lib/net8.0/Xbr.Sdk.dll").Hash -eq $sdkHash) 'Invalid SDK package content'
    $consumerCache = Initialize-XbrDirectory (Join-Path $work 'consumer-packages')
    $externalFlags = $flags + @('-p:ImportDirectoryBuildProps=false',"-p:RestorePackagesPath=$consumerCache")
    Push-Location $consumer
    try {
        Invoke-XbrDotNet (@('restore','Consumer.csproj','--source',$feed,'--packages',$consumerCache) + $restore + $externalFlags) 'consumer-restore'
        Invoke-XbrDotNet (@('build','Consumer.csproj','-c','Release','--no-restore') + $externalFlags) 'consumer-build'
        Invoke-XbrDotNet @('bin/Release/net8.0/Consumer.dll') 'consumer-run'
        $consumerOutput = (Get-Content "$logs/consumer-run.txt" -Raw).Trim()
        Confirm-XbrCheck ($consumerOutput.StartsWith('XBR SDK OK') -and (Get-FileHash 'bin/Release/net8.0/Xbr.Sdk.dll').Hash -eq $sdkHash) 'SDK consumer identity mismatch'
        Confirm-XbrCheck (@(Get-ChildItem $consumerCache -Directory).Count -eq 1 -and (Test-Path "$consumerCache/xbr.sdk")) 'External application restored an unexpected package'
    }
    finally { Pop-Location }

    Invoke-XbrDotNet (@('restore','Xbr.slnx','--locked-mode','--source',$PackageSource) + $restore + $flags) 'solution-restore'
    Invoke-XbrDotNet (@('build','Xbr.slnx','-c','Release','--no-restore') + $flags) 'solution-build'
    Invoke-XbrDotNet (@('pack','src/Xbr.Serial','--no-build','--no-restore','-c','Release','-o',$feed) + $flags) 'package-serial'
    $uiReportDir = Join-Path $reports 'studio'
    $selfContained = (!$FrameworkDependent).ToString().ToLowerInvariant()
    $patch = @(& $dotnet --list-runtimes | Where-Object { $_ -match '^Microsoft\.NETCore\.App 10\.0\.\d+ ' } |
        ForEach-Object { [version]($_.Split(' ')[1]) } | Sort-Object -Descending)[0].ToString()
    foreach ($name in 'Xbr.Cli','Xbr.Studio') {
        $publish = @('publish',"src/$name",'-c','Release','-r','win-x64','--self-contained',$selfContained,'-o',$release,
            '--source',$PackageSource,"-p:RestoreConfigFile=$cfg",'-p:RestoreLockedMode=false','-p:CopyOutputSymbolsToPublishDirectory=false')
        if (!$FrameworkDependent) { $publish += "-p:XbrRuntimePatch=$patch" }
        Invoke-XbrDotNet ($publish + $flags) "publish-$name"
    }
    Confirm-XbrCheck ((Get-FileHash "$release/Xbr.Sdk.dll").Hash -eq $sdkHash) 'Published SDK differs from the package'
    $studioHash = (Get-FileHash "$release/Xbr.Studio.dll").Hash
    # Run every UI check against the exact assemblies distributed with the desktop application.
    $runner = Join-Path $stage 'tests/Xbr.Studio.Checks/bin/Release/net10.0'
    foreach ($lib in 'Xbr.Studio.dll','Xbr.Sdk.dll','Xbr.Serial.dll') {
        Copy-Item -LiteralPath (Join-Path $release $lib) -Destination $runner -Force
    }
    Invoke-XbrDotNet @("$runner/Xbr.Studio.Checks.dll",$uiReportDir) 'studio-tests'
    $desktopHash = (Get-FileHash "$runner/Xbr.Studio.dll").Hash
    $exampleCounts = Get-Content "$uiReportDir/examples.json" -Raw | ConvertFrom-Json
    $examples = Initialize-XbrDirectory (Join-Path $work 'snippets')
    Copy-Item -LiteralPath "$uiReportDir/Examples.cs" -Destination $examples
    $version = $metadata.package.metadata.version
    $exampleProject = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup><ItemGroup><PackageReference Include="Xbr.Sdk" Version="[' + $version + ']" /><PackageReference Include="Xbr.Serial" Version="[' + $version + ']" /></ItemGroup></Project>'
    Set-Content -LiteralPath "$examples/Examples.csproj" -Value $exampleProject -Encoding utf8
    Push-Location -LiteralPath $examples
    try {
        Invoke-XbrDotNet (@('restore','Examples.csproj','--source',$feed,'--source',$PackageSource) + $restore + $flags) 'examples-restore'
        Invoke-XbrDotNet (@('build','Examples.csproj','--no-restore','-c','Release') + $flags) 'examples-build'
        Invoke-XbrDotNet @('bin/Release/net8.0/Examples.dll') 'examples-run'
        $lines = @(Get-Content "$logs/examples-run.txt")
        Confirm-XbrCheck ($lines.Count -eq $exampleCounts.demo -and @($lines | Where-Object { $_ -ne '1200' }).Count -eq 0) 'Generated C# lab examples failed'
    }
    finally { Pop-Location }

    $auditItems = [Collections.Generic.List[object]]::new()
    foreach ($p in (Get-ChildItem -Path "$stage/src","$stage/tests",$consumer -Filter *.csproj -File -Recurse)) {
        $sources = @(Get-Content -LiteralPath (Join-Path $p.DirectoryName 'obj/source-inputs.txt') | Where-Object { $_ })
        $refs = @(Get-Content -LiteralPath (Join-Path $p.DirectoryName 'obj/reference-inputs.txt') | Where-Object { $_ })
        Confirm-XbrCheck ($sources.Count -gt 0 -and $refs.Count -gt 0) "No inputs captured for $($p.BaseName)"
        foreach ($s in $sources) {
            Confirm-XbrCheck ((Test-XbrUnder $s $p.DirectoryName) -or ((Test-XbrUnder $s $stage) -and $s.EndsWith('.csproj'))) "External source or resource $s"
            Confirm-XbrAllowed $s 'source inputs'
        }
        foreach ($r in $refs) {
            Confirm-XbrCheck ((Test-XbrUnder $r $work) -or (Test-XbrUnder $r $dotnetRoot) -or (Test-XbrUnder $r $packageCache)) "Unexpected reference path $r"
            Confirm-XbrAllowed $r 'resolved references'
            if ($p.BaseName -eq 'Xbr.Sdk') { Confirm-XbrCheck (Test-XbrUnder $r $dotnetRoot) "Framework-only SDK: $r" }
        }
        $auditItems.Add([ordered]@{ project=$p.BaseName; sources=$sources.Count; references=$refs.Count;
            referenceFiles=@($refs | ForEach-Object { Split-Path -Leaf $_ } | Sort-Object -Unique) })
    }
    Confirm-XbrCheck ($auditItems.Count -eq $allowedProjects.Count) 'Unexpected number of projects'
    $auditItems | ConvertTo-Json -Depth 5 | Set-Content "$reports/build-inputs.json" -Encoding utf8
    $assemblyList = [Collections.Generic.List[object]]::new()
    foreach ($item in Get-ChildItem -LiteralPath $release -File -Recurse) {
        Confirm-XbrAllowed $item.Name 'publish file list'
        if ($item.Extension -eq '.dll') {
            $asm = Read-XbrManagedFile $item.FullName
            if ($asm) { $assemblyList.Add($asm) }
        }
        if ($item.Name.EndsWith('.deps.json')) {
            $deps = Get-Content -LiteralPath $item.FullName -Raw | ConvertFrom-Json -AsHashtable
            foreach ($k in $deps.libraries.Keys) { Confirm-XbrAllowed $k 'application dependency manifest' }
        }
    }
    $sdk = @($assemblyList | Where-Object { $_.name -eq 'Xbr.Sdk' })
    Confirm-XbrCheck ($sdk.Count -eq 1 -and $sdk[0].sha256 -eq $sdkHash -and $publicTypes.Count -ge 10) 'SDK metadata check failed'
    foreach ($ref in $sdk[0].references) { Confirm-XbrCheck ($ref -match '^System(\.|$)') "SDK depends on $ref" }
    $assemblyList | ConvertTo-Json -Depth 5 | Set-Content "$reports/managed-assemblies.json" -Encoding utf8
    $publicTypes | Sort-Object | Set-Content "$reports/public-sdk-types.txt" -Encoding utf8
    $probe = Join-Path $reports 'windows-process.json'
    $winProcess = Start-Process -FilePath "$release/Xbr.Studio.exe" -ArgumentList '--self-check',('"' + $probe + '"') -PassThru -WindowStyle Hidden -WorkingDirectory $release -RedirectStandardError "$logs/windows-errors.txt" -RedirectStandardOutput "$logs/windows-output.txt"
    Confirm-XbrCheck ($winProcess.WaitForExit(45000)) "Window self-check timed out, process $($winProcess.Id)"
    Confirm-XbrCheck ($winProcess.ExitCode -eq 0 -and (Test-Path -LiteralPath $probe)) 'Desktop failed to start'
    $native = Get-Content -LiteralPath $probe -Raw | ConvertFrom-Json
    Confirm-XbrCheck ($native.passed -and $native.disconnected -and $native.sdkHash -eq $sdkHash) 'Desktop self-check or identity mismatch'
    $sdkResult = Get-Content "$reports/sdk.json" -Raw | ConvertFrom-Json
    $uiResult = Get-Content "$uiReportDir/studio-report.json" -Raw | ConvertFrom-Json
    Confirm-XbrCheck ($sdkResult.passed -and $uiResult.passed -and $uiResult.sdkHash -eq $sdkHash -and $uiResult.studioHash -eq $studioHash) 'SDK or UI checks did not pass'
    if (!$FrameworkDependent) { Confirm-XbrCheck ($native.runtime -eq $patch) 'Unexpected bundled runtime' }
    foreach ($a in @($native.loaded) + @($uiResult.loaded)) { Confirm-XbrAllowed $a 'loaded assemblies' }
    & "$release/Xbr.Cli.exe" demo all --json > "$reports/cli.jsonl"
    Confirm-XbrCheck ($LASTEXITCODE -eq 0) 'CLI failed'
    $demos = @(Get-Content -LiteralPath "$reports/cli.jsonl" | ForEach-Object { $_ | ConvertFrom-Json })
    Confirm-XbrCheck ($demos.Count -eq $sdkResult.profiles.Count) 'CLI list is incomplete'
    foreach ($d in $demos) {
        Confirm-XbrCheck ($d.before -eq 1200 -and $d.after -eq -123 -and $d.RequestCount -eq 3 -and !$d.connected) "CLI failure: $($d.Id)"
    }
    $serverLog = Join-Path $logs 'cli-server.txt'
    $service = Start-Process -FilePath "$release/Xbr.Cli.exe" -WorkingDirectory $release -ArgumentList 'serve','modbus-tcp','--seconds','8','--readonly','--json' -PassThru -WindowStyle Hidden -RedirectStandardOutput $serverLog -RedirectStandardError "$logs/cli-server-errors.txt"
    $ready = $null
    for ($attempt=0; $attempt -lt 80; $attempt++) {
        if ($service.HasExited) { break }
        if ((Test-Path $serverLog) -and (Get-Item $serverLog).Length -gt 0) { $ready = Get-Content $serverLog -First 1 | ConvertFrom-Json; break }
        Start-Sleep -Milliseconds 50
    }
    Confirm-XbrCheck ($null -ne $ready -and $ready.host -eq '127.0.0.1' -and $ready.readOnly) 'CLI server failed'
    & "$release/Xbr.Cli.exe" watch modbus-tcp 127.0.0.1 $ready.Port 100 Int16 4 --ms 100 --rounds 4 --json > "$reports/cli-watch.jsonl"
    $watchResults = @(Get-Content -LiteralPath "$reports/cli-watch.jsonl" | ForEach-Object { $_ | ConvertFrom-Json })
    Confirm-XbrCheck ($LASTEXITCODE -eq 0 -and $watchResults.Count -eq 4 -and @($watchResults | Where-Object value -ne '[1200,240,85,42]').Count -eq 0) 'CLI client/server mismatch'
    Confirm-XbrCheck ($service.WaitForExit(15000) -and $service.ExitCode -eq 0) 'CLI server shutdown failed'
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$ready.Port)
    try { $listener.Start() } finally { $listener.Stop() }
    $notices = Initialize-XbrDirectory (Join-Path $release 'notices')
    $dependencies = (Get-Content "$release/Xbr.Studio.deps.json" -Raw | ConvertFrom-Json -AsHashtable).libraries.Keys
    $noticesList = foreach ($dep in $dependencies) {
        $id,$v = ($dep -replace '^runtimepack\.','').Split('/')
        if ($id -like 'Xbr.*') { continue }
        $pkg = Join-Path $packageCache "$($id.ToLowerInvariant())/$v"
        $manifest = Join-Path $pkg "$($id.ToLowerInvariant()).nuspec"
        if (!(Test-Path -LiteralPath $manifest)) { continue }
        [xml]$n = Get-Content -LiteralPath $manifest -Raw
        $m = $n.package.metadata
        foreach ($notice in Get-ChildItem -LiteralPath $pkg -File | Where-Object Name -Match '^(LICENSE|COPYING|THIRD-PARTY|NOTICE|OFL)') {
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $notices "$id-$($notice.Name)")
        }
        [ordered]@{ package=$id; version=$v; authors=[string]$m.authors; copyright=[string]$m.copyright
            license=[string]$m.license.InnerText; licenseUrl=[string]$m.licenseUrl; projectUrl=[string]$m.projectUrl }
    }
    $noticesList | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$notices/components.json" -Encoding utf8
    $publishFiles = @(Get-ChildItem -LiteralPath $release -File -Recurse | ForEach-Object {
        [ordered]@{file=[IO.Path]::GetRelativePath($release, $_.FullName); sha256=(Get-FileHash -LiteralPath $_.FullName).Hash} })
    $publishFiles | ConvertTo-Json -Depth 3 | Set-Content "$reports/windows-files.json" -Encoding utf8
    $data = [ordered]@{
        passed=$true; started=$start; ended=[DateTimeOffset]::UtcNow; dotnetSdk=$sdkVersion
        freshPackageCache=!$UseDevelopmentCache; sdkEmptySource=$true; selfContained=!$FrameworkDependent
        version=$metadata.package.metadata.version; sdkHash=$sdkHash; studioHash=$studioHash; testStudioHash=$desktopHash
        sourceFiles=$files.Count; checkedProjects=$auditItems.Count; publishedFiles=$publishFiles.Count
        managedAssemblies=$assemblyList.Count; loadedInDesktop=$native.loaded.Count; filtered=[bool]$ForbiddenPattern
        sdkAssemblyReferences=$sdk[0].references; sdkPublicTypes=$publicTypes.Count; consumer=$consumerOutput
        sdkAssertions=$sdkResult.assertions; desktopAssertions=$uiResult.assertions; profiles=$demos.Count
        forms=$sdkResult.captures.Count; actions=($sdkResult.captures.values | Measure-Object).Count
        requests=($sdkResult.captures.tx | Measure-Object).Count; responses=($sdkResult.captures.rx | Measure-Object).Count
        modbusActions=$sdkResult.modbus.Count; modbusRequests=$sdkResult.modbus.tx.Count; modbusResponses=$sdkResult.modbus.rx.Count
        cliWatch=$watchResults.Count; desktopProbe=$native.passed; hardwareTested=$false; nativeRuntime=$native.runtime
        compiledExamples=$exampleCounts.demo + $exampleCounts.field; executedLocalExamples=$exampleCounts.demo
    }
    $data | ConvertTo-Json -Depth 6 | Set-Content "$reports/verification.json" -Encoding utf8
    if (Test-Path -LiteralPath "$stage/README.md") { Copy-Item -LiteralPath "$stage/README.md" -Destination $delivery }
    [IO.Compression.ZipFile]::CreateFromDirectory($release, "$delivery/XBR-win-x64.zip")
    Write-Host "PASS $delivery"
    $data | ConvertTo-Json -Depth 5 | Write-Host
}
finally {
    Pop-Location
    foreach ($name in $vars) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
}
