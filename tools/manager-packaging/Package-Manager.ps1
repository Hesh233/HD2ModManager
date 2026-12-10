[CmdletBinding()]
param(
    [ValidateSet('Full','Startup')][string]$Mode = 'Full',
    [switch]$CheckOnly,
    [string]$InstallationRoot,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
function Get-LiteralSha256([string]$Path) {
    $stream = [IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose(); $stream.Dispose() }
}
if ([string]::IsNullOrWhiteSpace($InstallationRoot)) {
    $InstallationRoot = if ([string]::IsNullOrWhiteSpace($env:HD2_PACKAGE_INSTALLATION_ROOT)) { Join-Path $PSScriptRoot '..\..' } else { $env:HD2_PACKAGE_INSTALLATION_ROOT }
}
$root = [IO.Path]::GetFullPath($InstallationRoot)
if (-not (Test-Path -LiteralPath (Join-Path $root 'HD2ModManager.dll') -PathType Leaf)) { throw 'Invalid installation. Pass -InstallationRoot with the manager directory.' }
$rootPrefix = $root.TrimEnd('\') + '\'
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'package-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.schema -ne 2) { throw 'Unsupported manifest schema.' }
# The launcher directory name is historical; bind both Full and Startup to the actual GUI assembly.
$managerAssemblyVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $root 'HD2ModManager.dll')).Version
$managerVersion = '{0}.{1}.{2}' -f $managerAssemblyVersion.Major,$managerAssemblyVersion.Minor,$managerAssemblyVersion.Build
if ($manifest.managerVersion -ne $managerVersion) {
    throw ("Packaging manifest versions are stale: manifest={0}, installed GUI={1}. Synchronize Package-HD2ModManager.bat and its packaging tools with Sync-ManagerPackaging.ps1; do not disable the version/hash gates." -f $manifest.managerVersion,$managerVersion)
}
if ($manifest.buildFlavor -ne 'skeleton-test' -or $manifest.selfUpdatesEnabled -ne $false) { throw 'Missing skeleton-test build policy in packaging manifest.' }
Write-Host ("GUI version: {0}; skeleton-test; program self-updates disabled." -f $managerVersion)
$relativeFiles = if ($Mode -eq 'Full') { @($manifest.full) } else { @($manifest.startup) }
if ($relativeFiles.Count -eq 0) { throw 'Empty package manifest.' }
$seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$sources = @(foreach ($relative in $relativeFiles) {
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[/\\])\.\.?([/\\]|$)') { throw "Unsafe relative path: $relative" }
    $source = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (-not $source.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Unsafe path: $relative" }
    if ($relative -match '(^|[/\\])(__pycache__|test-library|logs|cache|测试包|测试与诊断脚本)([/\\]|$)' -or $relative -match '\.(bak|pdb)$') { throw "Forbidden payload: $relative" }
    if (-not $seen.Add($relative.Replace('\','/'))) { throw "Duplicate entry: $relative" }
    $info = Get-Item -LiteralPath $source
    if ($info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Not a regular file: $relative" }
    # Reject junctions in parent components, too.
    $parent = $info.Directory
    while ($parent.FullName.Length -gt $root.Length) {
        if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked directory: $relative" }
        $parent = $parent.Parent
    }
    [pscustomobject]@{ Relative = $relative.Replace('\','/'); Path = $source; Size = $info.Length; ModifiedTicks = $info.LastWriteTimeUtc.Ticks; Hash = $null }
})
# Fail closed if an updated build adds a managed/native dependency to its deps.json.
$stems = if ($Mode -eq 'Full') { @('HD2ModManager','hd2mod') } else { @('HD2ModManager') }
foreach ($stem in $stems) {
    $deps = Get-Content -LiteralPath (Join-Path $root ($stem+'.deps.json')) -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($target in $deps.targets.PSObject.Properties) {
        foreach ($library in $target.Value.PSObject.Properties) {
            foreach ($asset in $library.Value.runtime.PSObject.Properties) {
                $required = [IO.Path]::GetFileName($asset.Name)
                if (-not $seen.Contains($required)) { throw "Manifest is outdated: dependency $required must be allowlisted." }
            }
            foreach ($asset in $library.Value.runtimeTargets.PSObject.Properties) {
                if ($asset.Value.rid -eq 'win-x64' -and -not $seen.Contains($asset.Name.Replace('\','/'))) { throw "Manifest is outdated: native dependency $($asset.Name) must be allowlisted." }
            }
        }
    }
}
if ($Mode -eq 'Full') {
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root 'anim_batch_mod') -File -Filter '*.py') {
        if ($file.Name -notmatch '^(test_|diag_)' -and $file.Name -notin @('gui.py','remove_state_machine.py') -and -not $seen.Contains('anim_batch_mod/'+$file.Name)) {
            throw "Manifest is outdated: new Python module $($file.Name) requires dependency analysis."
        }
    }
}
$licensePath = Join-Path $PSScriptRoot '项目许可证.txt'
if (-not (Test-Path -LiteralPath $licensePath -PathType Leaf)) { throw 'Project license is missing.' }
# Full packages must carry the independently deployable production physics ZIP.
# Never select a candidate/test ZIP by name, date or highest version.
$artifacts = @()
$b3Capabilities = $null
$helper = Join-Path $PSScriptRoot 'ManagerPackageSupport.dll'
$helperFiles = @('ManagerPackageSupport.dll','ManagerPackageSupport.deps.json','ManagerPackageSupport.runtimeconfig.json')
if ($Mode -eq 'Full') {
    $artifacts = @($manifest.productionArtifacts)
    if ($artifacts.Count -ne 1 -or $artifacts[0].kind -notin @('physics-runtime','accepted-r10-physics-runtime','accepted-r15-physics-runtime','accepted-r24-physics-runtime','managed-r27-physics-runtime') -or $artifacts[0].path -ne '运行时配套/物理运行时.zip' -or $artifacts[0].addonId -ne 'mods/hd2modmanager/physbone' -or ($artifacts[0].kind -notin @('accepted-r15-physics-runtime','accepted-r24-physics-runtime','managed-r27-physics-runtime') -and $artifacts[0].modGuid -ne '7c1e2b90-5f3a-4d68-9a11-2b7c4e5f6a01')) { throw 'Full manifest must contain exactly one production physics artifact definition.' }
    if (-not $seen.Add($artifacts[0].path)) { throw 'Duplicate production artifact path.' }
    $installedBuild = Get-Content -LiteralPath (Join-Path $root 'anim_batch_mod/build-info.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($installedBuild.physicsSourceSelection -eq 'managed-r27-physics-runtime' -and $artifacts[0].kind -ne $installedBuild.physicsSourceSelection) {
        throw 'Stale Full packaging manifest: this installation requires the managed R27 companion.'
    }
    if ($artifacts[0].kind -eq 'managed-r27-physics-runtime') {
        $artifact = $artifacts[0]
        if ($artifact.runtimeVersion -ne '2.3.27-release.noscan.1' -or $manifest.physicsRuntimeVersion -ne $artifact.runtimeVersion -or
            $artifact.sourcePath -ne '运行时配套/r27-noscan-runtime.zip' -or $artifact.releaseManifestPath -ne '运行时配套/r27-noscan-release.json' -or
            -not $seen.Contains($artifact.releaseManifestPath)) { throw 'Wrong R27 deployment artifact identity or release allowlist.' }
        foreach ($field in @('sourcePath','releaseManifestPath')) {
            $resolved = [IO.Path]::GetFullPath((Join-Path $root ([string]$artifact.$field)))
            if (-not $resolved.StartsWith($rootPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw "R27 artifact outside installation: $field" }
            $info = Get-Item -LiteralPath $resolved
            if ($info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked R27 artifact refused: $field" }
            $parent = $info.Directory
            while ($parent.FullName.Length -gt $root.Length) {
                if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked R27 artifact directory: $field" }
                $parent = $parent.Parent
            }
            $artifact | Add-Member -NotePropertyName ($field+'Resolved') -NotePropertyValue $resolved -Force
        }
        $gate = & (Join-Path $root 'anim_batch_mod/runtime/python.exe') -B -X utf8 (Join-Path $PSScriptRoot 'verify_r27_artifact.py') --zip $artifact.sourcePathResolved --release $artifact.releaseManifestPathResolved --core (Join-Path $root 'HD2ModCore.dll')
        if ($LASTEXITCODE -ne 0) { throw 'Managed R27 artifact/Core protocol gate failed.' }
        $r27Proof = ($gate -join [Environment]::NewLine) | ConvertFrom-Json
        if ($r27Proof.status -ne 'PASS' -or $r27Proof.zipSha256 -ne $artifact.sha256 -or
            $r27Proof.releaseSha256 -ne $artifact.releaseManifestSha256 -or $r27Proof.guid -ne $artifact.modGuid) {
            throw 'R27 formal artifact and release pins do not match.'
        }
        if ($installedBuild.physicsSourceSelection -ne $artifact.kind -or $installedBuild.managedChefPhysicsCompanion.deploymentProtocol -ne $r27Proof.deploymentProtocol -or
            $installedBuild.managedChefPhysicsCompanion.zipSha256 -ne $r27Proof.zipSha256 -or $installedBuild.managedChefPhysicsCompanion.releaseSha256 -ne $r27Proof.releaseSha256) {
            throw 'R27 build-info protocol or release pins do not match.'
        }
        Write-Host ('Managed R27 Chef companion: '+$artifact.runtimeVersion+'; SHA256 '+$r27Proof.zipSha256)
    } elseif ($artifacts[0].kind -eq 'accepted-r24-physics-runtime') {
        $artifact = $artifacts[0]
        if ($managerVersion -ne '1.5.17' -or $manifest.skeletonRepairVersion -ne '1.01' -or
            $manifest.physicsRuntimeVersion -ne $artifact.runtimeVersion -or $manifest.physicsCompatVersion -ne $artifact.compatVersion -or
            $artifact.runtimeVersion -ne '2.3.22-release' -or $artifact.vrdVersion -ne '2.3.21-test.r18-config-split' -or
            $artifact.routerVersion -ne '1.7.4-release' -or $artifact.compatVersion -ne '1.3.13-test.r9-cohort' -or
            $artifact.modGuid -ne '22a21b12-5746-56e0-9e7b-970a1e48093e' -or
            $artifact.producer -ne 'User-accepted R24 Chef formal companion' -or
            $artifact.sha256 -ne '8071426573fc6bf3bf562ce274f595bef45503d97811f401915e3cf345328820' -or
            $artifact.sourcePath -ne '运行时配套/物理运行时.zip' -or
            $artifact.formalReleasePath -ne '运行时配套/formal-physics-release.json' -or
            $artifact.releaseManifestPath -ne '运行时配套/r24-release-manifest.json') {
            throw 'R24 accepted companion identity/versions are stale; generic Core semantics must not be promoted.'
        }
        foreach ($field in @('sourcePath','formalReleasePath','releaseManifestPath')) {
            $relative = [string]$artifact.$field
            if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[/\\])\.\.?([/\\]|$)') { throw "Unsafe R24 artifact path: $field" }
            $resolved = [IO.Path]::GetFullPath((Join-Path $root $relative))
            if (-not $resolved.StartsWith($rootPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw "R24 artifact outside installation: $field" }
            $info = Get-Item -LiteralPath $resolved
            if ($info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked R24 artifact refused: $field" }
            $parent = $info.Directory
            while ($parent.FullName.Length -gt $root.Length) {
                if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked R24 artifact directory: $field" }
                $parent = $parent.Parent
            }
            $artifact | Add-Member -NotePropertyName ($field+'Resolved') -NotePropertyValue $resolved -Force
        }
        foreach ($field in @('formalReleasePath','releaseManifestPath')) {
            if (-not $seen.Contains([string]$artifact.$field)) { throw "R24 acceptance metadata must be allowlisted in Full: $field" }
        }
        if ((Get-LiteralSha256 $artifact.sourcePathResolved) -ne $artifact.sha256 -or
            (Get-LiteralSha256 $artifact.formalReleasePathResolved) -ne $artifact.formalReleaseSha256 -or
            (Get-LiteralSha256 $artifact.releaseManifestPathResolved) -ne $artifact.releaseManifestSha256) { throw 'R24 formal artifact SHA mismatch; resynchronize correct metadata to pin its actual hashes.' }
        $r24Release = Get-Content -LiteralPath $artifact.formalReleasePathResolved -Raw -Encoding UTF8 | ConvertFrom-Json
        $r24Python = Join-Path $root 'anim_batch_mod/runtime/python.exe'
        $r24Gate = & $r24Python -B -X utf8 (Join-Path $PSScriptRoot 'verify_r24_artifact.py') --zip $artifact.sourcePathResolved --release $artifact.formalReleasePathResolved --manifest $artifact.releaseManifestPathResolved --build-info (Join-Path $root 'anim_batch_mod/build-info.json')
        if ($LASTEXITCODE -ne 0) { throw 'R24 exact accepted Lua/config/CRC/TOC artifact gate failed.' }
        $r24Proof = ($r24Gate -join [Environment]::NewLine) | ConvertFrom-Json
        if ($r24Proof.status -ne 'PASS' -or $r24Proof.resources -ne 8 -or $r24Proof.nestedEntries -ne 4 -or
            $r24Proof.sha256 -ne $artifact.sha256 -or $r24Proof.nodeGuid -ne $artifact.modGuid -or
            $r24Proof.formalReleaseSha256 -ne $artifact.formalReleaseSha256 -or
            $r24Proof.releaseManifestSha256 -ne $artifact.releaseManifestSha256 -or $r24Proof.buildInfoAligned -ne $true) { throw 'R24 artifact gate returned incomplete proof.' }
        Write-Host ('User-accepted R24 Chef companion: '+$artifact.runtimeVersion+'; 8 exact archived resources; SHA256 '+$artifact.sha256)
    } elseif ($artifacts[0].kind -eq 'accepted-r15-physics-runtime') {
        $artifact = $artifacts[0]
        if ($manifest.physicsRuntimeVersion -ne $artifact.runtimeVersion -or $manifest.physicsCompatVersion -ne $artifact.compatVersion -or
            $artifact.runtimeVersion -ne '2.3.21-test.r15-r2-demand-bind' -or $artifact.vrdVersion -ne '2.3.21-test.r15-r2-vrd-control' -or
            $artifact.routerVersion -ne '1.7.1-test.r15-r2-torso-armory-sync' -or $artifact.compatVersion -ne '1.3.13-test.r9-cohort') {
            throw 'R15 accepted companion versions are stale.'
        }
        foreach ($field in @('sourcePath','formalReleasePath','releaseManifestPath')) {
            $relative = [string]$artifact.$field
            if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[/\\])\.\.?([/\\]|$)') { throw "Unsafe R15 artifact path: $field" }
            $resolved = [IO.Path]::GetFullPath((Join-Path $root $relative))
            if (-not $resolved.StartsWith($rootPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw "R15 artifact outside installation: $field" }
            $info = Get-Item -LiteralPath $resolved
            if ($info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked R15 artifact refused: $field" }
            $parent = $info.Directory
            while ($parent.FullName.Length -gt $root.Length) {
                if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked R15 artifact directory: $field" }
                $parent = $parent.Parent
            }
            $artifact | Add-Member -NotePropertyName ($field+'Resolved') -NotePropertyValue $resolved -Force
        }
        if ((Get-LiteralSha256 $artifact.sourcePathResolved) -ne $artifact.sha256 -or
            (Get-LiteralSha256 $artifact.formalReleasePathResolved) -ne $artifact.formalReleaseSha256 -or
            (Get-LiteralSha256 $artifact.releaseManifestPathResolved) -ne $artifact.releaseManifestSha256) { throw 'R15 formal artifact SHA mismatch.' }
        $r15Release = Get-Content -LiteralPath $artifact.formalReleasePathResolved -Raw -Encoding UTF8 | ConvertFrom-Json
        $r15Manifest = Get-Content -LiteralPath $artifact.releaseManifestPathResolved -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($r15Release.status -ne 'USER_ACCEPTED_R15_CHEF' -or $r15Manifest.status -ne 'USER_ACCEPTED_R15_CHEF' -or
            $r15Release.nodeGuid -ne $artifact.modGuid -or $r15Manifest.formalReleaseSha256 -ne $artifact.formalReleaseSha256) { throw 'R15 user acceptance/provenance mismatch.' }
        $r15Python = Join-Path $root 'anim_batch_mod/runtime/python.exe'
        $r15Gate = & $r15Python -B -X utf8 (Join-Path $PSScriptRoot 'verify_r15_artifact.py') --zip $artifact.sourcePathResolved --release $artifact.formalReleasePathResolved --manifest $artifact.releaseManifestPathResolved
        if ($LASTEXITCODE -ne 0) { throw 'R15 exact Lua/profile/TOC artifact gate failed.' }
        $r15Proof = ($r15Gate -join [Environment]::NewLine) | ConvertFrom-Json
        if ($r15Proof.status -ne 'PASS' -or $r15Proof.resources -ne 3 -or $r15Proof.sha256 -ne $artifact.sha256) { throw 'R15 artifact gate returned incomplete proof.' }
        Write-Host ('User-accepted R15-R2 Chef companion: '+$artifact.runtimeVersion+'; 3 exact resources; SHA256 '+$artifact.sha256)
    } elseif ($artifacts[0].kind -eq 'accepted-r10-physics-runtime') {
        $artifact = $artifacts[0]
        $artifactRuntimeBase = ([string]$artifact.runtimeVersion -split '[-+]',2)[0]
        $artifactCompatBase = ([string]$artifact.compatVersion -split '[-+]',2)[0]
        if ($artifact.runtimeVersion -ne $manifest.physicsRuntimeVersion -or
            $artifact.compatVersion -ne $manifest.physicsCompatVersion -or
            ([string]$manifest.skeletonRepairPhysicsRuntimeVersion -split '[-+]',2)[0] -ne $artifactRuntimeBase -or
            ([string]$manifest.skeletonRepairPhysicsCompatVersion -split '[-+]',2)[0] -ne $artifactCompatBase -or
            ([string]$installedBuild.skeletonRepairPhysicsRuntimeVersion -split '[-+]',2)[0] -ne $artifactRuntimeBase -or
            ([string]$installedBuild.skeletonRepairPhysicsCompatVersion -split '[-+]',2)[0] -ne $artifactCompatBase -or
            $artifact.runtimeVersion -ne '2.3.21-test.r10-route-rollback' -or
            $artifact.compatVersion -ne '1.3.13-test.r9-cohort') {
            throw 'Accepted R10 companion versions do not match the pinned release and skeleton-repair base-version binding.'
        }
        $repositoryRoot = [IO.Path]::GetFullPath((Join-Path $root '..\..\..'))
        $repositoryPrefix = $repositoryRoot.TrimEnd('\') + '\'
        foreach ($field in @('sourcePath','formalReleasePath','releaseManifestPath')) {
            $relative = [string]$artifact.$field
            if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative)) { throw "R10 artifact path must be relative: $field" }
            $resolved = [IO.Path]::GetFullPath((Join-Path $root $relative))
            if (-not $resolved.StartsWith($repositoryPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw "R10 artifact path escapes the manager repository: $field" }
            $info = Get-Item -LiteralPath $resolved
            if ($info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Invalid R10 artifact input: $field" }
            $parent = $info.Directory
            while ($parent.FullName.Length -gt $repositoryRoot.Length) {
                if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked R10 artifact directory: $field" }
                $parent = $parent.Parent
            }
            $artifact | Add-Member -NotePropertyName ($field + 'Resolved') -NotePropertyValue $resolved -Force
        }
        $formalRelease = Get-Content -LiteralPath $artifact.formalReleasePathResolved -Raw -Encoding UTF8 | ConvertFrom-Json
        $releaseManifest = Get-Content -LiteralPath $artifact.releaseManifestPathResolved -Raw -Encoding UTF8 | ConvertFrom-Json
        if ((Get-LiteralSha256 $artifact.formalReleasePathResolved) -ne $artifact.formalReleaseSha256 -or
            (Get-LiteralSha256 $artifact.releaseManifestPathResolved) -ne $artifact.releaseManifestSha256 -or
            $formalRelease.status -ne 'USER_ACCEPTED_SKELETON_VRD_PHYSICS_SYNC_WITH_OPEN_TODOS' -or
            $formalRelease.physicsVersion -ne $artifact.runtimeVersion -or
            $formalRelease.compatVersion -ne $artifact.compatVersion -or
            $releaseManifest.status -ne 'USER_ACCEPTED_SKELETON_VRD_PHYSICS_SYNC_WITH_OPEN_TODOS' -or
            $releaseManifest.physicsVersion -ne $artifact.runtimeVersion -or
            $releaseManifest.compatVersion -ne $artifact.compatVersion -or
            $releaseManifest.formalReleaseSha256 -ne $artifact.formalReleaseSha256) {
            throw 'R10 acceptance/release manifests do not match the pinned formal companion.'
        }
        $releaseZip = @($formalRelease.packages | Where-Object { $_.sha256 -eq $artifact.sha256 -and [IO.Path]::GetFullPath($_.path) -eq $artifact.sourcePathResolved })
        if ($releaseZip.Count -ne 1 -or (Get-LiteralSha256 $artifact.sourcePathResolved) -ne $artifact.sha256) {
            throw 'Pinned R10 formal ZIP does not match its accepted release record.'
        }
        Write-Host ("Accepted R10 physics companion: {0} / {1}; SHA256 {2}" -f $artifact.runtimeVersion,$artifact.compatVersion,$artifact.sha256)
    } else {
        foreach ($file in $helperFiles) {
            $helperInfo = Get-Item -LiteralPath (Join-Path $PSScriptRoot $file)
            if ($helperInfo.PSIsContainer -or ($helperInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Invalid packaging helper: $file" }
        }
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet is required to export installed production physics.' }
        $physicsJson = & dotnet $helper physics-check $root
        if ($LASTEXITCODE -ne 0) { throw 'Installed production physics validation failed.' }
        $physics = $physicsJson | ConvertFrom-Json
        if ($physics.runtimeVersion -ne $manifest.physicsRuntimeVersion -or $physics.compatVersion -ne $manifest.physicsCompatVersion) {
            throw 'Installed physics version differs from packaging metadata; synchronize the exact Core/manifest pair.'
        }
        Write-Host ($physicsJson -join [Environment]::NewLine)
        if ($installedBuild.skeletonRepairPhysicsRuntimeVersion -and
            ($physics.runtimeVersion -ne $installedBuild.skeletonRepairPhysicsRuntimeVersion -or
             $physics.compatVersion -ne $installedBuild.skeletonRepairPhysicsCompatVersion)) {
            throw 'Skeleton repair build requires its explicit physics source binding; legacy/default physics cannot be relabeled as repair 1.01.'
        }
    }
    if ($manifest.skeletonRepairVersion -and $installedBuild.skeletonRepairVersion -ne $manifest.skeletonRepairVersion) {
        throw 'Skeleton repair version differs from packaging metadata.'
    }
    if ($seen.Contains('anim_batch_mod/runtime_companions.py')) {
        # 2026-11-26：双骨架 / B3 配套包（NativeRuntimeCompanionPackageExport）已删除，
        # ManagerPackageSupport 的 companion-check 随之移除。仍要保证打包清单里的运行时版本
        # 与随包 Python 侧修复策略一致，这里直接读策略文件校验。
        $policyPath = Join-Path $root 'anim_batch_mod/attachment_repair_policy.json'
        if (-not (Test-Path -LiteralPath $policyPath)) { throw 'Bundled attachment repair policy is missing.' }
        $policyVersion = (Get-Content -LiteralPath $policyPath -Raw -Encoding UTF8 | ConvertFrom-Json).version
        if ($manifest.runtimeCompanionVersion -ne $policyVersion -or $manifest.attachmentRepairPolicyVersion -ne $policyVersion) { throw 'Packaging manifest runtime/profile versions are stale.' }
        Write-Host ("Bundled repair profile {0}; skeleton/config hashes validated." -f $policyVersion)
    }
}
$totalBytes = ($sources | Measure-Object Size -Sum).Sum
Write-Host ("Mode: {0}; payload: {1} files, {2:N2} MiB; ZIP: {3} entries ({4} generated physics ZIP)" -f $Mode,$sources.Count,($totalBytes/1MB),($sources.Count+3+$artifacts.Count),$artifacts.Count)
Write-Host 'Requires Windows x64 + .NET 10 Desktop Runtime + Microsoft VC++ v14 x64 Redistributable. No personal library, paths, indexes or caches are included.'
if ($Mode -eq 'Startup') { Write-Warning 'STARTUP ONLY: CLI, VPK conversion, native/single skeleton animations, metadata and Chinese resources are NOT included.' }
if ($CheckOnly) { Write-Host 'All allowlisted source files and production artifact inputs validated. No ZIP has been written.'; return }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$outDir = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { [IO.Path]::GetFullPath((Join-Path $root '非运行文件\打包输出')) } else { [IO.Path]::GetFullPath($OutputDirectory) }
# Explicit output directories let verification keep generated ZIPs outside the user's installation.
# Validate every existing ancestor before creating anything, including when the caller selects another directory.
$ancestorPath = $outDir
while (-not [string]::IsNullOrWhiteSpace($ancestorPath)) {
    if (Test-Path -LiteralPath $ancestorPath) {
        $ancestor = Get-Item -LiteralPath $ancestorPath -Force
        if (-not $ancestor.PSIsContainer -or ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Output path must contain only real directories.' }
    }
    $parent = [IO.Directory]::GetParent($ancestorPath)
    $ancestorPath = if ($null -eq $parent) { $null } else { $parent.FullName }
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$repairVersion = [string]$manifest.skeletonRepairVersion
$repairDisplay = if ($repairVersion) { '骨架修复' + $repairVersion } else { '基于' + $managerVersion + ' 骨架测试' }
$time = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'China Standard Time').ToString('yyyyMMdd-HHmmss')
$name = 'HD2ModManager-' + $managerVersion + '-skeleton-test-' + $(if ($repairVersion) { $repairVersion + '-' } else { '' }) + 'win-x64-' + $Mode.ToLowerInvariant() + '-' + $time + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$zipPath = Join-Path $outDir ($name + '.zip')
$partial = $zipPath + '.partial'
$folder = 'HD2ModManager/'
$artifactRecords = @()
$artifactWork = $null
if ($Mode -eq 'Full') {
    if ($artifacts[0].kind -eq 'managed-r27-physics-runtime') {
        $physicsZip = $artifacts[0].sourcePathResolved
        $proof = $r27Proof
    } elseif ($artifacts[0].kind -eq 'accepted-r24-physics-runtime') {
        $physicsZip = $artifacts[0].sourcePathResolved
        $proof = [pscustomobject]@{
            kind = $artifacts[0].kind
            owner = $artifacts[0].addonId
            guid = $artifacts[0].modGuid
            runtimeVersion = $artifacts[0].runtimeVersion
            vrdVersion = $artifacts[0].vrdVersion
            routerVersion = $artifacts[0].routerVersion
            compatVersion = $artifacts[0].compatVersion
            zipSha256 = $artifacts[0].sha256
            acceptedFormalReleaseSha256 = $artifacts[0].formalReleaseSha256
            releaseManifestSha256 = $artifacts[0].releaseManifestSha256
            patchSha256 = $r24Release.patchSha256
            sourceArchiveSha256 = $r24Release.sourceArchiveSha256
            resourceCount = 8
            addons = $r24Release.addons
            configResources = $r24Release.configResources
            acceptedLuaBytesPreserved = $true
            archivedConfigBytesPreserved = $true
            producer = 'User-accepted R24 Chef formal companion'
        }
    } elseif ($artifacts[0].kind -eq 'accepted-r15-physics-runtime') {
        $physicsZip = $artifacts[0].sourcePathResolved
        $proof = [pscustomobject]@{
            owner = $artifacts[0].addonId
            guid = $artifacts[0].modGuid
            runtimeVersion = $artifacts[0].runtimeVersion
            vrdVersion = $artifacts[0].vrdVersion
            routerVersion = $artifacts[0].routerVersion
            compatVersion = $artifacts[0].compatVersion
            zipSha256 = $artifacts[0].sha256
            acceptedFormalReleaseSha256 = $artifacts[0].formalReleaseSha256
            releaseManifestSha256 = $artifacts[0].releaseManifestSha256
            nodes = $r15Release.nodes
            models = $r15Release.modelContracts
            producer = 'User-accepted R15-R2 Chef formal companion; exact accepted Lua payloads'
        }
    } elseif ($artifacts[0].kind -eq 'accepted-r10-physics-runtime') {
        $physicsZip = $artifacts[0].sourcePathResolved
        $proof = [pscustomobject]@{
            owner = $artifacts[0].addonId
            guid = $artifacts[0].modGuid
            runtimeVersion = $artifacts[0].runtimeVersion
            compatVersion = $artifacts[0].compatVersion
            zipSha256 = $artifacts[0].sha256
            acceptedFormalReleaseSha256 = $artifacts[0].formalReleaseSha256
            releaseManifestSha256 = $artifacts[0].releaseManifestSha256
            producer = 'User-accepted R10 formal companion; byte-identical source ZIP'
        }
    } else {
        $artifactWork = Join-Path $outDir ('.physics-' + [Guid]::NewGuid().ToString('N'))
        & dotnet $helper physics $root $artifactWork
        if ($LASTEXITCODE -ne 0) { throw 'Production physics export failed. No completed ZIP was published.' }
        $proof = Get-Content -LiteralPath (Join-Path $artifactWork 'physics-provenance.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $physicsZip = Join-Path $artifactWork 'physics-runtime.zip'
        if ($proof.owner -ne $artifacts[0].addonId -or $proof.guid -ne $artifacts[0].modGuid -or (Get-LiteralSha256 $physicsZip) -ne $proof.zipSha256 -or (Get-LiteralSha256 (Join-Path $root 'HD2ModCore.dll')) -ne $proof.inputs.'HD2ModCore.dll') { throw 'Production artifact provenance mismatch.' }
    }
    $info = Get-Item -LiteralPath $physicsZip
    $sources += [pscustomobject]@{ Relative = $artifacts[0].path; Path = $physicsZip; Size = $info.Length; ModifiedTicks = $info.LastWriteTimeUtc.Ticks; Hash = $null }
    $artifactRecords += [pscustomobject]@{ path = $folder + $artifacts[0].path; provenance = $proof }
}
$entryRecords = New-Object 'System.Collections.Generic.List[object]'
$settings = $manifest.settings | ConvertTo-Json -Depth 10 | ConvertFrom-Json
if ($Mode -eq 'Startup') { $settings.Language = 'en-US' }
$companionDescription = if ($Mode -eq 'Full' -and $artifacts[0].kind -eq 'managed-r27-physics-runtime') {
    'R27 managed no-scan companion (2.3.27-release.noscan.1). On Apply, the manager binds the final numbered Patch and Unit resources to the Lua config. Enable only this companion and Chef; fixed resource reads replace Lua Patch enumeration.'
} else { 'The selected production companion is verified against the packaging manifest before inclusion.' }
$readme = @"
HD2ModManager skeleton-test portable package ($managerVersion / $Mode / win-x64)

GUI display: $repairDisplay. Program self-update controls and
background update checks/downloads/installation are disabled in this build.
Fresh-package legacy Lua/boot safety flags remain off. Retired built-in Lua
and boot controls are not distribution features; no companion is auto-installed.

Install Microsoft .NET 10 Desktop Runtime x64 before launching HD2ModManager.exe.
Also install Microsoft Visual C++ v14 x64 Redistributable (2015-2022 or newer).
Sodium needs VCRUNTIME140; texconv also needs MSVCP140/VCOMP140/VCRUNTIME140_1.
These machine-wide prerequisites are not counted in this ZIP's file total.
Extract this entire folder to a writable location. Do not run inside the ZIP.
Choose your own game-data directory and Mod library in Settings.
Personal paths, active profiles, user libraries, game files, indexes, logs, caches,
PDBs, BAKs, tests and experimental delivery ZIPs are excluded.
Full additionally includes runtime companions at 运行时配套/物理运行时.zip:
$companionDescription
Import the physics ZIP into your Mod manager, enable ONE physics runtime,
redeploy and completely restart the game. Requires a compatible shared loader
and character patches containing physics parameters. Do not load duplicate physics
runtimes. Physics is independent of grip options.
Startup does NOT include this artifact and remains a loader-only diagnostic.
Dual-skeleton/B3 manager export is retired. Historical Python support files
do not enable that export. Physics remains an independent companion.
Automatic metadata/index checks and built-in Lua/physics are off in the fresh
settings. Configure them explicitly for your own library; installed settings
and the original library have NOT been changed by packaging.

Full: includes CLI, VPK tools, embedded CPython 3.11 x64, LZ4, metadata,
Chinese resources, material tools and native/single skeleton reference bundles.
Startup: assembly-loader minimum ONLY; it is not a functional distribution.
.NET runtime itself and the game are not included. Full requires ~650 MiB
uncompressed because the two version-matched animation references are needed.

License: GPL-3.0. See LICENSE.txt and third-party license files.
For redistribution, provide the matching source code as required by GPL.
"@
function Add-TextEntry([string]$Relative, [string]$Text) {
    if (-not $seen.Add($Relative)) { throw "Duplicate generated entry: $Relative" }
    $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($Text)
    $entry = $archive.CreateEntry($folder + $Relative, [IO.Compression.CompressionLevel]::Optimal)
    $stream = $entry.Open()
    try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose() }
    $entryRecords.Add([pscustomobject]@{path=$folder+$Relative;size=$bytes.Length;sha256=$hash})
}
$fileStream = $null; $archive = $null
try {
    $fileStream = [IO.File]::Open($partial,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $archive = New-Object IO.Compression.ZipArchive($fileStream,[IO.Compression.ZipArchiveMode]::Create,$true)
    $index = 0
    foreach ($source in $sources) {
        $input = [IO.File]::Open($source.Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $source.Hash = [BitConverter]::ToString($sha.ComputeHash($input)).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose() }
            $input.Position = 0
            $entry = $archive.CreateEntry($folder + $source.Relative,[IO.Compression.CompressionLevel]::Optimal)
            $modified = (Get-Item -LiteralPath $source.Path).LastWriteTime
            if ($modified.Year -ge 1980 -and $modified.Year -le 2107) { $entry.LastWriteTime = [DateTimeOffset]$modified }
            $output = $entry.Open()
            try { $input.CopyTo($output) } finally { $output.Dispose() }
        } finally { $input.Dispose() }
        $entryRecords.Add([pscustomobject]@{path=$folder+$source.Relative;size=$source.Size;sha256=$source.Hash})
        $index++
        Write-Progress -Activity 'Building ZIP' -Status $source.Relative -PercentComplete ([int](100*$index/$sources.Count))
    }
    Add-TextEntry 'settings.json' ($settings | ConvertTo-Json -Depth 10)
    Add-TextEntry 'PACKAGE-README.txt' $readme
    Add-TextEntry 'LICENSE.txt' (Get-Content -LiteralPath $licensePath -Raw -Encoding UTF8)
} finally {
    if ($archive) { $archive.Dispose() }
    if ($fileStream) { $fileStream.Dispose() }
    Write-Progress -Activity 'Building ZIP' -Completed
}
# Verify every entry's length and SHA256 without extracting into the installation.
$reader = [IO.Compression.ZipFile]::OpenRead($partial)
try {
    if ($reader.Entries.Count -ne $entryRecords.Count) { throw 'ZIP entry count mismatch.' }
    foreach ($record in $entryRecords) {
        $entry = $reader.GetEntry($record.path)
        if ($null -eq $entry -or $entry.Length -ne $record.size) { throw "ZIP length mismatch: $($record.path)" }
        $stream = $entry.Open(); $sha = [Security.Cryptography.SHA256]::Create()
        try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose(); $stream.Dispose() }
        if ($hash -ne $record.sha256) { throw "ZIP hash mismatch: $($record.path)" }
    }
} finally { $reader.Dispose() }
foreach ($source in $sources) {
    $info = Get-Item -LiteralPath $source.Path
    if ($info.Length -ne $source.Size -or $info.LastWriteTimeUtc.Ticks -ne $source.ModifiedTicks -or (Get-LiteralSha256 $source.Path) -ne $source.Hash) {
        throw "Source changed during packaging. Retry after maintenance finishes: $($source.Relative)"
    }
}
# For Core-generated companions, the packaged assembly must be the assembly
# that generated them. Accepted R10/R15/R24 companions instead carry their own pinned
# formal-release provenance and do not claim to come from the generic Core.
foreach ($artifact in $artifactRecords) {
    if ($artifact.provenance.kind -eq 'managed-r27-physics-runtime') {
        $requiredPins = @{
            '运行时配套/物理运行时.zip' = $artifact.provenance.zipSha256
            '运行时配套/r27-noscan-release.json' = $artifact.provenance.releaseSha256
            'HD2ModCore.dll' = $artifact.provenance.coreSha256
        }
        foreach ($relative in $requiredPins.Keys) {
            $matched = @($sources | Where-Object { $_.Relative -eq $relative })
            if ($matched.Count -ne 1 -or $matched[0].Hash -ne $requiredPins[$relative]) { throw "R27 input changed before packaging: $relative" }
        }
    } elseif ($artifact.provenance.kind -eq 'accepted-r24-physics-runtime') {
        $acceptedInputs = @{
            '运行时配套/物理运行时.zip' = $artifact.provenance.zipSha256
            '运行时配套/formal-physics-release.json' = $artifact.provenance.acceptedFormalReleaseSha256
            '运行时配套/r24-release-manifest.json' = $artifact.provenance.releaseManifestSha256
        }
        foreach ($relative in $acceptedInputs.Keys) {
            $matched = @($sources | Where-Object { $_.Relative -eq $relative })
            if ($matched.Count -ne 1 -or $matched[0].Hash -ne $acceptedInputs[$relative]) { throw "R24 accepted input changed before packaging: $relative" }
        }
    }
    if ($null -ne $artifact.provenance.inputs) {
        foreach ($dependency in $artifact.provenance.inputs.PSObject.Properties) {
            $matched = @($sources | Where-Object { $_.Relative -eq $dependency.Name })
            if ($matched.Count -ne 1 -or $matched[0].Hash -ne $dependency.Value) { throw "Production companion/packaged assembly mismatch: $($dependency.Name)" }
        }
    }
}
Move-Item -LiteralPath $partial -Destination $zipPath
$zipHash = (Get-LiteralSha256 $zipPath)
# Only remove this invocation's private workspace after all readbacks pass.
if ($artifactWork) {
    $resolved = [IO.Path]::GetFullPath($artifactWork)
    $outputPrefix = $outDir.TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($outputPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^\.physics-[a-f0-9]{32}$') { throw 'Unsafe artifact cleanup path.' }
    if ((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe linked artifact workspace.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
$report = [ordered]@{managerVersion=$managerVersion;buildFlavor='skeleton-test';skeletonRepairVersion=$repairVersion;selfUpdatesEnabled=$false;mode=$Mode;platform='win-x64';fileCount=$entryRecords.Count;payloadCount=$relativeFiles.Count;generatedArtifactCount=$artifactRecords.Count;productionArtifacts=$artifactRecords;modelRuntimeCompanions=$b3Capabilities;uncompressedBytes=($entryRecords|Measure-Object size -Sum).Sum;zipBytes=(Get-Item -LiteralPath $zipPath).Length;sha256=$zipHash;entries=$entryRecords.ToArray()}
$report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath ($zipPath+'.manifest.json') -Encoding UTF8
Write-Host ("SUCCESS: {0}" -f $zipPath)
Write-Host ("{0} entries; {1:N2} MiB ZIP; SHA256 {2}" -f $entryRecords.Count,($report.zipBytes/1MB),$zipHash)




