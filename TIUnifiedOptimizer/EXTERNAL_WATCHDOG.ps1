param(
    [int]$ProcessId=0,
    [ValidateRange(1,1800)][int]$Seconds=300,
    [ValidateRange(250,5000)][int]$IntervalMs=500,
    [switch]$Checkpoint
)
$ErrorActionPreference='Stop'
try {
    if ($ProcessId -gt 0) {
        $game=Get-Process -Id $ProcessId -ErrorAction Stop
    } else {
        $candidates=@(Get-Process | Where-Object {$_.ProcessName -match '^TerraInvicta$|^Terra Invicta$'})
        if($candidates.Count -ne 1){throw 'Start Terra Invicta first. If multiple game processes exist, specify -ProcessId <PID>.'}
        $game=$candidates[0]
    }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TIWatchNative {
    [StructLayout(LayoutKind.Sequential)]
    public struct Io { public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Memory {
        public uint Size,PageFaults;
        public UIntPtr PeakWorking,Working,QuotaPeakPaged,QuotaPaged,QuotaPeakNonPaged,QuotaNonPaged,Pagefile,PeakPagefile,PrivateUsage;
    }
    [DllImport("kernel32.dll",SetLastError=true)] public static extern bool GetProcessIoCounters(IntPtr p,out Io io);
    [DllImport("psapi.dll",SetLastError=true)] public static extern bool GetProcessMemoryInfo(IntPtr p,out Memory m,uint cb);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr window);
    public static long PageFaults(IntPtr p) {
        Memory m;
        return GetProcessMemoryInfo(p,out m,(uint)Marshal.SizeOf(typeof(Memory))) ? (long)m.PageFaults : -1L;
    }
}
'@
    $outDir=Join-Path $PSScriptRoot 'external_reports'
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    $file=Join-Path $outDir ('External_'+(Get-Date -Format 'yyyyMMdd_HHmmss_fff')+'_'+$game.Id+'.csv')
    $summary=[IO.Path]::ChangeExtension($file,'.txt')
    $invariant=[Globalization.CultureInfo]::InvariantCulture
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $startUtc=[DateTime]::UtcNow.ToString('o',$invariant)
    $buffer=New-Object 'System.Collections.Generic.List[string]'
    $buffer.Add('utc,elapsed_ms,process_cpu_100ns,read_ops,write_ops,other_ops,read_bytes,write_bytes,other_bytes,working_set_bytes,private_bytes,page_faults_total,thread_count,handle_count,window_hung_flag,busiest_thread_id,busiest_thread_cpu_delta_100ns')
    $nextCheckpoint=30000
    $threadPrevious=@{}
    $sampleCount=0
    $reason='Duration reached'
    $written=0
    Write-Host "Watching $($game.ProcessName) (PID $($game.Id)), for $Seconds seconds."
    Write-Host 'Press Q in this console to stop and export (do not close the console).'
    Write-Host "Output: $file"
    if($Checkpoint){Write-Host 'Checkpoint mode enabled: append at most once per 30 seconds.'}
    else{Write-Host 'No periodic file writes; data stays in this external process until export.'}
    while($clock.Elapsed.TotalSeconds -lt $Seconds){
        try {
            if($game.HasExited){$reason='Game process exited';break}
            $game.Refresh()
            $utc=[DateTime]::UtcNow.ToString('o',$invariant)
            $elapsed=$clock.ElapsedMilliseconds
            $cpu=-1L;$working=-1L;$private=-1L;$faults=-1L;$threadCount=-1;$handles=-1;$hung=-1;$topId=-1;$topDelta=-1L
            $io=[TIWatchNative+Io]::new()
            $ioOk=$false
            try{$cpu=$game.TotalProcessorTime.Ticks}catch{}
            try{$working=$game.WorkingSet64;$private=$game.PrivateMemorySize64;$handles=$game.HandleCount}catch{}
            try{$ioOk=[TIWatchNative]::GetProcessIoCounters($game.Handle,[ref]$io);$faults=[TIWatchNative]::PageFaults($game.Handle)}catch{}
            try{$hwnd=$game.MainWindowHandle;if($hwnd -ne [IntPtr]::Zero){$hung=[int][TIWatchNative]::IsHungAppWindow($hwnd)}}catch{}
            try{
                $threads=$game.Threads;$threadCount=$threads.Count;$current=@{}
                foreach($t in $threads){
                    try{
                        $id=$t.Id;$tick=$t.TotalProcessorTime.Ticks;$current[$id]=$tick
                        if($threadPrevious.ContainsKey($id)){
                            $delta=$tick-[long]$threadPrevious[$id]
                            if($delta -gt $topDelta){$topDelta=$delta;$topId=$id}
                        }
                    }catch{}
                }
                $threadPrevious=$current
            }catch{}
            if($ioOk){$ioc=@($io.ReadOps,$io.WriteOps,$io.OtherOps,$io.ReadBytes,$io.WriteBytes,$io.OtherBytes)}
            else{$ioc=@(-1,-1,-1,-1,-1,-1)}
            $fields=@($utc,$elapsed,$cpu)+$ioc+@($working,$private,$faults,$threadCount,$handles,$hung,$topId,$topDelta)
            $buffer.Add(($fields -join ','))
            $sampleCount++
            if($Checkpoint -and $elapsed -ge $nextCheckpoint){
                [IO.File]::AppendAllLines($file,$buffer.ToArray())
                $written+=$buffer.Count
                $buffer.Clear()
                $nextCheckpoint=$elapsed+30000
            }
        } catch {
            $reason='Sampling stopped: '+$_.Exception.Message
            break
        }
        try{
            if([Console]::KeyAvailable){
                $key=[Console]::ReadKey($true)
                if($key.Key -eq [ConsoleKey]::Q){$reason='Manual stop';break}
            }
        }catch{}
        Start-Sleep -Milliseconds $IntervalMs
    }
    if($buffer.Count -gt 0){[IO.File]::AppendAllLines($file,$buffer.ToArray())}
    @(
        'TI Sim Companion independent external watchdog'
        "PID=$($game.Id) start_utc=$startUtc"
        "reason=$reason samples=$sampleCount interval_ms=$IntervalMs checkpoint=$Checkpoint"
        'Process counters are cumulative; compare adjacent samples. CPU uses 100ns units. Process I/O includes buffered/file/device traffic, not physical disk-only bytes.'
        'Busiest thread is an OS thread ID with max CPU delta, not necessarily the Unity main thread. A missing thread or inaccessible counters return -1.'
        'window_hung_flag is a Windows heuristic: 1 suspected window hang, 0 not flagged, -1 unavailable. It does not directly measure Unity frame time.'
        'Correlate UTC with the in-game SUMMARY.txt utc_anchor and elapsed_ms. This monitor is outside Unity and can continue if the game process is frozen, unless the OS or this monitor also stalls.'
        'The watcher never changes game state, memory contents, priorities, or affinity.'
    ) | Set-Content -LiteralPath $summary -Encoding utf8
    Write-Host "Exported $sampleCount samples: $file"
    Write-Host $reason
    exit 0
} catch {
    Write-Host ('ERROR: '+$_.Exception.Message) -ForegroundColor Red
    exit 1
}

