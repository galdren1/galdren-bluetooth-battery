[CmdletBinding()]
param([string] $Version)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    if (-not $Version) { $Version = ([xml](Get-Content -Raw Directory.Build.props)).Project.PropertyGroup.Version }
    if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw 'Expected a version in X.Y.Z format.' }
    dotnet run --project tests/Tests.csproj -c Release
    $publishOptions = @('-c','Release','-r','win-x64','--self-contained','-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=false',
        '-p:DebugType=none',"-p:Version=$Version",'-o','artifacts/publish')
    dotnet publish src/Galdren.Battery.csproj @publishOptions
    $assets = Get-Content -Raw 'src/obj/project.assets.json' | ConvertFrom-Json -AsHashtable
    $dependencies = $assets.project.frameworks.Values | ForEach-Object downloadDependencies
    function Copy-Notice($package, $notice, $destination) {
        $dependency = $dependencies | Where-Object name -eq $package | Select-Object -First 1
        $runtimeVersion = $dependency.version.TrimStart('[').Split(',')[0]
        $relative = Join-Path (Join-Path $package.ToLowerInvariant() $runtimeVersion) $notice
        $source = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $relative } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $source) { throw "Required notice $notice is missing from $package." }
        Copy-Item -LiteralPath $source -Destination "artifacts/publish/$destination" -Force
    }
    Copy-Notice 'Microsoft.NETCore.App.Runtime.win-x64' 'LICENSE.TXT' 'dotnet-license.txt'
    Copy-Notice 'Microsoft.NETCore.App.Runtime.win-x64' 'THIRD-PARTY-NOTICES.TXT' 'dotnet-notices.txt'
    Copy-Notice 'Microsoft.WindowsDesktop.App.Runtime.win-x64' 'LICENSE' 'windowsdesktop-license.txt'
    dotnet build installer/Setup.wixproj -c Release -p:Version=$Version
    $name = "galdren-bluetooth-battery-$Version-win-x64.msi"
    $msi = Get-ChildItem -LiteralPath 'installer/bin' -Recurse -Filter $name | Select-Object -First 1
    if (-not $msi) { throw "Setup output $name was not found." }
    [void](New-Item -ItemType Directory -Force artifacts/release)
    Copy-Item -LiteralPath $msi.FullName -Destination "artifacts/release/$name" -Force
    $hash = (Get-FileHash -LiteralPath "artifacts/release/$name" -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name" | Set-Content -Encoding ascii -LiteralPath "artifacts/release/$name.sha256"
}
finally { Pop-Location }
