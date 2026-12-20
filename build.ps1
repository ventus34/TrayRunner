param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'TrayRunner.exe')
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The .NET Framework compiler was not found.'
}

$source = Join-Path $PSScriptRoot 'TrayRunner.cs'
$localization = Join-Path $PSScriptRoot 'Language.cs'
$icon = Join-Path $PSScriptRoot 'assets\icon.ico'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$outputDirectory = Split-Path -Parent $output
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll "/win32icon:$icon" "/out:$output" $source $localization
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

$example = Join-Path $outputDirectory 'sequences.example.json'
if (-not (Test-Path -LiteralPath $example)) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'sequences.example.json') -Destination $example
}
$config = Join-Path $outputDirectory 'sequences.json'
if (-not (Test-Path -LiteralPath $config)) {
    Copy-Item -LiteralPath $example -Destination $config
}
