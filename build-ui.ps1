param([string]$OutputPath='dist\Rotor.exe')
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force dist,build | Out-Null
$outputParent=Split-Path -Parent $OutputPath
if (!$outputParent) { $outputParent='.' }
$mp3Directory=Join-Path $outputParent 'mp3'
$engine=Join-Path $mp3Directory 'Transcribe.exe'
$audioSourceTime=(Get-Item -LiteralPath 'desktop\mp3\AudioInput.hpp','desktop\mp3\Transcribe.cpp' | Measure-Object LastWriteTime -Maximum).Maximum
$needed=@('Transcribe.exe','onnxruntime.dll','onnxruntime_providers_shared.dll','nmp.onnx',
    'basic-pitch-LICENSE.txt','ONNXRuntime-LICENSE.txt','ONNXRuntime-ThirdPartyNotices.txt')
$missing=$needed | Where-Object { !(Test-Path -LiteralPath (Join-Path $mp3Directory $_)) }
if ($missing -or $audioSourceTime -gt (Get-Item -LiteralPath $engine).LastWriteTime) {
    & .\build-mp3.ps1 -OutputDirectory $mp3Directory
}
# 如本机已缓存多乐器模型，则同时生成增强推理组件，基础模型仍用于补齐漏识别的乐句。
$multiEngine=Join-Path $mp3Directory 'TranscribeMulti.exe'
$multiModel=Join-Path $mp3Directory 'muscriptor-small-f16.gguf'
if ((Test-Path -LiteralPath 'build\muscriptor-deps\muscriptor-small-f16.gguf') -and
    (!(Test-Path -LiteralPath $multiEngine) -or !(Test-Path -LiteralPath $multiModel) -or
     $audioSourceTime -gt (Get-Item -LiteralPath $multiEngine).LastWriteTime)) {
    & .\build-muscriptor.ps1 -OutputDirectory $mp3Directory
}
$separator=Join-Path $mp3Directory 'Separate.exe'
$separationModel=Join-Path $mp3Directory 'htdemucs_6s_fp16weights.onnx'
$sepSourceTime=(Get-Item -LiteralPath 'desktop\mp3\AudioInput.hpp','desktop\mp3\Separate.cpp' | Measure-Object LastWriteTime -Maximum).Maximum
if ((Test-Path -LiteralPath 'build\demucs-deps\htdemucs_6s_fp16weights.onnx') -and
    (!(Test-Path -LiteralPath $separator) -or !(Test-Path -LiteralPath $separationModel) -or
     $sepSourceTime -gt (Get-Item -LiteralPath $separator).LastWriteTime)) {
    & .\build-demucs.ps1 -OutputDirectory $mp3Directory
}
$converterNeeded=@('ffmpeg.exe','FFmpeg-LICENSE.txt','FFmpeg-README.txt','FFmpeg-NOTICE.txt') |
    Where-Object { !(Test-Path -LiteralPath (Join-Path $mp3Directory $_)) }
if ($converterNeeded) {
    & .\build-audio-convert.ps1 -OutputDirectory $mp3Directory
}
$csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /platform:anycpu /codepage:65001 /optimize+ /warnaserror /win32icon:desktop\Rotor.ico /win32manifest:desktop\Rotor.manifest "/out:$OutputPath" /r:System.Windows.Forms.dll /r:System.Drawing.dll desktop\*.cs
if($LASTEXITCODE -ne 0){throw 'Desktop compilation failed'}
Get-Item -LiteralPath $OutputPath | Select-Object Name,Length
