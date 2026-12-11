param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$Desktop,
    [switch]$Ocr,
    [ValidateSet('x64','x86')][string]$Architecture = 'x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Choose a new test output directory.' }
& (Join-Path $PSScriptRoot 'build-windows.ps1') -Console -Architecture $Architecture
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$toolsDirectory = if ($Architecture -eq 'x64') { 'windows-tools' } else { 'windows-tools-x86' }
$exe = Join-Path $root "artifacts\$toolsDirectory\Pagivault.exe"
& $exe --probe-worker
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $exe --document-worker
if ($LASTEXITCODE -ne 3) { throw 'Unisolated worker invocation should be rejected.' }
& $exe --self-test $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($Ocr) {
    & $exe --ocr-self-test $output
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

function Invoke-JsonCommand([int]$ExpectedExit, [string[]]$Arguments) {
    $response = & $exe @Arguments
    if ($LASTEXITCODE -ne $ExpectedExit) {
        throw "Unexpected exit $LASTEXITCODE for $($Arguments[0]); expected $ExpectedExit."
    }
    ($response -join "`n") | ConvertFrom-Json
}

$original = Join-Path $output 'classic\original.pdf'
$edited = Join-Path $output 'classic\edited.pdf'
$complex = Join-Path $output 'tagged-table-caption.pdf'
$modern = Join-Path $output 'modern-edited.pdf'
$broken = Join-Path $output 'missing-eof.pdf'
$linearized = Join-Path $root 'tests\fixtures\linearized-xref.pdf'
$linearizedEdit = Join-Path $output 'linearized-edited.pdf'
$linearizedInspection = Invoke-JsonCommand 0 @('inspect', $linearized)
$linearizedText = Invoke-JsonCommand 0 @('text-areas', $linearized, '1')
$line = @($linearizedText.areas | Where-Object { $_.Text -eq 'Second line visible' })
if ($linearizedInspection.pages -ne 1 -or $line.Count -ne 1) {
    throw 'The linearized cross-reference fixture lost its editable text.'
}
$saved = Invoke-JsonCommand 0 @('replace-text', $linearized, $linearizedEdit, '1', [string]$line[0].Id, 'Edited line')
$reopened = Invoke-JsonCommand 0 @('text-areas', $linearizedEdit, '1')
if ($saved.status -ne 'verified' -or 'Edited line' -notin $reopened.areas.Text) {
    throw 'The saved linearized PDF did not reopen with the requested edit.'
}
$diff = Invoke-JsonCommand 1 @('diff', $original, $edited, '--visual')
if (!$diff.visualEvaluated -or $diff.changedPageRasters.Count -ne 0 -or $diff.structuralChanges.Count -ne 2) {
    throw 'CLI diff did not distinguish structural changes from identical page rasters.'
}
$inspection = Invoke-JsonCommand 0 @('inspect', $modern)
if ($inspection.pages -ne 1 -or $inspection.tagCount -ne 3) { throw 'CLI inspection failed.' }
$structure = Invoke-JsonCommand 0 @('structure', $modern)
if ($structure.children[1].alt -ne 'Filled teal rectangle') { throw 'CLI structure output lost the edit.' }
$validation = Invoke-JsonCommand 1 @('validate', $complex)
if ('PV-HEADING' -notin $validation.findings.Rule) { throw 'CLI validation lost heading evidence.' }
$report = Join-Path $output 'cli-validation.html'
& $exe validate $complex --output $report
if ($LASTEXITCODE -ne 1 -or !(Select-String -Path $report -SimpleMatch -Quiet 'PV-FIGURE')) {
    throw 'CLI report export lost figure evidence.'
}
$batch = Invoke-JsonCommand 2 @('batch', $output)
if (@($batch.files | Where-Object { $_.file -eq 'missing-eof.pdf' -and $_.status -eq 'error' }).Count -ne 1) {
    throw 'CLI batch failed to expose its per-file error.'
}
$privacy = Invoke-JsonCommand 1 @('privacy', $complex)
if ('Embedded file' -notin $privacy.findings.Type -or ($privacy | ConvertTo-Json -Depth 8).Contains('Private Fixture Name')) {
    throw 'CLI privacy output omits evidence or echoes a private value.'
}
$diagnostic = Invoke-JsonCommand 1 @('diagnose', $broken)
if (!$diagnostic.candidateForEofRepair) { throw 'CLI diagnosis missed the repair candidate.' }
$repaired = Invoke-JsonCommand 0 @('repair-eof', $broken, (Join-Path $output 'cli-repaired.pdf'))
if ($repaired.status -ne 'verified') { throw 'CLI repair did not verify its output.' }
$suggest = Invoke-JsonCommand 0 @('suggest', $complex)
if ('Figure 7: Blue rectangle showing baseline' -notin $suggest.suggestions.EvidenceText) {
    throw 'CLI suggestions omitted the grounded figure caption.'
}

if ($Desktop) {
    & $exe --ui-smoke $original (Join-Path $output 'workbench.png')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
Write-Output 'Standalone behavior and CLI contract verified.'
