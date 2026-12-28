# Run only in the sandbox after logon.ps1 loads ui.ps1.
$shots = 'C:\Harness\.work\out\shots'
New-Item -ItemType Directory -Force $shots | Out-Null

function Go([string] $Page) { Invoke-El (Find-El $w -Name $Page -Type ListItem); Start-Sleep 2 }
function Toggle([string] $Name, [bool] $On) {
    $t = (Find-El $w -Name $Name -Type Button).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if (($t.Current.ToggleState -eq 'On') -ne $On) { $t.Toggle() }
}
function Seek([int] $Seconds) { (Find-El $w -Id MediaSeekerSlider).GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue($Seconds) }
# real clicks: a button invoked through UI Automation takes keyboard focus and shows its tooltip
function Press([string] $Name) { Click-El (Find-El $w -Name $Name -Type Button); Start-Sleep 1 }
function Pause { Press 'Pause' }
function Open-Album([string] $Album) { Go 'Albums'; Invoke-El (Find-Prefix $w $Album); Start-Sleep 2 }
function Play-Song([string] $Album, [string] $Song) { Open-Album $Album; Click-El (Find-El $w -Name $Song -Id SongTitle) -Double; Start-Sleep 2 }

# At 125% scaling this is the tallest frame that fits the sandbox.
# A narrower window collapses the player controls.
function Size {
    Set-WindowFrame $w 0 0 1800 1100
    $f = Get-Frame $w
    if ($f.R - $f.L -ne 1800 -or $f.B - $f.T -ne 1100) { throw "Window is $($f.R - $f.L)x$($f.B - $f.T), not 1800x1100; is the display at 125% and the sandbox maximized?" }
    Start-Sleep 1
}
function Shot([string] $Name) {
    Park-Pointer
    # artwork decodes after a resize or page change
    Start-Sleep 4
    $f = Get-Frame $w
    Save-Shot "$shots\$Name.png" $f.L $f.T ($f.R - $f.L) ($f.B - $f.T)
}

# Seed during the first run. Closing Nagi here leaves the next launch without artwork.
. C:\Harness\onboard.ps1
$w = Get-AppWindow
. C:\Harness\seed.ps1
Size
Go 'Settings'
Toggle 'Insights' $true
Toggle 'Collapsible Player' $false

foreach ($theme in 'Light', 'Dark') {
    $t = $theme.ToLower()
    Go 'Settings'
    $combo = Find-El $w -Name 'Theme' -Type ComboBox
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    (Find-El $w -Name $theme -Type ListItem).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep 2

    Open-Album 'Still Water Sessions'
    Press 'Play all'
    Start-Sleep 2
    Seek 60
    Pause
    Go 'Library'
    Press 'Up Next'
    Shot "library-$t"
    Press 'Up Next'
    Go 'Albums'
    Shot "albums-$t"
    Go 'Insights'
    Shot "insights-$t"

    # the current line only lights up while playing
    Play-Song 'Marigold Static' 'Marigold Static'
    Press 'Lyrics'
    Seek 23
    Start-Sleep 5
    Pause
    Shot "lyrics-$t"

    Play-Song 'Token Machine' 'Token Machine'
    Seek 95
    Pause
    Shot "player-$t"
}

# The mini-player is captured for manual checks only.
Go 'Settings'
Toggle 'Minimize to Mini-Player' $true
Invoke-El (Find-El $w -Name 'Minimize' -Type Button)
Park-Pointer
Start-Sleep 3
Save-Screen "$shots\..\mini-player.png"
