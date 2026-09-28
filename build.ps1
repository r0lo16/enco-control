$ErrorActionPreference = 'Stop'
$compilerPath = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compilerPath /nologo /target:winexe /platform:x64 /optimize+ /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll "/out:$PSScriptRoot\EncoControl.exe" "$PSScriptRoot\EncoControl.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

