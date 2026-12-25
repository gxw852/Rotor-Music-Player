# 只验证电脑上的寄存器模型和编译结果，不连接或烧录设备。
param([switch]$LevelTest, [switch]$BoostTest, [switch]$EnhancedToneTest)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$target='ToneTest'
$defines=@()
if (@($LevelTest,$BoostTest,$EnhancedToneTest | Where-Object { $_.IsPresent }).Count -gt 1) { throw 'Choose only one test target' }
if ($EnhancedToneTest) {
    $target='EnhancedToneTest'
    $defines=@('-DPLAYER_ENHANCED_TONETEST')
} elseif ($BoostTest) {
    $target='BoostTest'
    $defines=@('-DPLAYER_BOOSTTEST')
} elseif ($LevelTest) {
    $target='LevelTest'
    $defines=@('-DPLAYER_LEVELTEST')
}
New-Item -ItemType Directory -Force "build/$target" | Out-Null
& gcc @defines -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/tone.c -o "build/$target/tone.exe"
if ($LASTEXITCODE) { throw "$target simulator build failed" }
& ".\build\$target\tone.exe"
if ($LASTEXITCODE) { throw "$target simulation failed" }
& .\tests\image.ps1 -Target $target
$keil="firmware/MDK-ARM/${target}Objects/$target.hex"
if(Test-Path $keil) {
    if((Get-FileHash "dist/$target.hex").Hash -ne (Get-FileHash $keil).Hash){throw "$target HEX mismatch"}
    Write-Output "PASS Keil $target matches dist/$target.hex"
}
