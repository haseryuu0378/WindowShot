$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$app = Join-Path $env:WINDIR 'System32\notepad.exe'
$temp = (Resolve-Path -LiteralPath $env:TEMP).ProviderPath
$work = Join-Path $temp ('WindowShot プロファイル ' + [Guid]::NewGuid().ToString('N'))
$bin = Join-Path $work '実行 フォルダ'
$exe = Join-Path $bin 'WindowShot.exe'
$profiles = Join-Path $bin 'Profiles'

function Assert-WindowShotExit([int]$Expected, [string[]]$Parameters, [string[]]$Contains) {
    # Windows PowerShell 5.1 redirects stderr as error records, including expected failures.
    $ErrorActionPreference = 'Continue'
    $output = (& $exe @Parameters 2>&1 | Out-String)
    if ($LASTEXITCODE -ne $Expected) { throw "Exit $LASTEXITCODE (expected $Expected) $Parameters`n$output" }
    foreach ($name in $Contains) {
        if (!$output.Contains($name)) { throw "Missing profile $name`n$output" }
    }
}

function Write-WindowShotFixture([string]$File, [string]$Mode, [string]$Steps, [string]$Target = $app) {
    [IO.File]::WriteAllText($File, "WindowShot/1`t$Mode`t96`t64`t$Target`r`n$Steps`r`n", $utf8)
}

$originalEncoding = [Console]::OutputEncoding
[void](New-Item -ItemType Directory -Path $work)
Push-Location -LiteralPath $work
try {
    [Console]::OutputEncoding = $utf8
    [void][IO.Directory]::CreateDirectory($bin)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'WindowShot.exe') -Destination $exe
    $a = '案件 A'
    $b = '案件 B'
    Assert-WindowShotExit 0 @('--create-profile',$a,'--process','notepad','--exe',$app,'--relative','--delay-ms','5000')
    Assert-WindowShotExit 0 @('--create-profile',$b,'--process','notepad')
    Assert-WindowShotExit 0 @('--list-profiles') @($a,$b)
    foreach ($bad in $a,'..\外部','CON','末尾.') {
        Assert-WindowShotExit 1 @('--create-profile',$bad,'--process','notepad')
    }
    foreach ($name in $a,$b) {
        $root = Join-Path $profiles $name
        if (![IO.File]::Exists("$root\profile.ini") -or ![IO.Directory]::Exists("$root\Routes") -or
            ![IO.Directory]::Exists("$root\Captures")) { throw "Missing profile files for $name" }
        [void][IO.Directory]::CreateDirectory("$root\Routes\手順")
    }

    $route = '手順\操作 1.txt'
    $fileA = Join-Path $profiles "$a\Routes\$route"
    $fileB = Join-Path $profiles "$b\Routes\$route"
    $validateA = @('--profile',$a,'--validate',$route)
    $validateB = @('--profile',$b,'--validate',$route)
    # A's file initially matches B's mode so a cross-profile lookup would succeed.
    Write-WindowShotFixture $fileA 'pointer' 'move 12 16'
    Assert-WindowShotExit 1 $validateA
    Assert-WindowShotExit 1 $validateB
    Assert-WindowShotExit 1 @('--profile',$b,'--validate',$fileA)
    Assert-WindowShotExit 1 @('--profile',$b,'--validate',"..\..\$a\Routes\$route")
    Write-WindowShotFixture $fileB 'pointer' 'move 12 16' '\notepad.exe'
    Assert-WindowShotExit 1 $validateB
    Write-WindowShotFixture $fileB 'pointer' 'move 12 16'
    Assert-WindowShotExit 0 $validateB
    Write-WindowShotFixture $fileA 'relative' 'look 4 6' (Join-Path $bin 'notepad.exe')
    Assert-WindowShotExit 1 $validateA
    Write-WindowShotFixture $fileA 'invalid' 'wait 1'
    Assert-WindowShotExit 1 $validateA
    Write-WindowShotFixture $fileA 'relative' 'unknown'
    Assert-WindowShotExit 1 $validateA

    Write-WindowShotFixture $fileA 'relative' "look -4 6`r`ncheck"
    Assert-WindowShotExit 1 $validateA
    $png = "$fileA.001.png"
    [IO.File]::WriteAllText($png, 'invalid PNG', $utf8)
    Assert-WindowShotExit 1 $validateA
    Add-Type -AssemblyName System.Drawing
    $image = [Drawing.Bitmap]::new(96,64)
    $graphics = [Drawing.Graphics]::FromImage($image)
    try {
        $graphics.Clear([Drawing.Color]::Black)
        for ($x = 0; $x -lt 96; $x += 10) { $graphics.FillRectangle([Drawing.Brushes]::White,$x,0,5,64) }
        $image.Save($png,[Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $image.Dispose()
    }
    Assert-WindowShotExit 0 $validateA
    Assert-WindowShotExit 0 $validateB
    Assert-WindowShotExit 1 @('--profile',$a,'--list','--out','..\別案件')
    Assert-WindowShotExit 1 @('--profile',$a,'--list','--out',$bin)
    Assert-WindowShotExit 1 @('--profile',$a,'--list','--process','other')
    Assert-WindowShotExit 1 @('--profile',$a,'--list','--title','other')
    Assert-WindowShotExit 1 ($validateA + '--relative')
    Assert-WindowShotExit 1 ($validateA + @('--profile',$b))
    Assert-WindowShotExit 1 @('--profile','未登録','--validate',$route)
    Write-Output 'PASS offline profile isolation and WindowShot/1 validation'
} finally {
    Pop-Location
    [Console]::OutputEncoding = $originalEncoding
    $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
    if ($resolved -eq $work -and (Split-Path -Parent $resolved) -eq $temp) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
