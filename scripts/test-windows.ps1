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

$publicationSource = Join-Path $output 'publication-tools-source.pdf'
$publicationHash = (Get-FileHash -LiteralPath $publicationSource).Hash
$tiffInfo = Invoke-JsonCommand 0 @('image-info', (Join-Path $output 'resolution-two-pages.tiff'))
$placementInfo = Invoke-JsonCommand 0 @('pdf-image-dpi', $publicationSource, '1')
$documentDpi = Invoke-JsonCommand 0 @('pdf-image-dpi', (Join-Path $output 'document-image-dpi.pdf'), '--all')
$incompleteDpi = Invoke-JsonCommand 1 @('pdf-image-dpi', (Join-Path $output 'document-image-dpi-incomplete.pdf'))
if (!$documentDpi.Complete -or $documentDpi.PagesInspected -ne 4 -or $documentDpi.ImageCount -ne 5 -or
    $documentDpi.Pages[3].Images[0].DpiX -ne 600 -or $incompleteDpi.Complete -or
    $incompleteDpi.Pages[1].Complete -or !$incompleteDpi.Pages[3].Complete) {
    throw 'Document DPI inspection lost placements or its incomplete-page diagnostics.'
}
$chapterOutput = Join-Path $output 'cli-added-chapter.pdf'
$chapterSave = Invoke-JsonCommand 0 @('add-chapter', $publicationSource, $chapterOutput, '1', 'CLI chapter')
$chapters = Invoke-JsonCommand 0 @('chapters', $chapterOutput)
if ($tiffInfo.Frames.Count -ne 2 -or $tiffInfo.Frames[1].DpiX -ne 254 -or !$placementInfo.Complete -or
    $placementInfo.Images.Count -ne 3 -or $placementInfo.Images[0].DpiX -ne 150 -or
    $chapterSave.status -ne 'verified' -or $chapters.Count -ne 4 -or $chapters[1].Depth -ne 1 -or
    $chapters[3].Title -ne 'CLI chapter' -or $chapters[3].Page -ne 1 -or
    (Get-FileHash -LiteralPath $publicationSource).Hash -ne $publicationHash) {
    throw 'CLI DPI inspection or chapter append failed its expected values or source preservation.'
}

$autoTagSource = Join-Path $output 'auto-tag-source.pdf'
$authoredOrderSource = Join-Path $output 'auto-tag-verified.pdf'
$authoredTag = (Invoke-JsonCommand 0 @('tagged-order-page', $authoredOrderSource, '1')).Regions[0]
$changedRole = Join-Path $output 'cli-tag-role.pdf'
$roleResult = Invoke-JsonCommand 0 @('set-tag-role', $authoredOrderSource, $changedRole,
    "$($authoredTag.Number):$($authoredTag.Generation)", 'P')
$roleAfter = (Invoke-JsonCommand 0 @('tagged-order-page', $changedRole, '1')).Regions[0]
if ($roleResult.status -ne 'verified' -or $roleAfter.Role -ne 'P' -or $roleAfter.Number -ne $authoredTag.Number -or
    $roleAfter.Text -ne $authoredTag.Text) { throw 'Tag role edit did not preserve the original tag and marked text.' }
$agreedOrder = Invoke-JsonCommand 0 @('compare-reading-order', $authoredOrderSource, '1')
$columnOrder = Invoke-JsonCommand 1 @('compare-reading-order', $authoredOrderSource, '2')
$reordered = Invoke-JsonCommand 1 @('compare-reading-order', (Join-Path $output 'tagged-page-reordered.pdf'), '1')
$untaggedOrder = Invoke-JsonCommand 1 @('compare-reading-order', $autoTagSource, '1')
if (!$agreedOrder.ContentOrderAvailable -or $agreedOrder.Rows[0].Visual -ne 1 -or
    !$columnOrder.ContentOrderDiffers -or $columnOrder.VisualLayout -ne 'two-columns' -or
    $columnOrder.Rows[4].Content -ne 2 -or $columnOrder.Rows[4].Visual -ne 5 -or
    $reordered.Rows[-1].Tag.Text -ne 'Quarterly notes' -or $reordered.Rows[-1].VisualInversions -lt 1 -or
    $untaggedOrder.Rows.Count -ne 0) { throw 'CLI reading-order comparison lost ranks, differences or empty-page coverage.' }
$autoTagTarget = Join-Path $output 'auto-tag-cli.pdf'
$autoTagRefused = Join-Path $output 'auto-tag-cli-refused.pdf'
$autoTagBefore = (Get-FileHash -LiteralPath $autoTagSource).Hash
$autoTagReview = Invoke-JsonCommand 0 @('auto-tag-preview', $autoTagSource)
$autoTagSave = Invoke-JsonCommand 0 @('auto-tag', $autoTagSource, $autoTagTarget, $autoTagReview.Approval)
$autoTagRejected = Invoke-JsonCommand 1 @('auto-tag-preview', (Join-Path $output 'auto-tag-uncertain.pdf'))
if (!$autoTagReview.CanApply -or $autoTagReview.Pages[0].Blocks[0].Role -ne 'H1' -or
    $autoTagSave.status -ne 'verified' -or $autoTagRejected.CanApply -or $autoTagRejected.Approval -or
    (Get-FileHash -LiteralPath $autoTagSource).Hash -ne $autoTagBefore -or
    (Get-FileHash -LiteralPath $autoTagTarget).Hash -ne (Get-FileHash -LiteralPath (Join-Path $output 'auto-tag-verified.pdf')).Hash) {
    throw 'CLI auto-tag preview and verified save did not match the tested proposal.'
}
$savedTagHash = (Get-FileHash -LiteralPath $autoTagTarget).Hash
$ErrorActionPreference = 'Continue'
try {
    & $exe auto-tag $autoTagSource $autoTagRefused 'unapproved' 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $autoTagRefused)) { throw 'Unapproved auto-tag output was published.' }
    & $exe auto-tag $autoTagSource $autoTagTarget $autoTagReview.Approval 2>$null
    if ($LASTEXITCODE -ne 2 -or (Get-FileHash -LiteralPath $autoTagTarget).Hash -ne $savedTagHash) {
        throw 'Auto-tag overwrote an existing file.'
    }
} finally { $ErrorActionPreference = 'Stop' }

if ($Ocr) {
    $scanSource = Join-Path $output 'scanned-edit-source.pdf'
    $scanHash = (Get-FileHash -LiteralPath $scanSource).Hash
    $searchableScan = Join-Path $output 'searchable-cli.pdf'
    $searchableText = Join-Path $output 'searchable-cli.txt'
    $searchableSave = Invoke-JsonCommand 0 @('searchable-ocr', $scanSource, $searchableScan, '--page', '1')
    $null = Invoke-JsonCommand 0 @('export', $searchableScan, $searchableText)
    $extracted = Get-Content -LiteralPath $searchableText -Raw
    if ($searchableSave.status -ne 'verified' -or [regex]::Matches($extracted, 'SCANNED ENGLISH TEXT').Count -ne 1 -or
        (Get-FileHash -LiteralPath $scanSource).Hash -ne $scanHash) {
        throw 'CLI searchable OCR did not preserve its source or add text to only the requested page.'
    }
    $written = (Get-FileHash -LiteralPath $searchableScan).Hash
    $refused = Join-Path $output 'searchable-refused.pdf'
    $null = Invoke-JsonCommand 2 @('searchable-ocr', (Join-Path $output 'mixed-text-source.pdf'), $refused)
    $null = Invoke-JsonCommand 2 @('searchable-ocr', $searchableScan, $refused, '--page', '1')
    $null = Invoke-JsonCommand 2 @('searchable-ocr', $scanSource, $refused, '--page', '3')
    $null = Invoke-JsonCommand 2 @('searchable-ocr', $scanSource, $searchableScan)
    if ((Test-Path -LiteralPath $refused) -or (Get-FileHash -LiteralPath $searchableScan).Hash -ne $written) {
        throw 'Searchable OCR published an invalid result or overwrote an existing output.'
    }

    $selected = Invoke-JsonCommand 0 @('ocr-text', $scanSource, '1', '--region', '6', '16', '69', '17')
    if ($selected.Count -ne 1 -or $selected[0].Text -ne 'SCANNED ENGLISH TEXT' -or
        $selected[0].X -lt .06 -or $selected[0].Y -lt .16 -or
        ($selected[0].X + $selected[0].Width) -gt .75 -or ($selected[0].Y + $selected[0].Height) -gt .33) {
        throw 'CLI regional OCR returned text or coordinates outside the chosen area.'
    }
    $selectedText = Join-Path $output 'ocr-selected.txt'
    $selectedExport = Invoke-JsonCommand 0 @('ocr-text', $scanSource, '1', '--region', '6', '16', '69', '17', '--output', $selectedText)
    if ($selectedExport.status -ne 'exported' -or $selectedExport.lines -ne 1 -or
        (Get-Content -LiteralPath $selectedText -Raw).Trim() -ne 'SCANNED ENGLISH TEXT') {
        throw 'CLI OCR did not export the selected text to TXT.'
    }
    $selectedHash = (Get-FileHash -LiteralPath $selectedText).Hash
    $null = Invoke-JsonCommand 2 @('ocr-text', $scanSource, '1', '--region', '6', '32', '69', '19', '--output', $selectedText)
    if ((Get-FileHash -LiteralPath $selectedText).Hash -ne $selectedHash) { throw 'CLI OCR overwrote the existing TXT file.' }
    $regionScan = Join-Path $output 'searchable-cli-region.pdf'
    $regionText = Join-Path $output 'searchable-cli-region.txt'
    $regionSave = Invoke-JsonCommand 0 @('searchable-ocr', $scanSource, $regionScan, '--page', '2', '--region', '6', '32', '69', '19')
    $null = Invoke-JsonCommand 0 @('export', $regionScan, $regionText, '--page', '2')
    if ($regionSave.status -ne 'verified' -or (Get-Content -LiteralPath $regionText -Raw).Trim() -ne 'Second line stays intact.' -or
        (Get-FileHash -LiteralPath $scanSource).Hash -ne $scanHash) {
        throw 'CLI regional searchable OCR did not preserve the source or target only the selected text.'
    }
    $null = Invoke-JsonCommand 2 @('searchable-ocr', $scanSource, $refused, '--page', '1', '--region', '95', '15', '12', '15')
    if (Test-Path -LiteralPath $refused) { throw 'CLI regional OCR published an invalid selection.' }
}

$original = Join-Path $output 'classic\original.pdf'
$edited = Join-Path $output 'classic\edited.pdf'
$complex = Join-Path $output 'tagged-table-caption.pdf'
$modern = Join-Path $output 'modern-edited.pdf'
$broken = Join-Path $output 'missing-eof.pdf'
$linearized = Join-Path $root 'tests\fixtures\linearized-xref.pdf'
$linearizedEdit = Join-Path $output 'linearized-edited.pdf'
$reorderCopy = Join-Path $output 'tag-reordered.pdf'
$reorderRestored = Join-Path $output 'tag-order-restored.pdf'
$reorderHash = (Get-FileHash -LiteralPath $complex).Hash
$movedOrder = Invoke-JsonCommand 0 @('move-tag', $complex, $reorderCopy, '8', 'after', '13')
$movedStructure = Invoke-JsonCommand 0 @('structure', $reorderCopy)
$movedDiff = Invoke-JsonCommand 1 @('diff', $complex, $reorderCopy, '--visual')
$movedOwners = Invoke-JsonCommand 0 @('parent-tree', $reorderCopy, '1')
$originalOwners = Invoke-JsonCommand 0 @('parent-tree', $complex, '1')
$null = Invoke-JsonCommand 0 @('move-tag', $reorderCopy, $reorderRestored, '8', 'before', '9')
$restoredStructure = Invoke-JsonCommand 0 @('structure', $reorderRestored)
if ($movedOrder.status -ne 'verified' -or ($movedStructure.children.identifier -join ',') -ne '9 0 R,12 0 R,13 0 R,8 0 R' -or
    ($restoredStructure.children.identifier -join ',') -ne '8 0 R,9 0 R,12 0 R,13 0 R' -or
    ($movedOwners | ConvertTo-Json -Depth 12) -ne ($originalOwners | ConvertTo-Json -Depth 12) -or
    !$movedDiff.visualEvaluated -or $movedDiff.changedPageRasters.Count -ne 0 -or
    (Get-FileHash -LiteralPath $complex).Hash -ne $reorderHash) {
    throw 'Relative tag reordering changed the source, page raster or marked-content owners, or saved the wrong order.'
}
$reorderBlocked = Join-Path $output 'tag-order-rejected.pdf'
$null = Invoke-JsonCommand 2 @('move-tag', $complex, $reorderBlocked, '8', 'after', '15')
$null = Invoke-JsonCommand 2 @('move-tag', $complex, $reorderBlocked, '8', 'before', '9')
$null = Invoke-JsonCommand 2 @('move-tag', $complex, $reorderBlocked, '8', 'after', '13', '0', '1')
if (Test-Path -LiteralPath $reorderBlocked) { throw 'An invalid relative tag move published a PDF.' }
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
$markedScopes = Invoke-JsonCommand 1 @('marked-content', (Join-Path $output 'marked-content-scopes.pdf'), '1')
$markedClean = Invoke-JsonCommand 0 @('marked-content', (Join-Path $output 'marked-content-clean.pdf'), '1')
$markedIncomplete = Invoke-JsonCommand 1 @('marked-content', (Join-Path $output 'marked-content-incomplete.pdf'), '1')
$formOwners = Invoke-JsonCommand 0 @('form-owners', (Join-Path $output 'form-owners-clean.pdf'), '1')
$sharedFormKey = Invoke-JsonCommand 1 @('form-owners', (Join-Path $output 'form-owners-shared-key.pdf'), '1')
$formMismatches = Invoke-JsonCommand 1 @('form-owners', (Join-Path $output 'form-owners-mismatches.pdf'), '1')
$formRows = $formMismatches.Forms[0].Associations
$annClean = Invoke-JsonCommand 0 @('annotation-owners', (Join-Path $output 'annotation-owners-clean.pdf'), '1')
$annInferred = Invoke-JsonCommand 0 @('annotation-owners', (Join-Path $output 'annotation-owners-inferred.pdf'), '1')
$annShared = Invoke-JsonCommand 1 @('annotation-owners', (Join-Path $output 'annotation-owners-shared.pdf'), '1')
$annMissingState = Invoke-JsonCommand 1 @('annotation-owners', (Join-Path $output 'annotation-owners-missing-state.pdf'), '1')
$annBad = Invoke-JsonCommand 1 @('annotation-owners', (Join-Path $output 'annotation-owners-mismatches.pdf'), '1')
foreach ($mode in 'null','null-kids','missing','branched','branched-allocate','allocate','two-claims') {
    $source = Join-Path $output "annotation-repair-$mode.pdf"
    $saved = Join-Path $output "annotation-repaired-$mode.pdf"
    $before = (Get-FileHash -LiteralPath $source).Hash
    $command = @('repair-annotation-owner',$source,$saved,'30:0')
    if ($mode -eq 'two-claims') { $command += '38:0' }
    $null = Invoke-JsonCommand 0 $command
    $check = Invoke-JsonCommand $(if ($mode -eq 'two-claims') { 1 } else { 0 }) @('annotation-owners',$saved,'1')
    $object = if ($mode -eq 'two-claims') { '38 0 R' } else { '19 0 R' }
    $key = if ($mode -in @('allocate','branched-allocate','two-claims')) { 10 } else { 8 }
    $repaired = @($check.Annotations | Where-Object Object -eq $object)[0]
    $visual = Invoke-JsonCommand 0 @('diff',$source,$saved,'--visual')
    if (!$check.Complete -or $repaired.ParentKey -ne $key -or $repaired.Status -ne 'tagged' -or
        $repaired.ObjectOwner.MappedOwner -ne '30 0 R' -or !$visual.visualEvaluated -or $visual.changedPageRasters.Count -ne 0 -or
        (Get-FileHash -LiteralPath $source).Hash -ne $before) { throw "Annotation repair changed the source, target or page appearance for $mode." }
    if ($mode -eq 'null' -and (Invoke-JsonCommand 0 @('object',$saved,'20')).syntax -notmatch '30 0 R % preserve owner comment') {
        throw 'Annotation slot replacement changed an adjacent comment.'
    }
    if ($mode -eq 'branched') {
        foreach ($id in '42','43') {
            if ((Invoke-JsonCommand 0 @('object',$saved,$id)).syntax -notmatch '/Limits \[8 9\]') { throw 'Annotation insertion did not update its ancestor and leaf bounds.' }
        }
        if ((Invoke-JsonCommand 0 @('object',$saved,'41')).syntax -notmatch '/Limits \[7 7\]') { throw 'Annotation insertion changed an unrelated branch.' }
    }
    if ($mode -eq 'branched-allocate') {
        if ((Invoke-JsonCommand 0 @('object',$saved,'20')).syntax -notmatch '/Limits \[7 10\]' -or
            (Invoke-JsonCommand 0 @('object',$saved,'42')).syntax -notmatch '/Limits \[9 10\]' -or
            (Invoke-JsonCommand 0 @('object',$saved,'43')).syntax -notmatch '/Limits \[9 10\]') { throw 'Key allocation did not propagate the bounds through its full branch.' }
    }
}
$refusedAnnotation = Join-Path $output 'annotation-repair-refused.pdf'
foreach ($mode in 'missing-kids','shared-key','two-claims') {
    $null = Invoke-JsonCommand 2 @('repair-annotation-owner',(Join-Path $output "annotation-repair-$mode.pdf"),$refusedAnnotation,'30')
    if (Test-Path -LiteralPath $refusedAnnotation) { throw 'An unverified annotation repair was published.' }
}
$null = Invoke-JsonCommand 2 @('repair-annotation-owner',(Join-Path $output 'annotation-owners-clean.pdf'),$refusedAnnotation,'30')
if (Test-Path -LiteralPath $refusedAnnotation) { throw 'Annotation repair overwrote an existing owner.' }
$annBudget = Invoke-JsonCommand 1 @('annotation-owners', (Join-Path $output 'annotation-owners-budget.pdf'), '1')
$linkSource = Join-Path $output 'link-binding.pdf'
$linked = Join-Path $output 'link-bound.pdf'
$movedLink = Join-Path $output 'link-moved.pdf'
$linkHash = (Get-FileHash -LiteralPath $linkSource).Hash
$null = Invoke-JsonCommand 0 @('associate-link-annotation',$linkSource,$linked,'30:0','19:0')
$null = Invoke-JsonCommand 0 @('move-link-annotation',$linked,$movedLink,'31','19')
$linkedAudit = Invoke-JsonCommand 0 @('annotation-owners',$linked,'1')
$movedAudit = Invoke-JsonCommand 0 @('annotation-owners',$movedLink,'1')
$linkTree = Invoke-JsonCommand 0 @('parent-tree',$movedLink,'1')
$linkDiff = Invoke-JsonCommand 0 @('diff',$linkSource,$movedLink,'--visual')
$originalLink = Invoke-JsonCommand 0 @('object',$linkSource,'19')
$afterLink = Invoke-JsonCommand 0 @('object',$movedLink,'19')
if ($linkedAudit.Annotations[0].ObjectOwner.MappedOwner -ne '30 0 R' -or $movedAudit.Annotations[0].ObjectOwner.MappedOwner -ne '31 0 R' -or
    $movedAudit.Annotations[0].ParentKey -ne $linkedAudit.Annotations[0].ParentKey -or
    ($linkTree.Associations.MappedOwner -join ',') -ne '30 0 R,31 0 R' -or ($linkTree.Associations.Status -join ',') -ne 'matched,matched' -or
    !$linkDiff.visualEvaluated -or $linkDiff.changedPageRasters.Count -ne 0 -or (Get-FileHash -LiteralPath $linkSource).Hash -ne $linkHash -or
    ($afterLink.syntax -replace '\s*/StructParent\s+\d+\s*(?=>>)', ' ') -cne $originalLink.syntax) { throw 'Link association or transfer changed the destination, page MCIDs, original or appearance.' }
foreach ($mode in 'dest','no-parent-tree') {
    $other = Join-Path $output "link-binding-$mode.pdf"
    $bound = Join-Path $output "link-bound-$mode.pdf"
    $null = Invoke-JsonCommand 0 @('associate-link-annotation',$other,$bound,'30','19')
    $audit = Invoke-JsonCommand 0 @('annotation-owners',$bound,'1')
    $saved = Invoke-JsonCommand 0 @('object',$bound,'19')
    if ($audit.Annotations[0].ObjectOwner.MappedOwner -ne '30 0 R' -or !$saved.syntax.Contains('/Dest [3 0 R /Fit]') -or
        ($mode -eq 'no-parent-tree' -and $audit.Annotations[0].ParentKey -ne 0)) { throw "Link binding failed for $mode." }
}
$refusedLink = Join-Path $output 'link-binding-refused.pdf'
$null = Invoke-JsonCommand 2 @('associate-link-annotation',$linked,$refusedLink,'31','19')
$null = Invoke-JsonCommand 2 @('move-link-annotation',$linkSource,$refusedLink,'31','19')
$null = Invoke-JsonCommand 2 @('move-link-annotation',$linked,$refusedLink,'30','19')
$null = Invoke-JsonCommand 2 @('associate-link-annotation',$linkSource,$refusedLink,'7','19')
$null = Invoke-JsonCommand 2 @('associate-link-annotation',$linkSource,$refusedLink,'30','19:1')
$null = Invoke-JsonCommand 2 @('associate-link-annotation',(Join-Path $output 'link-binding-other-page.pdf'),$refusedLink,'31','19')
$null = Invoke-JsonCommand 2 @('associate-link-annotation',(Join-Path $output 'link-binding-orphan-mcid.pdf'),$refusedLink,'30','19')
if (Test-Path -LiteralPath $refusedLink) { throw 'A refused link edit wrote an output.' }
$describedLink = Join-Path $output 'link-described.pdf'
$alternateLink = Join-Path $output 'link-alternate.pdf'
$describedDest = Join-Path $output 'link-dest-described.pdf'
$boundDest = Join-Path $output 'link-bound-dest.pdf'
$linkDescription = 'Download r' + [char]0xE9 + 'sum' + [char]0xE9 + ' (PDF) '
$linkDescription += [char]::ConvertFromUtf32(0x1F4C4)
$boundHash = (Get-FileHash -LiteralPath $movedLink).Hash
$null = Invoke-JsonCommand 0 @('set-link-alt',$movedLink,$alternateLink,'31:0','Open the documentation')
$null = Invoke-JsonCommand 0 @('set-link-description',$alternateLink,$describedLink,'31','19:0',$linkDescription)
$null = Invoke-JsonCommand 0 @('set-link-description',$boundDest,$describedDest,'30','19','Go to the first page')
$altTag = Invoke-JsonCommand 0 @('object',$alternateLink,'31')
$oldTag = Invoke-JsonCommand 0 @('object',$movedLink,'31')
$savedTag = Invoke-JsonCommand 0 @('object',$describedLink,'31')
$altClip = Invoke-JsonCommand 0 @('object',$alternateLink,'19')
$contentsClip = Invoke-JsonCommand 0 @('object',$describedLink,'19')
$destClip = Invoke-JsonCommand 0 @('object',$describedDest,'19')
$oldDestClip = Invoke-JsonCommand 0 @('object',$boundDest,'19')
$descriptionReport = Invoke-JsonCommand 0 @('annotation-owners',$describedLink,'1')
$pairedDiff = Invoke-JsonCommand 1 @('diff',$movedLink,$describedLink,'--visual')
if (!$altTag.syntax.Contains('/Alt <FEFF004F0070') -or $savedTag.syntax -cne $altTag.syntax -or
    ($altTag.syntax -replace '\s*/Alt\s+<[^>]+>\s*(?=>>$)', ' ') -cne ($oldTag.syntax -replace '\s+(?=>>$)', ' ') -or
    $altClip.syntax -cne $afterLink.syntax -or
    ($contentsClip.syntax -replace '/Contents\s+<[^>]+>\s*', '/Contents (Fixture link) ') -cne
        ($afterLink.syntax -replace '/Contents\s+\(Fixture link\)\s*', '/Contents (Fixture link) ') -or
    ($destClip.syntax -replace '\s*/Contents\s+<[^>]+>\s*(?=>>$)', ' ') -cne ($oldDestClip.syntax -replace '\s+(?=>>$)', ' ') -or
    $descriptionReport.Annotations[0].Description -cne $linkDescription -or
    $descriptionReport.Annotations[0].ObjectOwner.MappedOwner -ne '31 0 R' -or
    !$pairedDiff.visualEvaluated -or $pairedDiff.changedPageRasters.Count -ne 0 -or
    (Get-FileHash -LiteralPath $movedLink).Hash -ne $boundHash) { throw 'Editing link text changed an unrelated property, failed Unicode round-trip, or altered the page.' }
$badDescription = Join-Path $output 'link-description-malformed.pdf'
$badDescriptionBound = Join-Path $output 'link-description-malformed-bound.pdf'
$null = Invoke-JsonCommand 0 @('associate-link-annotation',$badDescription,$badDescriptionBound,'30','19')
$null = Invoke-JsonCommand 2 @('set-link-description',$badDescriptionBound,$refusedLink,'30','19','Replacement')
$null = Invoke-JsonCommand 2 @('set-link-alt',$badDescriptionBound,$refusedLink,'30','Replacement')
$null = Invoke-JsonCommand 2 @('set-link-description',$linkSource,$refusedLink,'30','19','Unowned')
$null = Invoke-JsonCommand 2 @('set-link-description',$movedLink,$refusedLink,'30','19','Wrong owner')
$null = Invoke-JsonCommand 2 @('set-link-description',$movedLink,$refusedLink,'31','19:1','Wrong generation')
$null = Invoke-JsonCommand 2 @('set-link-alt',$movedLink,$refusedLink,'7','Wrong tag')
$null = Invoke-JsonCommand 2 @('set-link-alt',$movedLink,$refusedLink,'31','  ')
$null = Invoke-JsonCommand 2 @('set-link-alt',$movedLink,$refusedLink,'31',('x' * 4097))
$null = Invoke-JsonCommand 2 @('set-link-description',$movedLink,$describedLink,'31','19','Collision')
if (Test-Path -LiteralPath $refusedLink) { throw 'A refused link description edit wrote an output.' }
$afterCollision = Invoke-JsonCommand 0 @('annotation-owners',$describedLink,'1')
if ($afterCollision.Annotations[0].Description -cne $linkDescription) { throw 'A link description edit overwrote an existing output.' }
$sharedDescription = Join-Path $output 'link-description-shared.pdf'
$sharedBound = Join-Path $output 'link-description-shared-bound.pdf'
$sharedEdited = Join-Path $output 'link-description-shared-edited.pdf'
$null = Invoke-JsonCommand 0 @('associate-link-annotation',$sharedDescription,$sharedBound,'30','19')
$sharedBefore = Invoke-JsonCommand 0 @('annotation-owners',$sharedBound,'1')
$null = Invoke-JsonCommand 0 @('set-link-description',$sharedBound,$sharedEdited,'30','19','New annotation label')
$sharedAfter = Invoke-JsonCommand 0 @('annotation-owners',$sharedEdited,'1')
$sharedTag = Invoke-JsonCommand 0 @('object',$sharedEdited,'30')
$sharedString = Invoke-JsonCommand 0 @('object',$sharedEdited,'44')
if ($sharedBefore.Annotations[0].Description -cne 'Shared link label' -or $sharedAfter.Annotations[0].Description -cne 'New annotation label' -or
    !$sharedTag.syntax.Contains('/Alt 44 0 R') -or $sharedString.syntax -cne '(Shared link label)') { throw 'Editing an indirect link description changed its shared string.' }
$linkReviewSource = Join-Path $output 'link-review.pdf'
$linkReviewHash = (Get-FileHash -LiteralPath $linkReviewSource).Hash
$linkReview = Invoke-JsonCommand 1 @('validate',$linkReviewSource)
$labelFindings = @($linkReview.findings | Where-Object Rule -eq 'PV-LINK-TEXT')
$destinationFindings = @($linkReview.findings | Where-Object Rule -eq 'PV-LINK-DESTINATION')
$wrongDestinations = @($destinationFindings | Where-Object Level -eq 'Review')
$manualDestinations = @($destinationFindings | Where-Object Level -eq 'Manual')
if (($labelFindings.Object -join ',') -ne '30 0 R,31 0 R,37 0 R,38 0 R,32 0 R,33 0 R,34 0 R' -or
    @($labelFindings | Where-Object { $_.Level -ne 'Manual' -or $_.Page -ne 1 }).Count -ne 0 -or
    !$labelFindings[0].Evidence.Contains('Click here') -or !$labelFindings[1].Evidence.Contains('Read more') -or
    !$labelFindings[2].Evidence.Contains('could not be recovered') -or !$labelFindings[3].Evidence.Contains('address') -or
    @($labelFindings | Where-Object Evidence -like '*different recorded destinations*').Count -ne 3) {
    throw 'Link text review lost a label, verified owner or annotation-page association.'
}
if (($wrongDestinations.Object -join ',') -ne '70 0 R,71 0 R,72 0 R,73 0 R,74 0 R,77 0 R,79 0 R,82 0 R,91 0 R,92 0 R,93 0 R' -or
    ($manualDestinations.Object -join ',') -ne '75 0 R,76 0 R,78 0 R,80 0 R,81 0 R,83 0 R,84 0 R,90 0 R' -or
    @($destinationFindings | Where-Object Page -ne 1).Count -ne 0 -or
    !($destinationFindings | Where-Object Object -eq '80 0 R').Evidence.Contains('additional action chain') -or
    !($destinationFindings | Where-Object Object -eq '92 0 R').Evidence.Contains('cyclic') -or
    ($linkReview.findings.Evidence -join ' ') -match 'fixture-secret|inert-script-fixture|example\.invalid') {
    throw 'Offline link validation misclassified an explicit target, named destination, remote target, URI or action.'
}
$cyclicLinkReview = Invoke-JsonCommand 1 @('validate',(Join-Path $output 'link-review-cyclic-names.pdf'))
if (@($cyclicLinkReview.findings | Where-Object { $_.Rule -eq 'PV-LINK-DESTINATION' -and $_.Object -eq '62 0 R' -and $_.Evidence -like '*name tree*' }).Count -ne 1 -or
    @($cyclicLinkReview.findings | Where-Object { $_.Rule -eq 'PV-LINK-DESTINATION' -and $_.Object -eq '64 0 R' }).Count -ne 0) {
    throw 'A cyclic destination name tree affected independent legacy destinations or went unreported.'
}
$cleanLinkReview = Join-Path $output 'link-review-clean.pdf'
$null = Invoke-JsonCommand 0 @('validate',$cleanLinkReview)
$updatedLinkReview = Join-Path $output 'link-review-updated.pdf'
$null = Invoke-JsonCommand 0 @('set-link-alt',$cleanLinkReview,$updatedLinkReview,'30','Product installation guide')
$linkDelta = Invoke-JsonCommand 0 @('compare-findings',$cleanLinkReview,$updatedLinkReview)
if ($linkDelta.Resolved.Count -ne 1 -or $linkDelta.Resolved[0].Rule -ne 'PV-LINK-TEXT' -or
    $linkDelta.Resolved[0].Object -ne '30 0 R' -or $linkDelta.Introduced.Count -ne 0) {
    throw 'Improving link text did not resolve its original manual finding.'
}
$linkPolicy = Join-Path $output 'link-review-policy.json'
[IO.File]::WriteAllText($linkPolicy, '{"schemaVersion":1,"name":"Link review","rules":[{"rule":"PV-LINK-TEXT","exclude":true,"reason":"Manual review is tracked separately."},{"rule":"PV-LINK-DESTINATION","severity":"warning"}]}')
$linkPolicyResult = Invoke-JsonCommand 0 @('validate-profile',$linkReviewSource,$linkPolicy)
$linkHtml = Join-Path $output 'link-review.html'
& $exe validate $linkReviewSource --output $linkHtml
if ($LASTEXITCODE -ne 1 -or $linkPolicyResult.RuleSetVersion -ne '2' -or $linkPolicyResult.Excluded.Count -ne $labelFindings.Count -or
    @($linkPolicyResult.Findings | Where-Object { $_.Finding.Rule -eq 'PV-LINK-DESTINATION' -and $_.Severity -eq 'warning' }).Count -ne $wrongDestinations.Count -or
    !((Get-Content -LiteralPath $linkHtml -Raw).Contains('PV-LINK-TEXT')) -or
    (Get-FileHash -LiteralPath $linkReviewSource).Hash -ne $linkReviewHash) {
    throw 'Link findings lost profile, HTML reporting, or original PDF integrity.'
}
$tabSource = Join-Path $output 'tab-order.pdf'
$tabHash = (Get-FileHash -LiteralPath $tabSource).Hash
$tabRows = Invoke-JsonCommand 0 @('annotation-order',$tabSource,'1')
$tabCols = Invoke-JsonCommand 0 @('annotation-order',$tabSource,'1','C')
$tabRotated = Invoke-JsonCommand 0 @('annotation-order',(Join-Path $output 'tab-order-rotated.pdf'),'1')
$tabMissing = Invoke-JsonCommand 1 @('annotation-order',(Join-Path $output 'tab-order-missing-owner.pdf'),'1')
$tabLegacy = Invoke-JsonCommand 1 @('annotation-order',(Join-Path $output 'tab-order-legacy.pdf'),'1')
$tabDuplicate = Invoke-JsonCommand 1 @('annotation-order',(Join-Path $output 'tab-order-duplicate.pdf'),'1')
if ($tabRows.Version -ne '1.7' -or $tabRows.Mode -ne 'R' -or $tabRows.OrderSource -ne 'geometry-preview' -or
    ($tabRows.EffectiveOrder -join ',') -ne '60 0 R,61 0 R,62 0 R,63 0 R' -or
    ($tabRows.AnnotationArray.Object -join ',') -ne '61 0 R,64 0 R,60 0 R,63 0 R,62 0 R' -or
    (!$tabRows.AnnotationArray[1].SupportingPopup) -or !$tabRows.StructureComplete -or
    ($tabRows.StructureOrder -join ',') -ne '60 0 R,62 0 R,61 0 R,63 0 R' -or
    ($tabCols.EffectiveOrder -join ',') -ne '60 0 R,62 0 R,61 0 R,63 0 R' -or
    $tabRotated.Direction -ne 'R2L' -or $tabRotated.Rotation -ne 90 -or ($tabRotated.EffectiveOrder -join ',') -ne '60 0 R,61 0 R,62 0 R,63 0 R' -or
    $tabMissing.OrderKnown -or $tabMissing.StructureComplete -or ($tabMissing.StructureOrder -join ',') -ne '60 0 R,61 0 R,63 0 R' -or
    $tabLegacy.AllowedModes.Count -ne 0 -or $tabDuplicate.MembershipComplete) {
    throw 'Annotation-order inspection lost a rotation, direction, nested OBJR, popup, or membership constraint.'
}
$structuredTabs = Join-Path $output 'tab-order-structured.pdf'
$overrideTabs = Join-Path $output 'tab-order-override-edited.pdf'
$null = Invoke-JsonCommand 0 @('set-tab-order',$tabSource,$structuredTabs,'1','S')
$null = Invoke-JsonCommand 0 @('set-tab-order',(Join-Path $output 'tab-order-override.pdf'),$overrideTabs,'1','S')
$tabReopened = Invoke-JsonCommand 0 @('annotation-order',$structuredTabs,'1')
$tabOverride = Invoke-JsonCommand 0 @('annotation-order',$overrideTabs,'1')
$tabPage = Invoke-JsonCommand 0 @('object',$structuredTabs,'3')
if ($tabReopened.OrderSource -ne 'structure' -or ($tabReopened.EffectiveOrder -join ',') -ne '60 0 R,62 0 R,61 0 R,63 0 R' -or
    $tabOverride.Version -ne '1.7' -or $tabOverride.Mode -ne 'S' -or !$tabPage.syntax.Contains('/Annots 50 0 R') -or
    (Get-FileHash -LiteralPath $tabSource).Hash -ne $tabHash) { throw 'Structure order did not reopen with the original annotation array or effective version.' }
$tabTwo = Join-Path $output 'tab-order-pdf2.pdf'
$arrayTabs = Join-Path $output 'tab-order-array.pdf'
$widgetTabs = Join-Path $output 'tab-order-widgets.pdf'
$movedTabs = Join-Path $output 'tab-order-widgets-moved.pdf'
$null = Invoke-JsonCommand 0 @('set-tab-order',$tabTwo,$arrayTabs,'1','A')
$null = Invoke-JsonCommand 0 @('set-tab-order',$tabTwo,$widgetTabs,'1','W')
$null = Invoke-JsonCommand 0 @('move-annotation-tab',$widgetTabs,$movedTabs,'1','60:0','before','61')
$arrayReopened = Invoke-JsonCommand 0 @('annotation-order',$arrayTabs,'1')
$widgetReopened = Invoke-JsonCommand 0 @('annotation-order',$widgetTabs,'1')
$movedReopened = Invoke-JsonCommand 0 @('annotation-order',$movedTabs,'1')
$beforeWidget = Invoke-JsonCommand 0 @('object',$tabTwo,'62')
$afterWidget = Invoke-JsonCommand 0 @('object',$movedTabs,'62')
$beforeCatalog = Invoke-JsonCommand 0 @('object',$tabTwo,'1')
$afterCatalog = Invoke-JsonCommand 0 @('object',$movedTabs,'1')
$tabVisual = & $exe diff $tabTwo $movedTabs --visual | ConvertFrom-Json
if ($LASTEXITCODE -notin 0,1 -or !$tabVisual.visualEvaluated -or $tabVisual.changedPageRasters.Count -ne 0 -or
    $arrayReopened.Version -ne '2.0' -or ($arrayReopened.EffectiveOrder -join ',') -ne '61 0 R,60 0 R,63 0 R,62 0 R' -or
    ($widgetReopened.EffectiveOrder -join ',') -ne '62 0 R,61 0 R,60 0 R,63 0 R' -or
    ($movedReopened.EffectiveOrder -join ',') -ne '62 0 R,60 0 R,61 0 R,63 0 R' -or
    $beforeWidget.syntax -cne $afterWidget.syntax -or $beforeCatalog.syntax -cne $afterCatalog.syntax) {
    throw 'PDF 2.0 tab-order edits changed the form, appearance, or widget sequence.'
}
$tabRefused = Join-Path $output 'tab-order-refused.pdf'
foreach ($badTab in 'tab-order-missing-owner.pdf','tab-order-legacy.pdf','tab-order-duplicate.pdf','tab-order-xfa.pdf','tab-order-signed.pdf') {
    $null = Invoke-JsonCommand 2 @('set-tab-order',(Join-Path $output $badTab),$tabRefused,'1','S')
}
$null = Invoke-JsonCommand 2 @('set-tab-order',$tabSource,$tabRefused,'1','A')
$null = Invoke-JsonCommand 2 @('move-annotation-tab',$widgetTabs,$tabRefused,'1','60','before','62')
$null = Invoke-JsonCommand 2 @('move-annotation-tab',$arrayTabs,$tabRefused,'1','64','after','60')
$null = Invoke-JsonCommand 2 @('set-link-alt',$tabTwo,$tabRefused,'30','Other edits require their own PDF 2.0 gate')
$overlappingTabs = Join-Path $output 'tab-order-overlap.pdf'
$overlappingDiff = Invoke-JsonCommand 1 @('diff',$overlappingTabs,(Join-Path $output 'tab-order-overlap-reversed.pdf'),'--visual')
if (!$overlappingDiff.visualEvaluated -or ($overlappingDiff.changedPageRasters -join ',') -ne '1') {
    throw 'The overlap fixture did not expose an annotation painting order change.'
}
$null = Invoke-JsonCommand 2 @('move-annotation-tab',$overlappingTabs,$tabRefused,'1','71','before','70')
if (Test-Path -LiteralPath $tabRefused) { throw 'A refused tab-order or out-of-scope edit wrote an output.' }
$accessible = Join-Path $output 'accessible-form.pdf'
$accessibleHash = (Get-FileHash -LiteralPath $accessible).Hash
$formAccess = Invoke-JsonCommand 1 @('form-accessibility',$accessible)
$nameField = $formAccess.Fields[0]
$sendWidget = $formAccess.Fields[2].Widgets[0]
$internalField = $formAccess.Fields[3].Widgets[0]
$expectedTooltip = 'Nom' + [char]0xE9
if (!$formAccess.Complete -or !$formAccess.HasAcroForm -or $nameField.QualifiedName -ne 'Customer.Name' -or
    $nameField.Tooltip -cne $expectedTooltip -or $nameField.MappingName -ne 'export_name' -or $nameField.TypeSource -ne '14 0 R' -or
    ($nameField.Widgets.StructureStatus -join ',') -ne 'matched,no-claim' -or $formAccess.Fields[1].Tooltip -or
    $sendWidget.Label -ne 'Send request' -or $sendWidget.LabelSource -ne 'MK/CA' -or $sendWidget.Description -ne 'Button description' -or
    $formAccess.Fields[2].Tooltip -ne 'Action help' -or $sendWidget.StructureStatus -ne 'missing-owner' -or
    $internalField.Label -or $internalField.StructureDescription -ne 'Tagged field description' -or
    $formAccess.UnassociatedWidgets[0].Object -ne '64 0 R' -or
    ($formAccess | ConvertTo-Json -Depth 12) -match 'PRIVATE ENTRY|PRIVATE ACTION') {
    throw 'Form inspection lost label provenance, widget associations, inheritance or privacy.'
}
$cyclicField = Invoke-JsonCommand 1 @('form-accessibility',(Join-Path $output 'accessible-form-cycle.pdf'))
$duplicateField = Invoke-JsonCommand 1 @('form-accessibility',(Join-Path $output 'accessible-form-duplicate.pdf'))
$xfaField = Invoke-JsonCommand 1 @('form-accessibility',(Join-Path $output 'tab-order-xfa.pdf'))
if ($cyclicField.Complete -or !($cyclicField.Notes -join ' ').Contains('cyclic') -or
    @($duplicateField.Fields | Where-Object DuplicateName).Count -ne 2 -or !$xfaField.HasXfa -or $xfaField.Complete) {
    throw 'A form inventory cycle, duplicate field identifier or XFA scope went unreported.'
}
$attachedWidget = Join-Path $output 'accessible-form-attached.pdf'
$repairedWidget = Join-Path $output 'accessible-form-repaired.pdf'
$repairedIndirectWidget = Join-Path $output 'accessible-form-repaired-indirect.pdf'
$initializedWidget = Join-Path $output 'accessible-form-initialized.pdf'
$null = Invoke-JsonCommand 0 @('repair-widget-association',$accessible,$attachedWidget,'31:0','61:0')
$null = Invoke-JsonCommand 0 @('repair-widget-association',$attachedWidget,$repairedWidget,'32','62')
$null = Invoke-JsonCommand 0 @('repair-widget-association',(Join-Path $output 'accessible-form-indirect.pdf'),$repairedIndirectWidget,'32','62')
$null = Invoke-JsonCommand 0 @('repair-widget-association',(Join-Path $output 'accessible-form-no-tree.pdf'),$initializedWidget,'31','61')
$afterForm = Invoke-JsonCommand 1 @('form-accessibility',$repairedWidget)
$afterIndirectForm = Invoke-JsonCommand 1 @('form-accessibility',$repairedIndirectWidget)
$afterTree = Invoke-JsonCommand 1 @('form-accessibility',$initializedWidget)
$beforeFieldObject = Invoke-JsonCommand 0 @('object',$accessible,'42')
$afterFieldObject = Invoke-JsonCommand 0 @('object',$repairedWidget,'42')
$beforeButtonObject = Invoke-JsonCommand 0 @('object',$accessible,'62')
$afterButtonObject = Invoke-JsonCommand 0 @('object',$repairedWidget,'62')
$formVisual = & $exe diff $accessible $repairedWidget --visual | ConvertFrom-Json
if ($LASTEXITCODE -notin 0,1 -or !$formVisual.visualEvaluated -or $formVisual.changedPageRasters.Count -ne 0 -or
    $afterForm.Fields[0].Widgets[1].FormTag -ne '31 0 R' -or $afterForm.Fields[0].Widgets[1].StructureStatus -ne 'matched' -or
    $afterForm.Fields[2].Widgets[0].StructureStatus -ne 'matched' -or $afterIndirectForm.Fields[2].Widgets[0].StructureStatus -ne 'matched' -or
    $afterTree.Fields[0].Widgets[1].StructureStatus -ne 'matched' -or $beforeFieldObject.syntax -cne $afterFieldObject.syntax -or
    $beforeButtonObject.syntax -cne $afterButtonObject.syntax -or (Get-FileHash -LiteralPath $accessible).Hash -ne $accessibleHash) {
    throw 'Widget repair lost ownership, changed form data, or altered appearance.'
}
$widgetRefused = Join-Path $output 'accessible-form-refused.pdf'
$null = Invoke-JsonCommand 2 @('repair-widget-association',$accessible,$widgetRefused,'31','64')
$null = Invoke-JsonCommand 2 @('repair-widget-association',$accessible,$widgetRefused,'31','61:1')
$null = Invoke-JsonCommand 2 @('repair-widget-association',$accessible,$widgetRefused,'7','61')
$null = Invoke-JsonCommand 2 @('repair-widget-association',$repairedWidget,$widgetRefused,'32','62')
$null = Invoke-JsonCommand 2 @('repair-widget-association',(Join-Path $output 'accessible-form-conflict.pdf'),$widgetRefused,'32','62')
$null = Invoke-JsonCommand 2 @('repair-widget-association',(Join-Path $output 'tab-order-xfa.pdf'),$widgetRefused,'31','62')
if (Test-Path -LiteralPath $widgetRefused) { throw 'A refused form repair wrote an output.' }
$annOn = @($annClean.Annotations[1].Appearances | Where-Object Object -eq '27 0 R')[0]
$annOff = @($annClean.Annotations[1].Appearances | Where-Object Object -eq '28 0 R')[0]
$annBadOn = @($annBad.Annotations[1].Appearances | Where-Object Object -eq '27 0 R')[0]
$annDetached = @($annBad.Annotations[1].Appearances | Where-Object Object -eq '37 0 R')[0]
if (!$annClean.Complete -or $annClean.Review -or ($annClean.Annotations.Status -join ',') -ne 'tagged,appearance-owned' -or
    $annClean.Annotations[0].ObjectOwner.MappedOwner -ne '30 0 R' -or !$annOn.NormalSelection -or
    $annOn.Associations[0].MappedOwner -ne '31 0 R' -or $annOff.NormalSelection -or ($annOff.States -join ',') -ne 'N/Off,R' -or
    ($annInferred.Annotations.Status -join ',') -ne 'tagged,appearance-owned' -or $annShared.Complete -or $annMissingState.Complete -or
    $annBudget.Complete -or 'Document-wide appearance states exceeded the inspection limit.' -notin $annBudget.Notes -or
    !$annBad.Complete -or $annBad.Annotations[0].Status -ne 'untagged' -or $annBad.Annotations[2].Membership -ne 'not-on-page' -or
    $annBadOn.Associations[0].ContentStatus -ne 'duplicate-sequence' -or $annBadOn.Associations[0].OwnerStatus -ne 'different-owner' -or
    $annDetached.Attachment -ne 'not-attached' -or $annDetached.Associations[0].ContentStatus -ne 'appearance-not-attached') {
    throw 'Annotation audit lost ownership, selection state, detached claims or incomplete coverage.'
}
if (!$formOwners.Complete -or ($formOwners.Forms.Object -join ',') -ne '26 0 R,27 0 R' -or
    ($formOwners.Forms.KeyStatus -join ',') -ne 'owner-array,object-owner' -or
    $formOwners.Forms[0].Associations[0].MappedOwner -ne '30 0 R' -or $formOwners.Forms[1].Associations[0].MappedOwner -ne '31 0 R' -or
    ($sharedFormKey.Forms.KeyStatus -join ',') -ne 'shared-form-key,shared-form-key' -or
    ($formRows.Mcid -join ',') -ne '0,1,2,3,4,5' -or
    ($formRows.OwnerStatus -join ',') -ne 'matched,matched,different-owner,missing-owner,invalid-owner,unclaimed-content' -or
    ($formRows.ContentStatus -join ',') -ne 'sequence-present,missing-sequence,duplicate-sequence,sequence-present,sequence-present,sequence-present' -or
    $formMismatches.Forms[2].Object -ne '28 0 R' -or $formMismatches.Forms[2].Associations[0].ContentStatus -ne 'form-not-invoked') {
    throw 'Form ParentTree inspection lost a claim or confused reachability, generations, key sharing or content ownership.'
}
foreach ($mode in 'direct','indirect','explicit') {
    $formSource = Join-Path $output "form-repair-$mode.pdf"
    $formCopy = Join-Path $output "form-repaired-$mode.pdf"
    $beforeHash = (Get-FileHash -LiteralPath $formSource).Hash
    $repairArgs = @('repair-form-owner', $formSource, $formCopy, '30')
    if ($mode -eq 'explicit') { $repairArgs += @('26:0','0') }
    $formSaved = Invoke-JsonCommand 0 $repairArgs
    $formReport = Invoke-JsonCommand 0 @('form-owners', $formCopy, '1')
    $formDiff = Invoke-JsonCommand 0 @('diff', $formSource, $formCopy, '--visual')
    $objectId = if ($mode -eq 'indirect') { '29' } else { '20' }
    $originalObject = Invoke-JsonCommand 0 @('object', $formSource, $objectId)
    $formObject = Invoke-JsonCommand 0 @('object', $formCopy, $objectId)
    $expectedObject = [regex]::new('\[null(?=\s|\])').Replace($originalObject.syntax, '[30 0 R', 1)
    if ($formSaved.status -ne 'verified' -or $formReport.Forms[0].Associations[0].MappedOwner -ne '30 0 R' -or
        $formReport.Forms[1].Associations[0].MappedOwner -ne '31 0 R' -or !$formDiff.visualEvaluated -or
        $formDiff.changedPageRasters.Count -ne 0 -or (Get-FileHash -LiteralPath $formSource).Hash -ne $beforeHash -or
        $expectedObject -ceq $originalObject.syntax -or $expectedObject -cne $formObject.syntax) {
        throw "Form owner repair failed or changed unrelated content for $mode."
    }
}
$refusedForm = Join-Path $output 'form-repair-refused.pdf'
foreach ($fixture in 'form-repair-shared-array.pdf','form-repair-nested-reuse.pdf','form-repair-covered.pdf','form-repair-appearance-reuse.pdf','form-repair-nested-appearance-reuse.pdf','form-repair-explicit.pdf','form-owners-clean.pdf','form-owners-shared-key.pdf') {
    $null = Invoke-JsonCommand 2 @('repair-form-owner', (Join-Path $output $fixture), $refusedForm, '30')
    if (Test-Path -LiteralPath $refusedForm) { throw 'An unverified Form owner repair was published.' }
}
$duplicates = @($markedScopes.Findings | Where-Object Kind -eq 'duplicate-mcid')
$invalid = @($markedScopes.Findings | Where-Object Kind -eq 'invalid-mcid')
$unmarked = @($markedScopes.Findings | Where-Object Kind -eq 'unmarked-paint')
if (!$markedScopes.Complete -or $markedScopes.Scopes -ne 4 -or ($duplicates.Scope -join ',') -ne '3 0 R,27 0 R' -or
    ($duplicates.Mcid -join ',') -ne '0,0' -or $invalid.Count -ne 3 -or ($invalid.Scope -join ',') -ne '27 0 R,27 0 R,27 0 R' -or
    $unmarked.Count -ne 1 -or $unmarked[0].Scope -ne '3 0 R' -or $unmarked[0].Message -notmatch '^1 paint' -or
    !$markedClean.Complete -or $markedClean.Scopes -ne 3 -or $markedClean.Findings.Count -ne 0 -or
    $markedIncomplete.Complete -or ($markedIncomplete.Findings.Kind -join ',') -ne 'incomplete,unmarked-paint' -or
    ($markedIncomplete.Findings.Scope -join ',') -ne '27 0 R,3 0 R' -or
    $markedIncomplete.Findings[0].Message -notmatch 'calls itself' -or
    $markedIncomplete.Findings[1].Message -notmatch '^1 paint') {
    throw 'Marked-content inspection confused stream scopes, duplicate invocations, artifacts, or incomplete coverage.'
}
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
$documentOrderSource = Join-Path $output 'document-reading-order.pdf'
$documentOrderHash = (Get-FileHash -LiteralPath $documentOrderSource).Hash
$documentOrder = Invoke-JsonCommand 0 @('document-reading-order', $documentOrderSource)
if ($documentOrder.SchemaVersion -ne 1 -or $documentOrder.PageCount -ne 2 -or $documentOrder.BackwardTransitions -ne 1 -or
    $documentOrder.Entries.Count -ne 5 -or $documentOrder.Entries[0].Page -ne 2 -or
    $documentOrder.Entries[1].Page -ne 1 -or $null -ne $documentOrder.Entries[2].Page -or
    (Get-FileHash -LiteralPath $documentOrderSource).Hash -ne $documentOrderHash) {
    throw 'Across-page reading order missed a page transition or changed its source.'
}
$branchSource = Join-Path $output 'tag-branch-source.pdf'
$branchCopy = Join-Path $output 'tag-branch-cli.pdf'
$branchHash = (Get-FileHash -LiteralPath $branchSource).Hash
$branchResult = Invoke-JsonCommand 0 @('reparent-tag', $branchSource, $branchCopy, '11', '14')
$branchObject = Invoke-JsonCommand 0 @('object', $branchCopy, '11')
$branchDiff = Invoke-JsonCommand 1 @('diff', $branchSource, $branchCopy, '--visual')
if ($branchResult.status -ne 'verified' -or $branchObject.syntax -notmatch '/P\s+14\s+0\s+R' -or
    $branchObject.syntax -notmatch '/Pg\s+3\s+0\s+R' -or !$branchDiff.visualEvaluated -or
    $branchDiff.changedPageRasters.Count -ne 0 -or (Get-FileHash -LiteralPath $branchSource).Hash -ne $branchHash) {
    throw 'Reparenting a section changed rendered pages or lost the inherited page association.'
}
$sectionSplit = Join-Path $output 'tag-section-cli-split.pdf'
$sectionMerge = Join-Path $output 'tag-section-cli-merge.pdf'
$sectionSplitResult = Invoke-JsonCommand 0 @('split-tag-section', $branchSource, $sectionSplit, '11', '13')
$sectionParent = Invoke-JsonCommand 0 @('object', $sectionSplit, '10')
if ($sectionSplitResult.status -ne 'verified' -or $sectionParent.syntax -notmatch '/K\s*\[11\s+0\s+R\s+(\d+)\s+0\s+R\]') {
    throw 'Section splitting did not create a new sibling in the expected position.'
}
$rightSection = $Matches[1]
$sectionMergedResult = Invoke-JsonCommand 0 @('merge-tag-sections', $sectionSplit, $sectionMerge, '11', $rightSection)
$sectionMergeVisual = Invoke-JsonCommand 1 @('diff', $sectionSplit, $sectionMerge, '--visual')
if ($sectionMergedResult.status -ne 'verified' -or !$sectionMergeVisual.visualEvaluated -or
    $sectionMergeVisual.changedPageRasters.Count -ne 0) {
    throw 'Section merging failed to preserve page appearance.'
}
$sectionRefusal = Join-Path $output 'tag-section-refused.pdf'
$ErrorActionPreference = 'Continue'
try {
    & $exe split-tag-section (Join-Path $output 'tag-section-identified.pdf') $sectionRefusal 11 13 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $sectionRefusal)) { throw 'Section splitting copied a unique tag ID.' }
    & $exe merge-tag-sections (Join-Path $output 'tag-section-external-ref.pdf') $sectionRefusal 11 $rightSection 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $sectionRefusal)) { throw 'Section merging discarded an external reference.' }
} finally { $ErrorActionPreference = 'Stop' }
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
foreach ($name in @('tag-reparent-source', 'tag-empty-no-kids')) {
    $emptySource = Join-Path $output "$name.pdf"
    $emptyCopy = Join-Path $output "$name-removed.pdf"
    $emptyHash = (Get-FileHash -LiteralPath $emptySource).Hash
    $emptyBefore = Invoke-JsonCommand 0 @('structure', $emptySource)
    $emptyResult = Invoke-JsonCommand 0 @('remove-empty-tag', $emptySource, $emptyCopy, '24')
    $emptyAfter = Invoke-JsonCommand 0 @('structure', $emptyCopy)
    $emptyDiff = Invoke-JsonCommand 1 @('diff', $emptySource, $emptyCopy, '--visual')
    $emptyOwners = Invoke-JsonCommand 0 @('parent-tree', $emptyCopy, '1')
    $expectedSiblings = @($emptyBefore.children.identifier | Where-Object { $_ -ne '24 0 R' }) -join ','
    if ($emptyResult.status -ne 'verified' -or ($emptyAfter.children.identifier -join ',') -ne $expectedSiblings -or
        !$emptyDiff.visualEvaluated -or $emptyDiff.changedPageRasters.Count -ne 0 -or
        $emptyOwners.Associations[1].MappedOwner -ne '9 0 R' -or $emptyOwners.Associations[1].Status -ne 'matched' -or
        (Get-FileHash -LiteralPath $emptySource).Hash -ne $emptyHash) {
        throw 'Empty tag removal changed sibling order, original bytes, page appearance or marked-content ownership.'
    }
}
$bulkRoleSource = Join-Path $output 'replace-tag-roles-source.pdf'
$bulkRoleSave = Join-Path $output 'replace-tag-roles-cli.pdf'
$bulkRoleRejected = Join-Path $output 'replace-tag-roles-refused.pdf'
$bulkRoleHash = (Get-FileHash -LiteralPath $bulkRoleSource).Hash
$bulkRoleResult = Invoke-JsonCommand 0 @('replace-tag-roles', $bulkRoleSource, $bulkRoleSave, 'P', 'H2')
$bulkRoleDiff = Invoke-JsonCommand 1 @('diff', $bulkRoleSource, $bulkRoleSave, '--visual')
if ($bulkRoleResult.status -ne 'verified' -or !$bulkRoleDiff.visualEvaluated -or
    $bulkRoleDiff.changedPageRasters.Count -ne 0 -or $bulkRoleDiff.structuralChanges.Count -lt 2 -or
    (Get-FileHash -LiteralPath $bulkRoleSource).Hash -ne $bulkRoleHash) {
    throw 'Bulk role replacement changed the original or rendering, or missed a matching tag.'
}
$ErrorActionPreference = 'Continue'
try {
    & $exe replace-tag-roles (Join-Path $output 'replace-tag-roles-attributed.pdf') $bulkRoleRejected P H2 2>$null
    if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $bulkRoleRejected)) { throw 'Bulk role replacement partially published a refused edit.' }
} finally { $ErrorActionPreference = 'Stop' }
$attributeSource = Join-Path $output 'tag-attributes.pdf'
$attributeHash = (Get-FileHash -LiteralPath $attributeSource).Hash
$attributes = Invoke-JsonCommand 0 @('tag-attributes', $attributeSource, '7')
$incompleteAttributes = Invoke-JsonCommand 1 @('tag-attributes', (Join-Path $output 'tag-attributes-incomplete.pdf'), '7')
$namespacedRoles = Invoke-JsonCommand 0 @('tag-role-map', (Join-Path $output 'tag-role-map-namespaces.pdf'), '7')
$cyclicRoles = Invoke-JsonCommand 1 @('tag-role-map', (Join-Path $output 'tag-role-map-cycle.pdf'), '7')
if ($attributes.SchemaVersion -ne 1 -or $attributes.Attributes.Count -ne 4 -or
    $attributes.Attributes[2].ClassName -ne '/PrintClass' -or $attributes.Attributes[2].Revision -ne 2 -or
    $incompleteAttributes.Complete -or $incompleteAttributes.Attributes.Count -ne 1 -or
    $namespacedRoles.TerminalRole -ne 'Document' -or $namespacedRoles.Path[1].NamespaceObject -ne '42 0 R' -or
    $cyclicRoles.Complete -or $cyclicRoles.Issue -notmatch 'cycle' -or
    (Get-FileHash -LiteralPath $attributeSource).Hash -ne $attributeHash) {
    throw 'Tag inspector CLI omitted authored evidence, accepted a malformed map or modified its input.'
}
$tagFileSource = Join-Path $output 'tag-associated-files.pdf'
$fileSourceHash = (Get-FileHash -LiteralPath $tagFileSource).Hash
$tagFiles = Invoke-JsonCommand 0 @('tag-associated-files', $tagFileSource, '7')
$unassociatedTag = Invoke-JsonCommand 0 @('tag-associated-files', $tagFileSource, '8')
$incompleteFiles = Invoke-JsonCommand 1 @('tag-associated-files', (Join-Path $output 'tag-associated-files-incomplete.pdf'), '7')
if ($tagFiles.SchemaVersion -ne 1 -or $tagFiles.DeclaredCount -ne 2 -or
    $tagFiles.Files[0].Relationship -ne 'Data' -or $tagFiles.Files[0].Streams[0].MediaType -ne 'text/csv' -or
    $tagFiles.Files[1].Storage -ne 'external-reference' -or $unassociatedTag.DeclaredCount -ne 0 -or
    $incompleteFiles.Files[0].Specification -ne '99 0 R' -or $incompleteFiles.Complete -or
    (Get-FileHash -LiteralPath $tagFileSource).Hash -ne $fileSourceHash) {
    throw 'Associated-file inspection lost scoped metadata, incomplete evidence or source preservation.'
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
    foreach ($name in @('tag-reparent-edited', 'tag-empty-referenced', 'tag-empty-claims-content', 'tag-empty-with-id')) {
        & $exe remove-empty-tag (Join-Path $output "$name.pdf") $reparentRejected 24 2>$null
        if ($LASTEXITCODE -ne 2 -or (Test-Path -LiteralPath $reparentRejected)) { throw "Empty tag removal accepted $name." }
    }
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
    $policyReview.ProfileVersion -ne '2026.12' -or $policyReview.RuleSetVersion -ne '2' -or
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
$speech = Invoke-JsonCommand 0 @('speech-preview', $semanticSource, '1')
$wholeSpeech = Invoke-JsonCommand 0 @('speech-preview', (Join-Path $output 'auto-tag-verified.pdf'))
$limitedSpeech = Invoke-JsonCommand 1 @('speech-preview', (Join-Path $output 'limited-speech-preview.pdf'), '1')
if ($speech.Page -ne 1 -or $speech.Truncated -or $speech.Text -notmatch 'Sample display label' -or
    $speech.Text -match 'PRIVATE FIELD VALUE|pdf-h-' -or $null -ne $wholeSpeech.Page -or
    $wholeSpeech.Text -notmatch 'Right column line 1' -or !$limitedSpeech.Truncated -or $limitedSpeech.Text.Length -ne 23999) {
    throw 'CLI speech preview lost its scope, accessible labels or Unicode length limit.'
}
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
    & $exe speech-preview $linearized 2>$null
    if ($LASTEXITCODE -ne 2) { throw 'The speech preview accepted an untagged PDF.' }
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
