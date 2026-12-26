$ErrorActionPreference = 'Stop'

$tags = git tag --list 'v*' --merged HEAD --sort=-version:refname
if ($LASTEXITCODE -ne 0) { throw 'Não foi possível consultar as tags.' }
$last = $tags | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } | Select-Object -First 1
if (!$last) {
    $project = [xml](Get-Content -Raw (Join-Path $PSScriptRoot '../../src/TokenBar.csproj'))
    return $project.Project.PropertyGroup.Version
}

$version = [version]$last.Substring(1)
$commits = git log --format=%B "$last..HEAD"
if ($LASTEXITCODE -ne 0) { throw 'Não foi possível consultar os commits.' }
if (!$commits) { return $version.ToString() }

if ($commits -match '^[a-z]+(\([^)]*\))?!:|^BREAKING[ -]CHANGE:') {
    return "$($version.Major + 1).0.0"
}
if ($commits -match '^feat(\([^)]*\))?:') {
    return "$($version.Major).$($version.Minor + 1).0"
}
return "$($version.Major).$($version.Minor).$($version.Build + 1)"
