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
$authoredType = @(Invoke-JsonCommand 0 @('find-tag-type', $original, '/diagram'))
$mappedRole = @(Invoke-JsonCommand 0 @('find-tag-type', $original, 'Figure'))
if ($authoredType.Count -ne 1 -or $mappedRole.Count -ne 1 -or
    $authoredType[0].identifier -ne '8 0 R' -or $mappedRole[0].identifier -ne '8 0 R' -or
    $authoredType[0].type -ne 'Diagram' -or $mappedRole[0].role -ne 'Figure') {
    throw 'Structure tag search did not match both authored and resolved role names.'
}
$noParentTree = Invoke-JsonCommand 0 @('parent-tree', $linearized, '1')
$parentTree = Invoke-JsonCommand 0 @('parent-tree', $complex, '1')
$wrongTree = Invoke-JsonCommand 0 @('parent-tree', (Join-Path $output 'parent-tree-mismatches.pdf'), '1')
if ($noParentTree.KeyStatus -ne 'missing-page-key' -or $noParentTree.Associations.Count -ne 0 -or
    $parentTree.PageObject -ne '3 0 R' -or $parentTree.ParentKey -ne 3 -or $parentTree.Associations.Count -ne 3 -or
    ($parentTree.Associations.Status -join ',') -ne 'matched,matched,matched' -or
    ($wrongTree.Associations.Status -join ',') -ne 'matched,missing-owner,different-owner,unclaimed-slot,invalid-owner' -or
    $wrongTree.Associations[2].MappedOwner -ne '9 0 R' -or $wrongTree.Associations[2].ClaimedOwners[0] -ne '12 0 R') {
    throw 'ParentTree inspection did not distinguish matches and broken page associations.'
}
$parentBroken = Join-Path $output 'parent-tree-mismatches.pdf'
$parentFixed = Join-Path $output 'parent-tree-owner-restored.pdf'
$parentHash = (Get-FileHash -LiteralPath $parentBroken).Hash
$parentSave = Invoke-JsonCommand 0 @('repair-parent-owner', $parentBroken, $parentFixed, '9')
$parentCheck = Invoke-JsonCommand 0 @('parent-tree', $parentFixed, '1')
$parentDiff = Invoke-JsonCommand 1 @('diff', $parentBroken, $parentFixed, '--visual')
if ($parentSave.status -ne 'verified' -or
    ($parentCheck.Associations.Status -join ',') -ne 'matched,matched,different-owner,unclaimed-slot,invalid-owner' -or
    $parentCheck.Associations[1].MappedOwner -ne '9 0 R' -or !$parentDiff.visualEvaluated -or
    $parentDiff.changedPageRasters.Count -ne 0 -or (Get-FileHash -LiteralPath $parentBroken).Hash -ne $parentHash) {
    throw 'ParentTree repair changed unrelated associations, the source or page appearance.'
}
$parentRejected = Join-Path $output 'parent-owner-rejected.pdf'
$dupParent = Join-Path $output 'parent-tree-duplicate-sequence.pdf'
$sharedParent = Join-Path $output 'parent-tree-shared-key.pdf'
$ErrorActionPreference = 'Continue'
try {
    & $exe repair-parent-owner $parentBroken $parentRejected 12 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $parentRejected)) { throw 'ParentTree repair overwrote an existing owner.' }
    & $exe repair-parent-owner $dupParent $parentRejected 9 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $parentRejected)) { throw 'ParentTree repair accepted a duplicated BDC sequence.' }
    & $exe repair-parent-owner $sharedParent $parentRejected 9 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $parentRejected)) { throw 'ParentTree repair accepted a key used by another object.' }
} finally { $ErrorActionPreference = 'Stop' }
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
$reparentSource = Join-Path $output 'tag-reparent-source.pdf'
$reparentCopy = Join-Path $output 'tag-reparent-edited.pdf'
$reparentHash = (Get-FileHash -LiteralPath $reparentSource).Hash
$reparented = Invoke-JsonCommand 0 @('reparent-tag', $reparentSource, $reparentCopy, '9', '24')
$reparentLeaf = Invoke-JsonCommand 0 @('object', $reparentCopy, '9')
$reparentContainer = Invoke-JsonCommand 0 @('object', $reparentCopy, '24')
$reparentTree = Invoke-JsonCommand 0 @('parent-tree', $reparentCopy, '1')
$reparentDiff = Invoke-JsonCommand 1 @('diff', $reparentSource, $reparentCopy, '--visual')
if ($reparented.status -ne 'verified' -or $reparentLeaf.syntax -notmatch '/P\s+24\s+0\s+R' -or
    $reparentContainer.syntax -notmatch '/K\s*\[9\s+0\s+R\]' -or
    $reparentTree.Associations[1].MappedOwner -ne '9 0 R' -or $reparentTree.Associations[1].Status -ne 'matched' -or
    !$reparentDiff.visualEvaluated -or $reparentDiff.changedPageRasters.Count -ne 0 -or
    (Get-FileHash -LiteralPath $reparentSource).Hash -ne $reparentHash) {
    throw 'Reparenting changed marked content, the original or visible page rasters.'
}
$wrappedCopy = Join-Path $output 'tag-wrapped.pdf'
$wrapped = Invoke-JsonCommand 0 @('wrap-tag', $reparentCopy, $wrappedCopy, '9', 'Div')
$wrappedStructure = Invoke-JsonCommand 0 @('structure', $wrappedCopy)
$section = @($wrappedStructure.children | Where-Object { $_.identifier -eq '24 0 R' })
$wrappedDiff = Invoke-JsonCommand 1 @('diff', $reparentCopy, $wrappedCopy, '--visual')
if ($wrapped.status -ne 'verified' -or $section.Count -ne 1 -or $section[0].children.Count -ne 1 -or
    $section[0].children[0].role -ne 'Div' -or $section[0].children[0].children[0].identifier -ne '9 0 R' -or
    $section[0].children[0].children[0].mcid -ne 1 -or !$wrappedDiff.visualEvaluated -or $wrappedDiff.changedPageRasters.Count -ne 0) {
    throw 'Tag grouping did not create a container while preserving the original leaf and rendering.'
}
$unwrappedCopy = Join-Path $output 'tag-unwrapped.pdf'
$wrapperNumber = ($section[0].children[0].identifier -split ' ')[0]
$unwrapped = Invoke-JsonCommand 0 @('unwrap-tag', $wrappedCopy, $unwrappedCopy, $wrapperNumber)
$unwrappedStructure = Invoke-JsonCommand 0 @('structure', $unwrappedCopy)
$unwrappedSection = @($unwrappedStructure.children | Where-Object { $_.identifier -eq '24 0 R' })
$unwrappedDiff = Invoke-JsonCommand 0 @('diff', $reparentCopy, $unwrappedCopy, '--visual')
if ($unwrapped.status -ne 'verified' -or $unwrappedSection.Count -ne 1 -or
    $unwrappedSection[0].children[0].identifier -ne '9 0 R' -or $unwrappedSection[0].children[0].mcid -ne 1 -or
    !$unwrappedDiff.visualEvaluated -or $unwrappedDiff.changedPageRasters.Count -ne 0) {
    throw 'Removing a container did not preserve its child, marked content and page appearance.'
}
$orphans = Invoke-JsonCommand 1 @('orphan-tags', (Join-Path $output 'orphan-tags-source.pdf'))
$unwrappedOrphans = Invoke-JsonCommand 1 @('orphan-tags', $unwrappedCopy)
$cleanTags = Invoke-JsonCommand 0 @('orphan-tags', $complex)
if ($orphans.UnreadableObjects -ne 0 -or ($orphans.Tags.Object -join ',') -ne '28 0 R,29 0 R' -or
    $unwrappedOrphans.Tags.Count -ne 1 -or $unwrappedOrphans.Tags[0].Object -ne "$wrapperNumber 0 R" -or
    $cleanTags.Tags.Count -ne 0 -or $cleanTags.UnreadableObjects -ne 0) {
    throw 'Orphan tag inspection missed an unlinked object or included an unrelated action or owner generation.'
}
$reparentRejected = Join-Path $output 'tag-reparent-rejected.pdf'
$ErrorActionPreference = 'Continue'
try {
    & $exe reparent-tag $reparentSource $reparentRejected 9 8 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $reparentRejected)) { throw 'Reparenting accepted a figure as the destination.' }
    & $exe reparent-tag $reparentSource $reparentRejected 24 24 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $reparentRejected)) { throw 'Reparenting accepted a self-reference.' }
    & $exe wrap-tag $reparentSource $reparentRejected 9 TH 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $reparentRejected)) { throw 'Tag grouping accepted a table header container role.' }
    & $exe unwrap-tag (Join-Path $output 'tag-container-referenced.pdf') $reparentRejected 24 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $reparentRejected)) { throw 'Unwrapping removed an externally referenced container.' }
} finally { $ErrorActionPreference = 'Stop' }
$diff = Invoke-JsonCommand 1 @('diff', $original, $edited, '--visual')
if (!$diff.visualEvaluated -or $diff.changedPageRasters.Count -ne 0 -or $diff.structuralChanges.Count -ne 2) {
    throw 'CLI diff did not distinguish structural changes from identical page rasters.'
}
$sameFindings = Invoke-JsonCommand 0 @('compare-findings', $original, $original)
$afterFindings = Invoke-JsonCommand 0 @('compare-findings', $original, $edited)
$regression = Invoke-JsonCommand 1 @('compare-findings', $edited, $original)
if ($sameFindings.SchemaVersion -ne 1 -or $sameFindings.UnchangedCount -lt 2 -or
    $sameFindings.Introduced.Count -ne 0 -or $sameFindings.Resolved.Count -ne 0 -or
    @($afterFindings.Resolved | Where-Object { $_.Rule -eq 'PV-FIGURE' -and $_.Object -eq '8 0 R' -and $_.Level -eq 'Review' }).Count -ne 1 -or
    @($afterFindings.Introduced | Where-Object { $_.Rule -eq 'PV-FIGURE' -and $_.Object -eq '8 0 R' -and $_.Level -eq 'Manual' }).Count -ne 1 -or
    @($regression.Introduced | Where-Object { $_.Rule -eq 'PV-FIGURE' -and $_.Level -eq 'Review' }).Count -ne 1) {
    throw 'CLI findings comparison did not distinguish resolved findings, manual review and regressions.'
}
$inspection = Invoke-JsonCommand 0 @('inspect', $modern)
if ($inspection.pages -ne 1 -or $inspection.tagCount -ne 3) { throw 'CLI inspection failed.' }
$objectFixture = Join-Path $output 'object-index.pdf'
$beforeObjects = (Get-FileHash -LiteralPath $objectFixture).Hash
$firstObjects = Invoke-JsonCommand 0 @('objects', $objectFixture)
$lastObjects = Invoke-JsonCommand 0 @('objects', $objectFixture, '2')
$objectNumbers = @($firstObjects.Objects.Number) + @($lastObjects.Objects.Number)
if ($firstObjects.Page -ne 1 -or $firstObjects.Objects.Count -ne 100 -or $lastObjects.Page -ne 2 -or
    $firstObjects.Total -ne $objectNumbers.Count -or $objectNumbers[-1] -ne 120 -or
    ($objectNumbers -join ',') -ne (($objectNumbers | Sort-Object -Unique) -join ',')) {
    throw 'Object index omitted or repeated an active entry.'
}
$largeObject = Invoke-JsonCommand 0 @('object', $objectFixture, '120')
if (!$largeObject.syntaxTruncated -or $largeObject.syntax.Length -ne 16000 -or (Get-FileHash -LiteralPath $objectFixture).Hash -ne $beforeObjects) {
    throw 'Object inspection did not bound output or preserve the source.'
}
$compression = Invoke-JsonCommand 0 @('objects', (Join-Path $output 'modern.pdf'))
$compressed = Invoke-JsonCommand 0 @('object', (Join-Path $output 'modern.pdf'), '1', '0')
if ($compression.Objects[0].ObjectStream -ne 12 -or $compressed.index.StreamIndex -ne 0 -or
    $null -ne $compressed.index.ByteOffset -or $compressed.schemaVersion -ne 1 -or $compressed.syntax -notmatch '/Catalog') {
    throw 'Object browser did not resolve the compressed catalog via its xref entry.'
}
$linearizedIndex = Invoke-JsonCommand 0 @('objects', $linearized)
if ($linearizedIndex.Total -lt 4) { throw 'Linearized object index is incomplete.' }
$ErrorActionPreference = 'Continue'
try {
    & $exe objects $objectFixture 3 2>$null
    if ($LASTEXITCODE -ne 2) { throw 'Object browser accepted an out-of-range index page.' }
    & $exe object $objectFixture 120 1 2>$null
    if ($LASTEXITCODE -ne 2) { throw 'Object inspector accepted the wrong generation.' }
} finally { $ErrorActionPreference = 'Stop' }
$rowSpanSource = Join-Path $output 'row-span-repair.pdf'
$colSpanSource = Join-Path $output 'column-span-repair.pdf'
$rowSpanCopy = Join-Path $output 'row-span-fixed.pdf'
$colSpanCopy = Join-Path $output 'column-span-fixed.pdf'
$colSpanHash = (Get-FileHash -LiteralPath $colSpanSource).Hash
$rowSpanResult = Invoke-JsonCommand 0 @('set-cell-span', $rowSpanSource, $rowSpanCopy, '15', '2', '1')
$colSpanResult = Invoke-JsonCommand 0 @('set-cell-span', $colSpanSource, $colSpanCopy, '15', '1', '2')
$rowGrid = Invoke-JsonCommand 0 @('table-grid', $rowSpanCopy, '13')
$colGrid = Invoke-JsonCommand 0 @('table-grid', $colSpanCopy, '13')
$spanDiff = Invoke-JsonCommand 1 @('diff', $colSpanSource, $colSpanCopy, '--visual')
if ($rowSpanResult.status -ne 'verified' -or $colSpanResult.status -ne 'verified' -or
    $rowGrid.Rows -ne 2 -or $rowGrid.Columns -ne 2 -or $rowGrid.Cells[0].RowSpan -ne 2 -or $rowGrid.Cells[-1].Column -ne 2 -or
    $colGrid.Rows -ne 2 -or $colGrid.Columns -ne 2 -or $colGrid.Cells[0].ColSpan -ne 2 -or $colGrid.Cells[-1].Column -ne 2 -or
    !$spanDiff.visualEvaluated -or $spanDiff.changedPageRasters.Count -ne 0 -or
    @($spanDiff.structuralChanges | Where-Object { $_.before.colSpan -eq 1 -and $_.after.colSpan -eq 2 }).Count -ne 1 -or
    (Get-FileHash -LiteralPath $colSpanSource).Hash -ne $colSpanHash) {
    throw 'Tagged table span repair did not produce the expected grid and preserve the original appearance.'
}
$spanRejected = Join-Path $output 'span-rejected.pdf'
$ErrorActionPreference = 'Continue'
try {
    & $exe table-grid $colSpanSource 13 2>$null
    if ($LASTEXITCODE -ne 2) { throw 'The grid inspector accepted an uncovered position.' }
    & $exe set-cell-span $rowSpanSource $spanRejected 15 3 1 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $spanRejected)) { throw 'Span editing accepted a row outside the table.' }
} finally { $ErrorActionPreference = 'Stop' }
$structure = Invoke-JsonCommand 0 @('structure', $modern)
if ($structure.children[1].alt -ne 'Filled teal rectangle') { throw 'CLI structure output lost the edit.' }
$validation = Invoke-JsonCommand 1 @('validate', $complex)
if ('PV-HEADING' -notin $validation.findings.Rule) { throw 'CLI validation lost heading evidence.' }
$policyFile = Join-Path $output 'review-policy.json'
$policyJson = @'
{
  "schemaVersion": 1,
  "name": "Local review",
  "version": "2026.12",
  "rules": [
    {"rule":"PV-FIGURE","exclude":true,"reason":"Figures go through a separate visual review."},
    {"rule":"PV-LANG","severity":"warning"},
    {"rule":"PV-HEADING","severity":"warning"},
    {"rule":"PV-READING-ORDER","severity":"error"}
  ]
}
'@
[IO.File]::WriteAllText($policyFile, $policyJson)
$policyReview = Invoke-JsonCommand 0 @('validate-profile', $complex, $policyFile)
$defaultPolicy = Join-Path $output 'review-default.json'
[IO.File]::WriteAllText($defaultPolicy, '{"schemaVersion":1,"name":"Defaults","rules":[]}')
$defaultReview = Invoke-JsonCommand 1 @('validate-profile', $complex, $defaultPolicy)
if ($policyReview.SchemaVersion -ne 1 -or $policyReview.ProfileSchemaVersion -ne 1 -or
    $policyReview.ProfileVersion -ne '2026.12' -or $policyReview.RuleSetVersion -ne '1' -or
    !$policyReview.ValidatorVersion -or $policyReview.ProfileSha256 -ne (Get-FileHash -LiteralPath $policyFile).Hash -or
    $policyReview.Errors -ne 0 -or $defaultReview.Errors -lt 1 -or $policyReview.Excluded.Count -ne 1 -or
    $policyReview.Excluded[0].Finding.Rule -ne 'PV-FIGURE' -or
    $policyReview.Excluded[0].ExclusionReason -ne 'Figures go through a separate visual review.' -or
    @($policyReview.Findings | Where-Object { $_.Finding.Rule -eq 'PV-HEADING' -and $_.Severity -eq 'warning' }).Count -ne 1 -or
    @($policyReview.Findings | Where-Object { $_.Finding.Rule -eq 'PV-READING-ORDER' -and $_.Severity -eq 'info' }).Count -ne 1) {
    throw 'Profile validation lost severity policy, exclusions, manual checks or provenance.'
}
$invalidPolicy = Join-Path $output 'review-invalid.json'
[IO.File]::WriteAllText($invalidPolicy, '{"schemaVersion":1,"name":"Invalid","rules":[{"rule":"PV-FIGURE","exclude":true}]}')
$ErrorActionPreference = 'Continue'
try {
    $invalidProfileOutput = @(& $exe validate-profile $complex $invalidPolicy 2>$null)
    if ($LASTEXITCODE -ne 2 -or $invalidProfileOutput.Count -ne 0) { throw 'A profile exclusion without a reason was accepted.' }
} finally { $ErrorActionPreference = 'Stop' }
$headingCopy = Join-Path $output 'heading-level-edited.pdf'
$headingSourceHash = (Get-FileHash -LiteralPath $complex).Hash
$headingSaved = Invoke-JsonCommand 0 @('set-heading-level', $complex, $headingCopy, '12', '1')
$headingDiff = Invoke-JsonCommand 1 @('diff', $complex, $headingCopy, '--visual')
$headingFindings = Invoke-JsonCommand 0 @('compare-findings', $complex, $headingCopy)
$headingObject = Invoke-JsonCommand 0 @('object', $headingCopy, '12')
if ($headingSaved.status -ne 'verified' -or $headingObject.syntax -notmatch '/S\s*/H1\b' -or
    $headingObject.syntax -notmatch '/K\s*2\b' -or $headingDiff.changedPageRasters.Count -ne 0 -or
    'PV-HEADING' -notin $headingFindings.Resolved.Rule -or (Get-FileHash -LiteralPath $complex).Hash -ne $headingSourceHash) {
    throw 'Heading repair changed source bytes, content associations, appearance, or the expected finding.'
}
$bulkHeadingSource = Join-Path $output 'headings-batch.pdf'
$bulkHeadingCopy = Join-Path $output 'headings-batch-edited.pdf'
$bulkHash = (Get-FileHash -LiteralPath $bulkHeadingSource).Hash
$bulkSaved = Invoke-JsonCommand 0 @('set-heading-levels', $bulkHeadingSource, $bulkHeadingCopy, '2', '12,27:0')
$bulkDiff = Invoke-JsonCommand 1 @('diff', $bulkHeadingSource, $bulkHeadingCopy, '--visual')
$bulkTagTree = Invoke-JsonCommand 0 @('structure', $bulkHeadingCopy)
$bulkTags = @($bulkTagTree.children | Where-Object { $_.identifier -in @('12 0 R','27 0 R') })
if ($bulkSaved.status -ne 'verified' -or $bulkTags.Count -ne 2 -or
    ($bulkTags.role -join ',') -ne 'H2,H2' -or ($bulkTags.mcid -join ',') -ne '2,3' -or
    $bulkDiff.structuralChanges.Count -ne 2 -or !$bulkDiff.visualEvaluated -or
    $bulkDiff.changedPageRasters.Count -ne 0 -or (Get-FileHash -LiteralPath $bulkHeadingSource).Hash -ne $bulkHash) {
    throw 'Bulk heading correction changed unrelated tags, marked content, source bytes or visible output.'
}
$headingRejected = Join-Path $output 'heading-rejected.pdf'
$mappedHeading = Join-Path $output 'mapped-heading.pdf'
$savedHeadingHash = (Get-FileHash -LiteralPath $headingCopy).Hash
$ErrorActionPreference = 'Continue'
try {
    & $exe set-heading-levels $bulkHeadingSource $headingRejected 1 '12,8' 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $headingRejected)) { throw 'An invalid tag published part of a bulk heading edit.' }
    & $exe set-heading-levels $bulkHeadingSource $headingRejected 1 '12,12:0' 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $headingRejected)) { throw 'Bulk editing accepted duplicate tag references.' }
    & $exe set-heading-level $mappedHeading $headingRejected 12 1 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $headingRejected)) { throw 'Heading repair accepted a mapped target role.' }
    & $exe set-heading-level $complex $headingRejected 8 1 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $headingRejected)) { throw 'Heading repair accepted a non-heading tag.' }
    & $exe set-heading-level $complex $headingCopy 12 2 2>$null
    if ($LASTEXITCODE -ne 2 -or (Get-FileHash -LiteralPath $headingCopy).Hash -ne $savedHeadingHash) {
        throw 'Heading repair overwrote an existing output.'
    }
} finally { $ErrorActionPreference = 'Stop' }
$report = Join-Path $output 'cli-validation.html'
$rowHeader = Join-Path $output 'row-header.pdf'
$unsetHeader = Join-Path $output 'unset-header-scope.pdf'
$columnHeader = Join-Path $output 'column-header.pdf'
$scopeEdit = Invoke-JsonCommand 0 @('set-header-scope', $complex, $rowHeader, '15', 'Row')
$scopeDiff = Invoke-JsonCommand 1 @('diff', $complex, $rowHeader, '--visual')
$rowObject = Invoke-JsonCommand 0 @('object', $rowHeader, '15')
$columnEdit = Invoke-JsonCommand 0 @('set-header-scope', $unsetHeader, $columnHeader, '15', 'Column')
$scopeFindings = Invoke-JsonCommand 0 @('compare-findings', $unsetHeader, $columnHeader)
if ($scopeEdit.status -ne 'verified' -or $columnEdit.status -ne 'verified' -or
    $rowObject.syntax -notmatch '/Scope\s*/Row\b' -or $rowObject.syntax -notmatch '/ColSpan\s*2\b' -or
    !$scopeDiff.visualEvaluated -or $scopeDiff.changedPageRasters.Count -ne 0 -or
    @($scopeDiff.structuralChanges | Where-Object { $_.before.headerScope -eq 'Column' -and $_.after.headerScope -eq 'Row' }).Count -ne 1 -or
    'PV-HEADER-ASSOCIATION' -notin $scopeFindings.Resolved.Rule -or (Get-FileHash -LiteralPath $complex).Hash -ne $headingSourceHash) {
    throw 'Table header edit did not preserve neighboring attributes, source bytes and page appearance.'
}
$scopeRejected = Join-Path $output 'header-scope-rejected.pdf'
$indirectHeader = Join-Path $output 'indirect-header-attributes.pdf'
$ErrorActionPreference = 'Continue'
try {
    & $exe set-header-scope $indirectHeader $scopeRejected 15 Row 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $scopeRejected)) { throw 'Header scope edit accepted indirect attributes.' }
    & $exe set-header-scope $complex $scopeRejected 16 Row 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $scopeRejected)) { throw 'Header scope edit accepted a data cell.' }
} finally { $ErrorActionPreference = 'Stop' }
$headerSource = Join-Path $output 'table-header-id.pdf'
$headerCopy = Join-Path $output 'table-header-assigned.pdf'
$headerHash = (Get-FileHash -LiteralPath $headerSource).Hash
$assigned = Invoke-JsonCommand 0 @('set-cell-headers', $headerSource, $headerCopy, '16', '15:0')
$assignedCell = Invoke-JsonCommand 0 @('object', $headerCopy, '16')
$assignedDiff = Invoke-JsonCommand 1 @('diff', $headerSource, $headerCopy, '--visual')
if ($assigned.status -ne 'verified' -or $assignedCell.syntax -notmatch '/Headers\s*\[<48454144002D41>\]' -or
    !$assignedDiff.visualEvaluated -or $assignedDiff.changedPageRasters.Count -ne 0 -or
    @($assignedDiff.structuralChanges | Where-Object { $_.after.headerIdentifiers -contains 'SEVBRAAtQQ==' }).Count -ne 1 -or
    (Get-FileHash -LiteralPath $headerSource).Hash -ne $headerHash) {
    throw 'Header association did not preserve the exact byte identifier, source, and page appearance.'
}
$autoHeader = Join-Path $output 'table-header-auto-id.pdf'
$autoAssigned = Invoke-JsonCommand 0 @('set-cell-headers', $complex, $autoHeader, '16', '15')
$autoRoot = Invoke-JsonCommand 0 @('object', $autoHeader, '6')
$autoHeaderTag = Invoke-JsonCommand 0 @('object', $autoHeader, '15')
$autoCell = Invoke-JsonCommand 0 @('object', $autoHeader, '16')
if ($autoAssigned.status -ne 'verified' -or
    $autoRoot.syntax -notmatch '/IDTree\s*<<\s*/Names\s*\[<506167697661756C742E31352E30>\s+15\s+0\s+R\]' -or
    $autoHeaderTag.syntax -notmatch '/ID\s*<506167697661756C742E31352E30>' -or
    $autoCell.syntax -notmatch '/Headers\s*\[<506167697661756C742E31352E30>\]' -or
    (Get-FileHash -LiteralPath $complex).Hash -ne $headingSourceHash) {
    throw 'Missing header identifiers were not created and indexed consistently.'
}
$headerRejected = Join-Path $output 'header-association-rejected.pdf'
$ErrorActionPreference = 'Continue'
try {
    foreach ($invalid in 'table-header-id-duplicate.pdf', 'table-header-id-mismatched.pdf') {
        & $exe set-cell-headers (Join-Path $output $invalid) $headerRejected 16 15 2>$null
        if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $headerRejected)) { throw 'Header association accepted an ambiguous identifier.' }
    }
    & $exe set-cell-headers $headerSource $headerRejected 15 15 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $headerRejected)) { throw 'Header association accepted a self-link.' }
} finally { $ErrorActionPreference = 'Stop' }
$semanticSource = Join-Path $output 'semantic-preview.pdf'
$semanticHtml = Join-Path $output 'semantic-preview.html'
$semanticSourceHash = (Get-FileHash -LiteralPath $semanticSource).Hash
$semantic = Invoke-JsonCommand 0 @('semantic-preview', $semanticSource)
$semanticSaved = Invoke-JsonCommand 0 @('export-semantic-html', $semanticSource, $semanticHtml)
$semanticBody = Get-Content -LiteralPath $semanticHtml -Encoding UTF8 -Raw
if ($semanticSaved.status -ne 'exported' -or $semanticBody -notmatch '<h3>Test Methodology</h3>' -or
    $semanticBody -notmatch '<caption>Measurements</caption>' -or $semanticBody -notmatch '<thead>' -or
    $semanticBody -notmatch '<th id="pdf-h-15-0" colspan="2" scope="col">Group</th>' -or
    $semanticBody -notmatch '<td headers="pdf-h-15-0">&lt;b&gt;7 &amp; 9&lt;/b&gt;</td>' -or
    $semanticBody -notmatch '<ol type="1"><li>First entry</li><li>Second entry</li>' -or
    $semanticBody -notmatch '&lt;img src=x onerror=alert&gt;' -or
    $semanticBody -notmatch 'Form field: Sample display label' -or
    $semanticBody -match '<(img|script|a\s|form|input)' -or
    $semanticBody -match 'https://example.invalid|PRIVATE FIELD VALUE|internal field name' -or
    $semanticBody -notmatch "default-src 'none'" -or
    $semantic.readingOrder -notmatch '(?s)Test Methodology.*Measurements.*row 1, column 1.*Group.*row 2, column 1.*<b>7 & 9</b>.*First entry' -or
    (Get-FileHash -LiteralPath $semanticSource).Hash -ne $semanticSourceHash) {
    throw 'Semantic preview lost authored order, tagged associations or safe text escaping.'
}
$invalidSemanticHtml = Join-Path $output 'semantic-invalid-headers.html'
$invalidSemantic = Invoke-JsonCommand 0 @('export-semantic-html', (Join-Path $output 'semantic-invalid-headers.pdf'), $invalidSemanticHtml)
if (@($invalidSemantic.notes | Where-Object { $_ -match 'header associations were omitted' }).Count -ne 1 -or
    (Get-Content -LiteralPath $invalidSemanticHtml -Raw) -match ' headers=') {
    throw 'Semantic HTML invented an invalid table header relationship.'
}
$sheetSource = Join-Path $output 'spreadsheet-table.pdf'
$sheetHash = (Get-FileHash -LiteralPath $sheetSource).Hash
$tableCsv = Join-Path $output 'tagged-table.csv'
$tableXlsx = Join-Path $output 'tagged-table.xlsx'
$csvStatus = Invoke-JsonCommand 0 @('export-table', $sheetSource, $tableCsv, '13')
$xlsxStatus = Invoke-JsonCommand 0 @('export-table', $sheetSource, $tableXlsx, '13')
$spreadsheetRows = @(Get-Content -LiteralPath $tableCsv -Encoding UTF8)
if ($csvStatus.rows -ne 2 -or $xlsxStatus.columns -ne 2 -or
    $spreadsheetRows.Count -ne 2 -or $spreadsheetRows[0] -ne '"Group",""' -or
    $spreadsheetRows[1] -ne '"_x003D_ ""quoted""","Text: =2+2"' -or
    (Get-FileHash -LiteralPath $sheetSource).Hash -ne $sheetHash) {
    throw 'Table export lost its grid, CSV escaping, inert text prefix, or original source bytes.'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$spreadsheet = [IO.Compression.ZipFile]::OpenRead($tableXlsx)
try {
    if ($spreadsheet.Entries.Count -ne 5 -or !$spreadsheet.GetEntry('xl/workbook.xml') -or
        !$spreadsheet.GetEntry('xl/_rels/workbook.xml.rels')) { throw 'The spreadsheet package is incomplete.' }
    $sheetReader = New-Object IO.StreamReader($spreadsheet.GetEntry('xl/worksheets/sheet1.xml').Open())
    try { [xml]$sheet = $sheetReader.ReadToEnd() } finally { $sheetReader.Dispose() }
    $formulaText = $sheet.SelectSingleNode("//*[local-name()='c' and @r='B2' and @t='inlineStr']")
    $encodedText = $sheet.SelectSingleNode("//*[local-name()='c' and @r='A2' and @t='inlineStr']")
    if (!$formulaText -or $formulaText.InnerText -ne '=2+2' -or !$encodedText -or
        $encodedText.InnerText -ne '_x005F_x003D_ "quoted"' -or
        !$sheet.SelectSingleNode("//*[local-name()='mergeCell' and @ref='A1:B1']") -or
        $sheet.SelectSingleNode("//*[local-name()='f']")) {
        throw 'The spreadsheet lost a merged cell or serialized untrusted input as a formula.'
    }
} finally { $spreadsheet.Dispose() }
$ErrorActionPreference = 'Continue'
try {
    & $exe semantic-preview $linearized 2>$null
    if ($LASTEXITCODE -ne 2) { throw 'The semantic preview accepted an untagged PDF.' }
    $semanticHash = (Get-FileHash -LiteralPath $semanticHtml).Hash
    & $exe export-semantic-html $semanticSource $semanticHtml 2>$null
    if ($LASTEXITCODE -ne 2 -or (Get-FileHash -LiteralPath $semanticHtml).Hash -ne $semanticHash) {
        throw 'Semantic export overwrote an existing file.'
    }
    $csvHash = (Get-FileHash -LiteralPath $tableCsv).Hash
    & $exe export-table $sheetSource $tableCsv 13 2>$null
    if ($LASTEXITCODE -ne 2 -or (Get-FileHash -LiteralPath $tableCsv).Hash -ne $csvHash) {
        throw 'Tagged table export overwrote an existing file.'
    }
} finally { $ErrorActionPreference = 'Stop' }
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
