param([string]$GameRoot)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
function Full([string]$p) { [IO.Path]::GetFullPath($p) }
function IsGame([string]$p) {
    Test-Path -LiteralPath (Join-Path $p 'TerraInvicta_Data\Managed\Assembly-CSharp.dll') -PathType Leaf
}
try {
    if (-not $GameRoot) {
        $p = $src
        for ($i=0; $i -lt 6 -and $p; $i++) {
            if (IsGame $p) { $GameRoot = $p; break }
            $p = Split-Path -Path $p -Parent
        }
    }
    if (-not $GameRoot -or -not (IsGame $GameRoot)) {
        throw 'Game root not found. Extract this folder directly into the Terra Invicta game root and run BUILD_INSTALL.bat, or supply the game root as the first argument.'
    }
    $root = Full $GameRoot
    if (Get-Process -ErrorAction SilentlyContinue | Where-Object {$_.ProcessName -match '^TerraInvicta$|^Terra Invicta$'}) {
        throw 'Close Terra Invicta completely before installing.'
    }
    $managed = Join-Path $root 'TerraInvicta_Data\Managed'
    $dest = Full (Join-Path $root 'Mods\Enabled\TIUnifiedOptimizer')
    $expected = Full (Join-Path (Join-Path (Join-Path $root 'Mods') 'Enabled') 'TIUnifiedOptimizer')
    if ($dest -ne $expected -or -not $dest.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe destination path.' }
    $ummlocs = @((Join-Path $managed 'UnityModManager\UnityModManager.dll'),(Join-Path $managed 'UnityModManager.dll'))
    $harmlocs = @((Join-Path $managed 'UnityModManager\0Harmony.dll'),(Join-Path $managed '0Harmony.dll'))
    $umm = $ummlocs | Where-Object {Test-Path -LiteralPath $_ -PathType Leaf} | Select-Object -First 1
    $harm = $harmlocs | Where-Object {Test-Path -LiteralPath $_ -PathType Leaf} | Select-Object -First 1
    if (-not $umm) {$umm=Get-ChildItem -LiteralPath $managed -Recurse -Filter UnityModManager.dll -File | Select-Object -First 1 -ExpandProperty FullName}
    if (-not $harm) {$harm=Get-ChildItem -LiteralPath $managed -Recurse -Filter 0Harmony.dll -File | Select-Object -First 1 -ExpandProperty FullName}
    if(-not $umm -or -not $harm) {throw 'Unity Mod Manager and Harmony 2 are required.'}
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if(-not(Test-Path -LiteralPath $csc)){$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'}
    if(-not(Test-Path -LiteralPath $csc)) {throw 'Windows .NET Framework C# compiler missing.'}
    $refs = @('mscorlib.dll','System.dll','System.Core.dll','UnityEngine.dll','UnityEngine.CoreModule.dll','UnityEngine.IMGUIModule.dll')
    $argsList = @('/nologo','/noconfig','/nostdlib+','/target:library','/optimize+','/langversion:5')
    foreach ($r in $refs) {
        $p=Join-Path $managed $r
        if(-not(Test-Path -LiteralPath $p -PathType Leaf)){throw "Missing game dependency: $r"}
        $argsList += "/reference:$p"
    }
    $argsList += "/reference:game=$(Join-Path $managed 'Assembly-CSharp.dll')"
    $argsList += "/reference:$umm"
    $argsList += "/reference:$harm"
    $ns=Join-Path $managed 'netstandard.dll'
    if(-not(Test-Path -LiteralPath $ns -PathType Leaf)){$ns=Join-Path $managed 'Facades\netstandard.dll'}
    if(Test-Path -LiteralPath $ns -PathType Leaf){$argsList += "/reference:$ns"}
    # Build before touching the installed mod. Staging and backups live outside Mods.
    $stagingRoot=Full (Join-Path $root 'TI_UnifiedOptimizer_Staging')
    $backupRoot=Full (Join-Path $root 'TI_Mod_Backup')
    foreach($d in @($stagingRoot,$backupRoot)) {
        if(-not $d.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe staging/backup path.'}
        New-Item -ItemType Directory -Path $d -Force | Out-Null
        if((Get-Item -LiteralPath $d).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Refusing reparse-point directory: $d"}
    }
    $tag=(Get-Date -Format 'yyyyMMdd_HHmmss_fff')+'_'+[Guid]::NewGuid().ToString('N').Substring(0,8)
    $stage=Join-Path $stagingRoot ('TIUnifiedOptimizer_'+$tag)
    New-Item -ItemType Directory -Path $stage | Out-Null
    $dll=Join-Path $stage 'TIUnifiedOptimizer.dll'
    $argsList += "/out:$dll"
    foreach($n in @('Main.cs','Fleet.cs','Formation.cs','Invasion.cs','Diagnostics.cs','LowFrame.cs','Diplomacy.cs')) {$argsList += (Join-Path $src $n)}
    Write-Host "Game: $root"
    Write-Host "UMM: $umm"
    Write-Host "Harmony: $harm"
    $log=Join-Path $src 'build.log'
    & $csc @argsList 2>&1 | Tee-Object -FilePath $log
    if($LASTEXITCODE -ne 0 -or -not(Test-Path -LiteralPath $dll -PathType Leaf)){throw "Compilation failed. Send $log to ChatGPT. No existing mod was moved."}
    foreach($n in @('ModInfo.json','README_CN.txt','README_Fleet_CN.txt','README_Formation_CN.txt','README_Invasion_CN.txt','README_Diagnostics_CN.txt','README_Diplomacy_CN.txt','targets.txt','EXTERNAL_WATCHDOG.ps1','RUN_EXTERNAL_WATCHDOG.bat')) {
        Copy-Item -LiteralPath (Join-Path $src $n) -Destination $stage
    }
    $parent=Split-Path -Path $dest -Parent
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    # Verify existing directories are not junctions before moving anything.
    foreach($d in @((Join-Path $root 'Mods'),$parent)) {
        if((Get-Item -LiteralPath $d).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Refusing reparse-point directory: $d"}
    }
    # Inspect all old mod directories before moving any of them.
    $ids=@('TIUnifiedOptimizer','TIFleetValueApprox','TIFormationOptimizer','TIInvasionMCIndulgence','TISimCompanion')
    $moves=@()
    foreach($id in $ids){
        $old=Full (Join-Path $parent $id)
        if(-not $old.StartsWith($parent+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe old mod path.'}
        if(-not(Test-Path -LiteralPath $old)){continue}
        if(-not(Test-Path -LiteralPath $old -PathType Container)){throw "Not a directory: $old"}
        if((Get-Item -LiteralPath $old).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Refusing junction: $old"}
        $info=Join-Path $old 'ModInfo.json'
        if(-not(Test-Path -LiteralPath $info -PathType Leaf)){throw "Missing ModInfo for $old; move it manually after checking."}
        if((Get-Content -LiteralPath $info -Raw | ConvertFrom-Json).Id -ne $id){throw "Mod ID mismatch: $old"}
        $settings=@{}
        switch($id){
          'TIUnifiedOptimizer' {$settings=@{'modules.txt'='modules.txt';'fleet_config.txt'='fleet_config.txt';'preset.txt'='preset.txt';'options.txt'='options.txt';'lowframe_config.txt'='lowframe_config.txt';'diplomacy_config.txt'='diplomacy_config.txt';'invasion_config.txt'='invasion_config.txt'}}
          'TIFleetValueApprox' {$settings=@{'config.txt'='fleet_config.txt'}}
          'TIFormationOptimizer' {$settings=@{'preset.txt'='preset.txt';'options.txt'='options.txt'}}
          'TIInvasionMCIndulgence' {$settings=@{'config.txt'='invasion_config.txt'}}
        }
        foreach($key in $settings.Keys){
            $from=Join-Path $old $key; $to=Join-Path $stage $settings[$key]
            if((Test-Path -LiteralPath $from -PathType Leaf) -and -not(Test-Path -LiteralPath $to)){Copy-Item -LiteralPath $from -Destination $to}
        }
        $backup=Full (Join-Path $backupRoot ($id+'_before_'+$tag))
        if(-not $backup.StartsWith($backupRoot+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe backup destination.'}
        if(Test-Path -LiteralPath $backup){throw 'Backup already exists.'}
        $moves+=@([pscustomobject]@{From=$old;To=$backup})
    }
    $done=@()
    try{
        foreach($pair in $moves){
            Move-Item -LiteralPath $pair.From -Destination $pair.To
            $done+=@($pair)
            Write-Host "Old mod and its reports preserved in: $($pair.To)"
        }
        Move-Item -LiteralPath $stage -Destination $dest
    }catch{
        for($i=$done.Count-1;$i -ge 0;$i--){
            $pair=$done[$i]
            if((Test-Path -LiteralPath $pair.To) -and -not(Test-Path -LiteralPath $pair.From)){
                try{Move-Item -LiteralPath $pair.To -Destination $pair.From}catch{Write-Host "Rollback needs manual restoration: $($pair.To)"}
            }
        }
        throw
    }
    Write-Host "Installed: $dest"
    Write-Host 'Start game, open Ctrl+F10, expand TI Unified Optimizer.'
    exit 0
} catch {
    Write-Host ('ERROR: '+$_.Exception.Message) -ForegroundColor Red
    exit 1
}




