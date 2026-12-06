param(
    [string] $OutputPath = (Join-Path $PSScriptRoot 'Dayledge.exe'),
    [version] $Version = '2.4.2'
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references = @(
    (Join-Path $framework 'WPF\PresentationFramework.dll')
    (Join-Path $framework 'WPF\PresentationCore.dll')
    (Join-Path $framework 'WPF\WindowsBase.dll')
    (Join-Path $framework 'System.Xaml.dll')
    (Join-Path $framework 'System.Runtime.Serialization.dll')
    (Join-Path $framework 'System.Drawing.dll')
    (Join-Path $framework 'System.Windows.Forms.dll')
    (Join-Path $framework 'System.Security.dll')
    (Join-Path $framework 'WPF\UIAutomationClient.dll')
    (Join-Path $framework 'WPF\UIAutomationTypes.dll')
)
$arguments = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001', ('/out:' + $OutputPath))
$icon = Join-Path $PSScriptRoot 'Dayledge.ico'
$arguments += ('/win32icon:' + $icon), ('/resource:' + $icon + ',Dayledge.ico')
$arguments += $references | ForEach-Object { '/reference:' + $_ }
$arguments += 'Dayledge.cs', 'Appearance.cs', 'Repeat.cs', 'Routine.cs', 'Tasks.cs', 'GoogleSync.cs', 'GoogleView.cs', 'ScheduleView.cs', 'SettingsView.cs', 'SetupGuide.cs', 'TaskbarSpace.cs', 'WhatsNew.cs', 'WindowPlacement.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
# The OAuth client of the Google sync. Without it the app builds, but the sync cannot be connected.
$googleClient = Join-Path $PSScriptRoot 'google-client.json'
if (Test-Path -LiteralPath $googleClient) { $arguments += ('/resource:' + $googleClient + ',google-client.json') }

$versionSource = Join-Path $env:TEMP ('Dayledge-Version-' + [guid]::NewGuid().ToString('N') + '.cs')
$fileVersion = [version]::new($Version.Major, $Version.Minor, [Math]::Max(0, $Version.Build), [Math]::Max(0, $Version.Revision))
try {
    [IO.File]::WriteAllText($versionSource, @"
using System.Reflection;
[assembly: AssemblyTitle("Dayledge")]
[assembly: AssemblyProduct("Dayledge")]
[assembly: AssemblyVersion("$fileVersion")]
[assembly: AssemblyFileVersion("$fileVersion")]
[assembly: AssemblyInformationalVersion("$($fileVersion.ToString(3))")]
"@)
    & (Join-Path $framework 'csc.exe') @arguments $versionSource
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    if (Test-Path -LiteralPath $versionSource) { Remove-Item -LiteralPath $versionSource }
}
