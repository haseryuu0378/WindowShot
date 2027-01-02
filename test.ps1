$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'test-profiles.ps1')
$sdk = dotnet --list-sdks | Select-Object -Last 1
if ($sdk -notmatch '^(\S+) \[(.+)\]$') { throw '.NET SDK が必要です。' }
$compiler = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = foreach ($name in 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms') {
    '/reference:' + (Join-Path $framework "$name.dll")
}
$dir = Join-Path $env:TEMP ('WindowShotTest-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$target = Join-Path $dir 'TestCards.exe'
dotnet $compiler /nologo /noconfig /nostdlib+ /target:exe /platform:x64 /langversion:8 /utf8output "/out:$target" @refs (Join-Path $PSScriptRoot 'TestCards.cs')
if ($LASTEXITCODE -ne 0) { throw 'テストのビルドに失敗しました。' }
& $target (Join-Path $PSScriptRoot 'WindowShot.exe')
exit $LASTEXITCODE
