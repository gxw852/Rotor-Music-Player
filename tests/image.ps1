# 检查烧录镜像和引导向量，不需要烧录器或实物。
param([ValidateSet('Player','SelfTest','ToneTest','LevelTest','BoostTest','BirthdayTrial','PlayerEnhanced','PlayerEnhancedTrial','EnhancedToneTest','PlayerHighGain','PlayerHighGainHalf')][string]$Target='Player')
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$bin=[IO.File]::ReadAllBytes((Resolve-Path "dist/$Target.bin"))
if ($bin.Length -gt 0x5000 -or $bin.Length -lt 236) {throw 'Flash image size'}
$base=0
$addr=0x08000000
$end=$false
foreach($line in Get-Content "dist/$Target.hex") {
    if($end -or $line -notmatch '^:([A-Fa-f0-9]{2})+$'){throw 'Intel HEX format'}
    $raw=[byte[]]@(for($j=1;$j -lt $line.Length;$j+=2){[Convert]::ToByte($line.Substring($j,2),16)})
    if($raw.Count -ne 5+$raw[0] -or ((($raw|Measure-Object -Sum).Sum) % 256) -ne 0){throw 'HEX checksum error'}
    switch($raw[3]){
        4 {$base=65536*(256*[int]$raw[4]+$raw[5])}
        0 {
            if($base+256*[int]$raw[1]+$raw[2] -ne $addr){throw 'Unexpected address'}
            for($k=0;$k -lt $raw[0];$k++){
                if($raw[4+$k] -ne $bin[$addr-0x08000000]){throw "Data mismatch $addr"}
                $addr++
            }
        }
        5 {if([Convert]::ToUInt32($line.Substring(9,8),16) -ne [BitConverter]::ToUInt32($bin,4)){throw 'Entry mismatch'}}
        1 {$end=$true}
        default {throw 'Unsupported HEX record'}
    }
}
if(!$end -or $addr-0x08000000 -ne $bin.Length){throw 'HEX incomplete'}
$sp=[BitConverter]::ToUInt32($bin,0)
if($sp -le 0x20000000 -or $sp -gt 0x20002800 -or $sp%8){throw 'MSP invalid'}
$items=@(1,3,15,23,45,53)
$vectors=@(foreach($i in $items){
    $v=[BitConverter]::ToUInt32($bin,$i*4)
    if($v%2 -ne 1 -or $v -lt 0x080000ec -or $v -ge $addr){throw "Vector $i invalid"}
    $v
})
if(($vectors|Sort-Object -Unique).Count -ne $items.Count){throw 'Unexpected default handler'}
Write-Output "PASS HEX checksums, BIN equality, image boundaries, MSP, Reset/HardFault/SysTick/EXTI1/TIM3/USART1 vectors ($($bin.Length) bytes)"
if($Target -eq 'Player' -and (Test-Path firmware/MDK-ARM/Objects/Player.hex)){
    if((Get-FileHash dist/Player.hex).Hash -ne (Get-FileHash firmware/MDK-ARM/Objects/Player.hex).Hash){throw 'Rebuild both CLI and Keil targets'}
    Write-Output 'PASS Keil and command line HEX files match'
}
