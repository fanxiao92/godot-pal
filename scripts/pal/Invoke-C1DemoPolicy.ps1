# Local offline NDJSON external policy agent for M12-4 (#378) controlled C1 subsegment verification.
# Reads 1 PlaytestObservation JSON line per turn from stdin and writes 1 PlaytestAction JSON line to stdout.
# Zero cloud LLM SDKs, zero network calls, zero credentials.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

while ($null -ne ($line = [Console]::In.ReadLine())) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $obs = $line | ConvertFrom-Json
    $step = [int]$obs.stepIndex
    $probe = $obs.probe

    $action = if ($null -ne $probe -and [bool]$probe.dialogueActive) {
        [ordered]@{ kind = 'key_tap'; key = 'Enter'; repeat = 1; note = 'advance dialogue' }
    } elseif ($step -eq 0) {
        [ordered]@{ kind = 'key_hold'; key = 'Right'; holdMs = 200; note = 'explore step right' }
    } elseif ($step -eq 1) {
        [ordered]@{ kind = 'capture'; frameName = 'ai-subsegment-check'; allowBlackFrame = $false; note = 'verify frame via L3' }
    } else {
        [ordered]@{ kind = 'stop'; note = 'controlled C1 subsegment complete' }
    }

    [Console]::Out.WriteLine(($action | ConvertTo-Json -Compress))
    [Console]::Out.Flush()
    if ($action.kind -eq 'stop') { break }
}
