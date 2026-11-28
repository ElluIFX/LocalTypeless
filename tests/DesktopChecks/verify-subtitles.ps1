param(
    [Parameter(Mandatory)] [Alias('ApplicationPath')] [string] $Executable,
    [Parameter(Mandatory)] [Alias('MediaPath')] [string] $MediaFile,
    [Parameter(Mandatory)] [Alias('OutputDirectory')] [string] $EvidenceDirectory,
    [ValidateNotNullOrEmpty()] [string] $ExpectedText = ([string][char]0x90AE + [char]0x653F)
)

$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Run this check inside Windows Sandbox' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SubtitleFileDialog
{
    private delegate bool ChildVisitor(IntPtr control, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, ChildVisitor visitor, IntPtr state);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr control);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr control);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr control);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr control, StringBuilder name, int length);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetText(IntPtr control, uint message, IntPtr unused, string text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr ReadText(IntPtr control, uint message, IntPtr length, StringBuilder text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr Send(IntPtr control, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr control, uint message, IntPtr command, IntPtr source);

    private static string GetText(IntPtr edit)
    {
        var value = new StringBuilder(32768);
        IntPtr result;
        return ReadText(edit, 0x000D, new IntPtr(value.Capacity), value, 2, 1000, out result) == IntPtr.Zero
            ? null : value.ToString();
    }

    public static bool Complete(IntPtr dialog, string path, string initialName)
    {
        if (string.IsNullOrEmpty(initialName)) initialName = null;
        IntPtr edit = IntPtr.Zero;
        var button = GetDlgItem(dialog, 1);
        EnumChildWindows(dialog, (control, state) =>
        {
            var name = new StringBuilder(64);
            GetClassName(control, name, name.Capacity);
            var kind = name.ToString();
            if (button == IntPtr.Zero && kind == "Button" && GetDlgCtrlID(control) == 1) button = control;
            if (!IsWindowVisible(control)) return true;
            if (kind != "Edit" && !kind.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) return true;
            var current = initialName == null ? null : GetText(control);
            if (current != null && (current.Equals(initialName, StringComparison.OrdinalIgnoreCase) ||
                current.Equals(System.IO.Path.GetFileNameWithoutExtension(initialName), StringComparison.OrdinalIgnoreCase)))
            {
                edit = control;
                return true;
            }
            if (initialName != null) return true;
            for (var ancestor = control; ancestor != IntPtr.Zero && ancestor != dialog; ancestor = GetParent(ancestor))
            {
                if (GetDlgCtrlID(ancestor) != 1148) continue;
                edit = control;
                break;
            }
            return true;
        }, IntPtr.Zero);
        if (edit == IntPtr.Zero || button == IntPtr.Zero) return false;
        IntPtr result;
        if (initialName != null)
        {
            // Use the edit operation and dialog keyboard handling used for a typed filename.
            if (Send(dialog, 0x0028, edit, new IntPtr(1), 2, 1000, out result) == IntPtr.Zero ||
                Send(edit, 0x00B1, IntPtr.Zero, new IntPtr(-1), 2, 1000, out result) == IntPtr.Zero ||
                SetText(edit, 0x00C2, new IntPtr(1), path, 2, 1000, out result) == IntPtr.Zero ||
                GetText(edit) != path)
                throw new InvalidOperationException("The native save edit did not retain the requested path.");
            if (!PostMessage(edit, 0x0100, new IntPtr(0x0D), new IntPtr(0x001C0001)) ||
                !PostMessage(edit, 0x0101, new IntPtr(0x0D), new IntPtr(unchecked((int)0xC01C0001))))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return true;
        }
        if (SetText(edit, 0x000C, IntPtr.Zero, path, 2, 1000, out result) == IntPtr.Zero || GetText(edit) != path)
            throw new InvalidOperationException("The native filename edit did not retain the requested path.");
        if (!PostMessage(dialog, 0x0111, new IntPtr(1), button))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return true;
    }
}
'@
$automation = [System.Windows.Automation.AutomationElement]
$descendants = [System.Windows.Automation.TreeScope]::Descendants

function Find-Child {
    param($Parent, $Property, $Value, [int] $Timeout = 10)
    $condition = [System.Windows.Automation.PropertyCondition]::new($Property, $Value)
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $element = $Parent.FindFirst($descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 100
    } while ($stopwatch.Elapsed.TotalSeconds -lt $Timeout)
    throw "Cannot find '$Value'"
}

function Invoke-Button($Control) {
    $Control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Complete-FileDialog {
    param([int] $ProcessId, [string] $FilePath, [string] $InitialName)
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $ProcessId),
        [System.Windows.Automation.PropertyCondition]::new($automation::ClassNameProperty, '#32770'))
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        $dialog = $automation::RootElement.FindFirst($descendants, $condition)
        if ($dialog) { break }
        Start-Sleep -Milliseconds 150
    }
    if (!$dialog) { throw 'File dialog did not appear' }
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        $title = $dialog.Current.Name
        if ([SubtitleFileDialog]::Complete([IntPtr]$dialog.Current.NativeWindowHandle, $FilePath, $InitialName)) {
            "${title}: $FilePath"
            return
        }
        Start-Sleep -Milliseconds 150
    }
    throw "Native filename edit or confirmation button not found in '$($dialog.Current.Name)'"
}

$null = New-Item -ItemType Directory -Path $EvidenceDirectory -Force
$outputPath = Join-Path ([IO.Path]::GetFullPath($EvidenceDirectory)) ('subtitles-' + [Guid]::NewGuid().ToString('N') + '.srt')
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$MediaPath = (Resolve-Path -LiteralPath $MediaFile).Path
$configDirectory = Join-Path (Split-Path $Executable -Parent) 'Resources/Config'
$configPath = Join-Path $configDirectory 'settings.json'
$hadPrevious = Test-Path -LiteralPath $configPath -PathType Leaf
$previous = if ($hadPrevious) { , [IO.File]::ReadAllBytes($configPath) }
$app = $null
try {
    $null = New-Item -ItemType Directory -Path $configDirectory -Force
    Set-Content -LiteralPath $configPath -Value '{"InterfaceLanguage":"en-US"}' -Encoding Ascii
    $app = Start-Process -FilePath $Executable -PassThru
    $null = $app.WaitForInputIdle(15000)
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        $app.Refresh()
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 200
    }
    $window = $automation::FromHandle($app.MainWindowHandle)
    $files = Find-Child $window $automation::NameProperty 'File subtitles'
    $files.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-Button (Find-Child $window $automation::AutomationIdProperty 'SelectFile')
    Complete-FileDialog -ProcessId $app.Id -FilePath $MediaPath
    $pathLabel = Find-Child $window $automation::NameProperty $MediaPath
    "Selected '$($pathLabel.Current.Name)'"
    Invoke-Button (Find-Child $window $automation::AutomationIdProperty 'Convert')
    $status = Find-Child $window $automation::AutomationIdProperty 'Status'
    $seen = @{}
    $export = Find-Child $window $automation::AutomationIdProperty 'Export'
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    while (!$export.Current.IsEnabled -and $stopwatch.Elapsed.TotalSeconds -lt 240) {
        $state = $status.Current.Name
        if (!$seen.ContainsKey($state)) {
            "Subtitle status: $state"
            $seen[$state] = $true
        }
        Start-Sleep -Milliseconds 400
    }
    if (!$export.Current.IsEnabled) { throw "Transcription did not complete: $($status.Current.Name)" }
    $completedStatus = $status.Current.Name
    "Subtitle status: $completedStatus"
    Invoke-Button $export
    $suggestedName = [IO.Path]::ChangeExtension([IO.Path]::GetFileName($MediaPath), '.srt')
    Complete-FileDialog -ProcessId $app.Id -FilePath $outputPath -InitialName $suggestedName
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        if ((Test-Path -LiteralPath $outputPath) -and (Get-Item -LiteralPath $outputPath).Length -gt 0) { break }
        Start-Sleep -Milliseconds 150
    }
    if (!(Test-Path -LiteralPath $outputPath)) {
        $dialogCondition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $app.Id),
            [System.Windows.Automation.PropertyCondition]::new($automation::ClassNameProperty, '#32770'))
        $remainingWindows = $automation::RootElement.FindAll($descendants, $dialogCondition)
        $windowTitles = @($remainingWindows | ForEach-Object { "$($_.Current.Name) [$($_.Current.ClassName)]" }) -join ', '
        throw "No SRT exported. Status: $($status.Current.Name). Remaining windows: $windowTitles"
    }
    $srt = Get-Content -LiteralPath $outputPath -Raw -Encoding UTF8
    $time = '\d{2,}:\d{2}:\d{2},\d{3}'
    $cues = [regex]::Matches($srt, "(?m)^(?<index>\d+)\r?\n(?<start>$time) --> (?<end>$time)\r?\n(?<text>\S[^\r\n]*)")
    $cueCount = $cues.Count
    if ($cueCount -eq 0) { throw 'The exported SRT has no timestamped cues' }
    $previousStart = [TimeSpan]::Zero
    for ($index = 0; $index -lt $cueCount; $index++) {
        $cue = $cues[$index]
        $start = [TimeSpan]::Parse($cue.Groups['start'].Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture)
        $end = [TimeSpan]::Parse($cue.Groups['end'].Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture)
        if ([int]$cue.Groups['index'].Value -ne ($index + 1) -or $start -lt $previousStart -or $end -le $start) {
            throw "Invalid SRT sequence or timestamps at cue $($index + 1)"
        }
        $previousStart = $start
    }
    if ($srt -notmatch [regex]::Escape($ExpectedText)) { throw "The exported SRT does not contain '$ExpectedText'" }
    if ($completedStatus -notmatch ('\b' + $cueCount + ' cues?$')) { throw 'The UI and exported SRT disagree on the cue count' }
    "Exported $cueCount timestamped cues to '$outputPath'"
    $confirmation = Find-Child $window $automation::NameProperty "Exported $([IO.Path]::GetFileName($outputPath))"
    "Subtitle status: $($confirmation.Current.Name)"
    $srt
    $settings = Find-Child $window $automation::AutomationIdProperty 'SettingsEntry'
    $settings.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $runtime = Find-Child $window $automation::AutomationIdProperty 'RuntimeStatus'
    "Settings reports: $($runtime.Current.Name)"
} finally {
    if ($app -and !$app.HasExited) {
        Stop-Process -Id $app.Id
        $null = $app.WaitForExit(10000)
    }
    if ($hadPrevious) { [IO.File]::WriteAllBytes($configPath, [byte[]]$previous) }
    elseif (Test-Path -LiteralPath $configPath -PathType Leaf) { Remove-Item -LiteralPath $configPath }
}
