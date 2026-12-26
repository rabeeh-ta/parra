# Builds Parra for Windows into dist\Parra.exe. build.sh builds the Mac app.
#
# It compiles against the .NET Framework that is part of Windows 10 and 11, so the app is one small
# file with nothing else to download.
param([switch]$Run)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$compiler = if (Test-Path $vswhere) { & $vswhere -latest -products * -find 'MSBuild\**\Roslyn\csc.exe' | Select-Object -First 1 }
if (-not $compiler) {
    throw "Building needs the C# compiler from Visual Studio 2022 or its Build Tools (the '.NET desktop build tools' workload)."
}

# Both apps share one version number.
$keys = ([xml](Get-Content Info.plist -Raw)).plist.dict
$version = $keys.SelectSingleNode("key[.='CFBundleShortVersionString']/following-sibling::string[1]").InnerText
$build = if ($env:PARRA_RELEASE_BUILD) { $env:PARRA_RELEASE_BUILD } else { 0 }
$details = @"
using System.Reflection;
[assembly: AssemblyTitle("Parra")]
[assembly: AssemblyProduct("Parra")]
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.$build")]
[assembly: AssemblyInformationalVersion("$version")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
"@
if ($env:PARRA_RELEASE_BUILD) {
    $details += @"

[assembly: AssemblyMetadata("ParraReleaseBuild", "$env:PARRA_RELEASE_BUILD")]
[assembly: AssemblyMetadata("ParraGitHubRepository", "$env:PARRA_RELEASE_REPOSITORY")]
"@
}

# Windows won't replace a running app, so quit the last build first.
$app = Join-Path $PSScriptRoot 'dist\Parra.exe'
Get-Process Parra -ErrorAction SilentlyContinue | Where-Object Path -eq $app | Stop-Process -Force -PassThru | Wait-Process

$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$references = 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Net.Http', 'System.Web.Extensions', 'System.Windows.Forms',
    'System.Xaml', 'WPF\PresentationCore', 'WPF\PresentationFramework', 'WPF\UIAutomationTypes', 'WPF\WindowsBase' |
    ForEach-Object { "-reference:$framework\$_.dll" }
$work = Join-Path ([IO.Path]::GetTempPath()) "parra-build-$PID"
New-Item -ItemType Directory -Force $work, dist | Out-Null
try {
    Set-Content "$work\Details.cs" $details -Encoding utf8
    & $compiler -nologo -noconfig -nostdlib -target:winexe -platform:anycpu -optimize -debug- -deterministic -utf8output -langversion:13 `
        -warnaserror -win32icon:Resources\Parra.ico -win32manifest:Windows\Parra.manifest `
        '-resource:Resources\Parra.ico,Parra.ico' '-resource:Resources\MenuBarMic.png,MenuBarMic.png' `
        $references "-out:$app" Windows\*.cs "$work\Details.cs"
    if ($LASTEXITCODE) { throw 'The build failed.' }
} finally {
    Remove-Item $work -Recurse -Force
}
"Built $app ($([math]::Round((Get-Item $app).Length / 1KB)) KB)"
if ($Run) { Start-Process $app }
