param([string]$ToolRoot="D:\Keil\ARM\ARMCLANG\bin", [switch]$SelfTest, [switch]$ToneTest, [switch]$LevelTest, [switch]$BoostTest, [switch]$BirthdayTrial, [switch]$Enhanced, [switch]$EnhancedTrial, [switch]$EnhancedToneTest, [switch]$HighGain, [switch]$HighGainHalf)
$ErrorActionPreference="Stop"
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force build,dist | Out-Null
function Invoke-Compiler([string]$Tool,[string[]]$Options) {
    & (Join-Path $ToolRoot "$Tool.exe") @Options
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed: $LASTEXITCODE" }
}
$target="Player"
$defines=@()
$dir="build"
if (@($SelfTest,$ToneTest,$LevelTest,$BoostTest,$BirthdayTrial,$Enhanced,$EnhancedTrial,$EnhancedToneTest,$HighGain,$HighGainHalf | Where-Object { $_.IsPresent }).Count -gt 1) { throw 'Choose only one target' }
if ($HighGainHalf) {
    $target="PlayerHighGainHalf"
    $defines=@("-DPLAYER_ENHANCED","-DPLAYER_HIGH_GAIN","-DPLAYER_HIGH_GAIN_HALF")
} elseif ($HighGain) {
    $target="PlayerHighGain"
    $defines=@("-DPLAYER_ENHANCED","-DPLAYER_HIGH_GAIN")
} elseif ($Enhanced) {
    $target="PlayerEnhanced"
    $defines=@("-DPLAYER_ENHANCED")
} elseif ($EnhancedTrial) {
    $target="PlayerEnhancedTrial"
    $defines=@("-DPLAYER_ENHANCED","-DPLAYER_ENHANCED_TRIAL")
} elseif ($EnhancedToneTest) {
    $target="EnhancedToneTest"
    $defines=@("-DPLAYER_TONETEST","-DPLAYER_ENHANCED_TONETEST")
} elseif ($BirthdayTrial) {
    $target="BirthdayTrial"
    $defines=@("-DPLAYER_BIRTHDAY_TRIAL")
} elseif ($SelfTest) {
    $target="SelfTest"
    $defines=@("-DPLAYER_SELFTEST")
} elseif ($ToneTest) {
    $target="ToneTest"
    $defines=@("-DPLAYER_TONETEST")
} elseif ($LevelTest) {
    $target="LevelTest"
    $defines=@("-DPLAYER_TONETEST","-DPLAYER_LEVELTEST")
} elseif ($BoostTest) {
    $target="BoostTest"
    $defines=@("-DPLAYER_TONETEST","-DPLAYER_BOOSTTEST")
}
if ($target -ne "Player") { $dir="build/$target" }
New-Item -ItemType Directory -Force $dir | Out-Null
$objs=@("$dir/startup.o")
$sources=@("Drivers/board")
if ($target -in 'Player','SelfTest','BirthdayTrial','PlayerEnhanced','PlayerEnhancedTrial','PlayerHighGain','PlayerHighGainHalf') { $sources+=@("Storage/storage","Music/player","Protocol/wire") }
foreach($file in $sources){
    $out="$dir/"+[IO.Path]::GetFileName($file)+".o"
    Invoke-Compiler armclang ($defines+@("--target=arm-arm-none-eabi","-mcpu=cortex-m3","-mthumb","-std=c11","-Oz","-g","-Wall","-Wextra","-Werror","-ffunction-sections","-DSTM32F103x6","-D__MICROLIB","-Ifirmware/Core","-Ifirmware/Drivers/CMSIS","-c","firmware/$file.c","-o",$out))
    $objs+=$out
}
Invoke-Compiler armasm @("--cpu=Cortex-M3","--pd","__MICROLIB SETA 1","-o","$dir/startup.o","firmware/Drivers/CMSIS/startup_stm32f103x6.s")
Invoke-Compiler armlink ($objs+@("--cpu=Cortex-M3","--library_type=microlib","--scatter=firmware/MDK-ARM/Player.sct","--entry=Reset_Handler","--map","--symbols","--list=$dir/$target.map","--info=sizes","-o","$dir/$target.axf"))
Invoke-Compiler fromelf @("--bin","--output=dist/$target.bin","$dir/$target.axf")
Invoke-Compiler fromelf @("--i32combined","--output=dist/$target.hex","$dir/$target.axf")
Get-Item "dist/$target.*" | Select-Object Name,Length
