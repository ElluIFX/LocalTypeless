[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Executable,
    [string] $EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$automation = [System.Windows.Automation.AutomationElement]
$descendants = [System.Windows.Automation.TreeScope]::Descendants
$source = (Resolve-Path -LiteralPath $Executable).ProviderPath

$activeEvent = $null
if ([Threading.EventWaitHandle]::TryOpenExisting('Local\OpenTypeless.Activate', [ref] $activeEvent)) {
    $activeEvent.Dispose()
    throw 'Quit the existing OpenTypeless instance before running this isolated release check.'
}

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testRoot = Join-Path $tempRoot ('OpenTypeless.ReleaseUi.' + [Guid]::NewGuid().ToString('N'))
$testExecutable = Join-Path $testRoot 'OpenTypeless.exe'
$settingsPath = Join-Path $testRoot 'Resources\Config\settings.json'
$sourceLicenses = Join-Path (Split-Path $source -Parent) 'Resources\Licenses'
if (!(Test-Path -LiteralPath $sourceLicenses -PathType Container)) {
    throw 'Extract the full release before testing its executable and license directory.'
}

if ($EvidenceDirectory) {
    $EvidenceDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidenceDirectory)
    $null = New-Item -ItemType Directory -Path $EvidenceDirectory -Force
    Add-Type -AssemblyName System.Drawing
    Add-Type -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);
[DllImport("dwmapi.dll")] public static extern int DwmFlush();
[StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
'@ -Name ReleaseWindow -Namespace OpenTypeless.Test
}

function Save-WindowEvidence($App, [string] $Name) {
    if (!$EvidenceDirectory) { return }
    Start-Sleep -Milliseconds 650
    $null = [OpenTypeless.Test.ReleaseWindow]::DwmFlush()
    $bounds = New-Object OpenTypeless.Test.ReleaseWindow+Rect
    if (![OpenTypeless.Test.ReleaseWindow]::GetWindowRect($App.MainWindowHandle, [ref] $bounds)) {
        throw 'The test window no longer has a screen rectangle.'
    }
    $bitmap = New-Object Drawing.Bitmap ($bounds.Right - $bounds.Left), ($bounds.Bottom - $bounds.Top)
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size)
            $bitmap.Save((Join-Path $EvidenceDirectory $Name), [Drawing.Imaging.ImageFormat]::Png)
        } finally { $graphics.Dispose() }
    } finally { $bitmap.Dispose() }
}

function Find-Control {
    param($App, [string] $Id, [string] $Name)
    $property = if ($Id) { $automation::AutomationIdProperty } else { $automation::NameProperty }
    $value = if ($Id) { $Id } else { $Name }
    $match = [System.Windows.Automation.PropertyCondition]::new($property, $value)
    $processMatch = [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $App.Id)
    $popupMatch = [System.Windows.Automation.AndCondition]::new($processMatch, $match)
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $App.Refresh()
        if ($App.HasExited) { throw "OpenTypeless exited while waiting for '$value'." }
        if ($App.MainWindowHandle -ne [IntPtr]::Zero) {
            $window = $automation::FromHandle($App.MainWindowHandle)
            $found = $window.FindFirst($descendants, $match)
            if (!$found) { $found = $automation::RootElement.FindFirst($descendants, $popupMatch) }
            if ($found) { return $found }
        }
        Start-Sleep -Milliseconds 150
    }
    throw "OpenTypeless did not expose '$value'."
}

function Select-Item($Control) {
    $Control.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

function Select-Combo($App, [string] $Id, [string] $Name) {
    $combo = Find-Control $App -Id $Id
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Select-Item (Find-Control $App -Name $Name)
}

function Assert-Name($Control, [string] $Expected) {
    if ($Control.Current.Name -ne $Expected) {
        throw "Expected '$Expected', found '$($Control.Current.Name)'."
    }
}

function Read-Settings {
    Get-Content -LiteralPath $settingsPath -Encoding UTF8 -Raw | ConvertFrom-Json
}

function Verify-Page($App, [string] $Name, [string] $UniqueControl) {
    Select-Item (Find-Control $App -Name $Name)
    Assert-Name (Find-Control $App -Id 'PageTitle') $Name
    $null = Find-Control $App -Name $UniqueControl
}

function Verify-About($App, [string] $Name, [string] $LicenseAction, [string] $DiagnosticsAction) {
    Select-Item (Find-Control $App -Name $Name)
    Assert-Name (Find-Control $App -Id 'PageTitle') $Name
    $null = Find-Control $App -Name $LicenseAction
    $null = Find-Control $App -Name $DiagnosticsAction
}

function Stop-TestApplication($App) {
    if (!$App.HasExited) { Stop-Process -Id $App.Id }
    if (!$App.WaitForExit(10000)) { throw 'The isolated OpenTypeless process did not exit.' }
}

try {
    $null = New-Item -ItemType Directory -Path (Join-Path $testRoot 'Resources') -Force
    Copy-Item -LiteralPath $source -Destination $testExecutable
    Copy-Item -LiteralPath $sourceLicenses -Destination (Join-Path $testRoot 'Resources') -Recurse

    $app = Start-Process -FilePath $testExecutable -PassThru
    try {
        $nav = Find-Control $app -Id 'SettingsEntry'
        $defaults = Read-Settings
        $credentials = Join-Path $testRoot 'Resources\Config\credentials'
        $presets = @($defaults.Roles | Where-Object Kind -eq 'Custom')
        $translationPreset = 'baebd4c4-beb6-47a1-bb3d-69bc95338e13'
        if ($defaults.InterfaceLanguage -ne 'system' -or $defaults.Theme -ne 'System' -or $defaults.Material -ne 'Mica' -or
            $defaults.Speech.ModelId -ne 'qwen3-asr-1.7b' -or $defaults.HoldThresholdMilliseconds -ne 350 -or
            $defaults.Providers.Count -ne 0 -or $defaults.Vocabulary.Count -ne 0 -or
            $defaults.Roles.Count -ne 3 -or $presets.Count -ne 1 -or $presets[0].Id -ne $translationPreset -or
            $presets[0].Enabled -or $presets[0].ProviderId -or $presets[0].Shortcut -or
            (Test-Path -LiteralPath $credentials)) {
            throw 'First launch did not create the expected clean defaults.'
        }
        if ($EvidenceDirectory) {
            Copy-Item -LiteralPath $settingsPath -Destination (Join-Path $EvidenceDirectory 'default-settings.json')
        }
        "Fresh defaults: system language, system theme, Mica, Qwen3-ASR-1.7B Q5_K"
        Select-Item $nav
        Select-Combo $app 'InterfaceLanguageChoice' 'English'
        if ((Read-Settings).InterfaceLanguage -ne 'en-US') { throw 'OpenTypeless did not save English.' }
    } finally { Stop-TestApplication $app }

    $app = Start-Process -FilePath $testExecutable -PassThru
    try {
        $nav = Find-Control $app -Id 'SettingsEntry'
        Assert-Name $nav 'Settings'
        Select-Item $nav
        Assert-Name (Find-Control $app -Id 'InterfaceLanguageChoice') 'Interface language'
        Assert-Name (Find-Control $app -Id 'ModelChoice') 'Recognition model'
        Select-Combo $app 'ThemeChoice' 'Dark'
        Select-Combo $app 'MaterialChoice' 'Acrylic'
        $appearance = Read-Settings
        if ($appearance.Theme -ne 'Dark' -or $appearance.Material -ne 'Acrylic') {
            throw 'The appearance choices did not persist.'
        }
        Save-WindowEvidence $app 'settings-en-US.png'
        Select-Combo $app 'InterfaceLanguageChoice' '简体中文'
        $null = Find-Control $app -Name 'Interface language saved. Quit and reopen the app to apply it'
        if ((Read-Settings).InterfaceLanguage -ne 'zh-CN') { throw 'OpenTypeless did not save Simplified Chinese.' }
        Verify-About $app 'About' 'Open license folder' 'Open diagnostic log folder'
        Save-WindowEvidence $app 'about-en-US.png'
        Verify-Page $app 'Dictation' 'Try recording'
        Verify-Page $app 'Roles and providers' 'Add role'
        Verify-Page $app 'Vocabulary' 'Add term'
        Verify-Page $app 'File subtitles' 'Choose file'
        'All six pages, appearance controls, and restart notice verified in English'
    } finally { Stop-TestApplication $app }

    $app = Start-Process -FilePath $testExecutable -PassThru
    try {
        $nav = Find-Control $app -Id 'SettingsEntry'
        Assert-Name $nav '设置'
        Select-Item $nav
        Assert-Name (Find-Control $app -Id 'InterfaceLanguageChoice') '界面语言'
        Assert-Name (Find-Control $app -Id 'ModelChoice') '识别模型'
        $previousAppearance = Read-Settings
        if ($previousAppearance.Theme -ne 'Dark' -or $previousAppearance.Material -ne 'Acrylic') {
            throw 'The appearance settings changed after restart.'
        }
        Select-Combo $app 'ThemeChoice' '浅色'
        Select-Combo $app 'MaterialChoice' '纯色'
        $appearance = Read-Settings
        if ($appearance.Theme -ne 'Light' -or $appearance.Material -ne 'Solid') {
            throw 'The localized appearance choices did not persist.'
        }
        Save-WindowEvidence $app 'settings-zh-CN.png'
        Select-Combo $app 'InterfaceLanguageChoice' 'English'
        $null = Find-Control $app -Name '已保存界面语言。请退出并重新启动应用'
        if ((Read-Settings).InterfaceLanguage -ne 'en-US') { throw 'OpenTypeless did not save English.' }
        Verify-About $app '关于' '打开许可证目录' '打开诊断日志目录'
        Save-WindowEvidence $app 'about-zh-CN.png'
        Verify-Page $app '听写' '试录一段'
        Verify-Page $app '角色与服务' '添加角色'
        Verify-Page $app '热词本' '添加热词'
        Verify-Page $app '文件字幕' '选择文件'
        'All six pages, appearance controls, and restart notice verified in Simplified Chinese'
    } finally { Stop-TestApplication $app }
} finally {
    if (Test-Path -LiteralPath $testRoot) {
        $resolved = (Resolve-Path -LiteralPath $testRoot).ProviderPath
        $resolvedRoot = (Resolve-Path -LiteralPath $tempRoot).ProviderPath
        $expected = Join-Path $resolvedRoot (Split-Path $testRoot -Leaf)
        if (![string]::Equals($resolved, $expected, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'The temporary application directory did not resolve to its expected path.'
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
