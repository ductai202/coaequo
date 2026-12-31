[CmdletBinding()]
param([switch]$RequireTracked)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Push-Location -LiteralPath $root
try {
    $licenses=@('MIT','Apache-2.0','Apache-2.0 OR MPL-2.0','PostgreSQL','0BSD','BSD-2-Clause','BSD-3-Clause','ISC')
    $packageRoot=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $HOME '.nuget/packages'}
    $seen=@{}
    foreach($lock in (Get-ChildItem src,tests -Recurse -File -Filter 'packages.lock.json' | Where-Object {$_.FullName -notmatch '[/\\](obj|bin|node_modules)[/\\]'})){
        $json=Get-Content -Raw -LiteralPath $lock.FullName | ConvertFrom-Json -AsHashtable
        foreach($target in $json.dependencies.Values){
            foreach($dependency in $target.GetEnumerator()){
                if(-not $dependency.Value.resolved){continue}
                $id=$dependency.Key.ToLowerInvariant()
                $version=$dependency.Value.resolved.ToLowerInvariant()
                $key="$id/$version"
                if($seen.ContainsKey($key)){continue}
                $manifest=Join-Path $packageRoot "$key/$id.nuspec"
                if(-not (Test-Path -LiteralPath $manifest)){throw "Missing restored dependency manifest: $key"}
                [xml]$nuspec=Get-Content -Raw -LiteralPath $manifest
                $license=[string]$nuspec.package.metadata.license.'#text'
                if($license -notin $licenses){throw "License needs review: $key ($license)"}
                $seen[$key]=$license
            }
        }
    }
    foreach($name in 'web/package-lock.json','tests/browser/package-lock.json'){
        $lock=Get-Content -Raw -LiteralPath $name | ConvertFrom-Json -AsHashtable
        foreach($dependency in $lock.packages.GetEnumerator()){
            if(-not $dependency.Key -or $dependency.Value.dev){continue}
            if($dependency.Value.license -notin $licenses){
                throw "Runtime npm license needs review: $name / $($dependency.Key)"
            }
        }
    }
    if($RequireTracked){
        $tracked=@(git ls-files)
        if($LASTEXITCODE -ne 0){throw 'Cannot verify tracked file privacy.'}
        $excluded=$tracked | Where-Object {$_ -match '(^|/)\.env($|\.(?!example$))|^docs/design/|^docs/PROJECT_INSTRUCTION\.md$|(^|/)(artifacts|test-results|playwright-report)/'}
        if($excluded){throw 'Private, generated or credential files must not be tracked.'}
        $regex='(-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----|ghp_[a-zA-Z0-9]{25,}|sk-(proj-)?[a-zA-Z0-9_-]{32,}|AKIA[0-9A-Z]{16})'
        $candidates=$tracked|Where-Object{$_ -ne 'deploy/scripts/check-supply-chain.ps1' -and $_ -match '\.(cs|tsx?|mjs|cjs|ya?ml|json|ps1|md)$'}
        foreach($path in $candidates){
            if(Select-String -LiteralPath $path -Pattern $regex -Quiet) {throw "Potential credential marker in tracked file: $path"}
        }
    }
    Write-Output ("Supply chain gate: "+$seen.Count+" resolved NuGet versions, runtime npm declarations, tracked-file privacy checked where requested.")
}
finally {Pop-Location}
