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
$par2 = Join-Path $dir 'data.bin.par2'
$bytes = New-Object byte[] (4MB)
(New-Object System.Random 7).NextBytes($bytes)
[System.IO.File]::WriteAllBytes($data, $bytes)
$origHash = (Get-FileHash -LiteralPath $data -Algorithm SHA256).Hash
# Unrelated file matching the "data.vol*.par2" wildcard must not inflate the efficiency calculation.
$volcanoBytes = New-Object byte[] (1MB)
(New-Object System.Random 5).NextBytes($volcanoBytes)
[System.IO.File]::WriteAllBytes((Join-Path $dir 'data.bin.volcano.par2'), $volcanoBytes)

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
function Select-ComboItem([string]$id, [string]$name) {
    $cb = Find-Id $id
    $ec = $cb.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $ec.Expand()
    Start-Sleep -Milliseconds 300
    $nameCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $itemCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $cond = New-Object System.Windows.Automation.AndCondition($nameCond, $itemCond)
    $matches = $cb.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($matches.Count -eq 0) {
        try { $ec.Collapse() } catch {}
        throw "ComboBox item not found: $id / $name"
    }
    $matches[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 300
    try { $ec.Collapse() } catch {}
    Start-Sleep -Milliseconds 250
}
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
function Corrupt-File([string]$path) {
    $b = [System.IO.File]::ReadAllBytes($path)
    for ($k = 0; $k -lt 500; $k++) {
        $b[($k * 7) % $b.Length] = $b[($k * 7) % $b.Length] -bxor 0x5A
    }
    [System.IO.File]::WriteAllBytes($path, $b)
}
function Corrupt-Data { Corrupt-File $data }
function Has-Text([string]$pattern) {
    return @((Texts-Of $script:root) | Where-Object { $_ -match $pattern }).Count -gt 0
}
function Same-Hash { return ((Get-FileHash -LiteralPath $data -Algorithm SHA256).Hash -eq $origHash) }
function Read-Settings { return Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json }
function Select-QueueRows([string]$pattern, [int]$skip = 0) {
    $selection = (Find-Id 'QueueListView').GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
    $selected = 0
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
        $matched = @((Get-QueueItems) | Where-Object { $_.Text -match $pattern } | Select-Object -Skip $skip)
        foreach ($m in $matched) {
            $item = $m.Element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            if (-not $item.Current.IsSelected) {
                $item.AddToSelection()
                Start-Sleep -Milliseconds 150
            }
        }
        Start-Sleep -Milliseconds 300
        $selected = @($selection.Current.GetSelection()).Count
        if ($selected -ge $matched.Count) { return $matched.Count }
    }
    return $selected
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
    Write-Host 'P1: create with Run now (default uniform + auto recovery files)'
    $sizingSel = (Find-Id 'SizingCombo').GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
    Assert-True ($sizingSel.Count -eq 1 -and $sizingSel[0].Current.Name -like '*统一*') 'default volume sizing is uniform' "got=$($sizingSel[0].Current.Name)"
    Assert-True ((Find-Id 'RecoveryFilesCombo').Current.IsEnabled) 'recovery file count is selectable by default'
    Invoke-El (Find-Id 'CreateRunButton')
    $r = Wait-Until { (Test-Path -LiteralPath $par2) -and ((Count-Rows '已完成.*创建') -ge 1) -and ((Count-Rows '完好.*校验.*data\.bin\.par2') -eq 1) } 30
    Assert-True ($r -eq 'ok') 'create run-now completes and auto-verifies' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True (Test-Path -LiteralPath $par2) 'data.bin.par2 generated'
    Assert-True ((Count-Rows '已完成.*创建') -eq 1) 'create row shows done'
    Assert-True ((Count-Rows '完好.*校验.*data\.bin\.par2') -eq 1) 'create success appends and runs a verify task'
    $createRow = [string]((Get-QueueRows) | Where-Object { $_ -match '已完成.*创建' } | Select-Object -First 1)
    $eff = 0.0
    if ($createRow -match '实际效率\s+([\d.]+)%') { $eff = [double]$Matches[1] }
    Assert-True ($eff -ge 80) 'efficiency ignores unrelated vol-like par2 files' "row=$createRow"

    Write-Host 'P2: auto-repair + auto re-verify'
    $okBeforeP2 = Count-Rows '完好.*校验'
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
    Assert-True ((Count-Rows '完好.*校验') -eq ($okBeforeP2 + 1)) 'follow-up verify row shows all ok'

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
    $okBeforeP3 = Count-Rows '完好.*校验'
    Invoke-El $repairBtn
    $r = Wait-Until { (Count-Rows '已修复.*修复') -ge ($repairBefore + 2) } 30
    Assert-True ($r -eq 'ok') 'two repair tasks complete' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True (Same-Hash) 'file restored after batch repair'
    Assert-True ((Count-Rows '完好.*校验') -eq $okBeforeP3) 're-verify did not run when option is off'

    Write-Host 'P4: multi-select removal of waiting tasks'
    Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 400
    Invoke-El (Find-Id 'ClearFinishedButton'); Start-Sleep -Milliseconds 400
    $r = Wait-Until { (Get-QueueItems).Count -eq 0 } 8
    Assert-True ($r -eq 'ok') 'clear finished empties the queue' "wait=$r"
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
    for ($i = 1; $i -le 2; $i++) {
        Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
        Add-Par2ViaDialog $par2
        Invoke-El (Find-Id 'VerifyQueueButton')
        Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 400
        $r = Wait-Until { (Count-Rows '等待中.*校验') -eq $i } 10
        Assert-True ($r -eq 'ok') "queued verify #$i appears" "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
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
    $script:p.CloseMainWindow() | Out-Null
    $script:p.WaitForExit(5000) | Out-Null
    $script:p = $null

    Write-Host 'P7: variable recovery volume layout when selected'
    $vdata = Join-Path $dir 'vdata.bin'
    [System.IO.File]::WriteAllBytes($vdata, $bytes)
    $vpar2 = Join-Path $dir 'vdata.bin.par2'
    $script:p = Start-Process -FilePath $Exe -ArgumentList @('"' + $vdata + '"') -PassThru
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        $script:p.Refresh()
        if ($script:p.HasExited) { throw "PawPar.exe exited during P7 startup (code $($script:p.ExitCode))" }
        if ($script:p.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    Start-Sleep -Milliseconds 900
    $script:root = [System.Windows.Automation.AutomationElement]::FromHandle($script:p.MainWindowHandle)
    Select-ComboItem 'SizingCombo' '可变'
    Select-ComboItem 'BlockSizeCombo' '64 KB'
    Invoke-El (Find-Id 'CreateRunButton')
    $r = Wait-Until { (Test-Path -LiteralPath $vpar2) -and ((Count-Rows '已完成.*创建') -ge 1) -and ((Count-Rows '完好.*校验.*vdata\.bin\.par2') -eq 1) } 30
    Assert-True ($r -eq 'ok') 'variable-mode create run-now completes and auto-verifies' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    $vols = @(Get-ChildItem -LiteralPath $dir -Filter 'vdata.bin.vol*.par2' | Sort-Object Name | ForEach-Object { $_.Name })
    Assert-True ($vols.Count -eq 3) 'variable mode creates 3 recovery volumes for 6 blocks' "got=$($vols -join ',')"
    Assert-True ($vols -contains 'vdata.bin.vol0+1.par2' -and $vols -contains 'vdata.bin.vol3+3.par2') 'variable volume sizes follow 1,2,3 layout' "got=$($vols -join ',')"

    Write-Host 'P8: existing output path is rejected before running'
    Select-El (Find-Id 'CreateNav'); Start-Sleep -Milliseconds 400
    Assert-True (Has-Text '尚未添加文件') 'create source entries are cleared after submission'
    $outValue = (Find-Id 'OutputPathBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    Assert-True ($outValue -eq '') 'create output path is cleared after submission' "got=$outValue"
    Stop-App
    Start-App @('"' + $vdata + '"')
    Invoke-El (Find-Id 'CreateRunButton')
    $r = Wait-Until { Has-Text '输出文件已存在' } 8
    Assert-True ($r -eq 'ok') 'existing output shows warning banner' "wait=$r texts=$((Texts-Of $script:root) -join ' | ')"
    Start-Sleep -Milliseconds 500
    Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 400
    Assert-True ((Get-QueueItems).Count -eq 0) 'rejected create does not add a queue row'
    Assert-True ((Count-Rows '等待中.*创建') -eq 0) 'rejected create does not leave a waiting row'
    Stop-App

    Write-Host 'P9: preflight catches a source file deleted after enqueue'
    $qdata = Join-Path $dir 'qdata.bin'
    $qbytes = New-Object byte[] 65536
    (New-Object System.Random 11).NextBytes($qbytes)
    [System.IO.File]::WriteAllBytes($qdata, $qbytes)
    Start-App @('"' + $qdata + '"')
    Invoke-El (Find-Id 'CreateQueueButton')
    Assert-True (Has-Text '尚未添加文件') 'queued create clears source entries after submission'
    Select-El (Find-Id 'QueueNav')
    $r = Wait-Until { (Count-Rows '等待中.*创建') -eq 1 } 10
    Assert-True ($r -eq 'ok') 'queued create task waits before start' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Remove-Item -LiteralPath $qdata -Force
    Invoke-El (Find-Id 'StartQueueButton')
    $r = Wait-Until { (Count-Rows '失败.*创建') -ge 1 } 15
    Assert-True ($r -eq 'ok') 'create task fails when source is missing' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True ((Count-Rows '源文件不存在或已变为空文件') -ge 1) 'missing source detail is shown'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $dir 'qdata.bin.par2'))) 'no par2 output produced for missing source'
    Stop-App

    Write-Host 'P10: recovery volume cleanup waits for auto re-verify'
    $cdata = Join-Path $dir 'cdata.bin'
    $cbytes = New-Object byte[] 262144
    (New-Object System.Random 13).NextBytes($cbytes)
    [System.IO.File]::WriteAllBytes($cdata, $cbytes)
    $corigHash = (Get-FileHash -LiteralPath $cdata -Algorithm SHA256).Hash
    $cpar2 = Join-Path $dir 'cdata.bin.par2'
    Start-App @('"' + $cdata + '"')
    Select-El (Find-Id 'SettingsNav'); Start-Sleep -Milliseconds 400
    Set-Check 'CleanupVolumesCheck' $true
    Set-Check 'CleanupRecycleCheck' $false
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
    Set-Check 'VerifyAutoRepairCheck' $true
    Set-Check 'VerifyAfterRepairCheck' $true
    Select-El (Find-Id 'CreateNav'); Start-Sleep -Milliseconds 400
    Invoke-El (Find-Id 'CreateRunButton')
    $r = Wait-Until { (Test-Path -LiteralPath $cpar2) -and ((Count-Rows '已完成.*创建') -ge 1) -and ((Count-Rows '完好.*校验.*cdata\.bin\.par2') -ge 1) } 30
    Assert-True ($r -eq 'ok') 'cleanup fixture created and auto-verified' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    $cvols = @(Get-ChildItem -LiteralPath $dir -Filter 'cdata.bin.vol*.par2')
    Assert-True ($cvols.Count -ge 1) 'cleanup fixture has recovery volumes'
    Corrupt-File $cdata
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
    Add-Par2ViaDialog $cpar2
    Invoke-El (Find-Id 'VerifyRunButton')
    $r = Wait-Until { (-not (Test-Path -LiteralPath $cpar2)) -and ((Count-Rows '完好.*校验') -ge 2) -and ((Count-Rows '已修复.*修复') -ge 1) -and ((Get-FileHash -LiteralPath $cdata -Algorithm SHA256).Hash -eq $corigHash) } 35
    Assert-True ($r -eq 'ok') 'repair -> re-verify -> deferred volume cleanup completes' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True ((Get-FileHash -LiteralPath $cdata -Algorithm SHA256).Hash -eq $corigHash) 'cleanup fixture restored'
    Assert-True (-not (Test-Path -LiteralPath $cpar2)) 'main par2 removed after re-verify'
    Assert-True (@(Get-ChildItem -LiteralPath $dir -Filter 'cdata.bin.vol*.par2').Count -eq 0) 'recovery volumes removed after re-verify'
    Assert-True ((Count-Rows '恢复卷将在复验后清理') -ge 1) 'repair row notes deferred cleanup'
    Stop-App

    Write-Host 'P11: @-prefixed target create auto-verify isolation'
    $at = Join-Path $dir '@at.bin'
    $atBytes = New-Object byte[] 65536
    (New-Object System.Random 17).NextBytes($atBytes)
    [System.IO.File]::WriteAllBytes($at, $atBytes)
    $atPar2 = Join-Path $dir '@at.bin.par2'
    Start-App @('"' + $at + '"')
    Select-El (Find-Id 'VerifyNav'); Start-Sleep -Milliseconds 400
    Add-Par2ViaDialog $par2
    Invoke-El (Find-Id 'VerifyQueueButton'); Start-Sleep -Milliseconds 500
    Select-El (Find-Id 'QueueNav'); Start-Sleep -Milliseconds 400
    $r = Wait-Until { (Count-Rows '等待中.*校验.*data\.bin\.par2') -eq 1 } 10
    Assert-True ($r -eq 'ok') 'unrelated verify task waits before create' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Select-El (Find-Id 'CreateNav'); Start-Sleep -Milliseconds 400
    Invoke-El (Find-Id 'CreateRunButton')
    $r = Wait-Until { ((Count-Rows '完好.*校验.*@at\.bin\.par2') -eq 1) -and ((Count-Rows '等待中.*校验.*data\.bin\.par2') -eq 1) } 25
    Assert-True ($r -eq 'ok') 'create auto-verify verifies @-prefixed set without starting other pending tasks' "wait=$r rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True ((Count-Rows '完好.*校验.*@at\.bin\.par2') -eq 1) '@-prefixed auto-verify succeeds' "rows=$((Get-QueueRows) -join ' ;; ')"
    Assert-True ((Count-Rows '等待中.*校验.*data\.bin\.par2') -eq 1) 'unrelated pending verify task stays waiting'
    Stop-App

    Write-Host 'P12: stale recovery volume blocks new create'
    $sdata = Join-Path $dir 'sdata.bin'
    $sbytes = New-Object byte[] 65536
    (New-Object System.Random 19).NextBytes($sbytes)
    [System.IO.File]::WriteAllBytes($sdata, $sbytes)
    $spar2 = Join-Path $dir 'sdata.bin.par2'
    [System.IO.File]::WriteAllText((Join-Path $dir 'sdata.bin.vol0+1.par2'), 'stale')
    Start-App @('"' + $sdata + '"')
    Invoke-El (Find-Id 'CreateRunButton')
    $r = Wait-Until { Has-Text '输出文件已存在' } 8
    Assert-True ($r -eq 'ok') 'stale recovery volume shows existing-output warning' "wait=$r texts=$((Texts-Of $script:root) -join ' | ')"
    Start-Sleep -Milliseconds 500
    Assert-True (-not (Test-Path -LiteralPath $spar2)) 'stale volume conflict does not start par2'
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