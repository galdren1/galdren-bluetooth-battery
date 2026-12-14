[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Installer,
    [Parameter(Mandatory)] [string] $PreviousInstaller
)

$ErrorActionPreference = 'Stop'
$product = 'Bluetooth Battery'
$app = 'Galdren.Battery.exe'
$registry = "HKCU:\Software\GALDREN STUDIO\$product\Installer"
$settings = Join-Path $env:LOCALAPPDATA "GALDREN STUDIO\$product\settings.json"
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) "$product.lnk"
$startup = Join-Path ([Environment]::GetFolderPath('Startup')) "$product.lnk"
$testRoot = Join-Path ([IO.Path]::GetTempPath()) "galdren-smoke-$([guid]::NewGuid().ToString('N'))"
$location = Join-Path $testRoot 'Custom Install'
$initial = (Resolve-Path -LiteralPath $PreviousInstaller).Path
$upgrade = (Resolve-Path -LiteralPath $Installer).Path
$installed = $null
$process = $null
$fixture = '{"Language":"en","Theme":"dark"}'

function Invoke-Msi($Action, $File, $Options = '') {
    $log = Join-Path $testRoot ((Split-Path -Leaf $File) + '.' + $Action.TrimStart('/') + '.log')
    $arguments = '{0} "{1}" /qn /norestart /l*v "{2}" {3}' -f $Action, $File, $log, $Options
    $run = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -Wait -PassThru
    if ($run.ExitCode -eq 3010) {
        Write-Warning 'Windows Installer reported success with a pending restart. The script will still verify the files and shortcuts.'
    }
    elseif ($run.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $log) { Get-Content -Tail 35 -LiteralPath $log | Write-Host }
        throw "Windows Installer returned $($run.ExitCode). See $log"
    }
}

if (@(Test-Path -LiteralPath $registry,$settings,$startMenu,$startup) -contains $true) {
    throw 'Run this smoke test under a Windows user without an existing copy of the app or its settings.'
}
[void](New-Item -ItemType Directory -Path $testRoot)
try {
    Invoke-Msi '/i' $initial ('INSTALLFOLDER="{0}" ADDLOCAL=Program,Startup' -f $location)
    $installed = $initial
    $binary = Join-Path $location $app
    foreach ($path in @($binary, $startMenu, $startup)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $path" }
    }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($startup)
    if ($shortcut.TargetPath -ne $binary -or $shortcut.Arguments -ne '--background') { throw 'Incorrect sign-in shortcut.' }
    Write-Host 'PASS per-user install, custom directory, Start menu and opt-in startup'
    $process = Start-Process -FilePath $binary -ArgumentList '--background' -PassThru
    Start-Sleep -Seconds 4
    if ($process.HasExited) { throw "First start failed with $($process.ExitCode)." }
    $second = Start-Process -FilePath $binary -Wait -PassThru
    if ($second.ExitCode -ne 0) { throw "Second launch failed with $($second.ExitCode)." }
    if ($process.HasExited) { throw 'The first instance exited on repeat launch.' }
    Write-Host 'PASS first start, background mode and single-instance restart'
    Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
    $process.WaitForExit()
    $process = $null
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $settings))
    Set-Content -LiteralPath $settings -Value $fixture -NoNewline -Encoding utf8NoBOM
    Invoke-Msi '/i' $upgrade
    $installed = $upgrade
    foreach ($path in @($binary, $startMenu, $startup, $settings)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Upgrade lost $path" }
    }
    if ((Get-Content -Raw -LiteralPath $settings) -cne $fixture) { throw 'Upgrade changed user preferences.' }
    $targetVersion = ((Split-Path -Leaf $upgrade) -split '-win-x64\.msi')[0].Split('-')[-1]
    if ((Get-Item -LiteralPath $binary).VersionInfo.FileVersion -notlike "$targetVersion.*") {
        throw 'Upgraded application binary version does not match the MSI.'
    }
    Write-Host 'PASS in-place upgrade retains user preferences and shortcuts'
    Invoke-Msi '/x' $upgrade
    $installed = $null
    foreach ($path in @($binary, $startMenu, $startup)) {
        if (Test-Path -LiteralPath $path) { throw "Uninstall left $path" }
    }
    if ((Get-ItemProperty -LiteralPath $registry -ErrorAction SilentlyContinue).InstallLocation) {
        throw 'Uninstall left the installation location registration.'
    }
    Write-Host 'PASS uninstall removes executable, shortcuts and installer registration'
}
finally {
    if ($process -and -not $process.HasExited) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $settings -PathType Leaf) { Remove-Item -LiteralPath $settings -Force }
    if ($installed) { Invoke-Msi '/x' $installed }
}
