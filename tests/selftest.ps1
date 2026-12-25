# 仅在电脑模拟寄存器，不打开串口或下载器。需要先用 build-fw.ps1 -SelfTest 编译。
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
New-Item -ItemType Directory -Force build/SelfTest | Out-Null
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -Ifirmware/Core -Ifirmware/Drivers/CMSIS -DPLAYER_SELFTEST tests/wave.c -o build/SelfTest/wave.exe
if ($LASTEXITCODE) { throw 'SelfTest simulation build failed' }
& .\build\SelfTest\wave.exe
if ($LASTEXITCODE) { throw 'SelfTest simulation failed' }
& .\tests\image.ps1 -Target SelfTest
$keil='firmware/MDK-ARM/SelfTestObjects/SelfTest.hex'
if(Test-Path $keil) {
    if((Get-FileHash dist/SelfTest.hex).Hash -ne (Get-FileHash $keil).Hash){throw 'SelfTest HEX mismatch'}
    Write-Output 'PASS Keil SelfTest matches dist/SelfTest.hex'
}
