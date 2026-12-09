# run_from_save_smoke.ps1
# Loads Survival_Backup (auto-save ~day30), forces the original seed, re-cuts the recording to the
# save's baseline tick, replays it, and runs for a few minutes to confirm it plays normally.
param(
    [string]$SaveName = "Survival_Backup.zxsav",
    [string]$Seed = "-1916067844",
    [string]$SourceRecord = "F:\SteamLibrary\steamapps\common\They Are Billions\TABCoopMod_Logs\record_host_20261205_124339_p91512.jsonl",
    [string]$CutRecord = "F:\SteamLibrary\steamapps\common\They Are Billions\TABCoopMod_Logs\record_from_save.jsonl",
    [string]$GameDir = "F:\SteamLibrary\steamapps\common\They Are Billions",
    [string]$JoinAddr = "frp-hip.com:11070",
    [int]$RunSeconds = 300,
    [int]$FallbackStartTick = 82162,
    [switch]$DropP2Stop,
    [string]$DumpName = "",
    # The save's TRUE recording tick (IAIteration). The mod re-bases the loaded sim tick from the
    # save's GameTime, which drifts ahead of IAIteration across reloads; so reported tick != true tick.
    # If 0 and -OriginalLog is given, it is auto-detected from the log line at the save's mtime.
    [int]$SaveTrueTick = 0,
    [string]$OriginalLog = "",
    [switch]$RawFp
)
$ErrorActionPreference = "Stop"
$exe = Join-Path $GameDir "TheyAreBillions.exe"
$logs = Join-Path $GameDir "TABCoopMod_Logs"
$hostLog = Join-Path $logs "TABCoopMod.host.log"
$saves = "E:\Documents\My Games\They Are Billions\Saves"
$savePath = Join-Path $saves $SaveName

Write-Host "[0] copy save + stop games"
Copy-Item "F:\game\TAB\$SaveName" $savePath -Force
$chk = [System.IO.Path]::ChangeExtension($SaveName, ".zxcheck")
Copy-Item "F:\game\TAB\$chk" (Join-Path $saves $chk) -Force
Get-Process *TheyAreBillions* -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800
Remove-Item (Join-Path $logs "TABCoopMod.host.log"), (Join-Path $logs "TABCoopMod.client.log") -Force -ErrorAction SilentlyContinue

Write-Host "[1] launch HOST (seed=$Seed, autoload=$SaveName)"
Remove-Item Env:TABCOOP_* -ErrorAction SilentlyContinue
$env:TABCOOP_TEST="1"; $env:TABCOOP_ROLE="host"; $env:TABCOOP_LOG_NAME="TABCoopMod.host.log"
$env:TABCOOP_JOIN_ADDR=""; $env:TABCOOP_RECORD_PATH=""; $env:TABCOOP_AUTO_LOAD_SAVE=$savePath
$env:TABCOOP_CONTROL_PORT="27901"; $env:TABCOOP_AUTO_SHOT="0"; $env:TABCOOP_SEED=$Seed
$env:TABCOOP_START_PAUSED="1"
$env:TABCOOP_AUTOLOAD_DELAY_MS="100000"
if ($RawFp) { $env:TABCOOP_RAW_FP="1"; $env:TABCOOP_RAW_DUMP="1" }
$hostProc = Start-Process -FilePath $exe -WorkingDirectory $GameDir -PassThru
Start-Sleep -Seconds 2

Write-Host "[2] launch CLIENT ($JoinAddr)"
Remove-Item Env:TABCOOP_* -ErrorAction SilentlyContinue
$env:TABCOOP_TEST="1"; $env:TABCOOP_ROLE="client"; $env:TABCOOP_LOG_NAME="TABCoopMod.client.log"
$env:TABCOOP_JOIN_ADDR=$JoinAddr; $env:TABCOOP_RECORD_PATH=""; $env:TABCOOP_AUTO_LOAD_SAVE=""
$env:TABCOOP_CONTROL_PORT="27902"; $env:TABCOOP_AUTO_SHOT="0"; $env:TABCOOP_SEED=$Seed
if ($RawFp) { $env:TABCOOP_RAW_FP="1"; $env:TABCOOP_RAW_DUMP="1" }
$clientProc = Start-Process -FilePath $exe -WorkingDirectory $GameDir -PassThru

Write-Host "[3] wait for sync..."
$deadline=(Get-Date).AddSeconds(240); $m=$null
while((Get-Date) -lt $deadline){
    if(Test-Path $hostLog){
        $m = Select-String -LiteralPath $hostLog -Pattern "Entered synced level at tick (\d+)" | Select-Object -Last 1
        if($m){ break }
    }
    Start-Sleep -Milliseconds 500
}
if(-not $m){ Write-Host "!! no synced level; tail:"; Get-Content -LiteralPath $hostLog -Tail 8; Get-Process *TheyAreBillions* | Stop-Process -Force; exit 2 }
$baseTick=[int]([regex]::Match($m.Line,'Entered synced level at tick (\d+)').Groups[1].Value)
Write-Host "    baseline tick=$baseTick"

if ($SaveTrueTick -le 0 -and $OriginalLog -ne "" -and (Test-Path $OriginalLog)) {
    $srcSavePath = "F:\game\TAB\$SaveName"
    if (Test-Path $srcSavePath) {
        $mt = (Get-Item $srcSavePath).LastWriteTime
        $todMs = $mt.TimeOfDay.TotalMilliseconds
        $bestTick = -1; $bestDelta = [double]::MaxValue
        foreach ($line in [System.IO.File]::ReadAllLines($OriginalLog)) {
            $m2 = [regex]::Match($line, '^\[(\d{2}):(\d{2}):(\d{2})\.(\d{3})\].*?(?:tick=|Tick=)(\d+)')
            if (-not $m2.Success) { continue }
            $lineMs = (([int]$m2.Groups[1].Value) * 3600 + ([int]$m2.Groups[2].Value) * 60 + [int]$m2.Groups[3].Value) * 1000 + [int]$m2.Groups[4].Value
            $delta = [Math]::Abs($lineMs - $todMs)
            if ($delta -lt $bestDelta) { $bestDelta = $delta; $bestTick = [int]$m2.Groups[5].Value }
        }
        if ($bestTick -gt 0) {
            $SaveTrueTick = $bestTick
            Write-Host "    AUTO SaveTrueTick=$bestTick (save mtime $($mt.ToString('HH:mm:ss.fff')), nearest log line delta=$([int]$bestDelta)ms)"
        }
    }
}

Write-Host "[4] re-cut record from tick=$baseTick"
$shift = 0
if ($SaveTrueTick -gt 0) { $shift = $baseTick - $SaveTrueTick }
$start = if ($SaveTrueTick -gt 0) { $SaveTrueTick } else { [math]::Max($baseTick, $FallbackStartTick) }
Write-Host "    SaveTrueTick=$SaveTrueTick loadBaseline=$baseTick tickShift=+$shift cutFrom=$start"
$all = Get-Content -LiteralPath $SourceRecord
$keep = $all | Where-Object { if($_ -match '"tick":(\d+)'){ [int]$Matches[1] -ge $start } }
if ($DropP2Stop) {
    $before = $keep.Count
    $keep = $keep | Where-Object { $_ -notmatch '"playerId":2' -or $_ -notmatch '"commandId":-1201535524' }
    Write-Host "    DropP2Stop: removed $($before - $keep.Count) P2 Stop command(s)"
}
if ($shift -ne 0) {
    $evaluator = [System.Text.RegularExpressions.MatchEvaluator]{
        param($mm)
        $newTick = [int]$mm.Groups[1].Value + $shift
        return '"tick":' + $newTick
    }
    $keep = $keep | ForEach-Object { [regex]::Replace($_, '"tick":(\d+)', $evaluator, 1) }
}
$utf8=New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines($CutRecord, @("# cut startTick=$start shift=+$shift (save baseline $baseTick)") + $keep, $utf8)
$firstTick = ($keep | ForEach-Object { if($_ -match '"tick":(\d+)'){[int]$Matches[1]} } | Measure-Object -Minimum).Minimum
Write-Host "    cut lines=$($keep.Count) firstTick(shifted)=$firstTick"

Write-Host "[5] connect control :27901 and replay_start"
$tcp=$null
for($i=0;$i -lt 60;$i++){ try{ $tcp=New-Object System.Net.Sockets.TcpClient; $tcp.Connect('127.0.0.1',27901); break }catch{ Start-Sleep -Milliseconds 300 } }
if(-not $tcp -or -not $tcp.Connected){ Write-Host "!! control unreachable"; Get-Process *TheyAreBillions* | Stop-Process -Force; exit 3 }
$st=$tcp.GetStream(); $wr=New-Object System.IO.StreamWriter($st); $wr.AutoFlush=$true; $rd=New-Object System.IO.StreamReader($st)
$script:rid=0
function Ctl($tool,$a){ $script:rid++; $wr.WriteLine((@{id=$script:rid;tool=$tool;args=$a}|ConvertTo-Json -Compress -Depth 8)); return $rd.ReadLine() }
# Put the CLIENT into replay mode so it suppresses its frame mayor popup (both peers apply host commands identically).
$ctcp=$null; for($i=0;$i -lt 40;$i++){ try{ $ctcp=New-Object System.Net.Sockets.TcpClient; $ctcp.Connect('127.0.0.1',27902); break }catch{ Start-Sleep -Milliseconds 300 } }
$cwr=$null;$crd=$null;$script:cid=0
if($ctcp -and $ctcp.Connected){ $cst=$ctcp.GetStream(); $cwr=New-Object System.IO.StreamWriter($cst); $cwr.AutoFlush=$true; $crd=New-Object System.IO.StreamReader($cst) }
function CCtl($tool,$a){ if(-not $cwr){ return $null }; $script:cid++; $cwr.WriteLine((@{id=$script:cid;tool=$tool;args=$a}|ConvertTo-Json -Compress -Depth 8)); return $crd.ReadLine() }
$cm = CCtl 'replay_client_mode' @{ active=$true }
Write-Host "    client replay mode => $cm"
$rp = Ctl 'replay_start' @{ path=$CutRecord; stopOnReload=$false }
Write-Host "    replay_start => $rp"
try {
    $rpj = $rp | ConvertFrom-Json
    if(-not $rpj.ok -or [int]$rpj.result.total -le 0){
        Write-Host "!! replay did not start; aborting before the run window."
        Get-Process *TheyAreBillions* -ErrorAction SilentlyContinue | Stop-Process -Force
        exit 4
    }
} catch {
    Write-Host "!! replay_start response parse failed; aborting."
    Get-Process *TheyAreBillions* -ErrorAction SilentlyContinue | Stop-Process -Force
    exit 4
}

Write-Host "[5b] unpause session (was paused at save tick so replay aligns exactly)"
$up = Ctl 'request_pause' @{ paused=$false }
Write-Host "    request_pause(false) => $up"
Start-Sleep -Seconds 5

Write-Host "[6] run for $RunSeconds s..."
$end=(Get-Date).AddSeconds($RunSeconds); $startTickCurrent=$null; $lastTick=$null; $maxGen=0
while((Get-Date) -lt $end){
    if($hostProc.HasExited){ Write-Host "!! HOST exited (code $($hostProc.ExitCode))"; break }
    $stj = Ctl 'game_state' @{}
    $j = $stj | ConvertFrom-Json
    if($j.ok){ $t=[int]$j.result.tick; $g=[int]$j.result.reloadGeneration; if($null -eq $startTickCurrent){$startTickCurrent=$t}; $lastTick=$t; if($g -gt $maxGen){$maxGen=$g} }
    Start-Sleep -Milliseconds 2000
}

Write-Host "[7] summary"
$rs = Ctl 'replay_status' @{}; Write-Host "    replay_status => $rs"
$hard = (Select-String -LiteralPath $hostLog -Pattern "HARD DESYNC DETECTED").Count
$late = (Select-String -LiteralPath $hostLog -Pattern "\[Replay\] LATE").Count
$injFail = (Select-String -LiteralPath $hostLog -Pattern "\[Replay\] inject failed").Count
$rej = (Select-String -LiteralPath $hostLog -Pattern "\[CommandExecutor\] Rejected").Count
$gm = (Select-String -LiteralPath $hostLog -Pattern "\[Replay\] GroupMove nearest-").Count
Write-Host "    tick: start=$startTickCurrent end=$lastTick  reloadGenMax=$maxGen"
Write-Host "    log: HARD=$hard LATE=$late injectFail=$injFail CmdRejected=$rej GroupMoveResolved=$gm"
if ($DumpName -ne "") {
    $dm = Ctl 'dump_entities' @{ name=$DumpName }
    Write-Host "    dump_entities => $dm"
}

try { & (Join-Path $PSScriptRoot 'archive_run_logs.ps1') -Tag 'smoke' } catch { Write-Host "archive failed" }
$tcp.Close()
Write-Host "[8] stopping instances I started"
Get-Process *TheyAreBillions* -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host "[done]"
