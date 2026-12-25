param([string]$OutputDirectory='dist\mp3')
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$cache='build\demucs-deps'
New-Item -ItemType Directory -Force $cache,$OutputDirectory | Out-Null
$model=Join-Path $cache 'htdemucs_6s_fp16weights.onnx'
$hash='7CE55792E2231C93FBF92DE95F5FD5B3A5E6C89F7DB690DFD693E8F1DCE56869'
# StemSplit 的 Demucs 六声部 ONNX 转换版，使用公开 SHA256 验证权重。
if (!(Test-Path -LiteralPath $model)) {
    curl.exe -fL --retry 2 --connect-timeout 15 --max-time 600 -o "$model.part" 'https://huggingface.co/StemSplitio/htdemucs-6s-onnx/resolve/main/htdemucs_6s_fp16weights.onnx'
    if ($LASTEXITCODE) { throw 'Demucs 模型下载失败' }
    if ((Get-FileHash -LiteralPath "$model.part").Hash -ne $hash) { throw 'Demucs 模型校验失败' }
    Move-Item -LiteralPath "$model.part" -Destination $model
}
if ((Get-FileHash -LiteralPath $model).Hash -ne $hash) { throw 'Demucs 模型校验失败' }
$license=Join-Path $cache 'LICENSE'
if (!(Test-Path -LiteralPath $license)) {
    curl.exe -fL --retry 2 --connect-timeout 15 --max-time 60 -o $license 'https://raw.githubusercontent.com/facebookresearch/demucs/main/LICENSE'
    if ($LASTEXITCODE) { throw 'Demucs 许可下载失败' }
}
if (!(Test-Path -LiteralPath 'build\mp3-deps\include\onnxruntime_cxx_api.h') -or
    !(Test-Path -LiteralPath (Join-Path $OutputDirectory 'onnxruntime.dll'))) {
    & .\build-mp3.ps1 -OutputDirectory $OutputDirectory
}
& g++ -std=gnu++17 -O2 -static -municode -I build/mp3-deps/include desktop/mp3/Separate.cpp -o (Join-Path $OutputDirectory 'Separate.exe') -lmfreadwrite -lmfplat -lmfuuid -lole32 -luuid
if ($LASTEXITCODE) { throw 'Demucs 分轨程序编译失败' }
Copy-Item -LiteralPath $model -Destination $OutputDirectory -Force
Copy-Item -LiteralPath $license -Destination (Join-Path $OutputDirectory 'Demucs-LICENSE.txt') -Force
@'
HT-Demucs six-source model: Meta Platforms, Inc. and affiliates (MIT).
https://github.com/facebookresearch/demucs
ONNX conversion: StemSplit, htdemucs_6s_fp16weights.onnx (MIT).
https://huggingface.co/StemSplitio/htdemucs-6s-onnx
SHA256: 7ce55792e2231c93fbf92de95f5fd5b3a5e6c89f7db690dfd693e8f1dce56869
'@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'Demucs-NOTICE.txt') -Encoding utf8
