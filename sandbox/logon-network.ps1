# The sandbox's logon command for run-network.ps1: installs Nagi with its online keys, adds the real-tagged songs to the
# demo library, runs network.ps1, collects the app's logs, database and the event log, then shuts the sandbox down.
$work = 'C:\Harness\.work'
$out = "$work\out-network"
Start-Transcript "$out\logon.log"
try {
    reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock /v AllowDevelopmentWithoutDevLicense /t REG_DWORD /d 1 /f | Out-Null
    Import-Certificate -FilePath "$work\nagi-test.cer" -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    Copy-Item "$work\Nagi-network.msix" C:\Nagi.msix
    Add-AppxPackage C:\Nagi.msix
    Copy-Item "$work\library" C:\Music -Recurse
    Copy-Item "$work\real-library" C:\Music\Real -Recurse
    . C:\Harness\ui.ps1
    . C:\Harness\network.ps1
} catch {
    "FAILED: $_`n$($_.ScriptStackTrace)"
    Save-Screen "$out\failure.png"
}
Get-Process Nagi -ErrorAction SilentlyContinue | Stop-Process -Force
$state = "$env:LOCALAPPDATA\Packages\$((Get-AppxPackage 48743Nagi.Nagi).PackageFamilyName)\LocalState"
Copy-Item "$state\Logs" "$out\logs" -Recurse -ErrorAction SilentlyContinue
Copy-Item "$state\nagi.db*" $out -ErrorAction SilentlyContinue
Get-WinEvent -LogName Application -MaxEvents 300 -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -in '.NET Runtime', 'Application Error', 'Windows Error Reporting', 'Application Hang' } |
    ForEach-Object { "[$($_.TimeCreated)] $($_.ProviderName) $($_.Id)`n$($_.Message)`n" } | Set-Content "$out\application-events.txt"
Stop-Transcript
'done' | Set-Content "$out\done"
shutdown /s /t 0
