# Inside the sandbox, after logon-network.ps1 has installed Nagi: drives everything that talks to the network, closes the
# app while work is in flight, and writes one PASS/FAIL/INFO line per check to results.txt, with evidence beside it.
# Run from logon-network.ps1; ui.ps1 must be dot-sourced first.
$out = 'C:\Harness\.work\out-network'
$shots = "$out\shots"
$ev = "$out\evidence"
New-Item -ItemType Directory -Force $shots, $ev | Out-Null
$fam = (Get-AppxPackage 48743Nagi.Nagi).PackageFamilyName
$appData = "$env:LOCALAPPDATA\Packages\$fam\LocalState"
. C:\Harness\db.ps1

function Result([string] $Id, [string] $Status, [string] $Text) {
    "$Status $Id $Text" | Tee-Object -FilePath "$out\results.txt" -Append
}
function Check([string] $Id, [bool] $Ok, [string] $Text) { Result $Id $(if ($Ok) { 'PASS' } else { 'FAIL' }) $Text }
function Shot([string] $Name) { Park-Pointer; Start-Sleep 2; Save-Screen "$shots\$Name.png" }
function Texts { Find-El $w -Type Text -All -Timeout 2 | ForEach-Object { $_.Current.Name } | Where-Object { $_ } }
# A failed scenario records the screen and the UI tree, then the run goes on with the next one.
function Scenario([string] $Id, [scriptblock] $Body) {
    Write-Host "=== $Id $(Get-Date -Format T)"
    try { & $Body } catch {
        Result $Id 'FAIL' "exception: $_ (line $($_.InvocationInfo.ScriptLineNumber))"
        Shot "$Id-failure"
        Show-Tree $w 40 | Set-Content "$ev\$Id-failure.tree.txt" -Encoding UTF8
    }
}

function Go([string] $Page) { Invoke-El (Find-El $w -Name $Page -Type ListItem); Start-Sleep 2 }
function Press([string] $Name) { Click-El (Find-El $w -Name $Name -Type Button); Start-Sleep 1 }
# A setting's switch, not the expander or card around it that has the same name.
function Get-Toggle([string] $Name) {
    $el = Find-El $w -Name $Name -Type Button -All | Where-Object { $_.Current.ClassName -eq 'ToggleSwitch' } | Select-Object -First 1
    if (-not $el) { throw "No switch '$Name'" }
    $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
}
function Toggle([string] $Name, [bool] $On) {
    $t = Get-Toggle $Name
    if (($t.Current.ToggleState -eq 'On') -ne $On) { $t.Toggle() }
    Start-Sleep -Milliseconds 500
}
function Is-On([string] $Name) { (Get-Toggle $Name).Current.ToggleState -eq 'On' }
function Set-Text($El, [string] $Text) { $El.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Text) }
function Range($El) { $El.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern) }
function Play-Song([string] $Album, [string] $Song) {
    Go 'Albums'; Invoke-El (Find-Prefix $w $Album); Start-Sleep 3
    Click-El (Find-El $w -Name $Song -Id SongTitle) -Double; Start-Sleep 3
}
function Position { try { (Range (Find-El $w -Id MediaSeekerSlider -Timeout 3)).Current.Value } catch { -1 } }

function Start-Nagi([string] $Id) {
    Start-Process "shell:AppsFolder\$fam!App"
    $script:w = Get-AppWindow -Timeout 90
    Set-WindowFrame $w 0 0 1500 1000
    $rows = try { Find-El $w -Id SongsListView -Timeout 90 | Out-Null; (Find-El $w -Id SongTitle -All -Timeout 10).Count } catch { 0 }
    Check $Id ($rows -gt 0) "relaunched, library list shows $rows song rows"
}

# Closes the main window as a user does: the process must leave within 15 s, with exit code 0 and no crash in the event log.
function Close-Nagi([string] $Id) {
    $p = Get-Process Nagi | Select-Object -First 1
    $null = $p.Handle
    $t0 = Get-Date
    $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    $exited = $p.WaitForExit(60000)
    $secs = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1)
    if (-not $exited) { Shot "$Id-hung"; Stop-Process -Id $p.Id -Force }
    Start-Sleep 3
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $t0.AddSeconds(-5) } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in '.NET Runtime', 'Application Error', 'Windows Error Reporting', 'Application Hang' -and $_.Message -match 'Nagi' })
    $events | ForEach-Object { "[$($_.TimeCreated)] $($_.ProviderName) $($_.Id)`n$($_.Message)`n" } | Set-Content "$ev\$Id-events.txt"
    $code = if ($exited) { $p.ExitCode } else { 'killed' }
    Check $Id ($exited -and $secs -le 15 -and "$code" -eq '0' -and -not $events) "exited in ${secs}s, exit code $code, $($events.Count) crash events"
}

function Card-Names { @(Find-El (Find-El $w -Id CollectionGrid) -Type ListItem -All -Timeout 3 | ForEach-Object { $_.Current.Name }) }
function Server-Card([string] $Name) { Find-El (Find-El $w -Id CollectionGrid) -Type ListItem -All -Timeout 3 | Where-Object { $_.Current.Name -eq $Name } | Select-Object -First 1 }

# Folders > Add > Music Server. Returns the new server's card name, or nothing if the dialog would not take it.
function Add-Server([string] $Id, [string] $Kind, [string] $Url, [string] $User, [string] $Password) {
    Go 'Folders'
    $before = Card-Names
    (Find-El $w -Name 'Add a music folder or server').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep 1
    Invoke-El (Find-El $w -Name 'Music Server' -Type MenuItem)
    Start-Sleep 2
    (Find-El $w -Name $Kind -Type RadioButton).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Set-Text (Find-El $w -Name 'Server Address' -Type Edit) $Url
    Set-Text (Find-El $w -Name 'User Name' -Type Edit) $User
    if ($Password) { (Find-El $w -Name 'Password' -Type Edit).SetFocus(); Start-Sleep -Milliseconds 300; Send-Keys $Password }
    Shot "$Id-dialog"
    Invoke-El (Find-El $w -Name 'Add' -Type Button -All | Where-Object { $_.Current.IsEnabled } | Select-Object -Last 1)
    $end = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $end) {
        Start-Sleep 1
        if (-not (Find-El $w -Name 'Server Address' -Type Edit -All -Timeout 1)) {
            Start-Sleep 3
            return Card-Names | Where-Object { $before -notcontains $_ } | Select-Object -First 1
        }
    }
    Texts | Set-Content "$ev\$Id-dialog-texts.txt" -Encoding UTF8
    Shot "$Id-dialog-stuck"
    Invoke-El (Find-El $w -Name 'Cancel' -Type Button -Timeout 3)
}

# Waits for the server's card to show a song count, then plays its first song for ~20 s.
function Sync-And-Play([string] $Id, [string] $Card, [int] $Wait) {
    $end = (Get-Date).AddSeconds($Wait)
    do {
        Go 'Folders'
        $el = Server-Card $Card
        $text = if ($el) { (Find-El $el -Type Text -All -Timeout 2 | ForEach-Object { $_.Current.Name }) -join ' | ' } else { '' }
        if ($text -match '[1-9][\d,]* song') { break }
        Start-Sleep 8
    } while ((Get-Date) -lt $end)
    Check "$Id-sync" ($text -match '[1-9][\d,]* song') "card: $text"
    Shot "$Id-folders"
    Invoke-El $el
    Start-Sleep 4
    $first = Find-El $w -Id SongTitle -Timeout 30
    Click-El $first -Double
    Start-Sleep 22
    $pos = Position
    Shot "$Id-playing"
    Check "$Id-play" ($pos -ge 8) "played '$($first.Current.Name)' for ~22 s, seek bar at $([math]::Round($pos)) s"
    Press 'Pause'
}

function Rescan {
    Go 'Settings'
    Invoke-El (Find-El $w -Name 'Rescan Library' -Type Button)
    Invoke-El (Find-El $w -Name 'Rescan' -Type Button)
}

Scenario 'network' {
    $probes = 'https://api.github.com/zen', 'https://lrclib.net/api/search?q=karma+police', 'https://demo.jellyfin.org/stable/System/Info/Public',
        'https://demo.navidrome.org/rest/ping.view?f=json', 'https://github.com/Anthonyy232/Nagi/releases/download/romanization-packs/catalog.json'
    $ok = 0
    foreach ($u in $probes) {
        $line = try { $r = Invoke-WebRequest $u -UseBasicParsing -TimeoutSec 30; $ok++; "$u -> $($r.StatusCode)" } catch { "$u -> $_" }
        Add-Content "$ev\network.txt" $line
    }
    Check 'network' ($ok -eq $probes.Count) "$ok/$($probes.Count) services answered"
}
if (-not (Select-String "$out\results.txt" -Pattern '^PASS network' -Quiet)) { throw 'The sandbox has no network.' }

# The stand-in for Discord has to listen before Nagi starts.
Start-Process powershell.exe '-ExecutionPolicy Bypass -File C:\Harness\discord-mock.ps1' -WindowStyle Hidden
Start-Sleep 2

Scenario 'onboard' {
    . C:\Harness\onboard.ps1
    $script:w = Get-AppWindow
    Set-WindowFrame $w 0 0 1500 1000
    Check 'onboard' $true "library ready with $((Find-El $w -Id SongTitle -All).Count) song rows"

    Shot 'onboard'
}

Scenario 'settings' {
    Go 'Settings'
    Toggle 'Hide to System Tray' $false
    Toggle 'Retrieve Online Metadata' $true
    Toggle 'Fetch Online Lyrics' $true
    Toggle 'Discord' $true
    Toggle 'Hide Discord Status When Paused' $true
    Toggle 'Genres' $false
    $combo = Find-El $w -Name 'Theme' -Type ComboBox
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    (Find-El $w -Name 'Dark' -Type ListItem).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    (Range (Find-El $w -Name 'Preamp' -Type Slider)).SetValue(4)
    $band = Find-El $w -Type Slider -All | Where-Object { $_.Current.Name -match 'Hz$' } | Select-Object -First 1
    (Range $band).SetValue(5)
    $script:bandName = $band.Current.Name
    $t = Texts
    Check 'integrations' (($t -contains 'ListenBrainz') -and -not ($t -match 'Last\.fm')) 'Settings lists ListenBrainz and nothing for Last.fm'
    Shot 'settings'
}

Scenario 'lyrics' {
    Play-Song 'OK Computer' 'Karma Police'
    Press 'Lyrics'
    $end = (Get-Date).AddSeconds(60)
    do { Start-Sleep 4; $t = (Texts) -join "`n" } while ($t -notmatch '(?i)arrest this man' -and (Get-Date) -lt $end)
    Shot 'lyrics'
    Check 'lyrics' ($t -match '(?i)arrest this man') 'Karma Police lyrics fetched online and shown'
    # with Hide When Paused, a pause clears the Discord activity and resuming sets it again
    Press 'Pause'; Start-Sleep 5
    Press 'Play'; Start-Sleep 5
}

Scenario 'artist' {
    foreach ($artist in 'Radiohead', 'Queen') {
        Go 'Artists'
        Invoke-El (Find-Prefix $w $artist)
        $end = (Get-Date).AddSeconds(60)
        do { Start-Sleep 4; $bio = Texts | Where-Object { $_.Length -gt 150 } | Select-Object -First 1 } while (-not $bio -and (Get-Date) -lt $end)
        Shot "artist-$artist"
        Check "artist-$artist" ([bool]$bio) "biography: $(if ($bio) { $bio.Substring(0, 80) })"
    }
    Go 'Albums'
    Shot 'albums'
}

Scenario 'jellyfin' {
    $card = Add-Server 'jellyfin' 'Jellyfin' 'https://demo.jellyfin.org/stable' 'demo' ''
    Check 'jellyfin-add' ([bool]$card) "added as '$card'"
    if ($card) { Sync-And-Play 'jellyfin' $card 300 }
}

Scenario 'navidrome' {
    $script:navidrome = Add-Server 'navidrome' 'Navidrome or another OpenSubsonic server' 'https://demo.navidrome.org' 'demo' 'demo'
    Check 'navidrome-add' ([bool]$navidrome) "added as '$navidrome'"
    # its first sync runs for minutes: close in the middle of it
    Start-Sleep 3
    Close-Nagi 'close-during-sync'
    Start-Nagi 'relaunch-after-sync'
    if ($navidrome) { Sync-And-Play 'navidrome' $navidrome 420 }
}

Scenario 'close-during-artist-fetch' {
    Go 'Artists'
    Invoke-El (Find-Prefix $w 'Daft Punk')
    Start-Sleep -Milliseconds 700
    Close-Nagi 'close-during-artist-fetch'
}

# A second library folder, written straight into the database (UI Automation cannot type into the folder picker), and a
# rescan of every folder that is still running when the window closes.
Scenario 'close-during-scan' {
    1..6 | ForEach-Object { Copy-Item C:\Harness\.work\library "C:\Big\Copy $_" -Recurse }
    Invoke-NagiSql "INSERT INTO Folders (Id, Name, Path, LastModifiedDate, ParentFolderId) VALUES ('$(([guid]::NewGuid()).ToString().ToUpper())', 'Big', 'C:\Big', NULL, NULL);"
    Start-Nagi 'relaunch-with-seeded-folder'
    Rescan
    Start-Sleep 2
    Shot 'close-during-scan'
    Close-Nagi 'close-during-scan'
    Start-Nagi 'relaunch-after-scan'
    Rescan
    Find-El $w -Name 'Rescan Complete' -Timeout 300 | Out-Null
    Invoke-El (Find-El $w -Name 'OK' -Type Button)
    $songs = Get-NagiNumber "SELECT count(*) FROM Songs WHERE FilePath LIKE 'C:\Big\%'"
    Check 'seeded-folder-scanned' ($songs -gt 0) "$songs songs from C:\Big after a full rescan"
}

Scenario 'settings-persisted' {
    Go 'Settings'
    $theme = (Find-El $w -Name 'Theme' -Type ComboBox).GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()[0].Current.Name
    $checks = [ordered]@{
        'hide to tray off' = -not (Is-On 'Hide to System Tray')
        'online metadata on' = Is-On 'Retrieve Online Metadata'
        'Discord on' = Is-On 'Discord'
        'Genres hidden' = -not (Is-On 'Genres')
        'theme Dark' = $theme -eq 'Dark'
        'preamp 4' = [math]::Abs((Range (Find-El $w -Name 'Preamp' -Type Slider)).Current.Value - 4) -lt 0.01
        "$bandName 5" = [math]::Abs((Range (Find-El $w -Name $bandName -Type Slider)).Current.Value - 5) -lt 0.01
    }
    Check 'settings-persisted' (-not ($checks.Values -contains $false)) (($checks.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ', ')
}

Scenario 'final-close' {
    Play-Song 'Discovery' 'One More Time'
    Start-Sleep 6
    Press 'Pause'
    Start-Sleep 4
    Close-Nagi 'final-close'
}

# Every frame Nagi wrote must parse, use snake_case keys and leave out nulls; there must be a handshake, an activity and a
# cleared activity (the pause above, with Hide When Paused on).
Scenario 'discord' {
    $problems = New-Object 'System.Collections.Generic.List[string]'
    function Walk($node, [string] $at) {
        if ($null -eq $node) { $problems.Add("null at $at"); return }
        if ($node -is [System.Management.Automation.PSCustomObject]) {
            foreach ($p in $node.PSObject.Properties) {
                if ($p.Name -cnotmatch '^[a-z0-9]+(_[a-z0-9]+)*$') { $problems.Add("key '$($p.Name)' at $at") }
                Walk $p.Value "$at.$($p.Name)"
            }
        } elseif ($node -is [array]) { $i = 0; foreach ($x in $node) { Walk $x "$at[$i]"; $i++ } }
    }
    $frames = @(Get-Content "$out\discord-frames.jsonl" -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
    $frames | ForEach-Object { Walk $_.payload 'payload' }
    $handshakes = @($frames | Where-Object opcode -eq 0).Count
    $activities = @($frames | Where-Object { $_.payload.args.activity }).Count
    $cleared = @($frames | Where-Object { $_.payload.cmd -eq 'SET_ACTIVITY' -and -not $_.payload.args.activity }).Count
    Check 'discord' ($handshakes -and $activities -and $cleared -and -not $problems.Count) "$($frames.Count) frames: $handshakes handshakes, $activities activities, $cleared cleared; $($problems -join '; ')"
}
