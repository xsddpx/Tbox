$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $root 'scripts\windows-package-policy.ps1')
$directory = Join-Path $root ('TEMP\package-policy-tests\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory -Force | Out-Null
try {
    $project = Join-Path $directory 'test.csproj'
    $manifest = Join-Path $directory 'AppxManifest.xml'
    $history = Join-Path $directory 'history.md'
    $package = Join-Path $directory 'candidate.msix'
    $originalProject = Get-Content (Join-Path $root 'src\Tbox.Desktop\Tbox.Desktop.csproj') -Raw -Encoding UTF8
    $originalManifest = Get-Content (Join-Path $root 'src\Tbox.Desktop\Platform\windows\Package.appxmanifest') -Raw -Encoding UTF8
    [xml]$original = $originalManifest
    $namespaces = [System.Xml.XmlNamespaceManager]::new($original.NameTable)
    $namespaces.AddNamespace('desktop4', 'http://schemas.microsoft.com/appx/manifest/desktop/windows10/4')
    $namespaces.AddNamespace('desktop5', 'http://schemas.microsoft.com/appx/manifest/desktop/windows10/5')
    $namespaces.AddNamespace('com', 'http://schemas.microsoft.com/appx/manifest/com/windows10')
    $fileMenu = $original.SelectSingleNode('//desktop4:ItemType[@Type="*"]/desktop4:Verb[@Id="NewFolderWithSelection"]', $namespaces)
    $folderMenu = $original.SelectSingleNode('//desktop5:ItemType[@Type="Directory"]/desktop5:Verb[@Id="NewFolderWithSelection"]', $namespaces)
    if (-not $fileMenu -or -not $folderMenu -or $fileMenu.Clsid -ne $folderMenu.Clsid) {
        throw 'File and folder selections must register the same Explorer command with their supported manifest schemas.'
    }
    foreach ($verbId in @('PinImage', 'ResizeImage')) {
        $verb = $original.SelectSingleNode("//desktop4:ItemType[@Type='*']/desktop4:Verb[@Id='$verbId']", $namespaces)
        if (-not $verb -or -not $original.SelectSingleNode("//com:ExeServer/com:Class[@Id='$($verb.Clsid)']", $namespaces)) {
            throw "Explorer command $verbId must refer to its packaged COM server class."
        }
    }
    $version = [string]$original.Package.Identity.Version
    Set-Content -Encoding UTF8 $project $originalProject; Set-Content -Encoding UTF8 $manifest $originalManifest; Set-Content -Encoding UTF8 $history '# Test history'
    function Expect-Rejection {
        param([string]$Case)
        $rejected = $false
        try { $null = Assert-DesktopPackageVersion $project $manifest $history $package } catch { $rejected = $true }
        if (-not $rejected) { throw "Policy accepted invalid input: $Case" }
    }
    if ((Assert-DesktopPackageVersion $project $manifest $history $package) -ne $version) { throw 'Valid project rejected.' }
    Set-Content -Encoding UTF8 $project ($originalProject -replace '<FileVersion>[^<]+</FileVersion>', '<FileVersion>0.0.1.0</FileVersion>')
    Expect-Rejection 'version mismatch'
    Set-Content -Encoding UTF8 $project $originalProject
    Set-Content -Encoding UTF8 $manifest ($originalManifest -replace 'Executable="Tbox.Desktop.exe"', 'Executable="Tbox.App.exe"')
    Expect-Rejection 'legacy executable'
    Set-Content -Encoding UTF8 $manifest ($originalManifest -replace 'Name="Tbox"', 'Name="Tbox.New"')
    Expect-Rejection 'changed package family'
    Set-Content -Encoding UTF8 $manifest ($originalManifest -replace 'MinVersion="10.0.22000.0"', 'MinVersion="10.0.19045.0"')
    Expect-Rejection 'Windows 10 minimum'
    Set-Content -Encoding UTF8 $manifest $originalManifest
    Set-Content -Encoding UTF8 $project ($originalProject -replace '>10.0.22000.0</SupportedOSPlatformVersion>', '>10.0.22621.0</SupportedOSPlatformVersion>')
    Expect-Rejection 'Windows minimum mismatch'
    Set-Content -Encoding UTF8 $project $originalProject
    Set-Content -Encoding UTF8 $history "| $version | 2026-01-01 | hash |"
    Expect-Rejection 'previously packaged version'
    Set-Content -Encoding UTF8 $history '# Test history'
    Set-Content $package 'existing artifact'
    Expect-Rejection 'existing artifact'
    Set-Content -Encoding UTF8 $history "| $version | 2026-01-01 | hash |"
    if ((Assert-DesktopPackageVersion $project $manifest $history $package -VerificationOnly) -ne $version) {
        throw 'Isolated unsigned verification must remain repeatable after a delivery.'
    }
    if ((Get-Content $package -Raw).Trim() -ne 'existing artifact') { throw 'Verification changed an existing delivery.' }
    Set-Content -Encoding UTF8 $project ($originalProject -replace '<FileVersion>[^<]+</FileVersion>', '<FileVersion>0.0.1.0</FileVersion>')
    $rejected = $false
    try { $null = Assert-DesktopPackageVersion $project $manifest $history $package -VerificationOnly } catch { $rejected = $true }
    if (-not $rejected) { throw 'Verification must still reject mismatched versions.' }
    $recorded = Add-DesktopPackageHistory "# History`n`n## Windows 共用桌面开发包`n`n| old | date | hash |`n`n## macOS 开发包`n`nmac-row`n" $version 'stamp' 'digest'
    if ($recorded.IndexOf("| $version | stamp | ``digest`` |") -gt $recorded.IndexOf('## macOS 开发包')) {
        throw 'Windows record was inserted into another platform section.'
    }
    if (-not $recorded.EndsWith("mac-row`n")) { throw 'Existing Mac history changed.' }
    $rejected = $false
    try { Assert-DesktopPayload $directory $version } catch { $rejected = $true }
    if (-not $rejected) { throw 'Incomplete runtime accepted.' }
    Write-Host 'Package policy passed: delivery uniqueness, repeatable isolated verification, payload and section placement.'
} finally { Remove-Item -LiteralPath $directory -Recurse -Force }
