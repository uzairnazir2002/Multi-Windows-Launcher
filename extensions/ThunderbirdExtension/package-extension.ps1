# Package Thunderbird Extension as XPI
# Run this script to create a .xpi file for installation

$extensionDir = $PSScriptRoot
$outputFile = Join-Path $extensionDir "ChatGPTClientLauncher.xpi"

Write-Host "Packaging Thunderbird extension..." -ForegroundColor Cyan
Write-Host "Source directory: $extensionDir" -ForegroundColor Gray
Write-Host "Output file: $outputFile" -ForegroundColor Gray
Write-Host ""

# Check required files
$requiredFiles = @("manifest.json", "background.js", "icon.png")
$missingFiles = @()

foreach ($file in $requiredFiles) {
    $filePath = Join-Path $extensionDir $file
    if (-not (Test-Path $filePath)) {
        $missingFiles += $file
        Write-Host "ERROR: Missing required file: $file" -ForegroundColor Red
    }
}

if ($missingFiles.Count -gt 0) {
    Write-Host ""
    Write-Host "Cannot package extension - missing required files!" -ForegroundColor Red
    exit 1
}

# Remove existing XPI if it exists
if (Test-Path $outputFile) {
    Remove-Item $outputFile -Force
    Write-Host "Removed existing XPI file" -ForegroundColor Yellow
}

# Create ZIP file (XPI is just a ZIP file)
try {
    # Use Compress-Archive (PowerShell 5.0+)
    $filesToInclude = Get-ChildItem -Path $extensionDir -File | Where-Object { 
        $_.Name -ne "package-extension.ps1" -and 
        $_.Name -ne "README.md" -and
        $_.Name -ne "INSTALL.md" -and
        $_.Name -notlike "*.xpi"
    }
    
    if ($filesToInclude.Count -eq 0) {
        throw "No files to include in XPI"
    }
    
    # Create temporary directory for packaging
    $tempDir = Join-Path $env:TEMP "thunderbird-extension-$(Get-Random)"
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
    
    try {
        # Copy files to temp directory
        foreach ($file in $filesToInclude) {
            Copy-Item -Path $file.FullName -Destination $tempDir -Force
            Write-Host "  Added: $($file.Name)" -ForegroundColor Gray
        }
        
        # Create ZIP file (XPI is just a ZIP with .xpi extension)
        $zipFile = $outputFile -replace '\.xpi$', '.zip'
        Compress-Archive -Path "$tempDir\*" -DestinationPath $zipFile -Force
        
        # Rename to .xpi
        if (Test-Path $zipFile) {
            if (Test-Path $outputFile) {
                Remove-Item $outputFile -Force
            }
            Rename-Item -Path $zipFile -NewName (Split-Path $outputFile -Leaf) -Force
        }
    } finally {
        # Clean up temp directory
        Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    
    Write-Host ""
    Write-Host "Extension packaged successfully!" -ForegroundColor Green
    Write-Host "XPI file: $outputFile" -ForegroundColor Green
    Write-Host ""
    Write-Host "To install:" -ForegroundColor Yellow
    Write-Host "  1. Open Thunderbird" -ForegroundColor White
    Write-Host "  2. Go to Add-ons (Ctrl+Shift+A)" -ForegroundColor White
    Write-Host "  3. Click the gear icon -> Install Add-on From File..." -ForegroundColor White
    Write-Host "  4. Select: $outputFile" -ForegroundColor White
    Write-Host ""
    
} catch {
    Write-Host ""
    Write-Host "ERROR: Failed to create XPI file" -ForegroundColor Red
    Write-Host $_.Exception.Message -ForegroundColor Red
    exit 1
}

