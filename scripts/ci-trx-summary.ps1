param(
    [Parameter(Mandatory = $true)]
    [string]$Title,

    [Parameter(Mandatory = $false)]
    [string]$Subtitle = "",

    [Parameter(Mandatory = $true)]
    [string]$TrxDirectory,

    [Parameter(Mandatory = $false)]
    [string[]]$Highlights = @()
)

$ErrorActionPreference = "Stop"

$trxFiles = @()
if (Test-Path $TrxDirectory) {
    $trxFiles = Get-ChildItem -Path $TrxDirectory -Filter "*.trx" | Sort-Object Name
}

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine("## $Title")
if (-not [string]::IsNullOrWhiteSpace($Subtitle)) {
    [void]$sb.AppendLine("> $Subtitle")
}
[void]$sb.AppendLine()

if ($Highlights.Count -gt 0) {
    foreach ($item in $Highlights) {
        if (-not [string]::IsNullOrWhiteSpace($item)) {
            [void]$sb.AppendLine("- $item")
        }
    }
    [void]$sb.AppendLine()
}

if ($trxFiles.Count -eq 0) {
    [void]$sb.AppendLine("_No `.trx` test result files were produced._")
} else {
    $areaRows = [System.Collections.Generic.List[object]]::new()
    $allTests = [System.Collections.Generic.List[object]]::new()
    $failedTests = [System.Collections.Generic.List[object]]::new()

    $grandTotal = 0
    $grandPassed = 0
    $grandFailed = 0
    $grandSkipped = 0

    foreach ($file in $trxFiles) {
        [xml]$xml = Get-Content -Path $file.FullName -Raw
        $ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
        $ns.AddNamespace("t", "http://microsoft.com/schemas/VisualStudio/TeamTest/2010")

        $counters = $xml.SelectSingleNode("//t:ResultSummary/t:Counters", $ns)
        $total = [int]$counters.total
        $passed = [int]$counters.passed
        $failed = [int]$counters.failed
        $skipped = [int]$counters.notExecuted

        $times = $xml.SelectSingleNode("//t:Times", $ns)
        $durationText = "-"
        if ($null -ne $times -and $times.start -and $times.finish) {
            $span = [datetimeoffset]::Parse($times.finish) - [datetimeoffset]::Parse($times.start)
            $durationText = "{0:0.00}s" -f $span.TotalSeconds
        }

        $statusIcon = if ($failed -gt 0) { "❌ Failed" } else { "✅ Passed" }
        $areaName = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)

        $areaRows.Add([pscustomobject]@{
            Area     = $areaName
            Total    = $total
            Passed   = $passed
            Failed   = $failed
            Skipped  = $skipped
            Duration = $durationText
            Status   = $statusIcon
        })

        $grandTotal += $total
        $grandPassed += $passed
        $grandFailed += $failed
        $grandSkipped += $skipped

        $results = $xml.SelectNodes("//t:Results/t:UnitTestResult", $ns)
        foreach ($r in $results) {
            $testName = [string]$r.testName
            $outcome = [string]$r.outcome
            $testDur = if ($r.duration) {
                $ts = [timespan]::Parse($r.duration)
                "{0:0} ms" -f $ts.TotalMilliseconds
            } else { "-" }

            $errMsg = ""
            if ($outcome -ne "Passed") {
                $msgNode = $r.SelectSingleNode("t:Output/t:ErrorInfo/t:Message", $ns)
                if ($null -ne $msgNode) {
                    $errMsg = ($msgNode.InnerText -replace "\r?\n", " ").Trim()
                }
                if ($outcome -eq "Failed") {
                    $failedTests.Add([pscustomobject]@{
                        Area    = $areaName
                        Name    = $testName
                        Message = $errMsg
                    })
                }
            }

            $allTests.Add([pscustomobject]@{
                Area     = $areaName
                Name     = $testName
                Outcome  = $outcome
                Duration = $testDur
            })
        }
    }

    [void]$sb.AppendLine("| Area | Total | Passed | Failed | Skipped | Duration | Status |")
    [void]$sb.AppendLine("| :--- | :---: | :---: | :---: | :---: | :---: | :---: |")
    foreach ($row in $areaRows) {
        [void]$sb.AppendLine("| ``$($row.Area)`` | $($row.Total) | $($row.Passed) | $($row.Failed) | $($row.Skipped) | $($row.Duration) | $($row.Status) |")
    }
    $grandStatus = if ($grandFailed -gt 0) { "❌ Failed" } else { "✅ Passed" }
    [void]$sb.AppendLine("| **Total** | **$grandTotal** | **$grandPassed** | **$grandFailed** | **$grandSkipped** | — | **$grandStatus** |")
    [void]$sb.AppendLine()

    if ($failedTests.Count -gt 0) {
        [void]$sb.AppendLine("### ❌ Failed Tests")
        [void]$sb.AppendLine()
        foreach ($ft in $failedTests) {
            [void]$sb.AppendLine("- **[$($ft.Area)] ``$($ft.Name)``**: $($ft.Message)")
        }
        [void]$sb.AppendLine()
    }

    [void]$sb.AppendLine("<details>")
    [void]$sb.AppendLine("<summary>Detailed test results ($($allTests.Count) tests)</summary>")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("| Area | Test | Result | Duration |")
    [void]$sb.AppendLine("| :--- | :--- | :---: | :---: |")
    foreach ($t in $allTests) {
        $badge = switch ($t.Outcome) {
            "Passed" { "✅ Passed" }
            "Failed" { "❌ Failed" }
            default  { "⏭️ $($t.Outcome)" }
        }
        $safeName = ($t.Name -replace "\|", "\\|")
        [void]$sb.AppendLine("| ``$($t.Area)`` | ``$safeName`` | $badge | $($t.Duration) |")
    }
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("</details>")
}

$output = $sb.ToString()
if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_STEP_SUMMARY)) {
    Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value $output -Encoding UTF8
} else {
    Write-Output $output
}
