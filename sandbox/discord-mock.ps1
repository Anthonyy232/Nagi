# Inside the sandbox: a stand-in for Discord's IPC pipe. Answers the handshake with READY and every frame with its nonce,
# and records each frame Nagi sends: one JSON line per frame in $Out.jsonl (opcode plus the payload as sent) and the
# raw bytes, header included, in $Out.bin.
param([string] $Out = 'C:\Harness\.work\out-network\discord-frames', [string] $Pipe = 'discord-ipc-0')
$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding $false
$jsonl = "$Out.jsonl"; $bin = "$Out.bin"; $log = "$Out.log"
function Note([string] $s) { [IO.File]::AppendAllText($log, "$(Get-Date -Format 'HH:mm:ss.fff') $s`r`n", $utf8) }

function Read-Exactly($Stream, [int] $Count) {
    $buf = New-Object byte[] $Count; $got = 0
    while ($got -lt $Count) {
        $n = $Stream.Read($buf, $got, $Count - $got)
        if ($n -le 0) { return $null }
        $got += $n
    }
    , $buf
}
function Send-Frame($Stream, [int] $Op, [string] $Json) {
    $body = $utf8.GetBytes($Json)
    $frame = New-Object byte[] (8 + $body.Length)
    [BitConverter]::GetBytes([int]$Op).CopyTo($frame, 0)
    [BitConverter]::GetBytes([int]$body.Length).CopyTo($frame, 4)
    $body.CopyTo($frame, 8)
    $Stream.Write($frame, 0, $frame.Length); $Stream.Flush()
    Note "sent op=$Op $Json"
}

Note "listening on \\.\pipe\$Pipe"
$session = 0
while ($true) {
    $server = New-Object IO.Pipes.NamedPipeServerStream($Pipe, [IO.Pipes.PipeDirection]::InOut, 1, [IO.Pipes.PipeTransmissionMode]::Byte, [IO.Pipes.PipeOptions]::None)
    $server.WaitForConnection()
    $session++
    Note "session $session connected"
    try {
        while ($true) {
            $header = Read-Exactly $server 8
            if (-not $header) { break }
            $op = [BitConverter]::ToInt32($header, 0)
            $len = [BitConverter]::ToInt32($header, 4)
            $body = if ($len -gt 0) { Read-Exactly $server $len } else { New-Object byte[] 0 }
            if ($null -eq $body) { break }
            $fs = [IO.File]::Open($bin, 'Append', 'Write', 'ReadWrite'); $fs.Write($header, 0, 8); $fs.Write($body, 0, $body.Length); $fs.Close()
            $raw = $utf8.GetString($body)
            [IO.File]::AppendAllText($jsonl, "{`"session`":$session,`"opcode`":$op,`"payload`":$raw}`n", $utf8)
            Note "recv op=$op len=$len $raw"
            switch ($op) {
                0 { Send-Frame $server 1 '{"cmd":"DISPATCH","evt":"READY","data":{"v":1,"user":{"id":"0","username":"mock"}}}' }
                1 {
                    $nonce = ($raw | ConvertFrom-Json).nonce
                    Send-Frame $server 1 ('{"cmd":"SET_ACTIVITY","evt":null,"nonce":' + (ConvertTo-Json ([string]$nonce)) + ',"data":{}}')
                }
                3 { Send-Frame $server 4 $raw }
            }
        }
    } catch { Note "session $session error: $_" }
    Note "session $session closed"
    $server.Dispose()
}
