param(
    [switch]$RunTests
)

$ErrorActionPreference = "Stop"
$fw = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$msbuild = Join-Path $fw "MSBuild.exe"
$csc = Join-Path $fw "csc.exe"

if (-not (Test-Path $msbuild)) {
    throw "In-box MSBuild.exe not found at $msbuild"
}

$root = $PSScriptRoot
Push-Location $root
try {
    Write-Host "Building MPVDialogueImprovement.exe with in-box MSBuild (.NET Framework 4.8)..."
    & $msbuild "MPVDialogueImprovement.csproj" /t:Build /p:Configuration=Release /verbosity:minimal
    if ($LASTEXITCODE -ne 0) {
        throw "MSBuild failed with exit code $LASTEXITCODE"
    }

    $exe = Join-Path $root "bin\MPVDialogueImprovement.exe"
    $info = Get-Item $exe
    Write-Host ("Built {0} ({1:N0} bytes)" -f $info.FullName, $info.Length)

    if ($RunTests) {
        Write-Host "Compiling and running C# 5 test runner..."
        $objDir = Join-Path $root "obj"
        if (-not (Test-Path $objDir)) { New-Item -ItemType Directory -Path $objDir | Out-Null }
        $testExe = Join-Path $objDir "MPVDialogueImprovementTests.exe"
        $oldBinTest = Join-Path $root "bin\MPVDialogueImprovementTests.exe"
        if (Test-Path $oldBinTest) { Remove-Item $oldBinTest -Force }
        $sources = @(
            "Tests\TestRunner.cs",
            "Compat\CompatHelpers.cs",
            "Shell\OpenWithIntegration.cs",
            "Mkv\EbmlReader.cs",
            "Mkv\MkvModels.cs",
            "Mkv\MkvTrackParser.cs",
            "Mkv\MkvBlockScanner.cs",
            "Audio\Dsp.cs",
            "Audio\WavStream.cs",
            "Audio\DialogueAnalyzer.cs",
            "Audio\Ac3Bitstream.cs",
            "Audio\ProcessingPlan.cs",
            "Audio\WindowsAudioProbe.cs",
            "Mpv\MpvLocator.cs",
            "Mpv\MpvRunner.cs",
            "Engine\AnalysisSession.cs"
        )
        & $csc /nologo /optimize+ /out:$testExe /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll $sources
        if ($LASTEXITCODE -ne 0) {
            throw "Test compilation failed with exit code $LASTEXITCODE"
        }
        & $testExe
        if ($LASTEXITCODE -ne 0) {
            throw "Tests failed with exit code $LASTEXITCODE"
        }
    }
}
finally {
    Pop-Location
}
