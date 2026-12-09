# On the host: builds Nagi from a checkout with its appsettings.json, runs it in Windows Sandbox with networking on against
# real services and collects the results.
#   powershell -ExecutionPolicy Bypass -File sandbox\run-network.ps1 <nagi-checkout>
param([Parameter(Mandatory)] [string] $Nagi, [int] $TimeoutMinutes = 60)
$ErrorActionPreference = 'Stop'
$Nagi = (Resolve-Path $Nagi).Path
$here = $PSScriptRoot
$work = Join-Path $here '.work'
$out = Join-Path $work 'out-network'

if (Get-Process WindowsSandboxRemoteSession, WindowsSandboxServer -ErrorAction SilentlyContinue) { throw 'Windows Sandbox is already running; only one can run at a time.' }

& "$here\cert.ps1" -Manifest "$Nagi\src\Nagi.WinUI\Package.appxmanifest" -OutDir $work
if (-not (Test-Path "$work\library")) { node "$here\library.cjs" "$work\library"; if ($LASTEXITCODE) { throw 'library.cjs failed' } }
if (-not (Test-Path "$work\real-library")) { & "$here\real-library.ps1" -Out "$work\real-library" }

# The same x64 Release package as run.ps1, but with the checkout's appsettings.json, which holds the online keys.
if (-not (Test-Path "$Nagi\src\Nagi.WinUI\appsettings.json")) { throw 'The checkout has no src\Nagi.WinUI\appsettings.json; online metadata needs it.' }
$pkg = Join-Path $work 'pkg-network'
if (Test-Path $pkg) { Remove-Item $pkg -Recurse -Force }
dotnet publish "$Nagi\src\Nagi.WinUI\Nagi.WinUI.csproj" -c Release -r win-x64 -p:Platform=x64 -nologo -v:q `
    -p:GenerateAppxPackageOnBuild=true -p:AppxBundle=Never -p:UapAppxPackageBuildMode=SideloadOnly `
    -p:AppxPackageSigningEnabled=true -p:PackageCertificateKeyFile="$work\nagi-test.pfx" -p:PackageCertificatePassword= `
    -p:AppxPackageDir="$pkg\\" | Tee-Object "$work\publish-network.log"
if ($LASTEXITCODE) { throw 'Build failed' }
Copy-Item (Get-ChildItem $pkg -Recurse -Filter *.msix | Select-Object -First 1).FullName "$work\Nagi-network.msix" -Force
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead("$work\Nagi-network.msix")
$hasSettings = [bool]$zip.GetEntry('appsettings.json')
$zip.Dispose()
if (-not $hasSettings) { throw 'The package has no appsettings.json.' }

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
@"
<Configuration>
  <vGPU>Enable</vGPU>
  <Networking>Enable</Networking>
  <MemoryInMB>8192</MemoryInMB>
  <MappedFolders>
    <MappedFolder><HostFolder>$here</HostFolder><SandboxFolder>C:\Harness</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -ExecutionPolicy Bypass -File C:\Harness\logon-network.ps1</Command></LogonCommand>
</Configuration>
"@ | Set-Content "$work\nagi-network.wsb" -Encoding UTF8
Start-Process WindowsSandbox.exe "$work\nagi-network.wsb"

Add-Type @'
using System; using System.Runtime.InteropServices;
public static class SandboxWindow {
  [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int ht, uint f);
  public static void Unminimize(IntPtr h) { if (IsIconic(h)) { ShowWindow(h, 4); SetWindowPos(h, (IntPtr)1, 0, 0, 0, 0, 0x13); } }
  public static void Maximize(IntPtr h) { ShowWindow(h, 3); SetWindowPos(h, (IntPtr)1, 0, 0, 0, 0, 0x13); }
}
'@
$end = (Get-Date).AddMinutes($TimeoutMinutes)
$maximized = $false
while (-not (Test-Path "$out\done")) {
    if ((Get-Date) -gt $end) { throw "No result after $TimeoutMinutes minutes; see $out\logon.log" }
    Get-Process WindowsSandboxRemoteSession -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0 | ForEach-Object {
        if (-not $maximized) { [SandboxWindow]::Maximize($_.MainWindowHandle); $maximized = $true }
        [SandboxWindow]::Unminimize($_.MainWindowHandle)
    }
    Start-Sleep 2
}
Start-Sleep 20
Get-Process WindowsSandboxRemoteSession, WindowsSandboxServer -ErrorAction SilentlyContinue | Stop-Process -Force
while (Get-Process vmmemWindowsSandbox -ErrorAction SilentlyContinue) { Start-Sleep 2 }
Get-Content "$out\results.txt"
if (Select-String -Path "$out\logon.log", "$out\results.txt" -Pattern '^FAIL' -Quiet) { throw "Some checks failed; see $out" }
