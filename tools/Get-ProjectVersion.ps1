param([string]$Version, [ValidateSet('Ocr','Vision')][string]$InputMode = 'Ocr')
$ErrorActionPreference = 'Stop'
if (!$Version) {
    [xml]$projectVersion = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Version.props') -Raw
    $Version = $projectVersion.SelectSingleNode('/Project/PropertyGroup/Version[not(@Condition)]').InnerText
}
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?$') {
    throw '版本号应由三个数字段组成，可附加预发布名称。'
}
return $Version
