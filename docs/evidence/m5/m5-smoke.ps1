param(
    [string]$Exe = 'E:\PrismBolt-browser\PrismBolt\src\PrismBolt.App\bin\Debug\net10.0-windows10.0.19041.0\PrismBolt.exe',
    [string]$McpExe = 'E:\PrismBolt-browser\PrismBolt\src\PrismBolt.Mcp\bin\Debug\net10.0\PrismBolt.Mcp.exe',
    [string]$Evidence = 'E:\PrismBolt-browser\PrismBolt\docs\evidence\m5'
)

$ErrorActionPreference = 'Stop'
. 'C:\Users\pc\AppData\Local\Temp\opencode\uia.ps1'

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class M5Dpi {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
'@
if (-not [M5Dpi]::SetProcessDpiAwarenessContext([IntPtr](-4))) { [M5Dpi]::SetProcessDPIAware() | Out-Null }

$root = 'C:\Users\pc\AppData\Local\Temp\opencode\m5-smoke'
$dataA = Join-Path $root 'data-a'
$dataB = Join-Path $root 'data-b'
$syncFolder = Join-Path $root 'sync-folder'
$siteIndex = Join-Path $root 'site\index.html'
$siteSecond = Join-Path $root 'site\second.html'
$logPath = Join-Path $Evidence 'smoke.log'
$script:checks = New-Object System.Collections.Generic.List[object]
$script:failures = New-Object System.Collections.Generic.List[string]
$script:appProcess = $null
$script:lastExit = $null

New-Item -ItemType Directory -Force -Path $Evidence | Out-Null
if (Test-Path $logPath) { Remove-Item $logPath -Force }

function Log([string]$Message) {
    $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $Message
    [Console]::Out.WriteLine($line)
    Add-Content -LiteralPath $logPath -Value $line -Encoding utf8
}

function Section([string]$Title) {
    Log ''
    Log "== $Title =="
}

function Check([string]$Name, [bool]$Condition, [string]$Detail = '') {
    $ok = [bool]$Condition
    $entry = [pscustomobject]@{ Name = $Name; Pass = $ok; Detail = $Detail }
    $script:checks.Add($entry)
    if ($ok) {
        Log ("PASS: $Name" + $(if ($Detail) { " ($Detail)" } else { '' }))
    }
    else {
        $script:failures.Add($Name)
        Log ("FAIL: $Name" + $(if ($Detail) { " ($Detail)" } else { '' }))
    }
}

function Wait-Until([scriptblock]$Condition, [int]$TimeoutSeconds = 20, [int]$IntervalMs = 300) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try { if (& $Condition) { return $true } } catch { }
        Start-Sleep -Milliseconds $IntervalMs
    }
    return $false
}

function Get-MainWindowElement {
    $p = Get-PbProcess
    if (-not $p) { return $null }
    return Get-PbWindow $p.Id
}

function Get-ChildButtons($win) {
    if (-not $win) { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    return @($win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
}

function Get-TabCloseCount($win) {
    return @(Get-ChildButtons $win | Where-Object { $_.Current.Name -like 'Close tab:*' }).Count
}

function Get-TabTitles($win) {
    return @(Get-ChildButtons $win | Where-Object { $_.Current.Name -like 'Close tab:*' } | ForEach-Object { $_.Current.Name -replace '^Close tab: ', '' })
}

function Get-Texts($win) {
    if (-not $win) { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $all = @($win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
    return @($all | ForEach-Object { $_.Current.Name } | Where-Object { $_ })
}

function Find-TextLike($win, [string]$Pattern) {
    return @(Get-Texts $win | Where-Object { $_ -match $Pattern } | Select-Object -First 1)
}

function Set-ElementValue($element, [string]$Value) {
    if (-not $element) { throw 'Element not found for Set-ElementValue' }
    $pattern = $null
    if (-not $element.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) {
        throw "Element '$($element.Current.Name)' does not support ValuePattern"
    }
    $pattern.SetValue($Value)
    Start-Sleep -Milliseconds 250
}

function Set-ElementChecked($element, [bool]$Checked) {
    if (-not $element) { throw 'Element not found for Set-ElementChecked' }
    $pattern = $null
    if (-not $element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern)) {
        throw "Element '$($element.Current.Name)' does not support TogglePattern"
    }
    $isOn = $pattern.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On
    if ($isOn -ne $Checked) {
        $pattern.Toggle()
        Start-Sleep -Milliseconds 500
    }
    return ($pattern.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On)
}

function Focus-MainWindow {
    $p = Get-PbProcess
    if (-not $p) { throw 'PrismBolt is not running' }
    $h = [IntPtr]$p.MainWindowHandle
    for ($i = 0; $i -lt 6; $i++) {
        [M5Dpi]::ShowWindow($h, 9) | Out-Null
        [M5Dpi]::SetForegroundWindow($h) | Out-Null
        Start-Sleep -Milliseconds 250
        if ([M5Dpi]::GetForegroundWindow() -eq $h) { return }
        # Tap Alt so this process owns the last input event, releasing the foreground lock.
        [System.Windows.Forms.SendKeys]::SendWait('%')
        Start-Sleep -Milliseconds 200
    }
    throw 'Could not bring PrismBolt main window to the foreground'
}

function Send-Keys([string]$Keys) {
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
    Start-Sleep -Milliseconds 350
}

function Save-Shot([string]$Name, $Window = $null) {
    if (-not $Window) { $Window = Get-MainWindowElement }
    if (-not $Window) { Log "SHOT SKIPPED (no window): $Name"; return }
    $r = $Window.Current.BoundingRectangle
    $path = Join-Path $Evidence $Name
    $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $bmp.Size)
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        Log "SHOT: $path ($([int]$r.Width)x$([int]$r.Height))"
    }
    finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

function Start-App([string]$DataRoot, [string]$Label) {
    $env:PRISMBOLT_DATA_DIR = $DataRoot
    $env:DOTNET_DbgEnableMiniDump = '1'
    $env:DOTNET_DbgMiniDumpType = '4'
    $env:DOTNET_DbgMiniDumpName = (Join-Path $root "dumps\$Label.%p.dmp")
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'dumps') | Out-Null
    $start = Get-Date
    $p = Start-Process -FilePath $Exe -PassThru
    Log "START $Label pid=$($p.Id) data=$DataRoot at $($start.ToString('o'))"
    $ready = Wait-Until { $p.Refresh(); $p.MainWindowHandle -ne [IntPtr]::Zero } 40
    if (-not $ready) { throw "PrismBolt ($Label) did not show a main window" }
    Start-Sleep -Seconds 3
    return $p
}

function Stop-App($Process, [string]$Label) {
    if (-not $Process) { return $null }
    $start = Get-Date
    [void]$Process.CloseMainWindow()
    $exited = $Process.WaitForExit(20000)
    if (-not $exited) {
        Log "FORCE KILL $Label pid=$($Process.Id)"
        try { $Process.Kill() } catch { }
        [void]$Process.WaitForExit(5000)
    }
    $script:lastExit = [pscustomobject]@{
        Label = $Label
        Pid = $Process.Id
        ExitCode = $(if ($exited) { $Process.ExitCode } else { $null })
        Forced = -not $exited
        Seconds = [math]::Round(((Get-Date) - $start).TotalSeconds, 1)
    }
    Log "EXIT $Label pid=$($Process.Id) code=$($script:lastExit.ExitCode) forced=$($script:lastExit.Forced) seconds=$($script:lastExit.Seconds)"
    Start-Sleep -Milliseconds 800
    return $script:lastExit
}

function Get-LatestLog([string]$DataRoot) {
    return Get-ChildItem -LiteralPath (Join-Path $DataRoot 'logs') -Filter 'app-*.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
}

function Invoke-McpSession([string]$McpPath, [string]$DataRoot, [string[]]$Lines) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $McpPath
    $psi.Arguments = "--data-dir `"$DataRoot`""
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $p = [System.Diagnostics.Process]::Start($psi)
    try {
        $outTask = $p.StandardOutput.ReadToEndAsync()
        $errTask = $p.StandardError.ReadToEndAsync()
        foreach ($line in $Lines) { $p.StandardInput.WriteLine($line) }
        $p.StandardInput.Close()
        if (-not $p.WaitForExit(30000)) { $p.Kill(); throw 'MCP server did not exit after stdin closed.' }
        $stdout = $outTask.Result
        $stderr = $errTask.Result
        $parsed = @()
        foreach ($line in ($stdout -split "`r?`n")) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $parsed += ($line | ConvertFrom-Json)
        }
        return [pscustomobject]@{ ExitCode = $p.ExitCode; Responses = $parsed; Raw = $stdout; StdErr = $stderr }
    }
    finally {
        $p.Dispose()
    }
}

function Get-ResponseById($Session, [string]$Id) {
    return ($Session.Responses | Where-Object { [string]$_.id -eq $Id } | Select-Object -First 1)
}

function Get-SettingsTabs($SettingsWindow) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::TabItem)
    $all = @($SettingsWindow.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
    return @($all | ForEach-Object {
        $r = $_.Current.BoundingRectangle
        [pscustomobject]@{
            Name = $_.Current.Name
            Selected = $_.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
            Y = [math]::Round($r.Y)
            Element = $_
        }
    })
}

function Select-SettingsTab($SettingsWindow, [string]$Name) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)))
    $tab = $SettingsWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $tab) { return $false }
    $ok = Select-Pb $tab
    Start-Sleep -Milliseconds 400
    return $ok
}

function Open-Settings {
    $main = Get-MainWindowElement
    $button = Get-PbByName $main 'Settings' ([System.Windows.Automation.ControlType]::Button)
    if (-not (Invoke-Pb $button)) { throw 'Settings button not found' }
    $found = Wait-Until { $null -ne (Get-PbWindowByTitle 'PrismBolt Settings') } 15
    if (-not $found) { throw 'Settings window did not open' }
    return Get-PbWindowByTitle 'PrismBolt Settings'
}

function Close-Settings($SettingsWindow, [string]$Button = 'Cancel') {
    $b = Get-PbByName $SettingsWindow $Button ([System.Windows.Automation.ControlType]::Button)
    if (-not $b) { throw "$Button button not found" }
    [void](Invoke-Pb $b)
    Start-Sleep -Milliseconds 700
}

function Save-Settings($SettingsWindow) {
    $b = Get-PbByName $SettingsWindow 'Save changes' ([System.Windows.Automation.ControlType]::Button)
    if (-not $b) { throw 'Save changes button not found' }
    [void](Invoke-Pb $b)
    Start-Sleep -Milliseconds 900
}

function Open-SyncTab($SettingsWindow) {
    if (-not (Select-SettingsTab $SettingsWindow 'Sync')) { throw 'Sync tab not found' }
    Start-Sleep -Milliseconds 500
}

function Open-McpTab($SettingsWindow) {
    if (-not (Select-SettingsTab $SettingsWindow 'MCP')) { throw 'MCP tab not found' }
    Start-Sleep -Milliseconds 500
}

try {
    # ---------- Preconditions ----------
    Section 'Preconditions'
    foreach ($p in @(Get-Process PrismBolt -ErrorAction SilentlyContinue)) {
        try { $p.Kill(); Log "Killed stale PrismBolt pid=$($p.Id)" } catch { }
    }
    Remove-Item -LiteralPath $dataA, $dataB, $syncFolder, (Join-Path $root 'dumps') -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $dataA, $dataB, $syncFolder, (Join-Path $root 'dumps') | Out-Null
    Check 'debug app exe exists' (Test-Path -LiteralPath $Exe) $Exe
    Check 'debug MCP exe exists' (Test-Path -LiteralPath $McpExe) $McpExe
    Check 'test site exists' (Test-Path -LiteralPath $siteIndex) $siteIndex

    # ---------- App A: shell ----------
    Section 'App A: shell startup and tabs'
    $script:appProcess = Start-App $dataA 'A'
    $main = Get-MainWindowElement
    $tabCount = Get-TabCloseCount $main
    Check 'startup shows zero tabs (M1 rule)' ($tabCount -eq 0) "tabs=$tabCount"
    Save-Shot 'smoke-01-startup.png' $main

    Focus-MainWindow
    Send-Keys '^t'
    $opened = Wait-Until { (Get-TabCloseCount (Get-MainWindowElement)) -ge 1 } 20
    Check 'Ctrl+T opens one tab' $opened "tabs=$(Get-TabCloseCount (Get-MainWindowElement))"
    $titles = Get-TabTitles (Get-MainWindowElement)
    Check 'new tab title is New tab' ($titles -contains 'New tab') "titles=$($titles -join ',')"
    Save-Shot 'smoke-02-newtab.png'

    $main = Get-MainWindowElement
    $address = Get-PbByName $main 'Address and search' ([System.Windows.Automation.ControlType]::Edit)
    Check 'address box found' ($null -ne $address)
    if ($address) {
        Set-ElementValue $address ('file:///' + ($siteIndex -replace '\\', '/'))
        $address.SetFocus()
        Start-Sleep -Milliseconds 300
        Send-Keys '{ENTER}'
    }
    $navigated = Wait-Until { (Get-TabTitles (Get-MainWindowElement)) -contains 'M5SecretBookmarkTitle' } 30
    Check 'local page navigated and title propagated' $navigated "titles=$((Get-TabTitles (Get-MainWindowElement)) -join ',')"
    $addrValue = Get-PbValue (Get-PbByName (Get-MainWindowElement) 'Address and search' ([System.Windows.Automation.ControlType]::Edit))
    Check 'address box shows local file URL' ($addrValue -like 'file:///*index.html*') "value=$addrValue"
    Save-Shot 'smoke-03-navigated.png'

    Focus-MainWindow
    Send-Keys '^d'
    Start-Sleep -Seconds 1
    Log 'Bookmarked first page with Ctrl+D'

    Focus-MainWindow
    Send-Keys '^w'
    $zero = Wait-Until { (Get-TabCloseCount (Get-MainWindowElement)) -eq 0 } 15
    Check 'Ctrl+W on last tab leaves zero tabs' $zero "tabs=$(Get-TabCloseCount (Get-MainWindowElement))"
    $stillOpen = Get-PbProcess
    Check 'window stays open with zero tabs' ($null -ne $stillOpen -and -not $stillOpen.HasExited)
    Save-Shot 'smoke-04-zero-tabs.png'

    Focus-MainWindow
    Send-Keys '^+t'
    $reopened = Wait-Until { (Get-TabTitles (Get-MainWindowElement)) -contains 'M5SecretBookmarkTitle' } 20
    Check 'Ctrl+Shift+T reopens the closed tab' $reopened "titles=$((Get-TabTitles (Get-MainWindowElement)) -join ',')"
    Save-Shot 'smoke-05-reopened.png'

    # ---------- App A: Settings tabs ----------
    Section 'App A: Settings tabs'
    $settings = Open-Settings
    $expectedOrder = @('Appearance', 'Layout', 'Home', 'Search', 'Privacy', 'Behavior', 'Sync', 'MCP', 'About')
    $tabs0 = Get-SettingsTabs $settings
    $order0 = @($tabs0 | ForEach-Object { $_.Name }) -join ','
    Check 'Settings has 9 tabs' ($tabs0.Count -eq 9) "count=$($tabs0.Count)"
    Check 'Settings tab order includes Sync/MCP/About' ($order0 -eq ($expectedOrder -join ',')) "order=$order0"
    $y0 = @{}
    foreach ($t in $tabs0) { $y0[$t.Name] = $t.Y }
    Save-Shot 'smoke-06-settings-appearance.png' $settings

    $tabOrderStable = $true
    foreach ($name in $expectedOrder) {
        if (-not (Select-SettingsTab $settings $name)) { Check "select Settings tab $name" $false; $tabOrderStable = $false; continue }
        $tabs = Get-SettingsTabs $settings
        $selected = @($tabs | Where-Object { $_.Selected } | ForEach-Object { $_.Name }) -join ','
        $moved = @($tabs | Where-Object { $y0[$_.Name] -ne $_.Y } | ForEach-Object { "$($_.Name):$($_.Y)" })
        if ($selected -ne $name) { Check "select Settings tab $name" $false "selected=$selected"; $tabOrderStable = $false }
        if ($moved.Count -gt 0) { Check "tab Y stable for $name" $false "moved=$($moved -join ',')"; $tabOrderStable = $false }
    }
    Check 'all Settings tabs selectable with stable positions' $tabOrderStable

    [void](Select-SettingsTab $settings 'Sync')
    Start-Sleep -Milliseconds 500
    $syncTexts = Get-Texts $settings
    Check 'Sync tab shows folder-sync-off status' (($syncTexts -join ' | ') -match 'Folder sync is off') "texts=$($syncTexts -join ' | ')"
    Check 'Sync tab shows Google Drive not-wired notice' (($syncTexts -join ' | ') -match 'not wired') 
    Save-Shot 'smoke-07-settings-sync-off.png' $settings

    [void](Select-SettingsTab $settings 'MCP')
    Start-Sleep -Milliseconds 500
    $mcpTexts = Get-Texts $settings
    Check 'MCP tab shows default read-only listening status' (($mcpTexts -join ' | ') -match 'Listening for PrismBolt\.Mcp\.exe \(read-only; write tools disabled\)') "texts=$($mcpTexts -join ' | ')"
    $mcpConfigBox = Get-PbByName $settings 'MCP client configuration' ([System.Windows.Automation.ControlType]::Edit)
    $mcpConfigValue = Get-PbValue $mcpConfigBox
    Check 'MCP client configuration names PrismBolt.Mcp.exe' ($mcpConfigValue -match 'PrismBolt\.Mcp\.exe') "value=$mcpConfigValue"
    $mcpConfigParsed = $null
    try { $mcpConfigParsed = $mcpConfigValue | ConvertFrom-Json } catch { }
    $mcpConfigArgs = @()
    if ($mcpConfigParsed) { $mcpConfigArgs = @($mcpConfigParsed.mcpServers.prismbolt.args) }
    Check 'MCP client configuration includes isolated data dir' (($mcpConfigArgs -contains '--data-dir') -and ($mcpConfigArgs -contains $dataA)) "args=$($mcpConfigArgs -join ' ')"
    Save-Shot 'smoke-08-settings-mcp-default.png' $settings

    [void](Select-SettingsTab $settings 'About')
    Start-Sleep -Milliseconds 500
    $dataFolderBox = Get-PbByName $settings 'Data folder' ([System.Windows.Automation.ControlType]::Edit)
    $dataFolderValue = Get-PbValue $dataFolderBox
    Check 'About tab shows data folder' ($dataFolderValue -eq $dataA) "value=$dataFolderValue"
    Save-Shot 'smoke-09-settings-about.png' $settings

    # ---------- App A: folder sync UI ----------
    Section 'App A: folder sync via Settings UI'
    Open-SyncTab $settings
    $folderBox = Get-PbByName $settings 'Sync folder' ([System.Windows.Automation.ControlType]::Edit)
    Check 'Sync folder textbox found' ($null -ne $folderBox)
    if ($folderBox) { Set-ElementValue $folderBox $syncFolder }
    $passBox = Get-PbByName $settings 'Sync passphrase' ([System.Windows.Automation.ControlType]::Edit)
    Check 'Sync passphrase box found' ($null -ne $passBox)
    if ($passBox) {
        $passBox.SetFocus()
        Start-Sleep -Milliseconds 250
        Send-Keys 'M5smokepassphrase123'
    }
    $unlock = Get-PbByName $settings 'Unlock sync' ([System.Windows.Automation.ControlType]::Button)
    Check 'Unlock sync button enabled' ($unlock -and $unlock.Current.IsEnabled)
    [void](Invoke-Pb $unlock)
    Start-Sleep -Milliseconds 800
    $lock = Get-PbByName $settings 'Lock sync' ([System.Windows.Automation.ControlType]::Button)
    Check 'sync unlocked (Lock sync enabled)' ($lock -and $lock.Current.IsEnabled)
    $unlockAfter = Get-PbByName $settings 'Unlock sync' ([System.Windows.Automation.ControlType]::Button)
    Check 'Unlock sync disabled after unlock' ($unlockAfter -and -not $unlockAfter.Current.IsEnabled)
    Save-Shot 'smoke-10-sync-unlocked.png' $settings

    $syncNow = Get-PbByName $settings 'Sync now' ([System.Windows.Automation.ControlType]::Button)
    Check 'Sync now button found' ($null -ne $syncNow)
    [void](Invoke-Pb $syncNow)
    $bundlePath = Join-Path $syncFolder 'prismbolt-sync.bundle'
    $synced = Wait-Until { (Test-Path -LiteralPath $bundlePath) -and ((Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' ') -match 'Sync complete' } 60
    Check 'first sync created prismbolt-sync.bundle' (Test-Path -LiteralPath $bundlePath) $bundlePath
    $statusTexts = (Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' | '
    Check 'sync status reports Sync complete' ($statusTexts -match 'Sync complete') "texts=$statusTexts"
    Save-Shot 'smoke-11-sync-complete.png' (Get-PbWindowByTitle 'PrismBolt Settings')

    $bundleText = Get-Content -LiteralPath $bundlePath -Raw
    $bundleJson = $null
    try { $bundleJson = $bundleText | ConvertFrom-Json } catch { }
    Check 'bundle is an encrypted JSON envelope' ($null -ne $bundleJson -and $null -ne $bundleJson.ciphertext -and $bundleJson.cipher -eq 'AES-256-GCM') "keys=$($bundleJson.PSObject.Properties.Name -join ',')"
    Check 'bundle does not contain bookmark title plaintext' (-not ($bundleText -match 'M5SecretBookmarkTitle'))
    Check 'bundle does not contain page marker plaintext' (-not ($bundleText -match 'M5-OK'))

    Close-Settings $settings 'Cancel'
    $settings = $null

    # Add a second bookmark so the next sync rewrites the bundle and keeps a .bak.
    Focus-MainWindow
    Send-Keys '^t'
    $null = Wait-Until { (Get-TabCloseCount (Get-MainWindowElement)) -ge 2 } 15
    $main = Get-MainWindowElement
    $address = Get-PbByName $main 'Address and search' ([System.Windows.Automation.ControlType]::Edit)
    Set-ElementValue $address ('file:///' + ($siteSecond -replace '\\', '/'))
    $address.SetFocus()
    Start-Sleep -Milliseconds 300
    Send-Keys '{ENTER}'
    $secondNav = Wait-Until { (Get-TabTitles (Get-MainWindowElement)) -contains 'M5SecondBookmarkTitle' } 30
    Check 'second local page navigated' $secondNav "titles=$((Get-TabTitles (Get-MainWindowElement)) -join ',')"
    Focus-MainWindow
    Send-Keys '^d'
    Start-Sleep -Seconds 1

    $settings = Open-Settings
    Open-SyncTab $settings
    $syncNow = Get-PbByName $settings 'Sync now' ([System.Windows.Automation.ControlType]::Button)
    [void](Invoke-Pb $syncNow)
    $bakPath = $bundlePath + '.bak'
    $secondSync = Wait-Until { Test-Path -LiteralPath $bakPath } 60
    Check 'second sync created prismbolt-sync.bundle.bak' $secondSync $bakPath
    $bakText = if (Test-Path -LiteralPath $bakPath) { Get-Content -LiteralPath $bakPath -Raw } else { '' }
    Check 'backup bundle has no plaintext bookmark titles' (-not ($bakText -match 'M5SecretBookmarkTitle' -or $bakText -match 'M5SecondBookmarkTitle'))
    Close-Settings $settings 'Cancel'
    $settings = $null

    # ---------- App A: MCP default bridge + read-only stdio ----------
    Section 'App A: MCP bridge default state + read-only stdio'
    $mcpFile = Join-Path $dataA 'mcp.json'
    Check 'mcp.json written at startup (bridge enabled by default)' (Test-Path -LiteralPath $mcpFile) $mcpFile
    $logA = Get-LatestLog $dataA
    $logAText = if ($logA) { Get-Content -LiteralPath $logA.FullName -Raw } else { '' }
    Check 'app log shows MCP bridge listening (read-only)' ($logAText -match 'MCP bridge listening on pipe .*write tools: disabled')

    $mcpLines = @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"m5-smoke","version":"1.0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        '{"jsonrpc":"2.0","id":2,"method":"tools/list"}',
        '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"browser_get_bookmarks","arguments":{}}}'
    )
    $session = Invoke-McpSession $McpExe $dataA $mcpLines
    Check 'MCP read-only session exit 0' ($session.ExitCode -eq 0) "exit=$($session.ExitCode) stderr=$($session.StdErr)"
    $tools = Get-ResponseById $session '2'
    $toolNames = @($tools.result.tools | ForEach-Object { $_.name })
    Check 'MCP read-only exposes 8 tools' ($tools.result.tools.Count -eq 8) "tools=$($toolNames -join ',')"
    Check 'MCP read-only hides write tools' (-not ($toolNames -contains 'browser_add_bookmark') -and -not ($toolNames -contains 'browser_open_tab'))
    $bookmarks = Get-ResponseById $session '3'
    $bookmarkText = [string]$bookmarks.result.content[0].text
    Check 'MCP read-only lists synced bookmark' (-not $bookmarks.result.isError -and $bookmarkText -match 'M5SecretBookmarkTitle') 
    $session.Raw | Out-File -LiteralPath (Join-Path $Evidence 'mcp-readonly-session.jsonl') -Encoding utf8

    Section 'App A: MCP write tools opt-in'
    $settings = Open-Settings
    Open-McpTab $settings
    $allowWrite = Get-PbByName $settings 'Allow MCP write tools' ([System.Windows.Automation.ControlType]::Button)
    Check 'Allow MCP write tools toggle found' ($null -ne $allowWrite)
    $writeOn = Set-ElementChecked $allowWrite $true
    Check 'Allow MCP write tools toggled on' $writeOn
    Save-Shot 'smoke-12-settings-mcp-write-on.png' $settings
    Save-Settings $settings
    $settings = $null
    Start-Sleep -Seconds 2

    $writeSession = Invoke-McpSession $McpExe $dataA @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"m5-smoke","version":"1.0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        '{"jsonrpc":"2.0","id":2,"method":"tools/list"}',
        '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"browser_add_bookmark","arguments":{"url":"https://example.com/m5-write-smoke","title":"M5 Write Smoke"}}}'
    )
    $writeTools = Get-ResponseById $writeSession '2'
    $writeNames = @($writeTools.result.tools | ForEach-Object { $_.name })
    Check 'MCP write-enabled exposes 13 tools' ($writeTools.result.tools.Count -eq 13) "count=$($writeTools.result.tools.Count)"
    Check 'MCP write-enabled includes browser_add_bookmark' ($writeNames -contains 'browser_add_bookmark')
    $add = Get-ResponseById $writeSession '3'
    Check 'MCP browser_add_bookmark succeeds with writes enabled' ($add.result.isError -eq $false) ([string]$add.result.content[0].text -replace "`r?`n", ' ')
    $writeSession.Raw | Out-File -LiteralPath (Join-Path $Evidence 'mcp-write-session.jsonl') -Encoding utf8

    Section 'App A: MCP disable'
    $settings = Open-Settings
    Open-McpTab $settings
    $enableMcp = Get-PbByName $settings 'Enable MCP bridge' ([System.Windows.Automation.ControlType]::Button)
    Check 'Enable MCP bridge toggle found' ($null -ne $enableMcp)
    $off = Set-ElementChecked $enableMcp $false
    Check 'Enable MCP bridge toggled off' (-not $off)
    Save-Settings $settings
    $settings = $null
    $mcpGone = Wait-Until { -not (Test-Path -LiteralPath $mcpFile) } 20
    Check 'mcp.json removed after disabling bridge' $mcpGone
    $logA = Get-LatestLog $dataA
    $logAText = if ($logA) { Get-Content -LiteralPath $logA.FullName -Raw } else { '' }
    Check 'app log shows MCP bridge stopped' ($logAText -match 'MCP bridge stopped')

    # ---------- App A: clean exit ----------
    Section 'App A: clean exit'
    $exitA = Stop-App $script:appProcess 'A'
    $script:appProcess = $null
    Check 'App A exited cleanly (not forced)' ($exitA -and -not $exitA.Forced)
    Check 'App A exit code 0' ($exitA.ExitCode -eq 0) "code=$($exitA.ExitCode)"
    $logA = Get-LatestLog $dataA
    $logAText = if ($logA) { Get-Content -LiteralPath $logA.FullName -Raw } else { '' }
    Check 'App A log has PrismBolt exiting (code 0)' ($logAText -match 'PrismBolt exiting \(code 0\)')
    $errorLinesA = @(($logAText -split "`r?`n") | Where-Object { $_ -match '\[ERROR\]' })
    Check 'App A log has no ERROR lines' ($errorLinesA.Count -eq 0) "errors=$($errorLinesA.Count)"
    if ($errorLinesA.Count -gt 0) { $errorLinesA | ForEach-Object { Log "  LOG-A ERROR: $_" } }

    # ---------- App B: wrong passphrase, then merge ----------
    Section 'App B: wrong passphrase rejected'
    $script:appProcess = Start-App $dataB 'B'
    $settings = Open-Settings
    Open-SyncTab $settings
    $folderBox = Get-PbByName $settings 'Sync folder' ([System.Windows.Automation.ControlType]::Edit)
    Set-ElementValue $folderBox $syncFolder
    $passBox = Get-PbByName $settings 'Sync passphrase' ([System.Windows.Automation.ControlType]::Edit)
    $passBox.SetFocus()
    Start-Sleep -Milliseconds 250
    Send-Keys 'wrongpassphrase999'
    $syncNow = Get-PbByName $settings 'Sync now' ([System.Windows.Automation.ControlType]::Button)
    [void](Invoke-Pb $syncNow)
    $wrongRejected = Wait-Until { ((Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' ') -match 'passphrase is incorrect' } 30
    Check 'wrong passphrase rejected with clear message' $wrongRejected "texts=$((Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' | ')"
    Start-Sleep -Milliseconds 500
    $wrongTexts = (Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' | '
    $wrongErrCount = ([regex]::Matches($wrongTexts, [regex]::Escape('The sync passphrase is incorrect, or the sync bundle was modified.'))).Count
    Check 'wrong passphrase error shown exactly once' ($wrongErrCount -eq 1) "count=$wrongErrCount"
    $unlockAfterWrong = Get-PbByName $settings 'Unlock sync' ([System.Windows.Automation.ControlType]::Button)
    $lockAfterWrong = Get-PbByName $settings 'Lock sync' ([System.Windows.Automation.ControlType]::Button)
    Check 'Unlock sync enabled after wrong passphrase' ($unlockAfterWrong -and $unlockAfterWrong.Current.IsEnabled)
    Check 'Lock sync disabled after wrong passphrase' ($lockAfterWrong -and -not $lockAfterWrong.Current.IsEnabled)
    Save-Shot 'smoke-13-sync-b-wrong-passphrase.png' (Get-PbWindowByTitle 'PrismBolt Settings')
    Close-Settings $settings 'Cancel'
    $settings = $null

    Section 'App B: confirm wrong passphrase did not merge (MCP read-only)'
    $mcpFileB = Join-Path $dataB 'mcp.json'
    $mcpWrittenB = Wait-Until { Test-Path -LiteralPath $mcpFileB } 20
    Check 'App B mcp.json written at startup' $mcpWrittenB
    Start-Sleep -Seconds 1
    $beforeMerge = Invoke-McpSession $McpExe $dataB @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"m5-smoke","version":"1.0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"browser_get_bookmarks","arguments":{}}}'
    )
    $beforeText = [string](Get-ResponseById $beforeMerge '2').result.content[0].text
    Check 'wrong passphrase did not merge bookmark' (-not ($beforeText -match 'M5SecretBookmarkTitle')) 

    Section 'App B: wrong-passphrase state and recovery'
    $settings = Open-Settings
    Open-SyncTab $settings
    $unlock = Get-PbByName $settings 'Unlock sync' ([System.Windows.Automation.ControlType]::Button)
    $lock = Get-PbByName $settings 'Lock sync' ([System.Windows.Automation.ControlType]::Button)
    Check 'reopened Settings remains locked after wrong passphrase' ($unlock -and $unlock.Current.IsEnabled -and $lock -and -not $lock.Current.IsEnabled)
    $passBox = Get-PbByName $settings 'Sync passphrase' ([System.Windows.Automation.ControlType]::Edit)
    $passBox.SetFocus()
    Start-Sleep -Milliseconds 250
    Send-Keys 'M5smokepassphrase123'
    $syncNow = Get-PbByName $settings 'Sync now' ([System.Windows.Automation.ControlType]::Button)
    [void](Invoke-Pb $syncNow)
    $merged = Wait-Until { ((Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' ') -match 'Sync complete' } 60
    Check 'correct passphrase + Sync now recovers directly without Lock' $merged "texts=$((Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' | ')"
    Start-Sleep -Milliseconds 400
    $mergedTexts = (Get-Texts (Get-PbWindowByTitle 'PrismBolt Settings')) -join ' | '
    $mergedErrCount = ([regex]::Matches($mergedTexts, [regex]::Escape('The sync passphrase is incorrect, or the sync bundle was modified.'))).Count
    Check 'error cleared after successful recovery' ($mergedErrCount -eq 0) "count=$mergedErrCount"
    $mergedCompleteCount = ([regex]::Matches($mergedTexts, [regex]::Escape('Sync complete: 2 bookmark(s).'))).Count
    Check 'success status shown exactly once' ($mergedCompleteCount -eq 1) "count=$mergedCompleteCount"
    Save-Shot 'smoke-14-sync-b-recovered.png' (Get-PbWindowByTitle 'PrismBolt Settings')
    Close-Settings $settings 'Cancel'
    $settings = $null

    $afterMerge = Invoke-McpSession $McpExe $dataB @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"m5-smoke","version":"1.0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"browser_get_bookmarks","arguments":{}}}'
    )
    $afterText = [string](Get-ResponseById $afterMerge '2').result.content[0].text
    Check 'correct passphrase merged bookmark into App B' ($afterText -match 'M5SecretBookmarkTitle') 
    Check 'correct passphrase merged second bookmark into App B' ($afterText -match 'M5SecondBookmarkTitle') 
    $afterMerge.Raw | Out-File -LiteralPath (Join-Path $Evidence 'mcp-b-after-merge.jsonl') -Encoding utf8

    Section 'App B: clean exit'
    $exitB = Stop-App $script:appProcess 'B'
    $script:appProcess = $null
    Check 'App B exited cleanly (not forced)' ($exitB -and -not $exitB.Forced)
    Check 'App B exit code 0' ($exitB.ExitCode -eq 0) "code=$($exitB.ExitCode)"
    $logB = Get-LatestLog $dataB
    $logBText = if ($logB) { Get-Content -LiteralPath $logB.FullName -Raw } else { '' }
    Check 'App B log has PrismBolt exiting (code 0)' ($logBText -match 'PrismBolt exiting \(code 0\)')
    $errorLinesB = @(($logBText -split "`r?`n") | Where-Object { $_ -match '\[ERROR\]' })
    Check 'App B log has no ERROR lines' ($errorLinesB.Count -eq 0) "errors=$($errorLinesB.Count)"
    if ($errorLinesB.Count -gt 0) { $errorLinesB | ForEach-Object { Log "  LOG-B ERROR: $_" } }
}
catch {
    Log "SMOKE ERROR: $($_.Exception.Message)"
    Log "SMOKE STACK: $($_.ScriptStackTrace)"
    $script:failures.Add('smoke script error')
}
finally {
    if ($script:appProcess) {
        try { Stop-App $script:appProcess 'cleanup' } catch { }
        $script:appProcess = $null
    }
    foreach ($p in @(Get-Process PrismBolt -ErrorAction SilentlyContinue)) {
        try { $p.Kill() } catch { }
    }
    $env:PRISMBOLT_DATA_DIR = $null
    $env:DOTNET_DbgEnableMiniDump = $null
    $env:DOTNET_DbgMiniDumpType = $null
    $env:DOTNET_DbgMiniDumpName = $null
}

Section 'Summary'
$passed = @($script:checks | Where-Object { $_.Pass }).Count
Log "SMOKE SUMMARY: checks=$($script:checks.Count) passed=$passed failed=$($script:failures.Count)"
if ($script:failures.Count -gt 0) {
    foreach ($f in $script:failures) { Log "  FAILED: $f" }
    exit 1
}
exit 0
