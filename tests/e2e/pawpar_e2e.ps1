#requires -Version 5.1
<#
.SYNOPSIS
    End-to-end UI test for PawPar (create / verify / auto-repair / auto re-verify / queue multi-select / exit confirmation).

.DESCRIPTION
    Drives the real PawPar.exe through UI Automation and Win32 dialog helpers.
    Uses a temporary fixture folder and temporarily replaces settings.json next to PawPar.exe,
    restoring the original file when finished.

    Run from Windows PowerShell 5.1 (pwsh 7 cannot load UIAutomationClient):
        powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\e2e\pawpar_e2e.ps1
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\artifacts\bin\PawPar\release_win-x64\PawPar.exe')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class W32s {
  public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr hWnd);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
  public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int n);
  public static string GetText(IntPtr hWnd) {
    var sb = new StringBuilder(1024); GetWindowText(hWnd, sb, 1024); return sb.ToString();
  }
  public static IntPtr FindDialog(uint pid, string cls) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p == pid && IsWindowVisible(h)) {
        var c = new StringBuilder(256); GetClassName(h, c, 256);
        if (c.ToString() == cls) { found = h; return false; }
      }
      return true;
    }, IntPtr.Zero);
    return found;
  }
  public static IntPtr FindChild(IntPtr dlg, int ctrlId, string cls) {
    IntPtr found = IntPtr.Zero;
    EnumChildWindows(dlg, (h, l) => {
      var c = new StringBuilder(256); GetClassName(h, c, 256);
      if (GetDlgCtrlID(h) == ctrlId && c.ToString() == cls) { found = h; return false; }
      return true;
    }, IntPtr.Zero);
    return found;
  }
}
"@

$script:failures = 0
function Assert-True([bool]$condition, [string]$message, [string]$detail = '') {
    if ($condition) {
        Write-Host "  [PASS] $message"
    } else {
        $script:failures++
        Write-Host "  [FAIL] $message $detail"
    }
}

$Exe = (Resolve-Path -LiteralPath $Exe).Path
$exeDir = Split-Path -Parent $Exe
$settingsPath = Join-Path $exeDir 'settings.json'
$settingsBak = "$settingsPath.e2e-bak"
if (Test-Path -LiteralPath $settingsBak) { Remove-Item -LiteralPath $settingsBak -Force }
if (Test-Path -LiteralPath $settingsPath) { Move-Item -LiteralPath $settingsPath -Destination $settingsBak -Force }

$dir = Join-Path ([System.IO.Path]::GetTempPath()) 'pawpar_e2e'
if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
New-Item -ItemType Directory -Path $dir | Out-Null
$data = Join-Path $dir 'data.bin'
$par2 = Join-Path $dir 'data.par2'
$bytes = New-Object byte[] (4MB)
(New-Object System.Random 7).NextBytes($bytes)
[System.IO.File]::WriteAllBytes($data, $bytes)
$origHash = (Get-FileHash -LiteralPath $data -Algorithm SHA256).Hash

$script:p = $null
$script:root = $null

function Start-App([string[]]$arguments) {
    if ($arguments -and $arguments.Count -gt 0) {
        $script:p = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru
    } else {
        $script:p = Start-Process -FilePath $Exe -PassThru
    }
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        $script:p.Refresh()
        if ($script:p.HasExited) { throw "PawPar.exe exited during startup (code $($script:p.ExitCode))" }
        if ($script:p.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    Start-Sleep -Milliseconds 900
    $script:root = [System.Windows.Automation.AutomationElement]::FromHandle($script:p.MainWindowHandle)
    if ($script:root -eq $null) { throw 'Main window not found' }
}
function Find-Id([string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $el = $script:root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($el -eq $null) { throw "Control not found: $id" }
    return $el
}
function Invoke-El($el) { $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Select-El($el) { $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
function Set-Check([string]$id, [bool]$on) {
    $el = Find-Id $id
    $tp = $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $want = if ($on) { [System.Windows.Automation.ToggleState]::On } else { [System.Windows.Automation.ToggleState]::Off }
    if ($tp.Current.ToggleState -ne $want) { $tp.Toggle() }
    Start-Sleep -Milliseconds 300
}
function Get-Check([string]$id) {
    $tp = (Find-Id $id).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    return ($tp.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On)
}
function Texts-Of($el) {
    if ($el -eq $null) { return @() }
    $textCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $texts = $el.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCond)
    $names = @()
    foreach ($t in $texts) { $names += $t.Current.Name }
    return @($names | Where-Object { $_ -ne '' })
}
function Get-QueueItems {
    $qlv = Find-Id 'QueueListView'
    $itemCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $items = $qlv.FindAll([System.Windows.Automation.TreeScope]::Children, $itemCond)
    $rows = @()
    foreach ($it in $items) {
        $rows += [pscustomobject]@{ Element = $it; Text = ((Texts-Of $it) -join ' | ') }
    }
    return $rows
}
function Get-QueueRows { return @((Get-QueueItems) | ForEach-Object { $_.Text }) }
function Count-Rows([string]$pattern) {
    return @((Get-QueueRows) | Where-Object { $_ -match $pattern }).Count
}
function Add-Par2ViaDialog([string]$path) {
    Invoke-El (Find-Id 'VerifyAddFilesButton')
    $h = [IntPtr]::Zero
    for ($i = 0; $i -lt 40; $i++) {
        $h = [W32s]::FindDialog([uint32]$script:p.Id, '#32770')
        if ($h -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($h -eq [IntPtr]::Zero) { throw 'File dialog not found' }
    Start-Sleep -Milliseconds 400
    $editH = [W32s]::FindChild($h, 1148, 'Edit')
    $okH = [W32s]::FindChild($h, 1, 'Button')
    if ($editH -eq [IntPtr]::Zero -or $okH -eq [IntPtr]::Zero) {
        [W32s]::PostMessage($h, 0x0111, [IntPtr]2, [IntPtr]::Zero) | Out-Null
        throw 'File dialog controls not found'
    }
    [W32s]::SendMessage($editH, 0x000C, [IntPtr]::Zero, $path) | Out-Null
    Start-Sleep -Milliseconds 250
    [W32s]::PostMessage($okH, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    Start-Sleep -Milliseconds 900
}
function Wait-Until([scriptblock]$cond, [int]$seconds = 25) {
    $n = $seconds * 4
    for ($i = 0; $i -lt $n; $i++) {
        $script:p.Refresh()
        if ($script:p.HasExited) { return 'exited' }
        try {
            if (& $cond) { Start-Sleep -Milliseconds 350; return 'ok' }
        } catch {
            # Tree can be briefly unavailable while UI updates; retry.
        }
        Start-Sleep -Milliseconds 250
    }
    return 'timeout'
}
function Corrupt-Data {
    $b = [System.IO.File]::ReadAllBytes($data)
    for ($k = 0; $k -lt 500; $k++) {
        $b[($k * 7) % $b.Length] = $b[($k * 7) % $b.Length] -bxor 0x5A
    }
    [System.IO.File]::WriteAllBytes($data, $b)
}
function Same-Hash { return ((Get-FileHash -LiteralPath $data -Algorithm SHA256).Hash -eq $origHash) }
function Read-Settings { return Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json }
function Select-QueueRows([string]$pattern, [int]$skip = 0) {
    $matched = @((Get-QueueItems) | Where-Object { $_.Text -match $pattern } | Select-Object -Skip $skip)
    foreach ($m in $matched) {
        $m.Element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).AddToSelection()
    }
    Start-Sleep -Milliseconds 300
    return $matched.Count
}
function Open-ConfirmDialog([int]$timeoutMs = 6000) {
    $deadline = [DateTime]::Now.AddMilliseconds($timeoutMs)
    while ([DateTime]::Now -lt $deadline) {
        $h = [W32s]::FindDialog([uint32]$script:p.Id, '#32770')
        if ($h -ne [IntPtr]::Zero) { return $h }
        Start-Sleep -Milliseconds 200
    }
    return [IntPtr]::Zero
}
function Stop-App {
    if ($script:p -eq $null) { return }
    $script:p.Refresh()
    if (-not $script:p.HasExited) {
        $script:p.CloseMainWindow() | Out-Null
        Start-Sleep -Milliseconds 900
        $script:p.Refresh()
        $dlg = [W32s]::FindDialog([uint32]$script:p.Id, '#32770')
        if ($dlg -ne [IntPtr]::Zero) {
            $yes = [W32s]::FindChild($dlg, 6, 'Button')
            if ($yes -ne [IntPtr]::Zero) { [W32s]::PostMessage($yes, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null }
            Start-Sleep -Milliseconds 800
        }
        $script:p.Refresh()
        if (-not $script:p.HasExited) { $script:p.Kill() }
    }
    $script:p = $null
}

try {
    $exeArgs = @('"' + $data + '"')
    Start-App $exeArgs
    Write-Host 'P1: create with Run now'
    Invoke-El (Find-Id 'CreateRunButton')
    $r = Wait-Until { (Test-Path -LiteralPath $par2) -and ((Count-Rows '已完成.*创建') -ge 1) } 25
    Assert-True ($r -eq 'ok') 'create run-now completes' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True (Test-Path -LiteralPath $par2) 'data.par2 generated'
    Assert-True ((Count-Rows '已完成.*创建') -eq 1) 'create row shows done'

    Write-Host 'P2: auto-repair + auto re-verify'
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 500
    Set-Check 'VerifyAutoRepairCheck' $true
    Set-Check 'VerifyAfterRepairCheck' $true
    $saved = Read-Settings
    Assert-True ($saved.VerifyAutoRepair -eq $true) 'auto-repair preference saved'
    Assert-True ($saved.VerifyAfterRepair -eq $true) 'auto re-verify preference saved'
    Corrupt-Data
    Add-Par2ViaDialog $par2
    Invoke-El (Find-Id 'VerifyRunButton')
    $r = Wait-Until { ((Count-Rows '已修复.*修复') -ge 1) -and ((Count-Rows '完好.*校验') -ge 1) } 30
    Assert-True ($r -eq 'ok') 'verify -> auto repair -> auto re-verify completes' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True (Same-Hash) 'file restored to original content'
    Start-Sleep -Milliseconds 400
    Assert-True ((Count-Rows '可修复.*校验') -eq 1) 'verify row marked repairable'
    Assert-True ((Count-Rows '已修复.*修复') -eq 1) 'auto repair row created'
    Assert-True ((Count-Rows '完好.*校验') -eq 1) 'follow-up verify row shows all ok'

    Write-Host 'P3: batch repair of multiple repairable items'
    $repairableBefore = Count-Rows '可修复.*校验'
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
    Set-Check 'VerifyAutoRepairCheck' $false
    Set-Check 'VerifyAfterRepairCheck' $false
    $saved = Read-Settings
    Assert-True ($saved.VerifyAutoRepair -eq $false) 'auto-repair off saved'
    Assert-True ($saved.VerifyAfterRepair -eq $false) 'auto re-verify off saved'
    Corrupt-Data
    for ($i = 1; $i -le 2; $i++) {
        Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
        Add-Par2ViaDialog $par2
        Invoke-El (Find-Id 'VerifyRunButton')
        $r = Wait-Until { (Count-Rows '可修复.*校验') -ge ($repairableBefore + $i) } 25
        Assert-True ($r -eq 'ok') "run-now verify #$i marked repairable" "wait=$r"
    }
    Assert-True (-not (Same-Hash)) 'file still damaged before manual repair'
    Start-Sleep -Milliseconds 500
    Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 500
    $selectedCount = Select-QueueRows '可修复.*校验' $repairableBefore
    Assert-True ($selectedCount -eq 2) 'two repairable rows selected' "selected=$selectedCount"
    $repairBtn = Find-Id 'QueueRepairNowButton'
    Assert-True ($repairBtn.Current.IsEnabled) 'Repair selected enabled for multi-selection'
    $repairBefore = Count-Rows '已修复.*修复'
    Invoke-El $repairBtn
    $r = Wait-Until { (Count-Rows '已修复.*修复') -ge ($repairBefore + 2) } 30
    Assert-True ($r -eq 'ok') 'two repair tasks complete' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True (Same-Hash) 'file restored after batch repair'
    Assert-True ((Count-Rows '完好.*校验') -eq 1) 're-verify did not run when option is off'

    Write-Host 'P4: multi-select removal of waiting tasks'
    Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 400
    Invoke-El (Find-Id 'ClearFinishedButton'); Start-Sleep -Milliseconds 400
    $r = Wait-Until { (Get-QueueItems).Count -eq 0 } 8
    Assert-True ($r -eq 'ok') 'clear finished empties the queue' "wait=$r"
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
    for ($i = 1; $i -le 2; $i++) {
        Add-Par2ViaDialog $par2
        Invoke-El (Find-Id 'VerifyQueueButton')
        Start-Sleep -Milliseconds 500
    }
    Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 500
    $r = Wait-Until { (Count-Rows '等待中.*校验') -eq 2 } 10
    Assert-True ($r -eq 'ok') 'two tasks waiting in queue' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    $totalBefore = (Get-QueueItems).Count
    $selectedCount = Select-QueueRows '等待中.*校验'
    Assert-True ($selectedCount -eq 2) 'two waiting rows selected' "selected=$selectedCount"
    Invoke-El (Find-Id 'RemoveQueueButton')
    $r = Wait-Until { ((Count-Rows '等待中') -eq 0) -and ((Get-QueueItems).Count -eq ($totalBefore - 2)) } 10
    Assert-True ($r -eq 'ok') 'multi-select remove cleans both rows' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"

    Write-Host 'P5: exit confirmation when waiting tasks remain'
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
    Add-Par2ViaDialog $par2
    Invoke-El (Find-Id 'VerifyQueueButton')
    Select-El (Find-Id 'QueueNav')
    $r = Wait-Until { (Count-Rows '等待中.*校验') -eq 1 } 10
    Assert-True ($r -eq 'ok') 'one waiting task queued before exit' "wait=$r"
    $script:p.CloseMainWindow() | Out-Null
    $dlg = Open-ConfirmDialog
    Assert-True ($dlg -ne [IntPtr]::Zero) 'exit confirm dialog appears with pending task'
    if ($dlg -ne [IntPtr]::Zero) {
        $no = [W32s]::FindChild($dlg, 7, 'Button')
        Assert-True ($no -ne [IntPtr]::Zero) 'confirm dialog has No button'
        if ($no -ne [IntPtr]::Zero) { [W32s]::PostMessage($no, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null }
        Start-Sleep -Milliseconds 900
        $script:p.Refresh()
        Assert-True (-not $script:p.HasExited) 'No keeps app running'
        Assert-True ((Count-Rows '等待中.*校验') -eq 1) 'waiting task kept after choosing No'
    }
    $script:p.CloseMainWindow() | Out-Null
    $dlg = Open-ConfirmDialog
    Assert-True ($dlg -ne [IntPtr]::Zero) 'exit confirm dialog appears again'
    if ($dlg -ne [IntPtr]::Zero) {
        $yes = [W32s]::FindChild($dlg, 6, 'Button')
        Assert-True ($yes -ne [IntPtr]::Zero) 'confirm dialog has Yes button'
        if ($yes -ne [IntPtr]::Zero) { [W32s]::PostMessage($yes, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null }
        $exited = $script:p.WaitForExit(6000)
        Assert-True $exited 'Yes exits the app'
    }
    $script:p = $null

    Write-Host 'P6: verify preferences persist across restart'
    Start-App @()
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 500
    Assert-True (-not (Get-Check 'VerifyAutoRepairCheck')) 'auto-repair starts off after restart'
    Assert-True (-not (Get-Check 'VerifyAfterRepairCheck')) 'auto re-verify starts off after restart'
    Set-Check 'VerifyAutoRepairCheck' $true
    Set-Check 'VerifyAfterRepairCheck' $true
    Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 300
    $script:p.CloseMainWindow() | Out-Null
    $script:p.WaitForExit(5000) | Out-Null
    $script:p = $null
    Start-App @()
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 500
    Assert-True (Get-Check 'VerifyAutoRepairCheck') 'auto-repair restored on after restart'
    Assert-True (Get-Check 'VerifyAfterRepairCheck') 'auto re-verify restored on after restart'
} catch {
    $script:failures++
    Write-Host "  [FAIL] unexpected error: $($_.Exception.Message)"
    Write-Host $_.ScriptStackTrace
} finally {
    Stop-App
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $settingsPath -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $settingsBak) { Move-Item -LiteralPath $settingsBak -Destination $settingsPath -Force }
}

if ($script:failures -gt 0) {
    Write-Host "E2E FAILED: $($script:failures) failure(s)"
    exit 1
}
Write-Host 'E2E PASSED'
exit 0