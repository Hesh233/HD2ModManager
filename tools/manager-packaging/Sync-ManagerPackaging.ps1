[CmdletBinding()]
param([string]$InstallationRoot, [switch]$Apply, [switch]$IncludeStaticSupport, [string]$BackupRoot)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
function Get-LiteralSha256([string]$Path) {
    $stream = [IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') } finally { $sha.Dispose(); $stream.Dispose() }
}
function Get-BytesSha256([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-','') } finally { $sha.Dispose() }
}
function Assert-RealDirectoryPath([string]$Path) {
    $current = [IO.Path]::GetFullPath($Path)
    while (-not [string]::IsNullOrWhiteSpace($current)) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked/non-directory path refused: $current" }
        }
        $parent = [IO.Directory]::GetParent($current)
        $current = if ($null -eq $parent) { $null } else { $parent.FullName }
    }
}
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if ([string]::IsNullOrWhiteSpace($InstallationRoot)) { $InstallationRoot = Join-Path $repo 'managerLocalTest' }
$root = [IO.Path]::GetFullPath($InstallationRoot)
if (-not (Test-Path -LiteralPath (Join-Path $root 'HD2ModManager.dll') -PathType Leaf)) { throw 'Not a manager installation.' }
$target = [IO.Path]::GetFullPath((Join-Path $root '非运行文件\打包工具'))
$rootPrefix = $root.TrimEnd('\') + '\'
if (-not $target.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe target.' }
# Bind the packaging manifest to this installation, not a historical directory name or another backend's metadata.
$managerAssemblyVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $root 'HD2ModManager.dll')).Version
$managerVersion = '{0}.{1}.{2}' -f $managerAssemblyVersion.Major,$managerAssemblyVersion.Minor,$managerAssemblyVersion.Build
$buildInfoPath = Join-Path $root 'anim_batch_mod\build-info.json'
$buildInfo = Get-Content -LiteralPath $buildInfoPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($buildInfo.managerVersion -ne $managerVersion) { throw 'Installed GUI and build-info versions differ; preserve configuration and synchronize the program metadata first.' }
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'package-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$boundFields = @('managerVersion','skeletonRepairVersion','skeletonRepairPhysicsRuntimeVersion','skeletonRepairPhysicsCompatVersion','runtimeCompanionVersion','firstPersonSourceVersion','attachmentRepairPolicyVersion','attachmentRepairPolicyRevision','attachmentRepairPolicySha256','attachmentFixConfigSha256','physicsRuntimeVersion','physicsCompatVersion','directPhysicsRuntimeVersion','directPhysicsCompatVersion','physicsRouteVersion','physicsRoutingPolicy','physicsSourceFiles','physicsSinglePolicy','physicsSingleUpstreamRuntimeVersion','physicsLegacySkeletonRuntimeVersion','physicsRealFpsAccepted','physicsSingleNamespaceProfileResources','physicsConsumerDistinctResources','physicsConsumerCatalogSha256','physicsGameAcceptanceStatus','physicsSourceSelection','physicsPackageExportRevision','acceptedChefPhysicsCompanion','managedChefPhysicsCompanion')
foreach ($name in $boundFields) {
    $manifest.PSObject.Properties.Remove($name)
    $property = $buildInfo.PSObject.Properties[$name]
    if ($null -ne $property) { $manifest | Add-Member -NotePropertyName $name -NotePropertyValue $property.Value }
}
# Dedicated accepted Chef artifacts keep their own version identity; the generic Core metadata stays unchanged.
$acceptedArtifact = @($manifest.productionArtifacts)
if ($acceptedArtifact.Count -eq 1 -and $acceptedArtifact[0].kind -in @('accepted-r10-physics-runtime','accepted-r15-physics-runtime','accepted-r24-physics-runtime','managed-r27-physics-runtime')) {
    $manifest.physicsRuntimeVersion = $acceptedArtifact[0].runtimeVersion
    $manifest.physicsCompatVersion = $acceptedArtifact[0].compatVersion
    $manifest.physicsSourceSelection = $acceptedArtifact[0].kind
}
if ($acceptedArtifact.Count -eq 1 -and $acceptedArtifact[0].kind -eq 'accepted-r24-physics-runtime') {
    $artifact = $acceptedArtifact[0]
    if ($managerVersion -ne '1.5.17' -or $buildInfo.skeletonRepairVersion -ne '1.01' -or $manifest.selfUpdatesEnabled -ne $false -or
        $artifact.runtimeVersion -ne '2.3.22-release' -or $artifact.vrdVersion -ne '2.3.21-test.r18-config-split' -or
        $artifact.routerVersion -ne '1.7.4-release' -or $artifact.compatVersion -ne '1.3.13-test.r9-cohort' -or
        $artifact.modGuid -ne '22a21b12-5746-56e0-9e7b-970a1e48093e' -or
        $artifact.producer -ne 'User-accepted R24 Chef formal companion' -or
        $artifact.sha256 -ne '8071426573fc6bf3bf562ce274f595bef45503d97811f401915e3cf345328820' -or
        $artifact.path -ne '运行时配套/物理运行时.zip' -or $artifact.sourcePath -ne $artifact.path -or
        $artifact.formalReleasePath -ne '运行时配套/formal-physics-release.json' -or
        $artifact.releaseManifestPath -ne '运行时配套/r24-release-manifest.json') { throw 'R24 packaging identity/versions are stale; do not promote generic Core version semantics.' }
    $resolvedPaths = @{}
    foreach ($field in @('sourcePath','formalReleasePath','releaseManifestPath')) {
        $relative = [string]$artifact.$field
        if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[/\\])\.\.?([/\\]|$)') { throw "Unsafe R24 artifact path: $field" }
        $resolved = [IO.Path]::GetFullPath((Join-Path $root $relative))
        if (-not $resolved.StartsWith($rootPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw "R24 artifact outside installation: $field" }
        Assert-RealDirectoryPath (Split-Path -Parent $resolved)
        $info = Get-Item -LiteralPath $resolved
        if ($info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked R24 artifact refused: $field" }
        $resolvedPaths[$field] = $resolved
    }
    foreach ($field in @('formalReleasePath','releaseManifestPath')) {
        if ([string]$artifact.$field -notin @($manifest.full)) { throw "R24 acceptance metadata must be allowlisted in Full: $field" }
    }
    $r24Python = Join-Path $root 'anim_batch_mod/runtime/python.exe'
    Assert-RealDirectoryPath (Split-Path -Parent $r24Python)
    $pythonInfo = Get-Item -LiteralPath $r24Python
    if ($pythonInfo.PSIsContainer -or ($pythonInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid R24 verifier Python runtime.' }
    $gate = & $r24Python -B -X utf8 (Join-Path $PSScriptRoot 'verify_r24_artifact.py') --zip $resolvedPaths.sourcePath --release $resolvedPaths.formalReleasePath --manifest $resolvedPaths.releaseManifestPath --build-info $buildInfoPath
    if ($LASTEXITCODE -ne 0) { throw 'R24 acceptance/artifact/build-info gate failed before packaging-tool sync.' }
    $proof = ($gate -join [Environment]::NewLine) | ConvertFrom-Json
    # Pin actual, verified metadata bytes. Never copy or rewrite the release record/ZIP.
    $artifact.formalReleaseSha256 = (Get-LiteralSha256 $resolvedPaths.formalReleasePath).ToLowerInvariant()
    $artifact.releaseManifestSha256 = (Get-LiteralSha256 $resolvedPaths.releaseManifestPath).ToLowerInvariant()
    if ($proof.status -ne 'PASS' -or $proof.resources -ne 8 -or $proof.nestedEntries -ne 4 -or $proof.buildInfoAligned -ne $true -or
        $proof.sha256 -ne $artifact.sha256 -or (Get-LiteralSha256 $resolvedPaths.sourcePath) -ne $artifact.sha256 -or
        $proof.formalReleaseSha256 -ne $artifact.formalReleaseSha256 -or $proof.releaseManifestSha256 -ne $artifact.releaseManifestSha256) { throw 'R24 metadata/artifact changed while calculating packaging pins.' }
}
if ($acceptedArtifact.Count -eq 1 -and $acceptedArtifact[0].kind -eq 'managed-r27-physics-runtime') {
    $artifact = $acceptedArtifact[0]
    if ($artifact.sourcePath -ne '运行时配套/r27-noscan-runtime.zip' -or $artifact.releaseManifestPath -ne '运行时配套/r27-noscan-release.json' -or $artifact.releaseManifestPath -notin @($manifest.full)) {
        throw 'Wrong R27 artifact paths or release allowlist.'
    }
    $runtime = Join-Path $root 'anim_batch_mod/runtime/python.exe'
    $zip = Join-Path $root $artifact.sourcePath
    $release = Join-Path $root $artifact.releaseManifestPath
    foreach ($path in @($runtime,$zip,$release)) {
        Assert-RealDirectoryPath (Split-Path -Parent $path)
        $info = Get-Item -LiteralPath $path
        if ($info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid R27 artifact input.' }
    }
    $gate = & $runtime -B -X utf8 (Join-Path $PSScriptRoot 'verify_r27_artifact.py') --zip $zip --release $release --core (Join-Path $root 'HD2ModCore.dll')
    if ($LASTEXITCODE -ne 0) { throw 'R27 artifact/Core protocol gate failed before package-tool sync.' }
    $proof = ($gate -join [Environment]::NewLine) | ConvertFrom-Json
    if ($proof.status -ne 'PASS' -or $proof.zipSha256 -ne $artifact.sha256 -or $proof.releaseSha256 -ne $artifact.releaseManifestSha256 -or $proof.guid -ne $artifact.modGuid) {
        throw 'Wrong R27 release pins; refusing to sync packaging tools.'
    }
    if ($buildInfo.physicsSourceSelection -ne $artifact.kind -or $buildInfo.managedChefPhysicsCompanion.deploymentProtocol -ne $proof.deploymentProtocol -or
        $buildInfo.managedChefPhysicsCompanion.zipSha256 -ne $proof.zipSha256 -or $buildInfo.managedChefPhysicsCompanion.releaseSha256 -ne $proof.releaseSha256) {
        throw 'Installed build-info and the managed R27 formal companion are not synchronized.'
    }
    $manifest.physicsPackageExportRevision = '20261129-r27-managed-noscan'
}
$manifest.managerVersion = $managerVersion
$manifestBytes = (New-Object Text.UTF8Encoding($false)).GetBytes(($manifest | ConvertTo-Json -Depth 20 -Compress) + [Environment]::NewLine)
# Normal and test installations retain their different physics backends. Full packaging still validates Core/Python/policy/config hashes.
# Existing generation-chain descriptions are intentionally NOT overwritten during an ordinary launcher/tool sync.
$staticPayloads = if ($IncludeStaticSupport) { @('生成链版本.txt') } else { @() }
foreach ($name in $staticPayloads) { if ($name -notin @($manifest.full)) { throw "Static support payload is not in the Full manifest: $name" } }
$entries = @(foreach ($name in @('Package-Manager.ps1','package-manifest.json','verify_r15_artifact.py','verify_r24_artifact.py','verify_r27_artifact.py','verify_manager_package.py','README.md','项目许可证.txt','ManagerPackageSupport.dll','ManagerPackageSupport.deps.json','ManagerPackageSupport.runtimeconfig.json')) {
    $source = if ($name -like 'ManagerPackageSupport.*') { Join-Path $repo ('tools\ManagerPackageSupport\bin\Release\net10.0\' + $name) } else { Join-Path $PSScriptRoot $name }
    [pscustomobject]@{ Source=$source; Target=(Join-Path $target $name); GeneratedBytes=$(if ($name -eq 'package-manifest.json') { $manifestBytes } else { $null }) }
})
$entries += [pscustomobject]@{ Source=(Join-Path $PSScriptRoot 'Package-HD2ModManager.bat'); Target=(Join-Path $root 'Package-HD2ModManager.bat'); GeneratedBytes=$null }
$entries += @(foreach ($name in $staticPayloads) { [pscustomobject]@{ Source=(Join-Path $PSScriptRoot $name); Target=(Join-Path $root $name); GeneratedBytes=$null } })
$plans = @(foreach ($entry in $entries) {
    if (-not (Test-Path -LiteralPath $entry.Source -PathType Leaf)) { throw "Missing packaging/static support source: $($entry.Source). Build the support helper if needed." }
    $sourceInfo = Get-Item -LiteralPath $entry.Source
    if ($sourceInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked support source refused: $($entry.Source)" }
    $dest = [IO.Path]::GetFullPath($entry.Target)
    if (-not $dest.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe support destination.' }
    $hash = if ($null -ne $entry.GeneratedBytes) { Get-BytesSha256 $entry.GeneratedBytes } else { Get-LiteralSha256 $entry.Source }
    $action = 'Copy'
    if ((Test-Path -LiteralPath $dest -PathType Leaf) -and (Get-LiteralSha256 $dest) -eq $hash) { $action = 'Unchanged' }
    [pscustomobject]@{ Source=$entry.Source; Target=$dest; Hash=$hash; Action=$action; GeneratedBytes=$entry.GeneratedBytes }
})
$backupDirectory = if ([string]::IsNullOrWhiteSpace($BackupRoot)) { Join-Path $target '验证记录' } else { [IO.Path]::GetFullPath($BackupRoot) }
if ($Apply) {
    if (-not (Test-Path -LiteralPath $target -PathType Container)) { throw 'The fixed packaging directory must already exist.' }
    foreach ($plan in $plans) {
        Assert-RealDirectoryPath (Split-Path -Parent $plan.Target)
        if (Test-Path -LiteralPath $plan.Target) {
            $existing = Get-Item -LiteralPath $plan.Target
            if ($existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid target file.' }
            if ($plan.Action -eq 'Copy') {
                if (-not (Test-Path -LiteralPath $backupDirectory -PathType Container)) { throw 'Existing verification directory required for backups; optionally pass -BackupRoot.' }
                Assert-RealDirectoryPath $backupDirectory
            }
        }
    }
    foreach ($plan in $plans) {
        if (Test-Path -LiteralPath $plan.Target) {
            $oldHash = Get-LiteralSha256 $plan.Target
            if ($oldHash -eq $plan.Hash) { continue }
            $backup = Join-Path $backupDirectory ((Split-Path -Leaf $plan.Target) + '.before-' + $oldHash.Substring(0,16))
            if (-not (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $plan.Target -Destination $backup }
            if ((Get-LiteralSha256 $backup) -ne $oldHash) { throw 'Packaging backup mismatch.' }
        }
        if ($null -ne $plan.GeneratedBytes) { [IO.File]::WriteAllBytes($plan.Target,[byte[]]$plan.GeneratedBytes) }
        else { Copy-Item -LiteralPath $plan.Source -Destination $plan.Target -Force }
        if ((Get-LiteralSha256 $plan.Target) -ne $plan.Hash) { throw 'Packaging support copy mismatch.' }
    }
}
Write-Output ($plans | Select-Object Source,Target,Hash,Action | ConvertTo-Json -Depth 4)
Write-Output "Packaging launcher/tool sync: Apply=$Apply; GUI=$managerVersion; IncludeStaticSupport=$IncludeStaticSupport. No Core/GUI/config/library/game writes."
