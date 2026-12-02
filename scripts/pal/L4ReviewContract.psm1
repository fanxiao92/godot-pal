# Structured L4 visual review report contract & sanitized Markdown renderer (ADR-0012 / ADR-0013 / M12-5 #379).
Set-StrictMode -Version Latest

$script:AllowedL4Severities = @('P0', 'P1', 'P2', 'Exempt')

function Test-L4ReviewReport {
    param(
        [Parameter(Mandatory)][psobject]$Report
    )
    $errors = [Collections.Generic.List[string]]::new()

    if (-not $Report.PSObject.Properties['schemaVersion'] -or [int]$Report.schemaVersion -ne 1) {
        $errors.Add('schemaVersion must be 1.')
    }
    foreach ($req in @('bundleManifest', 'commitSha', 'reviewedAtUtc', 'anchorsChecked', 'findings', 'summary')) {
        if (-not $Report.PSObject.Properties[$req]) {
            $errors.Add("Missing required property '$req'.")
        }
    }

    # Ensure zero private absolute host paths leak into report
    $serialized = $Report | ConvertTo-Json -Depth 10 -Compress
    if ($serialized -match '[A-Za-z]:\\\\Users\\\\' -or $serialized -match '/Users/' -or $serialized -match '/home/') {
        $errors.Add('L4 review report must not contain private absolute user paths.')
    }

    $p0 = 0; $p1 = 0; $p2 = 0; $exempt = 0
    if ($Report.PSObject.Properties['findings'] -and $null -ne $Report.findings) {
        foreach ($f in @($Report.findings)) {
            $sev = if ($f.PSObject.Properties['severity']) { [string]$f.severity } else { '' }
            if ($sev -notin $script:AllowedL4Severities) {
                $errors.Add("Invalid finding severity '$sev'. Allowed: $($script:AllowedL4Severities -join ', ').")
            }
            switch ($sev) {
                'P0'     { $p0++ }
                'P1'     { $p1++ }
                'P2'     { $p2++ }
                'Exempt' { $exempt++ }
            }
        }
    }

    if ($Report.PSObject.Properties['summary'] -and $null -ne $Report.summary) {
        if ([int]$Report.summary.p0Count -ne $p0) { $errors.Add("summary.p0Count ($($Report.summary.p0Count)) does not match findings P0 count ($p0).") }
        if ([int]$Report.summary.p1Count -ne $p1) { $errors.Add("summary.p1Count ($($Report.summary.p1Count)) does not match findings P1 count ($p1).") }
        if ([int]$Report.summary.p2Count -ne $p2) { $errors.Add("summary.p2Count ($($Report.summary.p2Count)) does not match findings P2 count ($p2).") }
        if ([int]$Report.summary.exemptCount -ne $exempt) { $errors.Add("summary.exemptCount ($($Report.summary.exemptCount)) does not match findings Exempt count ($exempt).") }
        $expectedZeroed = ($p0 -eq 0 -and $p1 -eq 0)
        if ([bool]$Report.summary.p0P1Zeroed -ne $expectedZeroed) {
            $errors.Add("summary.p0P1Zeroed ($($Report.summary.p0P1Zeroed)) does not match expected ($expectedZeroed).")
        }
    }

    return [ordered]@{
        valid  = ($errors.Count -eq 0)
        errors = @($errors)
        counts = [ordered]@{ p0 = $p0; p1 = $p1; p2 = $p2; exempt = $exempt; p0P1Zeroed = ($p0 -eq 0 -and $p1 -eq 0) }
    }
}

function Format-L4ReviewMarkdown {
    param(
        [Parameter(Mandatory)][psobject]$Report
    )
    $check = Test-L4ReviewReport -Report $Report
    if (-not $check.valid) {
        throw "Invalid L4 review report: $($check.errors -join '; ')"
    }

    $sb = [Text.StringBuilder]::new()
    [void]$sb.AppendLine('## L4 Visual Review & Reference Oracle Summary (Sanitized)')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine("- **Commit**: ``$($Report.commitSha)``")
    [void]$sb.AppendLine("- **Reviewed At (UTC)**: $($Report.reviewedAtUtc)")
    [void]$sb.AppendLine("- **Severity Counts**: P0=$($check.counts.p0), P1=$($check.counts.p1), P2=$($check.counts.p2), Exempt=$($check.counts.exempt)")
    [void]$sb.AppendLine("- **P0/P1 Zeroed**: $(if ($check.counts.p0P1Zeroed) { 'YES' } else { 'NO' })")
    [void]$sb.AppendLine('')

    $anchors = @($Report.anchorsChecked)
    if ($anchors.Count -gt 0) {
        [void]$sb.AppendLine('### Reference Oracle Anchors')
        [void]$sb.AppendLine('| Anchor | Segment | Visual | State | Audio | Verdict |')
        [void]$sb.AppendLine('| --- | --- | --- | --- | --- | --- |')
        foreach ($a in $anchors) {
            [void]$sb.AppendLine("| $($a.anchorId) | $($a.segment) | $($a.visual) | $($a.state) | $($a.audio) | $($a.verdict) |")
        }
        [void]$sb.AppendLine('')
    }

    $findings = @($Report.findings)
    if ($findings.Count -gt 0) {
        [void]$sb.AppendLine('### Findings')
        [void]$sb.AppendLine('| ID | Checkpoint | Severity | Oracle Arbitrated | Summary |')
        [void]$sb.AppendLine('| --- | --- | --- | --- | --- |')
        foreach ($f in $findings) {
            [void]$sb.AppendLine("| $($f.id) | $($f.checkpointId) | $($f.severity) | $($f.oracleArbitrated) | $($f.summary) |")
        }
    } else {
        [void]$sb.AppendLine('_No P0/P1/P2 findings recorded._')
    }
    return $sb.ToString()
}

Export-ModuleMember -Function @(
    'Test-L4ReviewReport',
    'Format-L4ReviewMarkdown'
)
