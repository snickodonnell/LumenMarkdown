$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$dist = Join-Path $root "dist"

# Windows PowerShell doesn't stop when a program fails, so every step checks its exit code.
# Without this, failing tests would still produce an installer.
function Invoke-Step([string]$Name, [scriptblock]$Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE. No installer was built." }
}

Invoke-Step "Core tests" { dotnet run --project (Join-Path $root "tests\LumenMarkdown.Tests\LumenMarkdown.Tests.csproj") -c Release }
Invoke-Step "UI tests" { dotnet run --project (Join-Path $root "tests\LumenMarkdown.UiTests\LumenMarkdown.UiTests.csproj") -c Release }

# Start clean so files from an earlier build can't end up in the installer.
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
Invoke-Step "Publish" { dotnet publish (Join-Path $root "src\LumenMarkdown\LumenMarkdown.csproj") -c Release -r win-x64 --self-contained false -p:DebugType=None -o $dist }
Invoke-Step "Installer build" { dotnet build (Join-Path $root "installer\LumenMarkdown.Installer.wixproj") -c Release }

Write-Host "Installer built in $root\installer-output"