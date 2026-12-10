"""Read back every portable-package member and its nested production physics ZIP."""
from pathlib import Path
import argparse
import hashlib
import io
import json
import re
import struct
import zipfile
from verify_r27_artifact import KIND as R27_KIND, verify_artifact as verify_r27_artifact
from verify_r24_artifact import (KIND as R24_KIND, PRODUCER as R24_PRODUCER,
                                 ZIP_SHA256 as R24_ZIP_SHA256, NODE_GUID as R24_NODE_GUID,
                                 VERSIONS as R24_VERSIONS, COMPAT_VERSION as R24_COMPAT_VERSION,
                                 verify_artifact as verify_r24_artifact, verify_build_info as verify_r24_build_info)

parser = argparse.ArgumentParser()
parser.add_argument('zip', type=Path)
parser.add_argument('--report', required=True, type=Path)
parser.add_argument('--protected', type=Path)
a = parser.parse_args()
sha = lambda data: hashlib.sha256(data).hexdigest()
m = json.loads(Path(str(a.zip) + '.manifest.json').read_text(encoding='utf-8-sig'))
assert m['mode'] == 'Full' and m['generatedArtifactCount'] == 1
assert m['buildFlavor'] == 'skeleton-test' and not m['selfUpdatesEnabled']
assert sha(a.zip.read_bytes()) == m['sha256']
with zipfile.ZipFile(a.zip) as outer:
    assert outer.testzip() is None
    assert len(outer.namelist()) == len(set(outer.namelist())) == m['fileCount']
    assert len(m['entries']) == len(outer.namelist())
    assert set(outer.namelist()) == {e['path'] for e in m['entries']}
    for name in outer.namelist():
        assert name.startswith('HD2ModManager/') and '\\' not in name and ':' not in name
        assert all(part not in ('', '.', '..') for part in name.split('/')), 'Unsafe outer ZIP path: ' + name
    for e in m['entries']:
        body = outer.read(e['path'])
        assert len(body) == e['size'] and sha(body) == e['sha256'], e['path']
        assert not re.search(r'(^|/)(test-library|logs|cache|__pycache__|测试包)(/|$)', e['path'])
        assert not e['path'].lower().endswith(('.bak', '.pdb'))
    b3 = m.get('modelRuntimeCompanions')
    compiler_path = 'HD2ModManager/anim_batch_mod/runtime_companions.py'
    legacy_compiler_included = compiler_path in outer.namelist()
    if b3 is not None:
        assert legacy_compiler_included
        assert b3 and b3['status'] == 'ready'
        assert b3['runtimeVersion'] == '1.0.19' and b3['firstPersonSourceVersion'] == '1.0.1'
        assert b3['schema'] == 'hd2-grip-switches-v1'
        assert len(b3['resources']) == len({r['name'] for r in b3['resources']}) == 8
        assert all('.PhysBone.Production.' in r['name'] for r in b3['resources'])
        assert sha(outer.read('HD2ModManager/HD2ModCore.dll')) == b3['coreSha256']
        assert sha(outer.read('HD2ModManager/anim_batch_mod/runtime_companions.py')) == b3['compilerSha256']
        info = json.loads(outer.read('HD2ModManager/anim_batch_mod/build-info.json'))
        assert info['runtimeCompanionVersion'] == b3['runtimeVersion']
        assert info['firstPersonSourceVersion'] == b3['firstPersonSourceVersion']
        assert info['managerVersion'] == b3['managerVersion'] == m['managerVersion']
        assert m['managerVersion'] in a.zip.name
    elif legacy_compiler_included:
        # After the dual-skeleton export was retired, only historical Python support remains.
        policy_bytes = outer.read('HD2ModManager/anim_batch_mod/attachment_repair_policy.json')
        policy = json.loads(policy_bytes)
        info = json.loads(outer.read('HD2ModManager/anim_batch_mod/build-info.json'))
        assert info['managerVersion'] == m['managerVersion'] and m['managerVersion'] in a.zip.name
        assert policy['version'] == info['runtimeCompanionVersion'] == info['attachmentRepairPolicyVersion']
        assert policy['revision'] == info['attachmentRepairPolicyRevision']
        assert sha(policy_bytes) == info['attachmentRepairPolicySha256']
    artifact = m['productionArtifacts'][0]
    proof = artifact['provenance']
    data = outer.read(artifact['path'])
    assert sha(data) == proof['zipSha256']
    accepted_r10 = proof.get('producer') == 'User-accepted R10 formal companion; byte-identical source ZIP'
    accepted_r15 = proof.get('producer') == 'User-accepted R15-R2 Chef formal companion; exact accepted Lua payloads'
    accepted_r24 = proof.get('kind') == R24_KIND or proof.get('producer') == R24_PRODUCER
    nested_entry_count = 0
    nested_resource_count = None
    r24_gate_proof = None
    managed_r27 = proof.get('kind') == R27_KIND
    if managed_r27:
        assert artifact['path'] == 'HD2ModManager/运行时配套/物理运行时.zip'
        release_bytes = outer.read('HD2ModManager/运行时配套/r27-noscan-release.json')
        verified = verify_r27_artifact(data, release_bytes, outer.read('HD2ModManager/HD2ModCore.dll'))
        assert proof == verified
        nested_entry_count = verified['nestedEntries']
        nested_resource_count = verified['resourceCount']
    elif accepted_r24:
        assert proof.get('kind') == R24_KIND and proof.get('producer') == R24_PRODUCER
        assert artifact['path'] == 'HD2ModManager/运行时配套/物理运行时.zip'
        assert proof['owner'] == 'mods/hd2modmanager/physbone' and proof['guid'] == R24_NODE_GUID
        assert proof['runtimeVersion'] == R24_VERSIONS['physical']
        assert proof['vrdVersion'] == R24_VERSIONS['vrd'] and proof['routerVersion'] == R24_VERSIONS['avatar']
        assert proof['compatVersion'] == R24_COMPAT_VERSION and proof['zipSha256'] == R24_ZIP_SHA256
        assert m['managerVersion'] == '1.5.17' and m['skeletonRepairVersion'] == '1.01'
        release_bytes = outer.read('HD2ModManager/运行时配套/formal-physics-release.json')
        manifest_bytes = outer.read('HD2ModManager/运行时配套/r24-release-manifest.json')
        assert sha(release_bytes) == proof['acceptedFormalReleaseSha256']
        assert sha(manifest_bytes) == proof['releaseManifestSha256']
        # Read the bytes actually nested in the final ZIP. No extraction, recompilation or profile fabrication.
        r24_gate_proof = verify_r24_artifact(data, release_bytes, manifest_bytes)
        release = json.loads(release_bytes)
        assert proof['resourceCount'] == r24_gate_proof['resources'] == 8
        assert proof['patchSha256'] == r24_gate_proof['patchSha256']
        assert proof['sourceArchiveSha256'] == r24_gate_proof['sourceArchiveSha256']
        assert proof['addons'] == release['addons'] and proof['configResources'] == release['configResources']
        verify_r24_build_info(json.loads(outer.read('HD2ModManager/anim_batch_mod/build-info.json')))
        nested_entry_count = r24_gate_proof['nestedEntries']
        nested_resource_count = r24_gate_proof['resources']
    elif accepted_r15:
        assert proof['runtimeVersion'] == '2.3.21-test.r15-r2-demand-bind'
        assert proof['vrdVersion'] == '2.3.21-test.r15-r2-vrd-control'
        assert proof['routerVersion'] == '1.7.1-test.r15-r2-torso-armory-sync'
        release_bytes = outer.read('HD2ModManager/运行时配套/r15-r2-formal-release.json')
        manifest_bytes = outer.read('HD2ModManager/运行时配套/r15-r2-release-manifest.json')
        assert sha(release_bytes) == proof['acceptedFormalReleaseSha256']
        assert sha(manifest_bytes) == proof['releaseManifestSha256']
        release = json.loads(release_bytes); release_manifest = json.loads(manifest_bytes)
        assert release['status'] == release_manifest['status'] == 'USER_ACCEPTED_R15_CHEF'
        assert release['formalZipSha256'] == sha(data)
        assert release_manifest['formalReleaseSha256'] == sha(release_bytes)
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            assert z.testzip() is None
            names=z.namelist();nested_entry_count=len(names)
            assert len(names)==len(set(names))
            patches=[n for n in names if n.endswith('.patch_0')];assert len(patches)==1
            patch=z.read(patches[0]);magic,nt,ne=struct.unpack_from('<III',patch)
            assert magic==0xf0000011 and nt==1 and ne==3
            records={}
            for i in range(ne):
                at=72+32*nt+i*80;rid,typ,off=struct.unpack_from('<QQQ',patch,at);size=struct.unpack_from('<I',patch,at+56)[0]
                body=patch[off:off+size];length,version=struct.unpack_from('<II',body)
                assert typ==0xa14e8dfa2cd117e2 and length==len(body)-8 and version==2 and size<=4194304
                records[f'{rid:016x}']=body[8:]
            for key,node in release['nodes'].items():
                assert sha(records[node['resourceId']])==node['luaSha256']
            for name,expected in release['profileHashes'].items():assert sha(z.read(name))==expected
    elif accepted_r10:
        assert proof['runtimeVersion'] == '2.3.21-test.r10-route-rollback'
        assert proof['compatVersion'] == '1.3.13-test.r9-cohort'
        assert proof['zipSha256'] == '754625314840a0f528c9635fb740245a9f292d792a90e5c25add07956047811a'
        assert proof['acceptedFormalReleaseSha256'] == 'c78964467fe55f4fecf8ed2f472d3cc988029f0490af19afdcff1b06ca88b3ed'
        assert proof['releaseManifestSha256'] == 'ca4e6d95c5ac49750b3cec1acc2f9f05bec8ab4ca80e46b90aab4cbdfdd001fc'
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            assert z.testzip() is None
            names = z.namelist()
            nested_entry_count = len(names)
            assert len(names) == 8 and len(names) == len(set(names))
            assert sum(n.endswith('.patch_0') for n in names) == 1
            assert sum(n.endswith('.patch_1') for n in names) == 1
            assert sum(n.endswith('manifest.json') for n in names) == 1
            assert all(not n.startswith('/') and '..' not in Path(n).parts for n in names)
    else:
        for name, expected in proof['inputs'].items():
            assert sha(outer.read('HD2ModManager/' + name)) == expected, name
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            assert z.testzip() is None
            nested_entry_count = len(z.namelist())
            assert set(z.namelist()) == {e['path'] for e in proof['entries']}
            for e in proof['entries']:
                b = z.read(e['path']); assert len(b) == e['bytes'] and sha(b) == e['sha256']
            manifest = json.loads(z.read('manifest.json'))
            assert manifest['Guid'] == proof['guid'] == '7c1e2b90-5f3a-4d68-9a11-2b7c4e5f6a01'
            assert manifest['Name'] == 'HD2 物理骨骼运行时'
            assert len(z.namelist()) == 4 and all('/' not in n for n in z.namelist())
            patch = z.read('9ba626afa44a3aa3.patch_0')
            offset = struct.unpack_from('<Q', patch, 120)[0]
            size = struct.unpack_from('<I', patch, offset)[0]
            source = patch[offset+8:offset+8+size].decode('utf-8').replace('\r\n', '\n')
            assert source.startswith('-- HD2-Addon: mods/hd2modmanager/physbone\n')
            assert sha(source.encode('utf-8')) == proof['sourceSha256']
    settings = json.loads(outer.read('HD2ModManager/settings.json'))
    assert settings['ModLibraryFolder'] is None and settings['GameDataFolder'] is None
    assert settings['PhysicsMode'] == 0 and not settings['BuiltInLuaEnabled']
    assert settings['AskToInstallSkeletonAnimation'] and not settings['EnableDualSkeletonAnimationVersion']
protected_count = 0
if a.protected:
    protected = json.loads(a.protected.read_text(encoding='utf-8-sig'))
    for path, expected in protected.items():
        assert sha(Path(path).read_bytes()) == expected, 'Protected input changed: ' + path
    protected_count = len(protected)
report = dict(status='PASS_OFFLINE', zip=str(a.zip.resolve()), zipBytes=a.zip.stat().st_size,
              zipSha256=m['sha256'], outerEntries=m['fileCount'], allowlistedPayloads=m['payloadCount'],
              productionPhysicsArtifact=artifact, nestedRootEntries=nested_entry_count, allOuterSha256AndCrcVerified=True,
              allNestedSha256AndCrcVerified=True,
              artifactSourceMode=R27_KIND if managed_r27 else 'accepted-r24-chef-formal-zip' if accepted_r24 else ('accepted-r15-chef-formal-zip' if accepted_r15 else ('accepted-r10-formal-zip' if accepted_r10 else 'installed-core-export')),
              physicalCompanionAndShippedDllsSameSource=not (accepted_r10 or accepted_r15 or accepted_r24 or managed_r27),
              acceptedFormalR24Companion=accepted_r24, nestedLuaResources=nested_resource_count, r24ArtifactGate=r24_gate_proof,
              acceptedFormalR15Companion=accepted_r15,
              acceptedFormalR10Companion=accepted_r10,
              testB3BasePanelIncluded=False, protectedFilesUnchanged=protected_count,
              modelRuntimeCompanionGeneratorIncluded=b3 is not None, legacyRuntimeCompanionPythonIncluded=legacy_compiler_included,
              modelRuntimeCompanionCapabilities=b3,
              verifierWritesRuntimeFiles=False, gameDeployed=False, newGameTestPerformed=False)
a.report.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({k:v for k,v in report.items() if k!='productionPhysicsArtifact'}, ensure_ascii=False, indent=2))
