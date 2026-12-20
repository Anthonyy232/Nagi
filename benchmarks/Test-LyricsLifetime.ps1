$ErrorActionPreference = 'Stop'

if ($env:USERNAME -ne 'WDAGUtilityAccount' -or !(Test-Path -LiteralPath 'C:\Harness\onboard.ps1') -or
    !(Get-Command -Name Find-El -CommandType Function -ErrorAction SilentlyContinue) -or
    (Get-Process -Name Nagi -ErrorAction SilentlyContinue)) {
    throw 'Run this in place of capture.ps1 in the media branch Windows Sandbox harness, after setup.ps1 and ui.ps1.'
}

$song = @(Get-ChildItem -LiteralPath C:\Music -Recurse -File -Filter '*Afterglow Avenue.mp3')
if ($song.Count -ne 1) { throw 'Expected the Afterglow Avenue demo track.' }
$sidecar = [IO.Path]::ChangeExtension($song[0].FullName, '.lrc')
if (Test-Path -LiteralPath $sidecar) { throw 'Expected a fresh demo library.' }

0..799 | ForEach-Object {
    $at = [TimeSpan]::FromMilliseconds($_ * 250).ToString('mm\:ss\.ff')
    $word = [TimeSpan]::FromMilliseconds($_ * 250 + 120).ToString('mm\:ss\.ff')
    "[$at]<$at>Phrase <$word>$($_.ToString('0000'))"
    if ($_ % 3 -eq 1) { "[$at]Translation $_" }
} | Set-Content -LiteralPath $sidecar -Encoding UTF8

. C:\Harness\onboard.ps1
$window = Get-AppWindow
$list = Find-El $window -Id SongsListView
$row = Find-Prefix $list 'Afterglow Avenue'
Invoke-El (Find-El $row -Name Play -Type Button)
$pause = Find-El $window -Name Pause -Type Button
Start-Sleep -Seconds 1
Invoke-El $pause
Start-Sleep -Seconds 1
$seek = Find-El $window -Name Seek -Type Slider
$range = [System.Windows.Automation.RangeValuePattern]::Pattern
$position = $seek.GetCurrentPattern($range)
$position.SetValue(25.125)
$lyrics = Find-El $window -Name Lyrics -Type Button
$player = Get-Process -Name Nagi
Start-Sleep -Seconds 1

$samples = foreach ($cycle in 1..100) {
    Invoke-El $lyrics
    Start-Sleep -Milliseconds 350
    $view = Find-El $window -Id LyricsScrollViewer
    $line = Find-El $view -Name 'Phrase 0100' -Type Text
    if ($line.Current.BoundingRectangle.IsEmpty) { throw "Missing active lyric at cycle $cycle." }
    Invoke-El $lyrics
    Start-Sleep -Milliseconds 300
    $null = Find-El $window -Id SongsListView
    $player.Refresh()
    if ($cycle % 10 -eq 0) {
        Write-Host "$cycle cycles, $($player.PrivateMemorySize64) private bytes, $($player.HandleCount) handles"
    }
    $player.PrivateMemorySize64
}

$early = ($samples[10..19] | Measure-Object -Average).Average
$late = ($samples[90..99] | Measure-Object -Average).Average
$growth = [long]($late - $early)
Write-Host "Mean private memory changed by $growth bytes from cycles 11-20 to 91-100."
if ($growth -gt 96MB) { throw 'Repeated visits to lyrics retained more than 96 MiB.' }

Invoke-El $lyrics
$bar = Find-El $window -Id LyricsProgressBar -Type ProgressBar
$progress = $bar.GetCurrentPattern($range)
foreach ($at in 25.125, 25.225, 25.025) {
    $position.SetValue($at)
    $expected = 100 * ($at - 25) / 0.25
    $limit = [DateTime]::UtcNow.AddSeconds(3)
    while ([Math]::Abs($progress.Current.Value - $expected) -gt 1) {
        if ([DateTime]::UtcNow -ge $limit) { throw "Paused at $at seconds, expected $expected% line progress." }
        Start-Sleep -Milliseconds 50
    }
}
Invoke-El $lyrics
