param(
    [string]$SetupExe = 'E:\PrismBolt-browser\PrismBolt\artifacts\PrismBolt-Setup-1.0.0.exe',
    [string]$FeedServerScript = 'C:\Users\pc\AppData\Local\Temp\opencode\m4-updater-test\feed-server.ps1'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$setupExe = (Resolve-Path $SetupExe).Path
$artifactsDir = Split-Path -Parent $setupExe
$installDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\PrismBolt'
$installedExe = Join-Path $installDir 'PrismBolt.exe'
$installedMcp = Join-Path $installDir 'PrismBolt.Mcp.exe'
$installedUpdater = Join-Path $installDir 'PrismBoltUpdater.exe'
$installedUninstaller = Join-Path $installDir 'uninstall.exe'
$dataRoot = Join-Path $root 'data'
$desktopShortcut = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'PrismBolt.lnk'
$startMenuShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'PrismBolt.lnk'
$oldDataEnv = $env:PRISMBOLT_DATA_DIR

$script:checks = @()
$script:failed = 0

function Check([string]$Name, [bool]$Condition, [string]$Detail = '') {
    if ($Condition) {
        $script:checks += [pscustomobject]@{ Name = $Name; Pass = $true; Detail = $Detail }
        "PASS: $Name" + $(if ($Detail) { " ($Detail)" } else { '' })
    }
    else {
        $script:failed++
        $script:checks += [pscustomobject]@{ Name = $Name; Pass = $false; Detail = $Detail }
        "FAIL: $Name" + $(if ($Detail) { " ($Detail)" } else { '' })
    }
}

function Section([string]$Title) {
    ""
    "== $Title =="
}

function ConvertTo-ArgString([string[]]$Arguments) {
    $parts = @()
    foreach ($arg in $Arguments) {
        if ($null -eq $arg -or $arg -eq '' -or $arg -match '[\s"]') {
            $escaped = ([string]$arg) -replace '(\\*)"', '$1$1\"'
            $escaped = $escaped -replace '(\\+)$', '$1$1'
            $parts += ('"' + $escaped + '"')
        }
        else {
            $parts += [string]$arg
        }
    }
    return ($parts -join ' ')
}

function Invoke-Captured([string]$FilePath, [string[]]$Arguments, [int]$TimeoutMs = 120000) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = ConvertTo-ArgString $Arguments
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $p = [System.Diagnostics.Process]::Start($psi)
    try {
        $outTask = $p.StandardOutput.ReadToEndAsync()
        $errTask = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit($TimeoutMs)) {
            try { $p.Kill() } catch { }
            throw "Timed out waiting for $FilePath ($Arguments)"
        }
        $p.WaitForExit()
        $stdout = $outTask.Result.Trim()
        $stderr = $errTask.Result.Trim()
        return [pscustomobject]@{ ExitCode = $p.ExitCode; StdOut = $stdout; StdErr = $stderr }
    }
    finally {
        $p.Dispose()
    }
}

function Start-AppAndWaitForReady([string]$Exe, [int]$TimeoutSeconds = 30) {
    $process = Start-Process -FilePath $Exe -PassThru
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $windowReady = $false
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 300
        if ($process.HasExited) {
            throw "PrismBolt exited early with code $($process.ExitCode)."
        }
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            $windowReady = $true
            break
        }
    }
    if (-not $windowReady) {
        throw 'PrismBolt did not show a main window in time.'
    }
    return $process
}

function Stop-AppProcess($Process, [int]$TimeoutMs = 10000) {
    if ($null -eq $Process) { return $true }
    try {
        $Process.Refresh()
        if ($Process.HasExited) { return $true }
        [void]$Process.CloseMainWindow()
        if ($Process.WaitForExit($TimeoutMs)) { return $true }
        $Process.Kill()
        [void]$Process.WaitForExit(5000)
        return $false
    }
    catch {
        return $false
    }
}

function Invoke-McpSession([string]$Exe, [string]$DataRootPath, [string[]]$Lines) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Exe
    $psi.Arguments = "--data-dir `"$DataRootPath`""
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
        foreach ($line in $Lines) {
            $p.StandardInput.WriteLine($line)
        }
        $p.StandardInput.Close()
        if (-not $p.WaitForExit(30000)) {
            $p.Kill()
            throw 'MCP server did not exit after stdin closed.'
        }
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

function Test-RegValue([string]$Path, [string]$Name, [string]$Expected) {
    $subKey = $Path
    if ($subKey.StartsWith('HKCU:\')) { $subKey = $subKey.Substring(6) }
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subKey, $false)
    if ($null -eq $key) { return $false }
    try {
        $value = $key.GetValue($Name)
        if ($null -eq $value) { return $false }
        return ([string]$value -eq $Expected)
    }
    finally {
        $key.Dispose()
    }
}

function Get-UserChoice([string]$Protocol) {
    $path = "HKCU:\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\$Protocol\UserChoice"
    if (Test-Path -LiteralPath $path) {
        $item = Get-ItemProperty -LiteralPath $path -Name 'ProgId' -ErrorAction SilentlyContinue
        if ($null -ne $item) { return [string]$item.ProgId }
    }
    return '<none>'
}

$server = $null
$appProcess = $null
try {
    # Preconditions: clean start so results cannot be confused with a previous install.
    if (Test-Path -LiteralPath $installDir) { throw "Install folder already exists: $installDir" }
    if (Test-Path -LiteralPath 'HKCU:\Software\PrismBolt') { throw 'HKCU\Software\PrismBolt already exists.' }
    if (Test-Path -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt') { throw 'Uninstall registry key already exists.' }
    if (Test-Path -LiteralPath $desktopShortcut) { throw "Desktop shortcut already exists: $desktopShortcut" }
    if (Test-Path -LiteralPath $startMenuShortcut) { throw "Start menu shortcut already exists: $startMenuShortcut" }
    if (Get-Process PrismBolt -ErrorAction SilentlyContinue) { throw 'A PrismBolt process is already running.' }

    Remove-Item -LiteralPath $dataRoot -Recurse -Force -ErrorAction SilentlyContinue
    $env:PRISMBOLT_DATA_DIR = $dataRoot
    $userChoiceHttpBefore = Get-UserChoice 'http'
    $userChoiceHttpsBefore = Get-UserChoice 'https'

    Section 'Installer version and silent install'
    $r = Invoke-Captured $setupExe @('--version')
    Check 'installer --version exit 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode) out=$($r.StdOut)"
    Check 'installer --version is 1.0.0' ($r.StdOut -eq '1.0.0') "out=$($r.StdOut)"

    $r = Invoke-Captured $setupExe @('--silent', '--no-launch') 300000
    Check 'silent install exit 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode) err=$($r.StdErr)"
    Check 'install folder created' (Test-Path -LiteralPath $installDir)
    foreach ($file in @('PrismBolt.exe', 'PrismBolt.Mcp.exe', 'PrismBoltUpdater.exe', 'uninstall.exe', 'install.json', 'version.txt', 'Assets\AdBlock\easylist.txt', 'Assets\Readability\Readability.js')) {
        Check "installed file $file" (Test-Path -LiteralPath (Join-Path $installDir $file) -PathType Leaf)
    }
    $versionText = (Get-Content -LiteralPath (Join-Path $installDir 'version.txt') -Raw).Trim()
    Check 'payload version.txt is 1.0.0' ($versionText -eq '1.0.0') "value=$versionText"
    $manifest = Get-Content -LiteralPath (Join-Path $installDir 'install.json') -Raw | ConvertFrom-Json
    Check 'install.json version is 1.0.0' ($manifest.version -eq '1.0.0') "value=$($manifest.version)"
    Check 'install.json installDir matches' ($manifest.installDir -eq $installDir) "value=$($manifest.installDir)"
    $installedCount = (Get-ChildItem -LiteralPath $installDir -Recurse -File).Count
    Check 'installed file count > 400' ($installedCount -gt 400) "count=$installedCount"

    Section 'Registry registration'
    Check 'HKCU Software\PrismBolt InstallDir' (Test-RegValue 'HKCU:\Software\PrismBolt' 'InstallDir' $installDir)
    Check 'HKCU Software\PrismBolt Version' (Test-RegValue 'HKCU:\Software\PrismBolt' 'Version' '1.0.0')
    Check 'Capabilities http association' (Test-RegValue 'HKCU:\Software\PrismBolt\Capabilities\URLAssociations' 'http' 'PrismBoltHTML')
    Check 'Capabilities https association' (Test-RegValue 'HKCU:\Software\PrismBolt\Capabilities\URLAssociations' 'https' 'PrismBoltHTML')
    Check 'Capabilities prismbolt protocol' (Test-RegValue 'HKCU:\Software\PrismBolt\Capabilities\URLAssociations' 'prismbolt' 'PrismBolt.URL')
    Check 'Capabilities .html association' (Test-RegValue 'HKCU:\Software\PrismBolt\Capabilities\FileAssociations' '.html' 'PrismBoltHTML')
    Check 'RegisteredApplications PrismBolt' (Test-RegValue 'HKCU:\Software\RegisteredApplications' 'PrismBolt' 'Software\PrismBolt\Capabilities')
    Check 'StartMenuInternet client registered' (Test-RegValue 'HKCU:\Software\Clients\StartMenuInternet\PrismBolt' '' 'PrismBolt')
    Check 'StartMenuInternet open command' (Test-RegValue 'HKCU:\Software\Clients\StartMenuInternet\PrismBolt\shell\open\command' '' "`"$installedExe`"")
    Check 'HTML ProgId command' (Test-RegValue 'HKCU:\Software\Classes\PrismBoltHTML\shell\open\command' '' "`"$installedExe`" `"%1`"")
    Check 'URL ProgId command' (Test-RegValue 'HKCU:\Software\Classes\PrismBolt.URL\shell\open\command' '' "`"$installedExe`" `"%1`"")
    Check 'prismbolt protocol registered' (Test-RegValue 'HKCU:\Software\Classes\prismbolt' 'URL Protocol' '')
    Check 'Applications PrismBolt.exe supported type .html' (Test-RegValue 'HKCU:\Software\Classes\Applications\PrismBolt.exe\SupportedTypes' '.html' '')
    Check 'Uninstall DisplayName' (Test-RegValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt' 'DisplayName' 'PrismBolt')
    Check 'Uninstall DisplayVersion' (Test-RegValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt' 'DisplayVersion' '1.0.0')
    Check 'Uninstall InstallLocation' (Test-RegValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt' 'InstallLocation' $installDir)
    Check 'Uninstall QuietUninstallString' (Test-RegValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt' 'QuietUninstallString' "`"$installedUninstaller`" --uninstall --silent")
    $estimated = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt' -Name 'EstimatedSize' -ErrorAction SilentlyContinue).EstimatedSize
    Check 'Uninstall EstimatedSize present' ($null -ne $estimated -and $estimated -gt 0) "kb=$estimated"

    Section 'Shortcuts and default-browser choice untouched'
    Check 'desktop shortcut created' (Test-Path -LiteralPath $desktopShortcut -PathType Leaf)
    Check 'start menu shortcut created' (Test-Path -LiteralPath $startMenuShortcut -PathType Leaf)
    $wsh = New-Object -ComObject WScript.Shell
    $lnk = $wsh.CreateShortcut($desktopShortcut)
    Check 'desktop shortcut targets installed updater' ($lnk.TargetPath -eq $installedUpdater) "target=$($lnk.TargetPath)"
    $lnkSm = $wsh.CreateShortcut($startMenuShortcut)
    Check 'start menu shortcut targets installed updater' ($lnkSm.TargetPath -eq $installedUpdater) "target=$($lnkSm.TargetPath)"
    Check 'http UserChoice untouched' ((Get-UserChoice 'http') -eq $userChoiceHttpBefore) "before=$userChoiceHttpBefore after=$(Get-UserChoice 'http')"
    Check 'https UserChoice untouched' ((Get-UserChoice 'https') -eq $userChoiceHttpsBefore) "before=$userChoiceHttpsBefore after=$(Get-UserChoice 'https')"

    Section 'Launch installed app with isolated data root'
    $appProcess = Start-AppAndWaitForReady $installedExe 30
    Check 'installed PrismBolt.exe started' (-not $appProcess.HasExited) "pid=$($appProcess.Id)"
    $mcpFile = Join-Path $dataRoot 'mcp.json'
    for ($i = 0; $i -lt 50 -and -not (Test-Path -LiteralPath $mcpFile); $i++) { Start-Sleep -Milliseconds 200 }
    Check 'MCP connection file written' (Test-Path -LiteralPath $mcpFile -PathType Leaf)
    $mcpInfo = Get-Content -LiteralPath $mcpFile -Raw | ConvertFrom-Json
    Check 'MCP connection file has pipe and token' (-not [string]::IsNullOrWhiteSpace($mcpInfo.PipeName) -and -not [string]::IsNullOrWhiteSpace($mcpInfo.Token)) "pipe=$($mcpInfo.PipeName)"
    Check 'MCP pipe name is per-data-root hash' ($mcpInfo.PipeName -like 'PrismBolt.Mcp.*')
    Check 'MCP connection file dataRoot matches' ($mcpInfo.dataRoot -eq $dataRoot)
    $acl = Get-Acl -LiteralPath $mcpFile
    $rules = @($acl.Access | Where-Object { -not $_.IsInherited })
    $currentSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $ruleSid = ''
    if ($rules.Count -gt 0) {
        try { $ruleSid = $rules[0].IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value }
        catch { $ruleSid = $rules[0].IdentityReference.Value }
    }
    Check 'MCP token file has protected current-user-only ACL' ($acl.AreAccessRulesProtected -and $rules.Count -eq 1 -and $ruleSid -eq $currentSid) "rules=$($rules.Count) sid=$ruleSid current=$currentSid"
    $logFile = Get-ChildItem -LiteralPath (Join-Path $dataRoot 'logs') -Filter 'app-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    Check 'app log file written' ($null -ne $logFile) "file=$($logFile.Name)"
    if ($logFile) {
        $logText = Get-Content -LiteralPath $logFile.FullName -Raw
        Check 'app log shows MCP bridge listening (read-only)' ($logText -match 'MCP bridge listening on pipe .*write tools: disabled')
        "--- app log excerpt ---"
        ($logText -split "`r?`n" | Where-Object { $_ -match 'MCP bridge|Active profile|window|Started|startup|Loaded' } | Select-Object -First 12) | ForEach-Object { "  $_" }
    }
    Start-Sleep -Seconds 2

    Section 'MCP stdio smoke test (read-only default)'
    $readLines = @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"m4-e2e","version":"1.0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        '{"jsonrpc":"2.0","id":2,"method":"tools/list"}',
        '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"browser_get_spaces","arguments":{}}}',
        '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"browser_get_tabs","arguments":{}}}',
        '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"browser_get_bookmarks","arguments":{}}}',
        '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"browser_add_bookmark","arguments":{"url":"https://example.com/mcp-smoke","title":"MCP Smoke"}}}'
    )
    $session = Invoke-McpSession $installedMcp $dataRoot $readLines
    Check 'MCP stdio server exit 0' ($session.ExitCode -eq 0) "exit=$($session.ExitCode) stderr=$($session.StdErr)"
    Check 'MCP stdio returned 6 responses (notification produced none)' ($session.Responses.Count -eq 6) "count=$($session.Responses.Count)"
    $init = Get-ResponseById $session '1'
    Check 'initialize serverInfo.name prismbolt' ($init.result.serverInfo.name -eq 'prismbolt') "name=$($init.result.serverInfo.name) version=$($init.result.serverInfo.version)"
    Check 'initialize negotiated 2025-06-18' ($init.result.protocolVersion -eq '2025-06-18') "version=$($init.result.protocolVersion)"
    $toolsList = Get-ResponseById $session '2'
    $toolNames = @($toolsList.result.tools | ForEach-Object { $_.name })
    Check 'tools/list exposes 8 read tools by default' ($toolsList.result.tools.Count -eq 8) "tools=$($toolNames -join ',')"
    Check 'tools/list hides write tools by default' (-not ($toolNames -contains 'browser_add_bookmark') -and -not ($toolNames -contains 'browser_open_tab'))
    Check 'all default tools marked readOnlyHint' (@($toolsList.result.tools | Where-Object { -not $_.annotations.readOnlyHint }).Count -eq 0)
    $spaces = Get-ResponseById $session '3'
    $spacesText = [string]$spaces.result.content[0].text
    Check 'browser_get_spaces returns Default space' (-not $spaces.result.isError -and $spacesText -match '"name": "Default"') ($spacesText -replace "`r?`n", ' ')
    $tabs = Get-ResponseById $session '4'
    $tabsText = [string]$tabs.result.content[0].text
    Check 'browser_get_tabs shows zero tabs on startup (M1 rule)' (-not $tabs.result.isError -and $tabsText -match '"count": 0') ($tabsText -replace "`r?`n", ' ')
    $bookmarks = Get-ResponseById $session '5'
    Check 'browser_get_bookmarks read succeeds' (-not $bookmarks.result.isError)
    $writeBlocked = Get-ResponseById $session '6'
    Check 'browser_add_bookmark blocked when write tools disabled' ($writeBlocked.result.isError -eq $true -and ([string]$writeBlocked.result.content[0].text) -match 'Write tools are disabled') ([string]$writeBlocked.result.content[0].text)
    "MCP_READONLY_SMOKE_JSON: $($session.Raw.Replace("`r`n", ' ').Replace("`n", ' '))" | Out-File -LiteralPath (Join-Path $root 'mcp-readonly-responses.txt') -Encoding utf8

    Section 'Close app and opt in to write tools in settings.json'
    $graceful = Stop-AppProcess $appProcess 10000
    Check 'installed app closed' ($appProcess.HasExited)
    "  graceful_close=$graceful"
    $appProcess = $null
    for ($i = 0; $i -lt 50 -and (Test-Path -LiteralPath $mcpFile); $i++) { Start-Sleep -Milliseconds 100 }
    Check 'MCP connection file removed on app close' (-not (Test-Path -LiteralPath $mcpFile))
    $profileDir = Get-ChildItem -LiteralPath (Join-Path $dataRoot 'profiles') -Directory | Select-Object -First 1
    Check 'isolated profile directory exists' ($null -ne $profileDir) "dir=$($profileDir.FullName)"
    $settingsFile = Join-Path $profileDir.FullName 'settings.json'
    # Settings missing from the JSON keep their defaults; only opt in to write tools.
    [System.IO.File]::WriteAllText(
        $settingsFile,
        '{"mcp":{"enabled":true,"allowWriteTools":true}}',
        (New-Object System.Text.UTF8Encoding($false)))
    Check 'settings.json written with write tools enabled' (Test-Path -LiteralPath $settingsFile)

    Section 'Restart app with write tools enabled and test MCP writes'
    $appProcess = Start-AppAndWaitForReady $installedExe 30
    Check 'installed app restarted' (-not $appProcess.HasExited) "pid=$($appProcess.Id)"
    for ($i = 0; $i -lt 50 -and -not (Test-Path -LiteralPath $mcpFile); $i++) { Start-Sleep -Milliseconds 200 }
    Start-Sleep -Seconds 2
    $writeLines = @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"m4-e2e","version":"1.0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        '{"jsonrpc":"2.0","id":2,"method":"tools/list"}',
        '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"browser_add_bookmark","arguments":{"url":"https://example.com/mcp-smoke","title":"MCP Smoke"}}}',
        '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"browser_get_bookmarks","arguments":{}}}',
        '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"browser_open_tab","arguments":{"url":"https://example.com/mcp-opened"}}}',
        '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"browser_get_tabs","arguments":{}}}',
        '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"browser_close_tab","arguments":{"tabId":"__TAB_ID__"}}}'
    )
    # First session: tools/list + bookmark write + open tab; then close the opened tab using its id.
    $firstWriteBatch = $writeLines[0..6]
    $sessionW = Invoke-McpSession $installedMcp $dataRoot $firstWriteBatch
    Check 'MCP write-enabled session exit 0' ($sessionW.ExitCode -eq 0) "exit=$($sessionW.ExitCode) stderr=$($sessionW.StdErr)"
    $toolsListW = Get-ResponseById $sessionW '2'
    $toolNamesW = @($toolsListW.result.tools | ForEach-Object { $_.name })
    Check 'tools/list exposes all 13 tools when writes enabled' ($toolsListW.result.tools.Count -eq 13) "count=$($toolsListW.result.tools.Count)"
    Check 'tools/list includes write tools' ($toolNamesW -contains 'browser_add_bookmark' -and $toolNamesW -contains 'browser_open_tab' -and $toolNamesW -contains 'browser_navigate' -and $toolNamesW -contains 'browser_activate_tab' -and $toolNamesW -contains 'browser_close_tab')
    $addBookmark = Get-ResponseById $sessionW '3'
    $addText = [string]$addBookmark.result.content[0].text
    Check 'browser_add_bookmark succeeds when enabled' ($addBookmark.result.isError -eq $false -and $addText -match 'MCP Smoke' -and $addText -match 'https://example.com/mcp-smoke') ($addText -replace "`r?`n", ' ')
    $bookmarksW = Get-ResponseById $sessionW '4'
    Check 'browser_get_bookmarks lists new bookmark' ($bookmarksW.result.isError -eq $false -and ([string]$bookmarksW.result.content[0].text) -match 'MCP Smoke')
    $openTab = Get-ResponseById $sessionW '5'
    Check 'browser_open_tab succeeds when enabled' ($openTab.result.isError -eq $false) ([string]$openTab.result.content[0].text -replace "`r?`n", ' ')
    $openObject = [string]$openTab.result.content[0].text | ConvertFrom-Json
    $openedTabId = [string]$openObject.id
    $parsedTabGuid = [guid]::Empty
    Check 'browser_open_tab returned tab id' ([guid]::TryParse($openedTabId, [ref]$parsedTabGuid)) "id=$openedTabId"
    Check 'browser_open_tab reports target URL immediately' ($openObject.url -eq 'https://example.com/mcp-opened') "url=$($openObject.url)"
    $tabsW = Get-ResponseById $sessionW '6'
    $tabsWText = [string]$tabsW.result.content[0].text
    Check 'browser_get_tabs lists opened tab' ($tabsW.result.isError -eq $false -and $tabsWText -match 'mcp-opened' -and $tabsWText -match 'example.com') ($tabsWText -replace "`r?`n", ' ')

    $closeSession = Invoke-McpSession $installedMcp $dataRoot @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"m4-e2e","version":"1.0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        ("{""jsonrpc"":""2.0"",""id"":2,""method"":""tools/call"",""params"":{""name"":""browser_close_tab"",""arguments"":{""tabId"":""$openedTabId""}}}"),
        '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"browser_get_tabs","arguments":{}}}'
    )
    $closeResp = Get-ResponseById $closeSession '2'
    Check 'browser_close_tab succeeds when enabled' ($closeResp.result.isError -eq $false) ([string]$closeResp.result.content[0].text -replace "`r?`n", ' ')
    $tabsAfterClose = Get-ResponseById $closeSession '3'
    Check 'browser_get_tabs empty after closing tab' (([string]$tabsAfterClose.result.content[0].text) -match '"count": 0') ([string]$tabsAfterClose.result.content[0].text -replace "`r?`n", ' ')
    "MCP_WRITE_SMOKE_JSON: $($sessionW.Raw.Replace("`r`n", ' ').Replace("`n", ' '))" | Out-File -LiteralPath (Join-Path $root 'mcp-write-responses.txt') -Encoding utf8

    $graceful2 = Stop-AppProcess $appProcess 10000
    Check 'installed app closed before update' ($appProcess.HasExited)
    "  graceful_close=$graceful2"
    $appProcess = $null

    Section 'Installed updater --check and silent self-update from local feed'
    $probe = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $probe.Start()
    $port = $probe.LocalEndpoint.Port
    $probe.Stop()
    $feedRoot = Join-Path $root 'feed'
    Remove-Item -LiteralPath $feedRoot -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $feedRoot | Out-Null
    $setupBytes = (Get-Item -LiteralPath $setupExe).Length
    $setupName = Split-Path -Leaf $setupExe
    $feed = [ordered]@{
        tag_name = 'v1.2.0'
        name = 'PrismBolt 1.2.0'
        draft = $false
        prerelease = $false
        published_at = '2026-01-01T00:00:00Z'
        html_url = 'https://example.test/releases/tag/v1.2.0'
        body = "Test release notes for the real installer payload.`n`n- folder sync`n- MCP bridge`n- updater"
        assets = @(
            [ordered]@{
                name = $setupName
                browser_download_url = "http://127.0.0.1:$port/assets/$setupName"
                size = $setupBytes
            },
            [ordered]@{
                name = 'SHA256SUMS.txt'
                browser_download_url = "http://127.0.0.1:$port/assets/SHA256SUMS.txt"
                size = 180
            }
        )
    }
    [System.IO.File]::WriteAllText(
        (Join-Path $feedRoot 'feed.json'),
        ($feed | ConvertTo-Json -Depth 6),
        (New-Object System.Text.UTF8Encoding($false)))
    $ready = Join-Path $feedRoot 'server-ready.txt'
    $serverParams = "-NoProfile -ExecutionPolicy Bypass -File `"$FeedServerScript`" -Port $port -Root `"$feedRoot`" -AssetDir `"$artifactsDir`""
    $server = Start-Process -FilePath 'powershell.exe' -ArgumentList $serverParams -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $feedRoot 'server.log') -RedirectStandardError (Join-Path $feedRoot 'server.err.log')
    for ($i = 0; $i -lt 100 -and -not (Test-Path -LiteralPath $ready); $i++) { Start-Sleep -Milliseconds 100 }
    Check 'local feed server started' (Test-Path -LiteralPath $ready)
    $feedUrl = "http://127.0.0.1:$port/latest"

    $r = Invoke-Captured $installedUpdater @('--check', '--feed', $feedUrl) 60000
    Check 'installed updater --check exit 10 (update available)' ($r.ExitCode -eq 10) "exit=$($r.ExitCode) out=$($r.StdOut) err=$($r.StdErr)"
    Check 'installed updater --check reports 1.0.0 -> 1.2.0' ($r.StdOut -match 'Update available: 1\.0\.0 -> 1\.2\.0' -and $r.StdOut -match "Installer: $([regex]::Escape($setupName))") ($r.StdOut -replace "`r?`n", ' | ')

    $beforeInstalledAt = (Get-Content -LiteralPath (Join-Path $installDir 'install.json') -Raw | ConvertFrom-Json).installedAtUtc
    # Start the installed app so the updater has to close a running browser before updating.
    $appProcess = Start-AppAndWaitForReady $installedExe 30
    $oldPid = $appProcess.Id
    Check 'installed app running before update' (-not $appProcess.HasExited) "pid=$oldPid"
    $r = Invoke-Captured $installedUpdater @('--silent', '--feed', $feedUrl) 300000
    Check 'silent self-update exit 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode) out=$($r.StdOut) err=$($r.StdErr)"
    $appProcess = $null

    $afterManifest = Get-Content -LiteralPath (Join-Path $installDir 'install.json') -Raw | ConvertFrom-Json
    Check 'update reinstalled payload (install.json timestamp changed)' ($afterManifest.installedAtUtc -ne $beforeInstalledAt) "before=$beforeInstalledAt after=$($afterManifest.installedAtUtc)"
    Check 'update kept installed version 1.0.0 from payload' ($afterManifest.version -eq '1.0.0') "version=$($afterManifest.version)"
    $downloadedVersionDir = Join-Path (Join-Path ([System.IO.Path]::GetTempPath()) 'PrismBoltUpdate') '1.2.0'
    Check 'downloaded installer removed after update' (-not (Test-Path -LiteralPath $downloadedVersionDir)) "path=$downloadedVersionDir"
    $oldProcessGone = $false
    try { $oldProcessGone = -not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue) } catch { $oldProcessGone = $true }
    Check 'updater closed the previously running app' $oldProcessGone "oldPid=$oldPid"
    $newProcess = $null
    for ($i = 0; $i -lt 100 -and $null -eq $newProcess; $i++) {
        Start-Sleep -Milliseconds 200
        $candidates = @(Get-Process PrismBolt -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $oldPid })
        foreach ($candidate in $candidates) {
            try {
                if ($candidate.Path -eq $installedExe) { $newProcess = $candidate; break }
            }
            catch { }
        }
    }
    Check 'updated app launched after silent update' ($null -ne $newProcess -and -not $newProcess.HasExited) "newPid=$($newProcess.Id)"
    if ($newProcess) {
        $deadline = (Get-Date).AddSeconds(20)
        $newWindow = $false
        while ((Get-Date) -lt $deadline) {
            $newProcess.Refresh()
            if ($newProcess.HasExited) { break }
            if ($newProcess.MainWindowHandle -ne [IntPtr]::Zero) { $newWindow = $true; break }
            Start-Sleep -Milliseconds 300
        }
        Check 'updated app shows main window' $newWindow "pid=$($newProcess.Id)"
        $graceful3 = Stop-AppProcess $newProcess 10000
        Check 'updated app closed' ($newProcess.HasExited)
        "  graceful_close=$graceful3"
    }
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    $server = $null

    Section 'Uninstall'
    $r = Invoke-Captured $installedUninstaller @('--uninstall', '--silent') 120000
    Check 'uninstaller exit 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode) out=$($r.StdOut) err=$($r.StdErr)"
    Check 'install folder removed' (-not (Test-Path -LiteralPath $installDir))
    Check 'desktop shortcut removed' (-not (Test-Path -LiteralPath $desktopShortcut))
    Check 'start menu shortcut removed' (-not (Test-Path -LiteralPath $startMenuShortcut))
    Check 'HKCU Software\PrismBolt removed' (-not (Test-Path -LiteralPath 'HKCU:\Software\PrismBolt'))
    Check 'HKCU StartMenuInternet client removed' (-not (Test-Path -LiteralPath 'HKCU:\Software\Clients\StartMenuInternet\PrismBolt'))
    Check 'Uninstall registry key removed' (-not (Test-Path -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt'))
    Check 'HTML ProgId removed' (-not (Test-Path -LiteralPath 'HKCU:\Software\Classes\PrismBoltHTML'))
    Check 'URL ProgId removed' (-not (Test-Path -LiteralPath 'HKCU:\Software\Classes\PrismBolt.URL'))
    Check 'prismbolt protocol ProgId removed' (-not (Test-Path -LiteralPath 'HKCU:\Software\Classes\prismbolt'))
    Check 'Applications PrismBolt.exe ProgId removed' (-not (Test-Path -LiteralPath 'HKCU:\Software\Classes\Applications\PrismBolt.exe'))
    $registeredAppValue = $null
    try { $registeredAppValue = (Get-ItemProperty -LiteralPath 'HKCU:\Software\RegisteredApplications' -Name 'PrismBolt' -ErrorAction SilentlyContinue).PrismBolt } catch { }
    Check 'RegisteredApplications PrismBolt value removed' ($null -eq $registeredAppValue)
    Check 'http UserChoice still untouched' ((Get-UserChoice 'http') -eq $userChoiceHttpBefore)
    Check 'https UserChoice still untouched' ((Get-UserChoice 'https') -eq $userChoiceHttpsBefore)
    Check 'isolated user data preserved after uninstall' (Test-Path -LiteralPath $dataRoot -PathType Container)
    Check 'user data contains profile database' ((Get-ChildItem -LiteralPath (Join-Path $dataRoot 'profiles') -Recurse -Filter 'browser.db' | Measure-Object).Count -ge 1)

    $tempUninstallers = @(Get-ChildItem -LiteralPath ([System.IO.Path]::GetTempPath()) -Filter 'PrismBolt-uninstall-*.exe' -ErrorAction SilentlyContinue)
    $tempGone = $false
    for ($i = 0; $i -lt 50; $i++) {
        $remaining = @($tempUninstallers | Where-Object { Test-Path -LiteralPath $_.FullName })
        if ($remaining.Count -eq 0) { $tempGone = $true; break }
        Start-Sleep -Milliseconds 200
    }
    Check 'moved temp uninstaller self-deleted' ($tempGone -and $tempUninstallers.Count -ge 0) "tempCopies=$($tempUninstallers.Count)"
    $remainingProcesses = @(Get-Process PrismBolt, PrismBoltUpdater, installer, uninstall -ErrorAction SilentlyContinue)
    Check 'no PrismBolt processes remain' ($remainingProcesses.Count -eq 0) "count=$($remainingProcesses.Count)"
}
catch {
    "E2E ERROR: $($_.Exception.Message)"
    "E2E STACK: $($_.ScriptStackTrace)"
    $script:failed++
}
finally {
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    if ($appProcess) {
        try { if (-not $appProcess.HasExited) { $appProcess.Kill() } } catch { }
    }
    # Kill any other PrismBolt left from this test's install folder.
    foreach ($p in @(Get-Process PrismBolt -ErrorAction SilentlyContinue)) {
        try {
            if ($p.Path -eq $installedExe) { $p.Kill() }
        }
        catch { }
    }
    $env:PRISMBOLT_DATA_DIR = $oldDataEnv
}

""
"E2E SUMMARY: checks=$($script:checks.Count) passed=$(@($script:checks | Where-Object { $_.Pass }).Count) failed=$($script:failed)"
if ($script:failed -gt 0) { exit 1 }
