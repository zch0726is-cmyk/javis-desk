# Build JAVIS Desk and JAVIS Eye with the C# compiler included in Windows.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
$ErrorActionPreference = "Stop"

$framework = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path -LiteralPath (Join-Path $framework "csc.exe"))) {
    $framework = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
}
if (-not (Test-Path -LiteralPath (Join-Path $framework "csc.exe"))) {
    $framework = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319"
}

$compiler = Join-Path $framework "csc.exe"
if (-not (Test-Path -LiteralPath $compiler)) {
    throw ".NET Framework 4.x compiler (csc.exe) was not found."
}

$rootDir = $PSScriptRoot
$distDir = Join-Path $rootDir "dist"
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

$common = @(
    "/nologo",
    "/optimize+",
    "/platform:anycpu",
    "/codepage:65001",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll"
)
foreach ($name in @("UIAutomationClient.dll", "UIAutomationTypes.dll", "WindowsBase.dll")) {
    $reference = Join-Path (Join-Path $framework "WPF") $name
    if (-not (Test-Path -LiteralPath $reference)) {
        throw "Required .NET Framework reference was not found: $reference"
    }
    $common += "/r:$reference"
}

function Build-Executable {
    param(
        [string]$OutputName,
        [string[]]$Options,
        [string[]]$Sources
    )
    $output = Join-Path $distDir $OutputName
    $sourcePaths = @($Sources | ForEach-Object { Join-Path $rootDir $_ })
    $compilerArgs = @($common) + @($Options) + @("/out:$output") + $sourcePaths
    Write-Host "Building $OutputName..."
    & $compiler @compilerArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Compilation of $OutputName failed with exit code $LASTEXITCODE."
    }
    $size = (Get-Item -LiteralPath $output).Length
    Write-Host ("  {0} ({1:N1} KB)" -f $output, ($size / 1KB))
}

Build-Executable -OutputName "javis-desk.exe" -Options @("/target:exe") -Sources @(
    "src\JavisDesk\JavisDesk.cs",
    "src\JavisDesk\JavisMacros.cs"
)
Build-Executable -OutputName "javis-eye.exe" -Options @("/target:winexe", "/warn:4", "/warnaserror+") -Sources @(
    "src\JavisEye\JavisEye.cs",
    "src\JavisEye\DxgiCapture.cs"
)

Write-Host "Build complete."
