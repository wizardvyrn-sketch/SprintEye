# R-07: window-spike(WebView2)の通信を実測する(使い捨て)。管理者権限は要らない。
#   - OS のソケット: netstat を 150ms ごとに取り、window-spike と WebView2 の子プロセスの TCP/UDP を記録(待ち受け・接続先)
#   - Chromium の NetLog: 全ての要求・名前解決・ソケットの記録(--log-net-log)。終了時に書き出される
#   - sink: ページが「外へ出ようとした」要求がループバックの送り先に実際に届いたか
# 使い方: pwsh/powershell -File netcheck.ps1 -Name base -Python <python.exe> -OutRoot <出力フォルダ> [-Harden all|args,settings,filter] [-Page probe.html] [-Cold | -ProfileDir <既存のプロファイル>] [-HoldSec 0]
param(
  [Parameter(Mandatory)] [string] $Name,
  [Parameter(Mandatory)] [string] $Python,
  [Parameter(Mandatory)] [string] $OutRoot,
  [string] $Harden = '',
  [string] $Page = 'probe.html',
  [switch] $Cold,
  [string] $ProfileDir = '',
  [int] $HoldSec = 0,
  [int] $Port = 18765,
  [string] $SinkHost = '127.0.0.1'   # LAN の IP を渡すと、ループバック以外(プロキシの対象)への試行になる。送り先はこの PC 自身
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$dll = Join-Path $here '..\bin\Release\net10.0-windows\window-spike.dll'
$out = Join-Path $OutRoot $Name
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
$sinkLog = Join-Path $out 'sink.log'; $netlog = Join-Path $out 'netlog.json'; $probeJson = Join-Path $out 'probe.json'
$data = if ($ProfileDir) { $ProfileDir } elseif ($Cold) { Join-Path $out 'profile' } else { Join-Path $env:LOCALAPPDATA 'TraceLoopSpike\webview2' }
New-Item -ItemType Directory -Force $data | Out-Null

$bind = if ($SinkHost -eq '127.0.0.1') { '127.0.0.1' } else { '0.0.0.0' }
$sink = Start-Process -FilePath $Python -ArgumentList @((Join-Path $here 'sink.py'), $Port, $sinkLog, $bind) -PassThru -WindowStyle Hidden
Start-Sleep -Milliseconds 600
$args = @($dll, 'probe', '--page', $Page, '--sink', "http://${SinkHost}:$Port", '--netlog', $netlog, '--data', $data, '--hold-ms', ($HoldSec * 1000), '--timeout-ms', '30000')
if ($Harden) { $args += @('--harden', $Harden) }
$p = Start-Process -FilePath 'dotnet' -ArgumentList $args -PassThru -WindowStyle Hidden -RedirectStandardOutput $probeJson -RedirectStandardError (Join-Path $out 'stderr.txt')

$seen = @{}; $rows = New-Object System.Collections.Generic.List[object]; $t0 = Get-Date
function Get-Tree([int] $root, [string] $dataDir) {
  $all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId, Name, CommandLine
  $set = New-Object 'System.Collections.Generic.HashSet[int]'; [void]$set.Add($root)
  do { $n = $set.Count; foreach ($q in $all) { if ($set.Contains([int]$q.ParentProcessId)) { [void]$set.Add([int]$q.ProcessId) } } } while ($set.Count -ne $n)
  foreach ($q in $all) { if ($q.Name -eq 'msedgewebview2.exe' -and $q.CommandLine -and $q.CommandLine.Contains($dataDir)) { [void]$set.Add([int]$q.ProcessId) } }
  $names = @{}; foreach ($q in $all) { $names[[int]$q.ProcessId] = $q.Name }
  return @{ Set = $set; Names = $names }
}
while ($true) {
  $alive = -not $p.HasExited
  $tree = Get-Tree $p.Id $data
  $net = netstat -ano
  foreach ($line in $net) {
    if ($line -match '^\s*(TCP|UDP)\s+(\S+)\s+(\S+)\s+(?:(\S+)\s+)?(\d+)\s*$') {
      $proto = $Matches[1]; $loc = $Matches[2]; $rem = $Matches[3]; $state = if ($proto -eq 'TCP') { $Matches[4] } else { '' }; $procId = [int]$Matches[5]
      if ($tree.Set.Contains($procId)) {
        $key = "$proto|$procId|$loc|$rem|$state"
        if (-not $seen.ContainsKey($key)) {
          $seen[$key] = 1
          $rows.Add([pscustomobject]@{ t = [math]::Round(((Get-Date) - $t0).TotalSeconds, 2); pid = $procId; proc = $tree.Names[$procId]; proto = $proto; local = $loc; remote = $rem; state = $state })
        }
      }
    }
  }
  if (-not $alive) { break }
  Start-Sleep -Milliseconds 150
}
$rows | ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 (Join-Path $out 'sockets.json')
# NetLog は WebView2 のブラウザプロセスの終了時に書き切られる。子プロセスが消えるまで待つ
for ($i = 0; $i -lt 40; $i++) {
  $left = Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($data) }
  if (-not $left) { break }; Start-Sleep -Milliseconds 500
}
Stop-Process -Id $sink.Id -Force -ErrorAction SilentlyContinue
"{0}: exit={1} sockets={2} netlog={3}B sink={4}" -f $Name, $p.ExitCode, $rows.Count, $(if (Test-Path $netlog) { (Get-Item $netlog).Length } else { 0 }), $(if (Test-Path $sinkLog) { (Get-Content $sinkLog).Count } else { 0 })
