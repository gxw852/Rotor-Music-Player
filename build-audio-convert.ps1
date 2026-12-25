param([string]$OutputDirectory='dist\mp3')
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$cache='build\ffmpeg-deps'
$release='ffmpeg-9.1-essentials_build'
$url="https://www.gyan.dev/ffmpeg/builds/packages/$release.zip"
$hash='B9BBBB3ACECE000CBEEC994F856649354E52C773807841E78908374B24D658FD'
New-Item -ItemType Directory -Force $cache,$OutputDirectory | Out-Null
$archive=Join-Path $cache "$release.zip"
# 固定构建版本及发布方的 SHA256，避免自动更新引入未知依赖。
if (!(Test-Path -LiteralPath $archive)) {
    curl.exe -fL --retry 2 --connect-timeout 15 --max-time 600 -o "$archive.part" $url
    if ($LASTEXITCODE) { throw 'FFmpeg download failed' }
    if ((Get-FileHash -LiteralPath "$archive.part").Hash -ne $hash) { throw 'FFmpeg checksum mismatch' }
    Move-Item -LiteralPath "$archive.part" -Destination $archive
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $hash) { throw 'FFmpeg checksum mismatch' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $archive).Path)
try {
    $files=@{'bin/ffmpeg.exe'='ffmpeg.exe'; 'LICENSE'='FFmpeg-LICENSE.txt'; 'README.txt'='FFmpeg-README.txt'}
    foreach ($file in $files.GetEnumerator()) {
        $entry=$zip.GetEntry("$release/$($file.Key)")
        if (!$entry) { throw "Missing FFmpeg archive entry: $($file.Key)" }
        $target=Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path $file.Value
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target,$true)
    }
} finally { $zip.Dispose() }

@'
FFmpeg 9.1 essentials build by Gyan Doshi (GPLv3), invoked as a separate executable.
Binary and published checksum:
https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.1-essentials_build.zip
https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.1-essentials_build.zip.sha256
FFmpeg source revision: https://github.com/FFmpeg/FFmpeg/commit/74e4393595
Build information and component source links: https://www.gyan.dev/ffmpeg/builds/
See the accompanying FFmpeg-LICENSE.txt and FFmpeg-README.txt for build details.
'@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'FFmpeg-NOTICE.txt') -Encoding utf8
