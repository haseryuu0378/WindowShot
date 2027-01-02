$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
$sdk = dotnet --list-sdks | Select-Object -Last 1
if ($sdk -notmatch '^(\S+) \[(.+)\]$') { throw '.NET SDK が必要です。' }
$compiler = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
$refs = foreach ($name in 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Runtime','System.Runtime.InteropServices','System.Runtime.InteropServices.WindowsRuntime','System.Runtime.WindowsRuntime','System.Threading.Tasks','System.IO') {
    '/reference:' + (Join-Path $framework "$name.dll")
}
foreach ($name in 'Windows.Foundation','Windows.Graphics','Windows.Storage','Windows.System','Windows.UI','Windows.ApplicationModel') {
    $refs += '/reference:' + (Join-Path $metadata "$name.winmd")
}
$target = Join-Path $PSScriptRoot 'WindowShot.exe'
dotnet $compiler /nologo /noconfig /nostdlib+ /target:exe /platform:x64 /langversion:8 /optimize+ /deterministic /utf8output "/out:$target" @refs (Join-Path $PSScriptRoot 'WindowShot.cs') (Join-Path $PSScriptRoot 'Route.cs') (Join-Path $PSScriptRoot 'Profile.cs')
if ($LASTEXITCODE -ne 0) { throw 'ビルドに失敗しました。' }
Write-Output $target
