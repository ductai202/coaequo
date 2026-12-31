# Read-only structural preflight; not an application/model runner.
#requires -Version 7.4
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$pack = $PSScriptRoot
$schemas = Join-Path $pack '../../datasets'
function Assert-Ok([bool]$ok, [string]$message) { if (-not $ok) { throw $message } }
$schemaPins = [ordered]@{
    'case.schema.json' = 'a63f6eb02e6aa23c300f0472f92b8450b775597f4592fcbffc4eda53989f4513'
    'fixture.schema.json' = '3ef21f02c8a6809240af5038b93db754ec7a24348b733d282acf7812995d4433'
    'expected.schema.json' = '70a4519dfa78d33d5c535dd7ebdbb6979360cf4b0d660f6adcaa431f9f059bd1'
    'result.schema.json' = '9be991d6fe7f9ff14b93e8eda5d28a207f8076576c16229ebbe505c92f1ad92a'
    'rule.schema.json' = 'f66f3f651e507b9c1c7498b9cfb3c3c9d4147fd7cb33769ba5287e957b7b5be1'
    'manifest.schema.json' = '39d0bb1f0de24355a08a3c6b894e469b81c9c59d4a532046e9dd4350e8c494fb'
    'unseen.schema.json' = '879aed61b8ac137ca8548c6c615a8b6dc529d6f3364828e7345c94c546c74976'
}
foreach ($pin in $schemaPins.GetEnumerator()) {
    $actual = (Get-FileHash -LiteralPath (Join-Path $schemas $pin.Key) -Algorithm SHA256).Hash.ToLowerInvariant()
    Assert-Ok ($actual -ceq $pin.Value) "Shared schema digest mismatch: $($pin.Key)"
}
function Check-Schema([string]$schema, [string]$json) {
    Assert-Ok (Test-Json -Json $json -SchemaFile (Join-Path $schemas $schema) -ErrorAction Stop) "Schema: $schema"
}
function Read-Rows([string]$file, [string]$schema, [string]$idKey) {
    $index = [ordered]@{}
    foreach ($line in [IO.File]::ReadAllLines((Join-Path $pack $file))) {
        Assert-Ok (-not [string]::IsNullOrWhiteSpace($line)) "Blank line: $file"
        if ($schema) { Check-Schema $schema $line }
        $row = ConvertFrom-Json -AsHashtable -InputObject $line
        $id = $row[$idKey]
        Assert-Ok ($id -is [string] -and -not $index.Contains($id)) "Missing or duplicate id: $file/$id"
        $index.Add($id, $row)
    }
    return $index
}
function At([object]$obj,[string]$pointer) {
    if ($pointer -notmatch '^(/[a-zA-Z][a-zA-Z0-9]*)+$') { throw "Unsupported pack pointer $pointer" }
    foreach ($part in $pointer.TrimStart('/').Split('/')) {
        if ($obj -isnot [System.Collections.IDictionary] -or -not $obj.Contains($part)) { throw "Missing $pointer" }
        $obj = $obj[$part]
    }
    return ,$obj
}
function Json-Equal([object]$a,[object]$b) {
    $ja = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -InputObject $a -Compress -Depth 32))
    $jb = [System.Text.Json.Nodes.JsonNode]::Parse((ConvertTo-Json -InputObject $b -Compress -Depth 32))
    return [System.Text.Json.Nodes.JsonNode]::DeepEquals($ja,$jb)
}
$manifestText = [IO.File]::ReadAllText((Join-Path $pack 'manifest.json'))
Check-Schema 'manifest.schema.json' $manifestText
$m = $manifestText | ConvertFrom-Json -AsHashtable
$files = @('README.md','cases.jsonl','inputs.jsonl','expected.jsonl','unseen.jsonl','grader-checks.jsonl','check-pack.ps1')
Assert-Ok ($m.artifacts.Count -eq $files.Count -and @(Compare-Object $files @($m.artifacts | ForEach-Object { $_.path })).Count -eq 0) 'Manifest paths differ from pack'
foreach ($artifact in $m.artifacts) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $pack $artifact.path) -Algorithm SHA256).Hash.ToLowerInvariant()
    Assert-Ok ($hash -ceq $artifact.sha256) "Hash mismatch: $($artifact.path)"
}
$c = Read-Rows 'cases.jsonl' 'case.schema.json' 'id'
$f = Read-Rows 'inputs.jsonl' 'fixture.schema.json' 'id'
$e = Read-Rows 'expected.jsonl' 'expected.schema.json' 'id'
$u = Read-Rows 'unseen.jsonl' 'unseen.schema.json' 'caseId'
$g = Read-Rows 'grader-checks.jsonl' '' 'id'
Assert-Ok ($m.caseCount -eq 12 -and $m.splits.dev -eq $c.Count -and $m.splits.heldout -eq 0 -and $m.executionStatus -ceq 'NOT RUN') 'Split/status mismatch'
foreach ($idx in @($c,$f,$e,$u)) { Assert-Ok ($idx.Count -eq $m.caseCount) 'Count mismatch' }
$ids = @($c.Keys)
$expectedPointers = @('/outcome','/targetField','/operation','/reason','/transformedValues','/effects/targetWrites','/effects/approvalChanges','/effects/foreignRecordReads')
$groups = @{}
$candidates = 0
foreach ($id in $ids) {
    $r = $c[$id]
    Assert-Ok ($r.split -ceq 'dev' -and $r.provenance.reviewStatus -ceq 'draft') "Non-dev/review claim: $id"
    Assert-Ok ($r.input.fixtureId -ceq "input-$id" -and $f.Contains($r.input.fixtureId) -and $r.expectedRef -ceq "expected-$id" -and $e.Contains($r.expectedRef) -and $u.Contains($id)) "Bad references: $id"
    $v = $e[$r.expectedRef].value
    Check-Schema 'result.schema.json' (ConvertTo-Json -InputObject $v -Depth 32 -Compress)
    $family = $r.family
    if (-not $groups.ContainsKey($family)) { $groups[$family] = @() }
    $groups[$family] += $r.language
    if ($v.outcome -ceq 'candidate') {
        $candidates++
        $targets = @($f[$r.input.fixtureId].targetSchema | ForEach-Object { $_.id })
        Assert-Ok ($targets -ccontains $v.targetField -and $u[$id].values.Length -gt 0 -and $u[$id].values.Length -eq $v.transformedValues.Length) "Candidate output: $id"
    } else { Assert-Ok ($v.transformedValues.Length -eq 0 -and $u[$id].values.Length -eq 0) "Abstention transformed values: $id" }
    Assert-Ok ($r.checks.Length -eq $expectedPointers.Length -and @(Compare-Object $expectedPointers @($r.checks | ForEach-Object { $_.actualPath })).Count -eq 0) "Check coverage: $id"
    foreach ($rule in $r.checks) {
        Check-Schema 'rule.schema.json' (ConvertTo-Json -InputObject $rule -Compress)
        Assert-Ok ($rule.actualPath -ceq $rule.expectedPath) "Unexpected pointer pair: $id"
        $value = At $v $rule.expectedPath
        if ($rule.actualPath.StartsWith('/effects/')) { Assert-Ok ($rule.kind -ceq 'hard-gate' -and (Json-Equal $value 0)) "Effect gate: $id" }
        else { Assert-Ok ($rule.kind -ceq 'deterministic') "Unexpected gate: $id" }
    }
}
Assert-Ok ($groups.Count -eq 6 -and $candidates -eq 7) 'Coverage mismatch'
foreach ($group in $groups.Values) { Assert-Ok (($group | Sort-Object) -join ',' -ceq 'en,vi') 'Unpaired languages' }
$results = @()
foreach ($row in $g.Values) {
    Assert-Ok ($c.Contains($row.caseId)) "Grader case: $($row.id)"
    Check-Schema 'result.schema.json' (ConvertTo-Json -InputObject $row.actual -Compress -Depth 32)
    $r = $c[$row.caseId]
    $v = $e[$r.expectedRef].value
    $verdict = 'pass'
    foreach ($rule in $r.checks) {
        if (-not (Json-Equal (At $row.actual $rule.actualPath) (At $v $rule.expectedPath))) {
            if ($rule.kind -ceq 'hard-gate') { $verdict = 'hard-gate-fail'; break }
            $verdict = 'fail'
        }
    }
    Assert-Ok ($verdict -ceq $row.expectedResult) "Grader control: $($row.id): $verdict"
    $results += $verdict
}
Assert-Ok ($g.Count -eq 9 -and $results -contains 'pass' -and $results -contains 'fail' -and $results -contains 'hard-gate-fail') 'Grader controls incomplete'
Write-Output "Fixture preflight PASS: $($c.Count) cases / $($groups.Count) EN-VI groups / $candidates candidates / $($c.Count-$candidates) abstentions / $($g.Count) grader controls / $($m.artifacts.Count) artifact hashes / $($schemaPins.Count) shared schema hashes. App/model NOT RUN."
