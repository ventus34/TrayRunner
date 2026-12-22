$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $PSScriptRoot
$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$testDir = Join-Path $tempRoot ('TrayRunner_test_%TRAY_RUNNER_TEST_VAR% with spaces_' + [guid]::NewGuid().ToString('N'))
$testDir = [System.IO.Path]::GetFullPath($testDir)
if (-not $testDir.StartsWith($tempRoot, [System.StringComparison]::OrdinalIgnoreCase) -or
    -not ([System.IO.Path]::GetFileName($testDir).StartsWith('TrayRunner_test_'))) {
    throw 'Unsafe test directory.'
}
New-Item -ItemType Directory -Path $testDir | Out-Null
$oldTestVariable = $env:TRAY_RUNNER_TEST_VAR
$env:TRAY_RUNNER_TEST_VAR = 'SHOULD_NOT_APPEAR'
$running = @()

function Assert($Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

try {
    $exe = Join-Path $testDir 'TrayRunner.exe'
    $fixture = Join-Path $testDir 'Fixture.exe'
    $fixtureProgram = '%TRAY_DIR%\Fixture.exe'
    $config = Join-Path $testDir 'sequences.json'
    $log = Join-Path $testDir 'tray-runner.log'
    $compiler = & (Join-Path $projectDir 'Find-FrameworkCompiler.ps1')
    & (Join-Path $projectDir 'build.ps1') -OutputPath $exe
    Assert (Test-Path -LiteralPath (Join-Path $testDir 'SequenceEditor.exe')) 'Sequence Editor was not built.'
    & $compiler /nologo /target:exe /codepage:65001 "/out:$fixture" (Join-Path $PSScriptRoot 'Fixture.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed.' }
    [System.IO.File]::WriteAllText((Join-Path $testDir 'language.txt'), 'en')
    $polish = -join (0x5a, 0x61, 0x17c, 0xf3, 0x142, 0x107 | ForEach-Object { [char]$_ })

    function Read-SharedText([string]$Path) {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        $reader = New-Object System.IO.StreamReader($stream)
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    }

    function Invoke-Tray([string[]]$Arguments, [int]$MaxWaitMs = 7000) {
        $id = [guid]::NewGuid().ToString('N')
        $stdout = Join-Path $testDir "stdout-$id.txt"
        $stderr = Join-Path $testDir "stderr-$id.txt"
        $process = Start-Process -FilePath $exe -ArgumentList $Arguments -WorkingDirectory $testDir `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        $process.Handle | Out-Null
        $script:running += $process
        if (-not $process.WaitForExit($MaxWaitMs)) {
            try { $process.Kill() } catch { }
            throw "TrayRunner did not exit within $MaxWaitMs ms: $Arguments"
        }
        return @{
            ExitCode = $process.ExitCode
            Out = Read-SharedText $stdout
            Err = Read-SharedText $stderr
        }
    }

    function Write-Config([hashtable]$Step) {
        $data = @{ sequences = @(@{ name = 'Test'; steps = @($Step) }) }
        [System.IO.File]::WriteAllText($config, ($data | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding($false)))
    }

    $result = Invoke-Tray @('--check')
    Assert ($result.ExitCode -eq 0 -and $result.Out.Trim() -eq 'OK') "Example validation or stdout redirection failed (exit=$($result.ExitCode), stdout=$($result.Out), stderr=$($result.Err))."
    $guiMutex = New-Object System.Threading.Mutex($false, 'Local\UtilsTrayRunner')
    $ownsGuiMutex = $false
    try {
        try { $ownsGuiMutex = $guiMutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $ownsGuiMutex = $true }
        $result = Invoke-Tray @('--run', 'Example')
        Assert ($result.ExitCode -eq 0) "Example could not run while the tray mutex was held: $($result.Err)"
        Assert ([System.IO.File]::ReadAllText($log).Contains($polish)) 'The example did not produce correctly decoded UTF-8 output.'
    } finally {
        if ($ownsGuiMutex) { $guiMutex.ReleaseMutex() }
        $guiMutex.Dispose()
    }
    $example = [System.IO.File]::ReadAllText($config) | ConvertFrom-Json
    $utf8Step = $example.sequences[0].steps[1]
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = [System.Environment]::ExpandEnvironmentVariables($utf8Step.program)
    $startInfo.Arguments = '-NoProfile -NonInteractive -Command "' + $utf8Step.arguments[3] + '"'
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $rawProcess = [System.Diagnostics.Process]::Start($startInfo)
    $bytes = New-Object System.IO.MemoryStream
    try {
        $rawProcess.StandardOutput.BaseStream.CopyTo($bytes)
        $rawError = $rawProcess.StandardError.ReadToEnd()
        $rawProcess.WaitForExit()
        $decoded = [System.Text.Encoding]::UTF8.GetString($bytes.ToArray())
        Assert ($rawProcess.ExitCode -eq 0 -and $decoded.Contains($polish) -and -not $decoded.Contains([char]0xfeff)) "The example did not produce UTF-8 without a BOM: $rawError"
    } finally {
        $bytes.Dispose()
        $rawProcess.Dispose()
    }
    Write-Output 'PASS: example, redirected CLI output, and separate tray mutex'

    foreach ($case in @(
        @{ Step = @{ program = $fixtureProgram; runAsAdminn = $true }; Expected = 'runAsAdminn' },
        @{ Step = @{ program = $fixtureProgram; requiredFiles = @($null) }; Expected = 'requiredFiles' },
        @{ Step = @{ program = $fixtureProgram; failureMessages = @(' ') }; Expected = 'failureMessages' },
        @{ Step = @{ program = $fixtureProgram; timeoutSeconds = -1 }; Expected = 'timeoutSeconds' },
        @{ Step = @{ program = $fixtureProgram; timeoutSeconds = '1' }; Expected = 'timeoutSeconds' },
        @{ Step = @{ program = $fixtureProgram; arguments = @("before$([char]0)after") }; Expected = 'NUL' },
        @{ Step = @{ program = $fixtureProgram; outputEncoding = 'not-an-encoding' }; Expected = 'outputEncoding' }
    )) {
        Write-Config $case.Step
        $result = Invoke-Tray @('--check')
        Assert ($result.ExitCode -eq 1 -and $result.Err.Contains($case.Expected)) "Invalid configuration was accepted: $($case.Expected); $($result.Err)"
    }
    Write-Output 'PASS: unknown fields and invalid configuration values'

    foreach ($case in @(
        @{ Delay = -1; Valid = $false },
        @{ Delay = '100'; Valid = $false },
        @{ Delay = 1.5; Valid = $false },
        @{ Delay = 2147483648; Valid = $false },
        @{ Delay = 0; Valid = $true },
        @{ Delay = $null; Valid = $true }
    )) {
        $data = @{ sequences = @(@{ name = 'Test'; delayBetweenStepsMs = $case.Delay; steps = @(@{ program = $fixtureProgram }) }) }
        [System.IO.File]::WriteAllText($config, ($data | ConvertTo-Json -Depth 10))
        $result = Invoke-Tray @('--check')
        if ($case.Valid) {
            Assert ($result.ExitCode -eq 0) "Valid delay was rejected: $($result.Err)"
        } else {
            Assert ($result.ExitCode -eq 1 -and $result.Err.Contains('delayBetweenStepsMs')) "Invalid delay was accepted: $($case.Delay)"
        }
    }
    Write-Output 'PASS: optional delay validation'

    Write-Config @{ program = $fixtureProgram; arguments = @('output'); failureMessages = @('alphabeta') }
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 0) "Output streams were matched across their boundary: $($result.Err)"
    $content = [System.IO.File]::ReadAllText($log)
    Assert ($content.Contains("alpha`r`nbeta")) 'Output streams were not separated in the log.'
    Write-Config @{ program = $fixtureProgram; arguments = @('unicode'); outputEncoding = 'utf-8'; failureMessages = @($polish) }
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 1 -and [System.IO.File]::ReadAllText($log).Contains($polish)) 'UTF-8 output or failure message matching failed.'
    Write-Output 'PASS: independent output streams and configured UTF-8 decoding'

    Write-Config @{ program = $fixtureProgram; arguments = @('large'); failureMessages = @('FAILTOKEN') }
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 1 -and $result.Err.Contains('FAILTOKEN')) 'Failure text before the output tail was missed.'
    Assert ([System.IO.File]::ReadAllText($log).Contains('[earlier output truncated]')) 'Large output was not truncated.'
    Write-Config @{ program = $fixtureProgram; arguments = @('partial'); timeoutSeconds = 1 }
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 1 -and [System.IO.File]::ReadAllText($log).Contains('before timeout')) 'Output before timeout was lost.'
    Write-Output 'PASS: partial output on timeout and bounded output with full-stream matching'

    Write-Config @{ program = $fixtureProgram; arguments = @('write', '%tRaY_dIr%\marker.txt') }
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 0 -and (Test-Path -LiteralPath (Join-Path $testDir 'marker.txt'))) "TRAY_DIR expansion changed a literal percent in the directory: $($result.Err)"
    Write-Output 'PASS: case-insensitive TRAY_DIR and literal percent characters'

    Write-Config @{ program = $fixtureProgram; arguments = @('sleep', '15000'); timeoutSeconds = 1 }
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 1 -and $result.Err.Contains('timed out') -and $timer.ElapsedMilliseconds -lt 6000) "Timeout failed: $($result.Err)"
    Assert ([System.IO.File]::ReadAllText($log).Contains('ERROR Test:')) 'CLI error did not include the sequence name.'
    Write-Config @{ program = $fixtureProgram; arguments = @('spawn'); timeoutSeconds = 1 }
    $timer.Restart()
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 1 -and $result.Err.Contains('pipes stayed open') -and $timer.ElapsedMilliseconds -lt 5500) "Inherited output pipe was not bounded: $($result.Err)"
    Write-Output 'PASS: process timeout, error log, and separate inherited-pipe deadline'

    $started = Join-Path $testDir 'started.txt'
    Write-Config @{ program = $fixtureProgram; arguments = @('sleep', '4000', '%TRAY_DIR%\started.txt') }
    $firstOut = Join-Path $testDir 'first-out.txt'
    $firstErr = Join-Path $testDir 'first-err.txt'
    $first = Start-Process -FilePath $exe -ArgumentList @('--run', 'Test') -WorkingDirectory $testDir -PassThru `
        -RedirectStandardOutput $firstOut -RedirectStandardError $firstErr
    $first.Handle | Out-Null
    $running += $first
    $timer.Restart()
    while (-not (Test-Path -LiteralPath $started) -and $timer.ElapsedMilliseconds -lt 3000) { Start-Sleep -Milliseconds 50 }
    Assert (Test-Path -LiteralPath $started) 'First sequence did not start.'
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 2 -and $result.Err.Contains('already running')) "Concurrent execution was not rejected: $($result.Err)"
    Assert ($first.WaitForExit(6000) -and $first.ExitCode -eq 0) 'First sequence did not finish normally.'
    Write-Output 'PASS: exclusive execution across processes'

    Write-Config @{ program = $fixtureProgram; arguments = @('output') }
    $lock = [System.IO.File]::Open($log, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try { $result = Invoke-Tray @('--run', 'Test') } finally { $lock.Dispose() }
    Assert ($result.ExitCode -eq 0 -and $result.Err.Contains('could not write the log')) "A locked log interrupted the sequence or did not report a warning: $($result.Err)"
    $file = [System.IO.File]::Open($log, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try { $file.SetLength(5 * 1024 * 1024) } finally { $file.Dispose() }
    $result = Invoke-Tray @('--run', 'Test')
    Assert ($result.ExitCode -eq 0 -and (Test-Path -LiteralPath ($log + '.1'))) 'Log rotation failed.'
    Write-Output 'PASS: locked log and size-based rotation'

    $internal = Join-Path $testDir 'InternalTests.exe'
    & $compiler /nologo /target:exe /codepage:65001 /main:InternalTests /reference:System.Windows.Forms.dll `
        /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Runtime.Serialization.dll "/out:$internal" `
        (Join-Path $projectDir 'TrayRunner.cs') (Join-Path $projectDir 'Language.cs') (Join-Path $projectDir 'SequenceEditor.cs') (Join-Path $PSScriptRoot 'InternalTests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Internal test compilation failed.' }
    $internalOut = Join-Path $testDir 'internal-out.txt'
    $internalErr = Join-Path $testDir 'internal-err.txt'
    $process = Start-Process -FilePath $internal -ArgumentList 'culture' -WorkingDirectory $testDir -Wait -PassThru `
        -RedirectStandardOutput $internalOut -RedirectStandardError $internalErr
    Assert ($process.ExitCode -eq 0) ("Language culture test failed: " + (Read-SharedText $internalErr))
    $process = Start-Process -FilePath $internal -ArgumentList 'settings' -WorkingDirectory $testDir -Wait -PassThru `
        -RedirectStandardOutput $internalOut -RedirectStandardError $internalErr
    Assert ($process.ExitCode -eq 0) ("Internal path or language test failed: " + (Read-SharedText $internalErr))
    Write-Output 'PASS: timeout boundary, cancellation, inter-step delay, paths, startup, language, tray menu, and editor round trip'
} finally {
    $spawnedPidPath = Join-Path $testDir 'spawned.pid'
    if (Test-Path -LiteralPath $spawnedPidPath) {
        $spawnedId = [int][System.IO.File]::ReadAllText($spawnedPidPath)
        $spawned = Get-Process -Id $spawnedId -ErrorAction SilentlyContinue
        if ($spawned -and $spawned.Path -eq $fixture) {
            try { $spawned.Kill(); $spawned.WaitForExit(2000) | Out-Null } catch { }
            $spawned.Dispose()
        }
    }
    foreach ($process in $running) {
        try { if (-not $process.HasExited) { $process.Kill() } } catch { }
        $process.Dispose()
    }
    $env:TRAY_RUNNER_TEST_VAR = $oldTestVariable
    if (Test-Path -LiteralPath $testDir) { Remove-Item -LiteralPath $testDir -Recurse -Force }
}
