param(
    [switch]$SkipTests,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"
$projectDir = Split-Path -Parent $PSScriptRoot
$solutionDir = Split-Path -Parent $projectDir
$artifactsDir = Join-Path $solutionDir "artifacts"
$publishDir = Join-Path $artifactsDir "publish"
$msiPath = Join-Path $solutionDir "DeviceManager-1.2.1-x64.msi"
$projectPath = Join-Path $projectDir "KouAppleManager.csproj"
$testPath = Join-Path $solutionDir "KouAppleManager.Tests\KouAppleManager.Tests.csproj"
$wxsPath = Join-Path $PSScriptRoot "Package.wxs"

New-Item -ItemType Directory -Path $artifactsDir -Force | Out-Null

if (-not $SkipTests) {
    & dotnet test $testPath -c Release --filter "TestCategory!=Integration"
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }
}

$publishArgs = @(
    "publish", $projectPath,
    "-c", "Release", "-r", "win-x64", "--self-contained", "true",
    "-p:PublishSingleFile=false", "-p:DebugType=None", "-p:DebugSymbols=false",
    "-o", $publishDir
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "Application publish failed." }

$generatedWxs = Join-Path $artifactsDir "PublishedFiles.wxs"
$componentIds = New-Object System.Collections.Generic.List[string]

function Get-StableId([string]$prefix, [string]$relativePath) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("DeviceManager:" + $relativePath.ToLowerInvariant())) }
    finally { $sha.Dispose() }
    $hex = [System.BitConverter]::ToString($hash).Replace("-", "")
    return $prefix + $hex
}

function Write-FileComponent([System.Xml.XmlWriter]$writer, [System.IO.FileInfo]$file) {
    $relativePath = $file.FullName.Substring($publishDir.Length).TrimStart('\')
    $componentId = Get-StableId "C" $relativePath
    $fileId = Get-StableId "F" $relativePath
    $guidHex = (Get-StableId "" $relativePath).Substring(0, 32)
    $guid = [System.Guid]::ParseExact($guidHex, "N").ToString()
    $writer.WriteStartElement("Component")
    $writer.WriteAttributeString("Id", $componentId)
    $writer.WriteAttributeString("Guid", $guid)
    $writer.WriteStartElement("File")
    $writer.WriteAttributeString("Id", $fileId)
    $writer.WriteAttributeString("Source", $file.FullName)
    $writer.WriteEndElement()
    $writer.WriteStartElement("RegistryValue")
    $writer.WriteAttributeString("Root", "HKCU")
    $writer.WriteAttributeString("Key", "Software\Kou Shigehiro\DeviceManager\Components")
    $writer.WriteAttributeString("Name", $relativePath)
    $writer.WriteAttributeString("Type", "integer")
    $writer.WriteAttributeString("Value", "1")
    $writer.WriteAttributeString("KeyPath", "yes")
    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $componentIds.Add($componentId)
}

function Write-DirectoryContents([System.Xml.XmlWriter]$writer, [System.IO.DirectoryInfo]$directory) {
    $relativeDirectory = $directory.FullName.Substring($publishDir.Length).TrimStart('\')
    if ([string]::IsNullOrEmpty($relativeDirectory)) { $relativeDirectory = "root" }
    $cleanupId = Get-StableId "R" $relativeDirectory
    $guidHex = (Get-StableId "" ("cleanup:" + $relativeDirectory)).Substring(0, 32)
    $writer.WriteStartElement("Component")
    $writer.WriteAttributeString("Id", $cleanupId)
    $writer.WriteAttributeString("Guid", ([System.Guid]::ParseExact($guidHex, "N").ToString()))
    $writer.WriteStartElement("RegistryValue")
    $writer.WriteAttributeString("Root", "HKCU")
    $writer.WriteAttributeString("Key", "Software\Kou Shigehiro\DeviceManager\Components")
    $writer.WriteAttributeString("Name", "Cleanup:$relativeDirectory")
    $writer.WriteAttributeString("Type", "integer")
    $writer.WriteAttributeString("Value", "1")
    $writer.WriteAttributeString("KeyPath", "yes")
    $writer.WriteEndElement()
    $writer.WriteStartElement("RemoveFolder")
    $writer.WriteAttributeString("Id", (Get-StableId "M" $relativeDirectory))
    $writer.WriteAttributeString("On", "uninstall")
    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $componentIds.Add($cleanupId)
    foreach ($file in (Get-ChildItem $directory.FullName -File | Sort-Object Name)) {
        Write-FileComponent $writer $file
    }
    foreach ($child in (Get-ChildItem $directory.FullName -Directory | Sort-Object Name)) {
        $relativePath = $child.FullName.Substring($publishDir.Length).TrimStart('\')
        $writer.WriteStartElement("Directory")
        $writer.WriteAttributeString("Id", (Get-StableId "D" $relativePath))
        $writer.WriteAttributeString("Name", $child.Name)
        Write-DirectoryContents $writer $child
        $writer.WriteEndElement()
    }
}

$xmlSettings = New-Object System.Xml.XmlWriterSettings
$xmlSettings.Indent = $true
$xmlSettings.Encoding = [System.Text.UTF8Encoding]::new($false)
$xmlWriter = [System.Xml.XmlWriter]::Create($generatedWxs, $xmlSettings)
try {
    $xmlWriter.WriteStartElement("Wix", "http://wixtoolset.org/schemas/v4/wxs")
    $xmlWriter.WriteStartElement("Fragment")
    $xmlWriter.WriteStartElement("DirectoryRef")
    $xmlWriter.WriteAttributeString("Id", "INSTALLFOLDER")
    Write-DirectoryContents $xmlWriter (Get-Item $publishDir)
    $xmlWriter.WriteEndElement()
    $xmlWriter.WriteEndElement()
    $xmlWriter.WriteStartElement("Fragment")
    $xmlWriter.WriteStartElement("ComponentGroup")
    $xmlWriter.WriteAttributeString("Id", "PublishedFiles")
    foreach ($componentId in $componentIds) {
        $xmlWriter.WriteStartElement("ComponentRef")
        $xmlWriter.WriteAttributeString("Id", $componentId)
        $xmlWriter.WriteEndElement()
    }
    $xmlWriter.WriteEndElement()
    $xmlWriter.WriteEndElement()
    $xmlWriter.WriteEndElement()
}
finally { $xmlWriter.Dispose() }

$exePath = Join-Path $publishDir "KouAppleManager.exe"
$commonSignArgs = @(
    "--subject-name", "Kou Shigehiro",
    "--digest", "sha256",
    "--description", "Device Manager for Apple and Android",
    "--timestamp-url", $TimestampUrl,
    "--timestamp-digest", "sha256"
)

& psign-tool sign @commonSignArgs $exePath
if ($LASTEXITCODE -ne 0) { throw "Application signing failed." }

$wixArgs = @(
    "build", $wxsPath, $generatedWxs,
    "-arch", "x64", "-dcl", "high",
    "-d", "AppProjectDir=$projectDir\",
    "-d", "PublishDir=$publishDir",
    "-pdbtype", "none",
    "-out", $msiPath
)
& wix @wixArgs
if ($LASTEXITCODE -ne 0) { throw "MSI build failed." }

& psign-tool sign @commonSignArgs $msiPath
if ($LASTEXITCODE -ne 0) { throw "MSI signing failed." }

& wix msi validate $msiPath
if ($LASTEXITCODE -ne 0) { throw "MSI ICE validation failed." }

$signature = Get-AuthenticodeSignature $msiPath
if ($signature.Status -in @("NotSigned", "HashMismatch", "NotSupportedFileFormat")) {
    throw "MSI signature validation failed: $($signature.Status)"
}

Write-Host "MSI: $msiPath"
Write-Host "Signer: $($signature.SignerCertificate.Subject)"
Write-Host "Signature status: $($signature.Status)"
