# On the host: quiet tones tagged as real, well-known songs, so online artist, album art and lyrics lookups return data.
# No embedded cover art, so album art has to come from the online providers.
param([Parameter(Mandatory)] [string] $Out)
$ErrorActionPreference = 'Stop'
$songs = @(
    @('Radiohead', 'OK Computer', 1997, 'Karma Police', '4:21', 6),
    @('Radiohead', 'OK Computer', 1997, 'Paranoid Android', '6:27', 2),
    @('Daft Punk', 'Discovery', 2001, 'One More Time', '5:20', 1),
    @('Queen', 'A Night at the Opera', 1975, 'Bohemian Rhapsody', '5:55', 11),
    @('YOASOBI', 'THE BOOK', 2021, '夜に駆ける', '4:21', 2)
)
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
foreach ($s in $songs) {
    $artist, $album, $year, $title, $len, $track = $s
    $dir = Join-Path $Out "$artist\$album"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $m, $sec = $len -split ':'
    $d = [int]$m * 60 + [int]$sec
    $file = Join-Path $dir ('{0:D2} {1}.mp3' -f $track, $title)
    ffmpeg -v error -y -f lavfi -i "sine=f=330:d=$($d):sample_rate=22050" -af volume=0.05 -c:a libmp3lame -b:a 32k -ac 1 -id3v2_version 3 `
        -metadata "title=$title" -metadata "artist=$artist" -metadata "album_artist=$artist" -metadata "album=$album" `
        -metadata "date=$year" -metadata "track=$track" $file
    if ($LASTEXITCODE) { throw "ffmpeg failed for $title" }
}
"$($songs.Count) real-tagged songs in $Out"
