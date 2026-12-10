[CmdletBinding()]
param([string] $PythonArchive = (Join-Path $PSScriptRoot 'python-runtime-cache\python-3.11.9-embed-amd64.zip'))
$ErrorActionPreference = 'Stop'
$managerRoot = Split-Path -Parent $PSScriptRoot
$animationRoot = Split-Path -Parent $managerRoot
$runtime = Join-Path $PSScriptRoot 'native-python\anim_batch_mod'
$pythonDirectory = Join-Path $runtime 'runtime'
if (!(Test-Path -LiteralPath $PythonArchive)) {
    throw 'Download the official python-3.11.9-embed-amd64.zip from python.org into tools/python-runtime-cache first. No generated executable is used.'
}
New-Item -ItemType Directory -Force -Path $pythonDirectory | Out-Null
Expand-Archive -LiteralPath $PythonArchive -DestinationPath $pythonDirectory -Force
$python = Join-Path $pythonDirectory 'python.exe'
$signature = Get-AuthenticodeSignature -LiteralPath $python
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Python Software Foundation*') {
    throw "Python executable signature is not valid: $($signature.Status)"
}
# Isolated stdlib plus the sibling source directory; main.py adds the package parent.
"python311.zip`n.`n..`n" | Set-Content -LiteralPath (Join-Path $pythonDirectory 'python311._pth') -Encoding ascii
$names = @('__init__.py','cli.py','native_skeleton.py','native_animation.py','native_arm_reference.py','attachment_skeleton.py','runtime_companions.py','attachment_repair_profile.py','attachment_repair_policy.json','attachment-fix.json','single_skeleton.py','independent_animation.py','independent_profile_workflow.py','single_animation_compaction.py','test_single_leg_ik.py','playback_reference.py','native_config.py','motion_skeleton.py','archive.py','batch.py','binary.py','constants.py','formats.py','math3d.py','processor.py','weapon_grip_targets.json','config.toml')
foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $animationRoot $name) -Destination $runtime -Force }
# Preserve the manager-owned entry point and certified blink sources across runtime rebuilds.
$packaging = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'manager-packaging/package-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$blinkRecipes = @($packaging.full | Where-Object { $_ -like 'anim_batch_mod/blink-recipes/*.json' })
if ($blinkRecipes.Count -eq 0) { throw 'No certified offline blink recipe in package-manifest.json.' }
$names += @('main.py','offline_blink.py','mdl_blink.py','eyelid_binding.py','studio_blink.py','studio-blink-test01.json') + @($blinkRecipes | ForEach-Object { $_.Substring('anim_batch_mod/'.Length) })
# The common router discovers data-only per-model registrations at boot.
$luaNames = @('armor_animation_auto.lua','armor_animation_auto_entry.lua','armor_animation_asset_gate.lua','armor_animation_registry.lua','armor_animation_r10_combined.lua')
New-Item -ItemType Directory -Force -Path (Join-Path $runtime 'runtime-lua') | Out-Null
foreach ($name in $luaNames) { Copy-Item -LiteralPath (Join-Path $animationRoot ('runtime-lua/' + $name)) -Destination (Join-Path $runtime ('runtime-lua/' + $name)) -Force }
$names += @($luaNames | ForEach-Object { 'runtime-lua/' + $_ })
# Lossless R2 template is a required, independently versioned single-route dependency.
$singleTemplate = Join-Path $animationRoot 'presets\single-normal-reference\playback.zip'
if (!(Test-Path -LiteralPath $singleTemplate)) {
    Push-Location (Split-Path -Parent $animationRoot)
    try {
        & $python -X utf8 -c 'import sys; sys.path.insert(0,sys.argv[1]); from anim_batch_mod.playback_reference import build_bundle; print(build_bundle(sys.argv[2],sys.argv[3]))' (Split-Path -Parent $animationRoot) (Join-Path $animationRoot 'output\9ba626afa44a3aa3.patch_0') $singleTemplate
        if ($LASTEXITCODE -ne 0) { throw 'Cannot build the accepted R2 playback template.' }
    } finally { Pop-Location }
}
if ((Get-FileHash -LiteralPath $singleTemplate -Algorithm SHA256).Hash -ne '5DF2F22B11BBA8B30FFA4A231C6C56949ADA67B66D56B429482E260E052DDC5A') { throw 'R2 playback template hash mismatch.' }
$singlePreset = Join-Path $runtime 'presets\single-normal-reference'
New-Item -ItemType Directory -Force -Path $singlePreset | Out-Null
Copy-Item -LiteralPath $singleTemplate -Destination (Join-Path $singlePreset 'playback.zip') -Force
# Complete native calibration inputs. They are runtime dependencies, not generated animation duplicates.
$preset = Join-Path $runtime 'presets\native-v15'
New-Item -ItemType Directory -Force -Path $preset | Out-Null
$referenceSource = Join-Path $managerRoot 'outputs\native-manual-20261103\project\refs\arm-reference.patch_0'
if (Test-Path -LiteralPath $referenceSource) { Copy-Item -LiteralPath $referenceSource -Destination (Join-Path $preset 'arm-reference.patch_0') -Force }
foreach ($suffix in @('', '.gpu_resources', '.stream')) {
    $templateSource = Join-Path $managerRoot ('outputs\native-manual-20261103\project\animations\avatar-template\9ba626afa44a3aa3.patch_0' + $suffix)
    if (Test-Path -LiteralPath $templateSource) { Copy-Item -LiteralPath $templateSource -Destination (Join-Path $preset ('avatar-template.patch_0' + $suffix)) -Force }
}
foreach ($required in @('preset.json','runtime-policy.json','grip-fixes-1.0.10.json','grip-fixes-1.0.11.json','arm-reference.patch_0','avatar-template.patch_0','avatar-template.patch_0.gpu_resources','avatar-template.patch_0.stream')) {
    if (!(Test-Path -LiteralPath (Join-Path $preset $required))) { throw "Missing required native preset: $required" }
}
$vendor = Join-Path (Split-Path -Parent $animationRoot) 'utils\lz4_311'
foreach ($relative in @('__init__.py','version.py','LICENSE.txt','_version.cp311-win_amd64.pyd','block\__init__.py','block\_block.cp311-win_amd64.pyd')) {
    $target = Join-Path $runtime ('utils\lz4_311\' + $relative)
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath (Join-Path $vendor $relative) -Destination $target -Force
}
& $python -X utf8 (Join-Path $runtime 'main.py') native-project --help
if ($LASTEXITCODE -ne 0) { throw 'Official Python + source entry point failed.' }
$manifest = [ordered]@{ builtUtc=[DateTime]::UtcNow.ToString('o'); runtime='Official CPython 3.11.9 embeddable x64';
    archiveSha256=(Get-FileHash -LiteralPath $PythonArchive -Algorithm SHA256).Hash;
    signer=$signature.SignerCertificate.Subject; pipelineVersion='1.0.15'; singleSkeletonPipelineVersion='1.0.22'; singleLegIkRevision='single-leg-clip-startup-hinge-continuity-r4'; singleLegIkStartupPolicy='first-reliable-pre-ik-bend-hemisphere-v1'; singleLegIkContinuityPolicy='input-and-solved-flex-smooth-15-to-30deg-v1'; singleLegIkSoftReachRatio=0.015; singleIkBendPlaneRevision='relative-normal-reject-r1'; singleFingerSegmentPolicy='native-axis-source-length-finger-chain-v1'; singleOutputEncodingProfile='single-constant-float-boundary2-v1'; singleProcessingProfile='standard-single-v3-normal-reference'; singlePlaybackRevision='normal-reference-r2'; singlePlaybackReferenceSha256='4030765f8066141df8ecd0440322d128a4827d2cf9f5064a3a918b34eaefbf18'; singleAnimationProgress='stderr-v1'; runtimePolicy='b23-1.0.8'; luaVersion='1.0.19'; legacyLuaVersion='1.0.17'; runtimeCompanionVersion='1.0.19'; firstPersonSourceVersion='1.0.1'; optionSwitchSchema='hd2-grip-switches-v1'; runtimeCompanionLayout='paired-standard-manifest-v1'; physicsRuntimeVersion='2.3.7'; physicsCompatVersion='1.3.7'; physicsPackageLayout='arsenal-flat-root-v1'; physicsPackageExportRevision='20261116-multiplayer-skeleton-fix'; gripFixVersion='test07-1.0.11'; gripFixRevision='bounded-runtime-logs-20261107';
    presetFiles=@((Get-ChildItem -LiteralPath $preset -File | ForEach-Object { @{name=('presets/native-v15/'+$_.Name);sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} }); @{name='presets/single-normal-reference/playback.zip';sha256=(Get-FileHash -LiteralPath $singleTemplate -Algorithm SHA256).Hash});
    files=@($names | ForEach-Object { @{name=$_;sha256=(Get-FileHash -LiteralPath (Join-Path $runtime $_) -Algorithm SHA256).Hash} }) }
$manifest.attachmentFixConfigSha256 = (Get-FileHash -LiteralPath (Join-Path $animationRoot 'attachment-fix.json')).Hash.ToLowerInvariant()
$manifest.singleIndependentResourceContract = 'independent-animation-extra-fsm-v1'
$manifest.singleOriginalResourceOverrides = 0
$manifest.singleIndependentImportRevision = 'independent-managed-r10-registry-r2'
$manifest.singleIndependentRouterModule = 'mods/hd2modmanager/physbone'
$manifest.singleManagedRegistryStatus = 'CANDIDATE_FOR_USER_TEST'
$manifest.singleSkeletonAlignmentPolicy = 'helmet-armor-world-positions-native-fingers-r2'
$manifest.singleSkeletonAlignmentReference = 'authoritative-helmet-unit-armor-or-undergarment-v1'
$manifest.singleSkeletonAlignmentStatus = 'PENDING_USER_TEST'
$manifest.singleWorkflowStatus = 'PENDING_USER_TEST'
$manifest.singleManagedRouterVersion = '1.7.1-test.r10-profile-registry'
$manifest.singleManagedPhysicsVersion = '2.3.21-test.r10-route-rollback'
$manifest.singleManagedRuntimeTemplateSha256 = (Get-FileHash -LiteralPath (Join-Path $runtime 'runtime-lua/armor_animation_r10_combined.lua')).Hash.ToLowerInvariant()
$manifest.singleConsumerFileNaming = 'archive-local-contiguous-v1'
$manifest.singleFullBuildIndependentDefault = $true
$manifest.singleCompactionExecutor = 'process-bounded-ordered-v1'
$manifest.managerVersion = '1.5.17'
$manifest.skeletonRepairVersion = '1.01'
$manifest.skeletonRepairPhysicsRuntimeVersion = '2.3.21'
$manifest.skeletonRepairPhysicsCompatVersion = '1.3.13'
# The GUI repair build requires an explicit A21 source binding after compilation; do not relabel legacy physics.
$manifest.directPhysicsRuntimeVersion = '2.1.45'
$manifest.directPhysicsCompatVersion = '1.0.0'
$manifest.physicsRouteVersion = '1.0.0'
$manifest.physicsRoutingPolicy = 'explicit-route-legacy-local-v1'
$manifest.physicsSinglePolicy = 'single-v3-master-b78e63e'
$manifest.physicsSingleUpstreamRuntimeVersion = '2.1.45'
$manifest.physicsLegacySkeletonRuntimeVersion = '2.3.6'
$manifest.physicsRealFpsAccepted = $false
$physicsSourceRoot = Join-Path $managerRoot 'HD2PhysBoneCompat/src'
$manifest.physicsSourceFiles = @('physbone_compat.lua', 'physbone_runtime.lua', 'direct/physbone_compat.lua', 'direct/physbone_runtime.lua', 'physbone_routes.lua') | ForEach-Object {
    @{ name=$_; sha256=(Get-FileHash -LiteralPath (Join-Path $physicsSourceRoot $_) -Algorithm SHA256).Hash.ToLowerInvariant() }
}
$test16Profile = Join-Path $physicsSourceRoot 'production/test16_breast_stability_profile.json'
$manifest.acceptedTest16BreastFix = @{ status='fixed'; acceptedByUser=$true; date='2026-11-16';
    scope='test16 chest spring jitter; exact accepted rig/resources/binds'; revision='test16-nominal-angular-radius-r1';
    changedRoots=@('Breast_L','Breast_R'); preciseResourceCount=25; springBindsPerResource=64;
    profileSha256=(Get-FileHash -LiteralPath $test16Profile -Algorithm SHA256).Hash.ToLowerInvariant();
    runtimeVersion='2.3.7'; compatVersion='1.3.7'; diagnosticsDefaultEnabled=$false; modelsOrAnimationsRebuilt=$false }
$manifest.attachmentRepairPolicyVersion = '1.0.19'
$manifest.attachmentRepairPolicyRevision = 'accepted-tp-profile-r1-20261112'
$manifest.attachmentRepairPolicySha256 = (Get-FileHash -LiteralPath (Join-Path $runtime 'attachment_repair_policy.json')).Hash.ToLowerInvariant()
# The approved Chef companion is independent of the generic embedded solvers.
# Publish only the explicitly accepted R24 artifact; never select by filename date/version.
$r24ReleasePath = Join-Path $physicsSourceRoot 'accepted/r24/release.json'
$r24Release = Get-Content -LiteralPath $r24ReleasePath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($r24Release.status -ne 'USER_ACCEPTED_R24_CHEF' -or $r24Release.acceptedByUser -ne $true -or
    $r24Release.formalZipSha256 -ne '8071426573fc6bf3bf562ce274f595bef45503d97811f401915e3cf345328820') {
    throw 'Missing or mismatched accepted R24 Chef companion source.'
}
$manifest.acceptedChefPhysicsCompanion = @{ revision='R24'; status=$r24Release.status; date='2026-11-25';
    versions=$r24Release.versions; zipSha256=$r24Release.formalZipSha256; sourceSelection='accepted-r24-physics-runtime';
    genericCoreSolverMathChanged=$false; completePackageExport=$true; acceptedLuaBytesPreserved=$true }
$manifest.physicsSourceSelection = 'accepted-r24-chef-formal-20261125'
# The Full packager declares the current managed companion. R24 above remains historical acceptance evidence.
if ($packaging.productionArtifacts[0].kind -eq 'managed-r27-physics-runtime') {
    $manifest.physicsSourceSelection = $packaging.productionArtifacts[0].kind
    $manifest.managedChefPhysicsCompanion = $packaging.managedChefPhysicsCompanion
}
$manifest.settingsLuaModePolicy = 'external-or-off-no-exclusive-boot-v1'
$manifest.acceptedPatchTransformEntryAbiRevision = 'native-dense-transform-entry-increment-r1'
$manifest.acceptedPatchTransformEntryAbiStatus = 'USER_ACCEPTED_CONVERSION3_GAME_TEST'
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $runtime 'build-info.json') -Encoding utf8

# Fail closed before this runtime becomes a source for a later merge/publish.
& $python -X utf8 (Join-Path $PSScriptRoot 'check_animation_config.py') --source-config (Join-Path $animationRoot 'config.toml') --bundle-root $runtime
if ($LASTEXITCODE -ne 0) { throw 'Animation configuration drift after runtime build.' }
