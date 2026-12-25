param([string]$OutputDirectory='dist\mp3')
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$cache='build\mp3-deps'
New-Item -ItemType Directory -Force $cache,$OutputDirectory | Out-Null

# 固定模型、运行库版本及哈希。只有构建时需要获取依赖，部署后的播放器不联网。
$packages=@(
    @{File='nmp.onnx'; Url='https://raw.githubusercontent.com/spotify/basic-pitch/main/basic_pitch/saved_models/icassp_2022/nmp.onnx'; Hash='2C3C1D144BFA61AD236E92E169C13535C880469A12A047D4E73451F2C059A0EC'},
    @{File='onnxruntime.zip'; Url='https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.20.1/microsoft.ml.onnxruntime.1.20.1.nupkg'; Hash='9C32108E9A1C78B090A95C2A219F244DD5F067D4CAF68FB0F967103F3F20839C'},
    @{File='basic-pitch-LICENSE.txt'; Url='https://raw.githubusercontent.com/spotify/basic-pitch/main/LICENSE'; Hash='929C910BAE2152FA87199A5D0660E09263419B7EEE6D4B301D05EE2AAF211C37'}
)
foreach ($package in $packages) {
    $path=Join-Path $cache $package.File
    if (!(Test-Path -LiteralPath $path)) {
        curl.exe -fL --retry 2 --connect-timeout 15 --max-time 180 -o "$path.part" $package.Url
        if ($LASTEXITCODE) { throw "下载失败：$($package.File)" }
        if ((Get-FileHash -LiteralPath "$path.part").Hash -ne $package.Hash) { throw "依赖哈希不一致：$($package.File)" }
        Move-Item -LiteralPath "$path.part" -Destination $path
    }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $package.Hash) { throw "依赖哈希不一致：$($package.File)" }
}

# 只提取 Windows x64 CPU 版运行库及编译头文件，避免将其他平台运行库复制到发布目录。
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$headers=Join-Path $cache 'include'
New-Item -ItemType Directory -Force $headers | Out-Null
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path (Join-Path $cache 'onnxruntime.zip')))
try {
    foreach($entry in $zip.Entries) {
        if($entry.FullName -like 'build/native/include/*.h') {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path (Resolve-Path $headers) $entry.Name),$true)
        }
    }
    $items=@{
        'runtimes/win-x64/native/onnxruntime.dll'='onnxruntime.dll'
        'runtimes/win-x64/native/onnxruntime_providers_shared.dll'='onnxruntime_providers_shared.dll'
        'LICENSE'='ONNXRuntime-LICENSE.txt'
        'ThirdPartyNotices.txt'='ONNXRuntime-ThirdPartyNotices.txt'
    }
    foreach($item in $items.GetEnumerator()) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($item.Key),(Join-Path (Resolve-Path $OutputDirectory) $item.Value),$true)
    }
} finally { $zip.Dispose() }
Copy-Item -LiteralPath (Join-Path $cache 'nmp.onnx'),(Join-Path $cache 'basic-pitch-LICENSE.txt') -Destination $OutputDirectory -Force
& g++ -std=gnu++17 -O2 -static -municode -I $headers desktop/mp3/Transcribe.cpp -o (Join-Path $OutputDirectory 'Transcribe.exe') -lmfreadwrite -lmfplat -lmfuuid -lole32 -luuid
if ($LASTEXITCODE) { throw 'MP3 转录模块编译失败' }
Get-Item -LiteralPath (Join-Path $OutputDirectory 'Transcribe.exe') | Select-Object Name,Length
