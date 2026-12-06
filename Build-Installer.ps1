param([string] $Version = '2.4.2')

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})$') {
    throw 'Use a three-part MSI version, such as 1.0.0.'
}
$parts = $Version.Split('.') | ForEach-Object { [int] $_ }
if ($parts[0] -gt 255 -or $parts[1] -gt 255 -or $parts[2] -gt 65535) {
    throw 'MSI version limits are 255.255.65535.'
}

$upgradeCode = '{1DF51CC6-16AF-47EC-9936-8E59D25D7084}'
$replacementCeiling = $Version
# 2.4.1: the same version replaces itself too (512 = the ceiling is in the range), so a new build of one version installs over the last.
$replacementFlags = 512
if ($Version -eq '1.0.0') {
    # This release reuses the display version and replaces the original 1.0.0 and 1.1.0 packages.
    $replacementCeiling = '1.1.0'
    # The ceiling is in the range here too.
}
# MSI needs three parts: 1.0.1 to 1.0.9 were the releases called 1.01 to 1.09.
$displayVersion = if ($parts[0] -eq 1 -and $parts[1] -eq 0 -and $parts[2] -gt 0 -and $parts[2] -lt 10) { '1.0' + $parts[2] } else { $Version }
$upgradeRows = @("$upgradeCode||$replacementCeiling||$replacementFlags||OLDERDAYLEDGE")
if ([version] $Version -gt [version] '1.0.0' -and [version] $Version -lt [version] '1.1.0') {
    # Development builds used 1.1.0 to 1.2.1 before the numbering returned to 1.0.x. Replace those too.
    $upgradeRows += "$upgradeCode|1.1.0|1.2.1||768||OLDERDAYLEDGE"
    $upgradeRows += "$upgradeCode|$Version|1.1.0||2||NEWERDAYLEDGE"
    $upgradeRows += "$upgradeCode|1.2.1|||2||NEWERDAYLEDGE"
}
else { $upgradeRows += "$upgradeCode|$replacementCeiling|||2||NEWERDAYLEDGE" }
$upgradeRows = $upgradeRows -join "`r`n"
# 2.4.1: every build is a product of its own. Before, one version always had the same product code, so a second build
# of the same version could not be installed over the first ("another version of this product is already installed").
# Running the very same file again opens the maintenance page instead (reinstall or uninstall).
$productCode = [guid]::NewGuid().ToString('B').ToUpperInvariant()
$packageCode = [guid]::NewGuid().ToString('B').ToUpperInvariant()
$output = Join-Path $PSScriptRoot 'DayledgeSetup.msi'
$stage = Join-Path $env:TEMP ('DayledgeSetup-' + [guid]::NewGuid().ToString('N'))
$exe = Join-Path $stage 'Dayledge.exe'
$cab = Join-Path $stage 'Dayledge.cab'
$msi = Join-Path $stage 'DayledgeSetup.msi'
$icon = Join-Path $PSScriptRoot 'Dayledge.ico'
$japanese = [Text.Encoding]::GetEncoding(932, [Text.EncoderFallback]::ExceptionFallback, [Text.DecoderFallback]::ExceptionFallback)

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public sealed class DayledgeMsi : IDisposable
{
    private uint database;

    public DayledgeMsi(string path)
    {
        Check(MsiOpenDatabase(path, new IntPtr(3), out database), "Open database");
    }

    public void Import(string directory, string file)
    {
        Check(MsiDatabaseImport(database, directory, file), "Import " + file);
    }

    public void AddStream(string table, string name, string path)
    {
        uint view;
        Check(MsiDatabaseOpenView(database, "SELECT * FROM " + table, out view), "Open " + table);
        uint record = MsiCreateRecord(2);
        try
        {
            Check(MsiViewExecute(view, 0), "Read " + table);
            Check(MsiRecordSetString(record, 1, name), "Name " + name);
            Check(MsiRecordSetStream(record, 2, path), "Read " + name);
            Check(MsiViewModify(view, 1, record), "Insert " + name);
        }
        finally
        {
            MsiCloseHandle(record);
            MsiCloseHandle(view);
        }
    }

    public void Commit(string packageCode)
    {
        uint summary;
        Check(MsiGetSummaryInformation(database, null, 9, out summary), "Open summary");
        try
        {
            SetSummary(summary, 1, 2, 932, null);
            SetSummary(summary, 2, 30, 0, "Installation Database");
            SetSummary(summary, 3, 30, 0, "Dayledge");
            SetSummary(summary, 4, 30, 0, "Dayledge");
            SetSummary(summary, 7, 30, 0, "Intel;1041");
            SetSummary(summary, 9, 30, 0, packageCode);
            SetSummary(summary, 14, 3, 500, null);
            SetSummary(summary, 15, 3, 10, null); // Compressed and per-user without elevation.
            SetSummary(summary, 19, 3, 2, null);
            Check(MsiSummaryInfoPersist(summary), "Save summary");
        }
        finally { MsiCloseHandle(summary); }
        Check(MsiDatabaseCommit(database), "Save database");
    }

    public void Dispose()
    {
        if (database == 0) return;
        MsiCloseHandle(database);
        database = 0;
    }

    private static void SetSummary(uint summary, uint property, uint type, int value, string text)
    {
        Check(MsiSummaryInfoSetProperty(summary, property, type, value, IntPtr.Zero, text),
            "Set summary property " + property);
    }

    private static void Check(uint result, string operation)
    {
        if (result == 0) return;
        uint error = MsiGetLastErrorRecord();
        try
        {
            var detail = new StringBuilder(768);
            uint length = (uint)detail.Capacity;
            if (error != 0 && MsiFormatRecord(0, error, detail, ref length) == 0)
                throw new InvalidOperationException(operation + ": " + detail);
            throw new Win32Exception((int)result, operation + " failed (" + result + ").");
        }
        finally { if (error != 0) MsiCloseHandle(error); }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, IntPtr mode, out uint handle);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseImport(uint database, string directory, string file);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint database, string sql, out uint view);
    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")]
    private static extern uint MsiCreateRecord(uint fields);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordSetString(uint record, uint field, string value);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordSetStream(uint record, uint field, string path);
    [DllImport("msi.dll")]
    private static extern uint MsiViewModify(uint view, int mode, uint record);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetSummaryInformation(uint database, string path, uint count, out uint summary);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiSummaryInfoSetProperty(uint summary, uint property, uint type, int value, IntPtr time, string text);
    [DllImport("msi.dll")]
    private static extern uint MsiSummaryInfoPersist(uint summary);
    [DllImport("msi.dll")]
    private static extern uint MsiDatabaseCommit(uint database);
    [DllImport("msi.dll")]
    private static extern uint MsiGetLastErrorRecord();
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiFormatRecord(uint install, uint record, StringBuilder result, ref uint length);
    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
}
'@

function Add-Table([string] $Name, [string] $Contents) {
    $archive = "$Name.idt"
    $lines = $Contents.TrimEnd() -split '\r?\n'
    $idt = ($lines -replace '\|', "`t") -join "`r`n"
    [IO.File]::WriteAllText((Join-Path $stage $archive), "$idt`r`n", $japanese)
    $database.Import($stage, $archive)
}

New-Item -ItemType Directory -Path $stage | Out-Null
try {
    & (Join-Path $PSScriptRoot 'Build.ps1') -OutputPath $exe -Version $Version
    if ($LASTEXITCODE -ne 0) { throw 'Dayledge compilation failed.' }
    & (Join-Path $env:WINDIR 'System32\makecab.exe') /D CompressionType=MSZIP $exe $cab | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cabinet creation failed.' }
    $database = [DayledgeMsi]::new($msi)
    try {
        [IO.File]::WriteAllText((Join-Path $stage '_ForceCodepage.idt'), "`r`n`r`n932`t_ForceCodepage`r`n", [Text.Encoding]::ASCII)
        $database.Import($stage, '_ForceCodepage.idt')

        Add-Table 'Property' @"
Property|Value
s72|l0
Property|Property
ProductName|Dayledge
ProductVersion|$Version
ProductCode|$productCode
UpgradeCode|$upgradeCode
Manufacturer|Dayledge
ProductLanguage|1041
ARPNOMODIFY|1
ARPPRODUCTICON|Dayledge.ico
DefaultUIFont|BodyText
REINSTALLMODE|amus
SecureCustomProperties|OLDERDAYLEDGE;NEWERDAYLEDGE
"@

        Add-Table 'Directory' @'
Directory|Directory_Parent|DefaultDir
s72|S72|l255
Directory|Directory
TARGETDIR||SourceDir
LocalAppDataFolder|TARGETDIR|.
UserPrograms|LocalAppDataFolder|Programs
INSTALLDIR|UserPrograms|Dayledge
ProgramMenuFolder|TARGETDIR|.
'@

        Add-Table 'Feature' @'
Feature|Feature_Parent|Title|Description|Display|Level|Directory_|Attributes
s38|S38|L64|L255|I2|i2|S72|i2
Feature|Feature
MainFeature||Dayledge|To Do・予定管理|1|1|INSTALLDIR|0
'@

        Add-Table 'Component' @'
Component|ComponentId|Directory_|Attributes|Condition|KeyPath
s72|S38|s72|i2|S255|S72
Component|Component
DayledgeFiles|{7ED7C3C9-09E0-4DD9-9027-2FADFF4B648A}|INSTALLDIR|4||InstallMarker
'@

        Add-Table 'FeatureComponents' @'
Feature_|Component_
s38|s72
FeatureComponents|Feature_|Component_
MainFeature|DayledgeFiles
'@

        $size = (Get-Item -LiteralPath $exe).Length
        Add-Table 'File' @"
File|Component_|FileName|FileSize|Version|Language|Attributes|Sequence
s72|s72|l255|i4|S72|S20|I2|i2
File|File
Dayledge.exe|DayledgeFiles|Dayledge.exe|$size|${Version}.0||16384|1
"@

        Add-Table 'Media' @'
DiskId|LastSequence|DiskPrompt|Cabinet|VolumeLabel|Source
i2|i2|L64|S255|S32|S72
Media|DiskId
1|1||#Dayledge.cab||
'@
        $database.AddStream('_Streams', 'Dayledge.cab', $cab)

        # The InstallMarker key keeps its Daybook name: it is the key path of this component since before 2.2.3.
        Add-Table 'Registry' @'
Registry|Root|Key|Name|Value|Component_
s72|i2|l255|L255|L0|s72
Registry|Registry
InstallMarker|1|Software\Daybook\Installer|Installed|#1|DayledgeFiles
AutoStart|1|Software\Microsoft\Windows\CurrentVersion\Run|Dayledge|"[#Dayledge.exe]" --startup|DayledgeFiles
'@

        Add-Table 'Shortcut' @'
Shortcut|Directory_|Name|Component_|Target|Arguments|Description|Hotkey|Icon_|IconIndex|ShowCmd|WkDir
s72|s72|l128|s72|s72|L255|L255|I2|S72|I2|I2|S72
Shortcut|Shortcut
StartDayledge|ProgramMenuFolder|Dayledge|DayledgeFiles|[#Dayledge.exe]||To Do・予定管理||Dayledge.ico|0|1|INSTALLDIR
'@

        Add-Table 'RemoveFile' @'
FileKey|Component_|FileName|DirProperty|InstallMode
s72|s72|L255|s72|i2
RemoveFile|FileKey
RemoveEmptyInstallFolder|DayledgeFiles||INSTALLDIR|2
'@

        Add-Table 'Icon' @'
Name|Data
s72|v0
Icon|Name
'@
        $database.AddStream('Icon', 'Dayledge.ico', $icon)

        Add-Table 'Binary' @'
Name|Data
s72|v0
Binary|Name
'@
        # Render the header at double resolution for Windows display scaling.
        Add-Type -AssemblyName System.Drawing
        $bannerPath = Join-Path $stage 'SetupBanner.bmp'
        $bitmap = [Drawing.Bitmap]::new(980, 170, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $bounds = [Drawing.Rectangle]::new(0, 0, 980, 170)
        $gradient = [Drawing.Drawing2D.LinearGradientBrush]::new($bounds, [Drawing.Color]::FromArgb(22,49,98), [Drawing.Color]::FromArgb(41,105,164), 0.0)
        $logo = [Drawing.Icon]::new($icon, 128, 128)
        $titleFont = [Drawing.Font]::new('Segoe UI', 42, [Drawing.FontStyle]::Bold, [Drawing.GraphicsUnit]::Pixel)
        $versionFont = [Drawing.Font]::new('Segoe UI', 24, [Drawing.FontStyle]::Regular, [Drawing.GraphicsUnit]::Pixel)
        try {
            $graphics.FillRectangle($gradient, $bounds)
            $graphics.DrawIcon($logo, [Drawing.Rectangle]::new(46, 31, 108, 108))
            $graphics.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
            $graphics.DrawString('Dayledge', $titleFont, [Drawing.Brushes]::White, 183, 27)
            $graphics.DrawString("Version $displayVersion", $versionFont, [Drawing.Brushes]::AliceBlue, 186, 92)
            $bitmap.Save($bannerPath, [Drawing.Imaging.ImageFormat]::Bmp)
        }
        finally {
            $versionFont.Dispose()
            $titleFont.Dispose()
            $logo.Dispose()
            $gradient.Dispose()
            $graphics.Dispose()
            $bitmap.Dispose()
        }
        $database.AddStream('Binary', 'SetupBanner', $bannerPath)

        # Ends the installed Dayledge (or Daybook) before its files are replaced.
        $closer = Join-Path $stage 'DayledgeCloser.exe'
        & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:winexe /optimize+ /codepage:65001 ('/out:' + $closer) (Join-Path $PSScriptRoot 'DayledgeCloser.cs')
        if ($LASTEXITCODE -ne 0) { throw 'Closer compilation failed.' }
        $database.AddStream('Binary', 'DayledgeCloser', $closer)

        Add-Table 'CustomAction' @'
Action|Type|Source|Target
s72|i2|S72|S255
CustomAction|Action
CloseDayledge|66|DayledgeCloser|
LaunchDayledge|210|Dayledge.exe|
'@

        Add-Table 'Upgrade' @"
UpgradeCode|VersionMin|VersionMax|Language|Attributes|Remove|ActionProperty
s38|S20|S20|S255|i4|S255|s72
Upgrade|UpgradeCode|VersionMin|VersionMax|Language|Attributes
$upgradeRows
"@

        Add-Table 'LaunchCondition' @'
Condition|Description
s255|l255
LaunchCondition|Condition
Installed OR NOT ALLUSERS|現在のユーザー向けにインストールしてください。
Installed OR NOT NEWERDAYLEDGE|より新しいバージョンの Dayledge がインストールされています。
'@

        Add-Table 'InstallExecuteSequence' @'
Action|Condition|Sequence
s72|S255|I2
InstallExecuteSequence|Action
FindRelatedProducts||25
LaunchConditions||100
CostInitialize||800
FileCost||900
CostFinalize||1000
CloseDayledge|UILevel < 5|1390
InstallValidate||1400
InstallInitialize||1500
RemoveExistingProducts|OLDERDAYLEDGE|1510
ProcessComponents||1600
UnpublishFeatures||1800
RemoveRegistryValues||2600
RemoveShortcuts||3200
RemoveFiles||3500
RemoveFolders||3600
InstallFiles||4000
CreateShortcuts||4500
WriteRegistryValues||5000
RegisterProduct||6100
PublishFeatures||6300
PublishProduct||6400
InstallFinalize||6600
'@

        Add-Table 'InstallUISequence' @'
Action|Condition|Sequence
s72|S255|I2
InstallUISequence|Action
FindRelatedProducts||25
LaunchConditions||100
CostInitialize||800
FileCost||900
CostFinalize||1000
Ready|NOT Installed|1200
Maintenance|Installed AND NOT REMOVE|1210
Progress||1250
CloseDayledge||1260
ExecuteAction||1300
Complete||-1
Failed||-3
'@

        Add-Table 'TextStyle' @'
TextStyle|FaceName|Size|Color|StyleBits
s72|l32|i2|I4|I2
TextStyle|TextStyle
BodyText|Yu Gothic UI|10||0
HeadingText|Yu Gothic UI|15||1
'@

        Add-Table 'Dialog' @'
Dialog|HCentering|VCentering|Width|Height|Attributes|Title|Control_First|Control_Default|Control_Cancel
s72|i2|i2|i2|i2|i4|L128|s50|S50|S50
Dialog|Dialog
Ready|50|50|392|229|3|Dayledge セットアップ|InstallButton|InstallButton|CancelButton
Maintenance|50|50|392|229|3|Dayledge セットアップ|RepairButton|RepairButton|CancelButton
ConfirmRemove|50|50|392|229|3|Dayledge セットアップ|BackButton|BackButton|BackButton
Progress|50|50|392|229|1|Dayledge セットアップ|CancelButton|CancelButton|CancelButton
Complete|50|50|392|229|3|Dayledge セットアップ|FinishButton|FinishButton|FinishButton
Failed|50|50|392|229|3|Dayledge セットアップ|CloseButton|CloseButton|CloseButton
ConfirmCancel|50|50|277|95|3|Dayledge セットアップ|ContinueButton|ContinueButton|ContinueButton
'@

        $controls = @'
Dialog_|Control|Type|X|Y|Width|Height|Attributes|Property|Text|Control_Next|Help
s72|s50|s20|i2|i2|i2|i2|i4|S50|L0|S50|L50
Control|Dialog_|Control
Ready|Heading|Text|24|83|344|24|3||{\HeadingText}Dayledge をインストール||
Ready|Body|Text|24|113|344|27|3||このユーザーのスタートメニューに Dayledge を追加します。||
Ready|ReplaceBody|Text|24|113|344|27|2||インストール済みの Dayledge（または Daybook）を、このバージョンに入れ替えます。To Do と予定は引き継がれます。||
Maintenance|Heading|Text|24|83|344|24|3||{\HeadingText}Dayledge はインストールされています||
Maintenance|Body|Text|24|113|344|40|3||入れ直すか、アンインストールするかを選んでください。どちらでも、登録した To Do や予定はこの PC に残ります。||
Maintenance|RepairButton|PushButton|24|197|94|22|3||入れ直す|RemoveButton|
Maintenance|RemoveButton|PushButton|126|197|110|22|3||アンインストール|CancelButton|
Maintenance|CancelButton|PushButton|298|197|70|22|3||キャンセル|RepairButton|
ConfirmRemove|Heading|Text|24|83|344|24|3||{\HeadingText}Dayledge をアンインストールしますか？||
ConfirmRemove|Body|Text|24|113|344|40|3||スタートメニューと Windows の起動時の自動起動から Dayledge を外し、アプリを削除します。登録した To Do や予定はこの PC に残ります。||
ConfirmRemove|RemoveNowButton|PushButton|170|197|120|22|3||アンインストールする|BackButton|
ConfirmRemove|BackButton|PushButton|298|197|70|22|3||戻る|RemoveNowButton|
Ready|Location|Text|24|150|344|15|3||インストール先||
Ready|Path|Text|24|164|344|24|131075||[INSTALLDIR]||
Ready|InstallButton|PushButton|195|197|94|22|3||インストール|CancelButton|
Ready|CancelButton|PushButton|298|197|70|22|3||キャンセル|InstallButton|
Progress|Heading|Text|24|83|344|24|3||{\HeadingText}セットアップを実行しています||
Progress|Body|Text|24|113|344|27|3||起動中の Dayledge（Daybook）を終了し、ファイルとスタートメニューを更新しています。||
Progress|Meter|ProgressBar|24|153|344|12|3||進行状況||
Progress|CancelButton|PushButton|298|197|70|22|3||キャンセル|CancelButton|
Complete|Heading|Text|24|83|344|24|3||{\HeadingText}Dayledge を使う準備ができました||
Complete|Body|Text|24|113|344|38|3||「完了」を押すと Dayledge が起動します。||
Complete|RemovalHeading|Text|24|83|344|24|2||{\HeadingText}アンインストールが完了しました||
Complete|RemovalBody|Text|24|113|344|38|2||登録した To Do や予定はこの PC に残っています。||
Complete|FinishButton|PushButton|298|197|70|22|3||完了|FinishButton|
Failed|Heading|Text|24|83|344|24|3||{\HeadingText}セットアップを完了できませんでした||
Failed|Body|Text|24|113|344|45|3||表示されたエラーを確認してから、セットアップを再実行できます。||
Failed|CloseButton|PushButton|298|197|70|22|3||閉じる|CloseButton|
ConfirmCancel|Prompt|Text|18|15|241|26|3||セットアップをキャンセルしますか？||
ConfirmCancel|StopButton|PushButton|88|58|79|22|3||キャンセルする|ContinueButton|
ConfirmCancel|ContinueButton|PushButton|175|58|84|22|3||続ける|StopButton|
'@
        $brandControls = foreach ($dialog in 'Ready', 'Maintenance', 'ConfirmRemove', 'Progress', 'Complete', 'Failed') {
            "$dialog|Banner|Bitmap|0|0|392|68|1||SetupBanner||"
            "$dialog|BottomLine|Line|0|189|392|1|1||||"
        }
        Add-Table 'Control' ($controls + "`r`n" + ($brandControls -join "`r`n"))

        Add-Table 'ControlEvent' @'
Dialog_|Control_|Event|Argument|Condition|Ordering
s72|s50|s50|s255|S255|I2
ControlEvent|Dialog_|Control_|Event|Argument|Condition
Ready|InstallButton|EndDialog|Return|1|1
Ready|CancelButton|EndDialog|Exit|1|1
Maintenance|RepairButton|ReinstallMode|amus|1|1
Maintenance|RepairButton|Reinstall|ALL|1|2
Maintenance|RepairButton|EndDialog|Return|1|3
Maintenance|RemoveButton|NewDialog|ConfirmRemove|1|1
Maintenance|CancelButton|EndDialog|Exit|1|1
ConfirmRemove|RemoveNowButton|Remove|ALL|1|1
ConfirmRemove|RemoveNowButton|EndDialog|Return|1|2
ConfirmRemove|BackButton|NewDialog|Maintenance|1|1
Progress|CancelButton|SpawnDialog|ConfirmCancel|1|1
ConfirmCancel|ContinueButton|EndDialog|Return|1|1
ConfirmCancel|StopButton|EndDialog|Exit|1|1
Complete|FinishButton|DoAction|LaunchDayledge|NOT (REMOVE="ALL")|1
Complete|FinishButton|EndDialog|Return|1|2
Failed|CloseButton|EndDialog|Return|1|1
'@

        Add-Table 'ControlCondition' @'
Dialog_|Control_|Action|Condition
s72|s50|s50|s255
ControlCondition|Dialog_|Control_|Action|Condition
Ready|Body|Hide|OLDERDAYLEDGE
Ready|ReplaceBody|Show|OLDERDAYLEDGE
Complete|Heading|Hide|REMOVE="ALL"
Complete|Body|Hide|REMOVE="ALL"
Complete|RemovalHeading|Show|REMOVE="ALL"
Complete|RemovalBody|Show|REMOVE="ALL"
'@

        Add-Table 'EventMapping' @'
Dialog_|Control_|Event|Attribute
s72|s50|s50|s50
EventMapping|Dialog_|Control_|Event
Progress|Meter|SetProgress|Progress
'@

        $database.Commit($packageCode)
    }
    finally {
        $database.Dispose()
    }
    Copy-Item -LiteralPath $msi -Destination $output -Force
    Get-Item -LiteralPath $output
}
finally {
    $tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    $resolved = (Resolve-Path -LiteralPath $stage).ProviderPath
    if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path -Leaf $resolved).StartsWith('DayledgeSetup-', [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
