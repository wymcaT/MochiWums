$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) {
    throw "Cannot find .NET Framework C# compiler at $csc"
}

$exeName = ([string][char]0x8F6F + [string][char]0x8F6F + 'wum.exe')
$outExe = Join-Path $root $exeName
$iconPath = Join-Path $root 'assets\tray_icon.ico'
$srcFiles = Get-ChildItem -Path (Join-Path $root 'src') -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/unsafe',
    '/platform:x64',
    '/codepage:65001',
    '/utf8output',
    "/out:$outExe",
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll'
)

if (Test-Path $iconPath) {
    $argsList += "/win32icon:$iconPath"
}

$argsList += $srcFiles

Write-Host "Compiling $exeName ..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

$info = Get-Item -LiteralPath $outExe
Write-Host ("Built successfully: {0} ({1:N1} KB)" -f $info.FullName, ($info.Length / 1024.0))
