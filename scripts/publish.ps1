[CmdletBinding()]
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $root 'dist'
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$cache = Join-Path $root '.build'
$model = Join-Path $cache 'ggml-base-q5_1.bin'
$checksum = '422F1AE452ADE6F30A004D7E5C6A43195E4433BC370BF23FAC9CC591F01A8898'
$url = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/f281eb45af861ab5e5297d23694b7d46e090c02c/ggml-base-q5_1.bin'

New-Item -ItemType Directory -Path $cache -Force | Out-Null
if (!(Test-Path -LiteralPath $model -PathType Leaf) -or (Get-FileHash -LiteralPath $model -Algorithm SHA256).Hash -ne $checksum) {
    $download = $model + '.' + [Guid]::NewGuid().ToString('N') + '.part'
    try {
        Invoke-WebRequest -Uri $url -OutFile $download
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $checksum) {
            throw 'O arquivo do modelo Whisper não corresponde ao SHA-256 esperado.'
        }
        Move-Item -LiteralPath $download -Destination $model -Force
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
}

$project = Join-Path $root 'Steve.csproj'
$publishArgs = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:IncludeAllContentForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=None', "-p:SteveSpeechModel=$model", '-o', $OutputDirectory
)
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "A compilação da Steve falhou (código $LASTEXITCODE)." }

$exe = Join-Path $OutputDirectory 'Steve.exe'
$sha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
"$sha  Steve.exe" | Set-Content -LiteralPath (Join-Path $OutputDirectory 'Steve.exe.sha256') -Encoding ASCII

$assets = Get-Content -LiteralPath (Join-Path $root 'obj/project.assets.json') -Raw | ConvertFrom-Json
$runtime = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
    Where-Object name -eq 'Microsoft.NETCore.App.Runtime.win-x64' | Select-Object -First 1
$version = $runtime.version.TrimStart('[').Split(',')[0].Trim()
$runtimeNotices = Join-Path $assets.project.restore.packagesPath "microsoft.netcore.app.runtime.win-x64/$version/THIRD-PARTY-NOTICES.TXT"
$notices = @(Get-Content -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Raw)
$notices += Get-Content -LiteralPath $runtimeNotices -Raw
$notices -join ([Environment]::NewLine * 2) |
    Set-Content -LiteralPath (Join-Path $OutputDirectory 'Steve.ThirdPartyNotices.txt') -Encoding UTF8
Write-Output $exe
