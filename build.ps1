param([switch]$Test)
$ErrorActionPreference = 'Stop'
$compilerPath = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sourcePaths = @('EncoControl.cs', 'NativeBluetooth.cs', 'Protocols.cs', 'HeadsetSession.cs', 'SelfTests.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$compilerArguments = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll', "/out:$PSScriptRoot\EncoControl.exe")
$iconPath = Join-Path $PSScriptRoot 'anc-icon.ico'
if (Test-Path -LiteralPath $iconPath) { $compilerArguments += "/win32icon:$iconPath" }
& $compilerPath @compilerArguments @sourcePaths
if ($LASTEXITCODE -ne 0) { throw 'Build failed. Close the running application if the executable is locked.' }
if ($Test) {
    $testRun = Start-Process -FilePath "$PSScriptRoot\EncoControl.exe" -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
    Get-Content -LiteralPath "$PSScriptRoot\test-results.txt"
    if ($testRun.ExitCode -ne 0) { throw 'Self-tests failed.' }
}
