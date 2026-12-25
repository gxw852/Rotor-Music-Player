param([switch]$SkipDesktopBuild)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
if(!$SkipDesktopBuild){ & .\build-ui.ps1 }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -DPLAYER_ENHANCED -DPLAYER_HIGH_GAIN -DPLAYER_HIGH_GAIN_HALF -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/voltage-warning.c -o build/voltage-warning.exe
if ($LASTEXITCODE) { throw 'Voltage warning build failed' }
& .\build\voltage-warning.exe
if ($LASTEXITCODE) { throw 'Voltage warning test failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Ifirmware/Core tests/sim.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/sim.exe
if ($LASTEXITCODE) { throw 'Simulator build failed' }
& .\build\sim.exe
if ($LASTEXITCODE) { throw 'Simulator tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/wave.c -o build/wave.exe
if ($LASTEXITCODE) { throw 'Waveform test build failed' }
& .\build\wave.exe
if ($LASTEXITCODE) { throw 'Waveform tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/birthday.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/birthday.exe
if ($LASTEXITCODE) { throw 'Birthday test build failed' }
& .\build\birthday.exe
if ($LASTEXITCODE) { throw 'Birthday tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -DPLAYER_BIRTHDAY_TRIAL -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/birthday.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/birthday-trial.exe
if ($LASTEXITCODE) { throw 'Birthday trial build failed' }
& .\build\birthday-trial.exe
if ($LASTEXITCODE) { throw 'Birthday trial tests failed' }
if ((Get-FileHash build/player-ac.raw).Hash -ne (Get-FileHash build/trial-ac.raw).Hash) {
    throw 'Player and BirthdayTrial differ at volume 50'
}
Write-Output 'PASS Player vs BirthdayTrial: 438400 A/C sample pairs match at volume 50'
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -DPLAYER_ENHANCED -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/enhanced.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/enhanced.exe
if ($LASTEXITCODE) { throw 'Enhanced simulator build failed' }
& .\build\enhanced.exe
if ($LASTEXITCODE) { throw 'Enhanced tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -DPLAYER_ENHANCED -DPLAYER_ENHANCED_TRIAL -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/enhanced.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/enhanced-trial.exe
if ($LASTEXITCODE) { throw 'Enhanced trial simulator build failed' }
& .\build\enhanced-trial.exe
if ($LASTEXITCODE) { throw 'Enhanced trial tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -DPLAYER_ENHANCED -DPLAYER_HIGH_GAIN -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/high_gain.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/high-gain.exe
if ($LASTEXITCODE) { throw 'High gain simulator build failed' }
& .\build\high-gain.exe
if ($LASTEXITCODE) { throw 'High gain tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -DPLAYER_ENHANCED -DPLAYER_HIGH_GAIN -Ifirmware/Core tests/sim.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/high-gain-sim.exe
if ($LASTEXITCODE) { throw 'High gain storage simulator build failed' }
& .\build\high-gain-sim.exe
if ($LASTEXITCODE) { throw 'High gain storage tests failed' }
foreach($target in @('enhanced','high-gain')) {
    $defines=@('-DPLAYER_ENHANCED')
    if($target -eq 'high-gain'){ $defines+= '-DPLAYER_HIGH_GAIN' }
    & gcc @defines -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/gain_equivalence.c -o "build/gain-equivalence-$target.exe"
    if ($LASTEXITCODE) { throw 'Gain equivalence test build failed' }
    & ".\build\gain-equivalence-$target.exe" "build/gain-equivalence-$target.raw"
    if ($LASTEXITCODE) { throw 'Gain equivalence test failed' }
}
if ((Get-FileHash 'build/gain-equivalence-enhanced.raw').Hash -ne (Get-FileHash 'build/gain-equivalence-high-gain.raw').Hash) { throw 'New 20 does not match old 100' }
Write-Output 'PASS 20 vs 100: old and new A/C traces identical'
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -DPLAYER_ENHANCED -DPLAYER_HIGH_GAIN -DPLAYER_HIGH_GAIN_HALF -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/high_gain.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/high-gain-half.exe
if ($LASTEXITCODE) { throw 'Half range simulator build failed' }
& .\build\high-gain-half.exe
if ($LASTEXITCODE) { throw 'Half range tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -DPLAYER_ENHANCED -DPLAYER_HIGH_GAIN -DPLAYER_HIGH_GAIN_HALF -Ifirmware/Core tests/sim.c firmware/Protocol/wire.c firmware/Storage/storage.c firmware/Music/player.c -o build/high-gain-half-sim.exe
if ($LASTEXITCODE) { throw 'Half range storage simulator build failed' }
& .\build\high-gain-half-sim.exe
if ($LASTEXITCODE) { throw 'Half range storage tests failed' }
& gcc -std=c11 -Wall -Wextra -Werror -O2 -Wno-int-to-pointer-cast -DPLAYER_ENHANCED -DPLAYER_HIGH_GAIN -DPLAYER_HIGH_GAIN_HALF -Ifirmware/Core -Ifirmware/Drivers/CMSIS tests/gain_equivalence.c -o build/gain-equivalence-half.exe
if ($LASTEXITCODE) { throw 'Half range trace build failed' }
foreach($level in @(25,50)) {
    & .\build\gain-equivalence-high-gain.exe "build/full-$level.raw" $level
    if ($LASTEXITCODE) { throw 'Full range trace failed' }
    & .\build\gain-equivalence-half.exe "build/half-$level.raw" ($level * 2)
    if ($LASTEXITCODE) { throw 'Half range trace failed' }
    if ((Get-FileHash "build/full-$level.raw").Hash -ne (Get-FileHash "build/half-$level.raw").Hash) { throw 'Half range waveform mismatch' }
}
Write-Output 'PASS half range: new 50 = current 25, new 100 = current 50'
$csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& g++ -std=gnu++17 -O2 -static -municode tests/mp3_fixture.cpp -o build/mp3-fixture.exe -lmfreadwrite -lmfplat -lmfuuid -lole32 -luuid
if($LASTEXITCODE){throw 'MP3 fixture build failed'}
& .\build\mp3-fixture.exe
if($LASTEXITCODE){throw 'MP3 fixture generation failed'}
& $csc /nologo /target:exe /codepage:65001 /win32icon:desktop\Rotor.ico /win32manifest:desktop\Rotor.manifest /out:build\Checks.exe /main:Checks /r:System.Windows.Forms.dll /r:System.Drawing.dll desktop\*.cs tests\*.cs
if($LASTEXITCODE){throw 'Test build failed'}
& .\build\Checks.exe
if($LASTEXITCODE){throw 'Tests failed'}
