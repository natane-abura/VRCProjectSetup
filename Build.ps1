# Requires a .NET SDK and .NET Framework 4.8 developer pack. The distributed EXE needs only Framework 4.8.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$dotnet = (Get-Command dotnet.exe).Source
$sdk = (& $dotnet --list-sdks | Select-Object -Last 1)
if ($sdk -notmatch '^(\S+)\s+\[(.*)\]') {throw 'Install a .NET SDK.'}
$csc = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
$fx = Join-Path (Get-Item 'C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8').FullName ''
$ref = @('mscorlib','System','System.Core','System.Runtime.Serialization','System.IO.Compression','System.Xml.Linq','System.Security','System.Xaml','System.Xml','PresentationCore','PresentationFramework','WindowsBase','System.Windows.Forms','System.Management') | ForEach-Object { '/reference:'+(Join-Path $fx "$_.dll") }
$output = Join-Path $PSScriptRoot 'out'
[void][IO.Directory]::CreateDirectory($output)
Push-Location (Join-Path $PSScriptRoot 'src')
try {
    $flags = @('/noconfig','/nostdlib+','/nologo','/utf8output','/codepage:65001','/optimize+','/langversion:9','/deterministic+','/platform:x64','/resource:Shell.xaml,Shell.xaml','/resource:Start.xaml,Start.xaml','/resource:..\LICENSE,LICENSE','SetupEngine.cs','SetupWindow.cs','Project.cs','StartWindow.cs','Distribution.cs')

    if ($Test) {
        $evidence = Join-Path $output 'test'
        [void][IO.Directory]::CreateDirectory($evidence)
        $testExe = Join-Path $evidence "WizardTests.exe"
        & $dotnet $csc @ref @flags /target:exe /main:VRCProjectSetup.Tests /define:SETUP_TEST "/out:$testExe" ..\tests\Tests.cs
        if ($LASTEXITCODE) {throw "Test build failed"}
        & $testExe
        if ($LASTEXITCODE) {throw "Tests failed"}
    }
    & $dotnet $csc @ref @flags /target:winexe /win32manifest:app.manifest /out:..\out\VRCProjectSetup.exe
    if ($LASTEXITCODE) {throw "Build failed"}
    $hash = Get-FileHash -LiteralPath ..\out\VRCProjectSetup.exe -Algorithm SHA256
    [IO.File]::WriteAllText((Join-Path $output 'VRCProjectSetup.exe.sha256'), $hash.Hash.ToLowerInvariant() + "  VRCProjectSetup.exe`n", [Text.Encoding]::ASCII)
    $hash | Format-List Path,Hash
} finally { Pop-Location }
