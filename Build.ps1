[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$GameDir,
    [string]$DotNet = 'dotnet',
    [string]$TestDotNet = '',
    [switch]$Tests,
    [string]$GameSource = '',
    [string]$ReferencePack = '',
    [string]$Python = 'python'
)
$ErrorActionPreference='Stop'
$here=$PSScriptRoot
$main=(Get-Command $DotNet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
if(!$TestDotNet){$TestDotNet=$main}
$managed=Join-Path $GameDir 'Worst Class Ever_Data\Managed'
$project=Join-Path $here 'WceHardBan.csproj'
$saved=@{}
foreach($key in @('DOTNET_ROOT','DOTNET_NOLOGO','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','TEST_DOTNET','TEST_TFM','HARDBAN_GAME_SOURCE','PYTHONUTF8')){
    $saved[$key]=[Environment]::GetEnvironmentVariable($key,'Process')
}
Push-Location -LiteralPath $here
try {
    $env:DOTNET_ROOT=Split-Path $main
    $env:DOTNET_NOLOGO='1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
    $env:PYTHONUTF8='1'
    [xml]$xml=Get-Content -LiteralPath $project -Raw -Encoding utf8
    $deps=@($xml.SelectNodes('//Reference/HintPath'))
    if($deps.Count -lt 1){throw 'Empty reference list'}
    foreach($node in $deps){
        $rel=$node.InnerText
        if($rel -notmatch '^refs\\[a-zA-Z0-9._-]+\.dll$'){throw "Invalid reference $rel"}
        $inputFile=Join-Path $managed (Split-Path -Leaf $rel)
        if(!(Test-Path -LiteralPath $inputFile -PathType Leaf)){throw "Game assembly missing $inputFile"}
    }
    [System.IO.Directory]::CreateDirectory((Join-Path $here 'refs')) | Out-Null
    foreach($node in $deps){
        $rel=$node.InnerText
        $inputFile=Join-Path $managed (Split-Path -Leaf $rel)
        $localFile=Join-Path $here $rel
        [System.IO.File]::Copy($inputFile,$localFile,$true)
    }
    $pack='netstandard.library.ref\2.1.0'
    $to=Join-Path (Join-Path $here 'packages') $pack
    $installed=Join-Path $env:DOTNET_ROOT 'packs\NETStandard.Library.Ref\2.1.0\ref\netstandard2.1\netstandard.dll'
    if(!(Test-Path -LiteralPath $installed) -and !(Test-Path -LiteralPath (Join-Path $to 'ref\netstandard2.1\netstandard.dll'))){
        $from=$ReferencePack
        if(!$from -and $env:NUGET_PACKAGES){$from=Join-Path $env:NUGET_PACKAGES $pack}
        if(!$from){$from=Join-Path $env:USERPROFILE ".nuget\packages\$pack"}
        if(!(Test-Path -LiteralPath (Join-Path $from 'ref\netstandard2.1\netstandard.dll'))){
            throw 'NETStandard.Library.Ref 2.1.0 unavailable. Select a .NET SDK with the reference pack or pass -ReferencePack.'
        }
        [System.IO.Directory]::CreateDirectory((Split-Path $to)) | Out-Null
        Copy-Item -LiteralPath $from -Destination $to -Recurse -Force
    }
    & $main build $project --configuration Release --verbosity quiet '-p:NuGetAudit=false'
    if($LASTEXITCODE -ne 0){throw 'Build failed'}
    $binary=Join-Path $here 'build\WCE.HardBan.dll'
    $manifest=Get-Content -LiteralPath (Join-Path $here 'mod.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $asm=[Reflection.AssemblyName]::GetAssemblyName($binary)
    if($asm.Name -ne 'WCE.HardBan' -or $asm.Version.ToString(3) -ne $manifest.version){throw 'Version mismatch'}
    if($Tests){
        & (Join-Path $here 'tests\CheckGameApi.ps1') -GameDir $GameDir
        $env:TEST_DOTNET=(Get-Command $TestDotNet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
        $env:DOTNET_ROOT=Split-Path $env:TEST_DOTNET
        $versionString=(& $env:TEST_DOTNET --version | Select-Object -Last 1)
        $major=[regex]::Match([string]$versionString,'^(\d+)\.').Groups[1].Value
        if($LASTEXITCODE -ne 0 -or [int]$major -lt 8){throw 'Test SDK must be .NET 8 or newer'}
        $env:TEST_TFM=$major+'.0'
        & $Python -X utf8 -B (Join-Path $here 'tests\harness.py')
        if($LASTEXITCODE -ne 0){throw 'Offline regression failure'}
        if($GameSource){
            $env:HARDBAN_GAME_SOURCE=(Resolve-Path -LiteralPath $GameSource).Path
            & $Python -X utf8 -B (Join-Path $here 'tests\run_regression.py')
            if($LASTEXITCODE -ne 0){throw 'Source contract check failed'}
        }
    }
    Write-Output "Build verified $($manifest.version) with $($deps.Count) local references"
    Write-Output "SHA256 $((Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash)"
} finally {
    Pop-Location
    foreach($key in $saved.Keys){[Environment]::SetEnvironmentVariable($key,$saved[$key],'Process')}
}
