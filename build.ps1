# Build script for DacCompute (C# and C++ Native)

Write-Host "--- Starting Build Process ---" -ForegroundColor Cyan

# 1. Build C# DLL
Write-Host "Building C# Project (.NET 8 / Standard 2.0)..."
dotnet build DacCompute.csproj -c Release --force
if ($LASTEXITCODE -ne 0) { Write-Error "C# Build Failed"; exit }

# 2. Build C++ Native DLL
Write-Host "Searching for MSVC Compiler..."
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = &$vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath

if ($vsPath) {
    $clPath = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
    Write-Host "Compiling Native C++ DLL..."
    
    # Run compiler within the VS environment context
    cmd /c "`"$clPath`" && cl.exe /LD /O2 /EHsc DacComputeNative.cpp /Fe:GeometryComputeNative.dll" # Source file is DacComputeNative.cpp
    
    if (Test-Path "GeometryComputeNative.dll") { # Check for the correct output name
        Write-Host "Successfully built GeometryComputeNative.dll" -ForegroundColor Green
        
        # 3. Deploy Native DLL to C# output directories for side-by-side loading
        $targetFolders = @("net8.0", "netstandard2.0")
        foreach ($folder in $targetFolders) {
            $outputPath = Join-Path "bin/Release" $folder
            if (Test-Path $outputPath) {
                Copy-Item "GeometryComputeNative.dll" -Destination (Join-Path $outputPath "GeometryComputeNative.dll") -Force # Copy the correct output name
                Write-Host "Deployed Native DLL to $outputPath" -ForegroundColor Gray
            }
        }
    }
} else {
    Write-Warning "Visual Studio C++ Build Tools not found. Skipping Native build."
}

Write-Host "--- Build Complete ---" -ForegroundColor Cyan
Write-Host "Artifacts located in:"
Write-Host "C#: bin/Release/"
Write-Host "C++: ./"