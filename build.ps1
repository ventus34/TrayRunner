param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'TrayRunner.exe')
)

$ErrorActionPreference = 'Stop'
$compiler = & (Join-Path $PSScriptRoot 'Find-FrameworkCompiler.ps1')

$source = Join-Path $PSScriptRoot 'TrayRunner.cs'
$localization = Join-Path $PSScriptRoot 'Language.cs'
$editorSource = Join-Path $PSScriptRoot 'SequenceEditor.cs'
$icon = Join-Path $PSScriptRoot 'assets\icon.ico'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$outputDirectory = Split-Path -Parent $output
$editor = Join-Path $outputDirectory 'SequenceEditor.exe'
if ($output -ieq $editor) {
    throw 'OutputPath cannot use the Sequence Editor executable name.'
}
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$compilerOptions = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001', '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll', '/reference:System.Web.Extensions.dll', '/reference:System.Runtime.Serialization.dll', "/win32icon:$icon")
& $compiler @compilerOptions "/out:$output" $source $localization
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

& $compiler @compilerOptions /main:SequenceEditorProgram "/out:$editor" $source $localization $editorSource
if ($LASTEXITCODE -ne 0) {
    throw "Sequence Editor build failed with exit code $LASTEXITCODE."
}

$example = Join-Path $outputDirectory 'sequences.example.json'
if (-not (Test-Path -LiteralPath $example)) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'sequences.example.json') -Destination $example
}
$config = Join-Path $outputDirectory 'sequences.json'
if (-not (Test-Path -LiteralPath $config)) {
    Copy-Item -LiteralPath $example -Destination $config
}
