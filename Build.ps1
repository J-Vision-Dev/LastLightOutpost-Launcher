param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
function Invoke-BuildTool {
    param([string]$Tool, [string[]]$Parameters)
    & $Tool @Parameters
    if ($LASTEXITCODE -ne 0) { throw "Build or test failed with exit code $LASTEXITCODE" }
}
# The tiny fixture uses Windows' built-in .NET Framework WPF. The launcher and release tool bundle .NET 10.
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$fake = Join-Path $PSScriptRoot 'src\Fake\bin\demo\LastLight.exe'
New-Item -ItemType Directory -Force -Path (Split-Path $fake) | Out-Null
Invoke-BuildTool "$framework\csc.exe" @('/nologo','/target:winexe','/optimize+','/platform:x64',"/out:$fake","/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\WindowsBase.dll","/r:$framework\System.Xaml.dll",'src\Fake\Program.cs')
$publish = @('-c','Release','-r','win-x64','--self-contained','true','-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=true','-o','bin')
foreach ($project in 'Launcher','Release') {
    Invoke-BuildTool dotnet (@('publish',"src/$project") + $publish)
}
if ($Test) {
    $run = Join-Path $env:TEMP ('Outpost-tests-' + [guid]::NewGuid().ToString('N'))
    if ($env:OUTPOST_TEST_BASE) { $run = Join-Path $env:OUTPOST_TEST_BASE ('Outpost-tests-' + [guid]::NewGuid().ToString('N')) }
    New-Item -ItemType Directory -Path $run | Out-Null
    Write-Output "Test area $run"
    Invoke-BuildTool dotnet @('build','src/Tests','-c','Release')
    $testExe = '.\src\Tests\bin\Release\net10.0-windows\Tests.exe'
    Invoke-BuildTool $testExe @('check',"$run\transfer",$fake,'bin\LastLightLauncher.exe',(Get-Command dotnet).Source)
    Invoke-BuildTool dotnet @('build','src/Launcher','-c','Release','-p:DefineConstants=UI_CHECK')
    Invoke-BuildTool dotnet @('src/Launcher/bin/Release/net10.0-windows/LastLightLauncher.dll',"$run\interface")
    foreach ($version in '1.0.0','1.0.1') {
        Invoke-BuildTool dotnet @('publish','src/Launcher','-c','Release','-r','win-x64','--self-contained','false','-p:PublishSingleFile=true','-p:DefineConstants=UPGRADE_TEST',"-p:Version=$version",'-o',"$run\$version")
    }
    Invoke-BuildTool $testExe @('upgrade',"$run\restart","$run\1.0.0\LastLightLauncher.exe","$run\1.0.1\LastLightLauncher.exe")
    Write-Output 'All tests finished. Test data stays in the test area only.'
}
