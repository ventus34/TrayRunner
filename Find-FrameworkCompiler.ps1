$ErrorActionPreference = 'Stop'

$frameworkRoot = Join-Path $env:SystemRoot 'Microsoft.NET'
foreach ($framework in @('Framework64', 'Framework')) {
    $directory = Join-Path $frameworkRoot $framework
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        continue
    }

    $versions = Get-ChildItem -LiteralPath $directory -Directory | Where-Object {
        $_.Name -match '^v\d+(\.\d+)+$' -and ([version]$_.Name.Substring(1)).Major -ge 4
    } | Sort-Object -Property { [version]$_.Name.Substring(1) } -Descending

    foreach ($version in $versions) {
        $compiler = Join-Path $version.FullName 'csc.exe'
        if (Test-Path -LiteralPath $compiler -PathType Leaf) {
            return $compiler
        }
    }
}

throw 'A compatible .NET Framework 4.x or newer C# compiler (csc.exe) was not found. Make sure .NET Framework is enabled on Windows.'
