param([string]$OutputDirectory='dist\mp3')
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$cache='build\muscriptor-deps'
New-Item -ItemType Directory -Force $cache,$OutputDirectory | Out-Null

# 固定多乐器推理源码版本和模型 SHA256。缓存齐全时整个构建过程可离线完成。
$muscriptorCommit='6edb16425d1d6b4c2a13f062659777066a2424c9'
$ggmlCommit='b01bbb837ebb3a211e133566324fa7631ee723de'
$modelHash='925F55AF65A20EBC4F8B45CEAF095A12B72493D436CB112623CD0041A1AF23D4'
$model=Join-Path $cache 'muscriptor-small-f16.gguf'
function Get-Dependency([string]$path,[string]$url) {
    if (!(Test-Path -LiteralPath $path)) {
        curl.exe -fL --connect-timeout 15 --max-time 600 --retry 2 -o "$path.part" $url
        if ($LASTEXITCODE) { throw "下载失败：$path" }
        Move-Item -LiteralPath "$path.part" -Destination $path
    }
}
Get-Dependency $model 'https://huggingface.co/DamRsn/muscriptor-gguf/resolve/main/v1/muscriptor-small-f16.gguf'
if ((Get-FileHash -LiteralPath $model).Hash -ne $modelHash) { throw 'MuScriptor 模型 SHA256 校验失败' }
Get-Dependency (Join-Path $cache 'LICENSE') 'https://huggingface.co/DamRsn/muscriptor-gguf/resolve/main/LICENSE'
Get-Dependency (Join-Path $cache 'NOTICE.md') 'https://huggingface.co/DamRsn/muscriptor-gguf/resolve/main/NOTICE.md'
$sourceZip=Join-Path $cache 'muscriptor.zip'
$ggmlZip=Join-Path $cache 'ggml-complete.zip'
Get-Dependency $sourceZip "https://codeload.github.com/DamRsn/muscriptor.cpp/zip/$muscriptorCommit"
Get-Dependency $ggmlZip "https://codeload.github.com/DamRsn/ggml/zip/$ggmlCommit"

function Expand-PinnedSource([string]$path,[string]$commit) {
    # GitHub 源码 ZIP 的归档注释包含完整提交 ID，避免不知情地构建更新后的主分支。
    $bytes=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $path))
    if ([Text.Encoding]::ASCII.GetString($bytes,$bytes.Length-40,40) -ne $commit) { throw "源码版本不匹配：$path" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $path))
    try { $root=($zip.Entries[0].FullName -split '/')[0] } finally { $zip.Dispose() }
    $folder=Join-Path $cache $root
    if (!(Test-Path -LiteralPath $folder)) { Expand-Archive -LiteralPath $path -DestinationPath $cache -Force }
    return (Resolve-Path -LiteralPath $folder).Path
}
$source=Expand-PinnedSource $sourceZip $muscriptorCommit
$ggml=Expand-PinnedSource $ggmlZip $ggmlCommit
& cmake -S desktop/mp3 -B build/muscriptor-build -G Ninja '-DCMAKE_BUILD_TYPE=Release' "-DMUSCRIPTOR_SOURCE=$source" "-DFETCHCONTENT_SOURCE_DIR_GGML=$ggml" '-DCMAKE_C_COMPILER=gcc' '-DCMAKE_CXX_COMPILER=g++' '-DMUSCRIPTOR_NATIVE=ON'
if ($LASTEXITCODE) { throw 'MuScriptor 配置失败' }
& cmake --build build/muscriptor-build --parallel 6 --target TranscribeMulti
if ($LASTEXITCODE) { throw 'MuScriptor 编译失败' }
Copy-Item -LiteralPath 'build\muscriptor-build\TranscribeMulti.exe',$model -Destination $OutputDirectory -Force
Copy-Item -LiteralPath (Join-Path $cache 'LICENSE') -Destination (Join-Path $OutputDirectory 'MuScriptor-model-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $cache 'NOTICE.md') -Destination (Join-Path $OutputDirectory 'MuScriptor-model-NOTICE.md') -Force
Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination (Join-Path $OutputDirectory 'muscriptor.cpp-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $ggml 'LICENSE') -Destination (Join-Path $OutputDirectory 'ggml-LICENSE.txt') -Force
$pffft=Get-Content -LiteralPath (Join-Path $source 'cpp\third_party\pffft\pffft.c') -Raw
$license=$pffft.Substring(0,$pffft.IndexOf('*/')+2)
Set-Content -LiteralPath (Join-Path $OutputDirectory 'pffft-LICENSE.txt') -Value $license -Encoding utf8
