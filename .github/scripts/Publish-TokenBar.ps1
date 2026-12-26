param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../..'
$publish = Join-Path $root 'bin/publish'
$dist = Join-Path $root 'bin/release'
$exe = Join-Path $publish 'TokenBar.exe'
$guide = Join-Path $publish 'Guia-TokenBar-New-Relic.html'
$archive = Join-Path $dist 'TokenBar-win-x64.zip'

dotnet publish (Join-Path $root 'src/TokenBar.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=None `
    "-p:Version=$Version" "-p:InformationalVersion=$Version" -p:IncludeSourceRevisionInInformationalVersion=false `
    -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Falha na publicação do TokenBar.' }

if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -ne $Version) {
    throw "A versão do executável difere de $Version."
}
if ((Get-FileHash $guide).Hash -ne (Get-FileHash (Join-Path $root 'Guia-TokenBar-New-Relic.html')).Hash) {
    throw 'O guia do New Relic diverge do original.'
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null
Compress-Archive -LiteralPath $exe, $guide -DestinationPath $archive -Force
$checksum = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$archive.sha256" -Value "$checksum  TokenBar-win-x64.zip" -Encoding ascii
