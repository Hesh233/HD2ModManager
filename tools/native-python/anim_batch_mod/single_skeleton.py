"""One HD2 skeleton pipeline. Reuses the original batch processor and patch writer.

VPK models are converted by vpk2patch --single-hd2-skeleton, never --source-skeleton. No Source
channels, B23 parenting, native-v15 arm archive, swaps or attachment Lua enter
this route. The batch configuration is derived from this model's HD2 bind.
"""
from pathlib import Path
import argparse,copy,hashlib,json,math,struct,sys,tomllib
from types import SimpleNamespace
from collections import deque
from concurrent.futures import ProcessPoolExecutor
from .archive import PackageStore,ResourceIndex,TocArchive
from .constants import UNIT_TYPE_ID,BONE_TYPE_ID,STATE_MACHINE_TYPE_ID,ANIMATION_TYPE_ID
from .formats import UnitData,BonesData
from .playback_reference import NormalPlaybackReference,PLAYBACK_REVISION,FRAME_TIME_POLICY
from .single_animation_compaction import compact_single_animation,OUTPUT_ENCODING_PROFILE,BOUNDARY_FRAMES_EACH_END
from .processor import ModConfig,FINGER_AXIS_POLICY,IK_BEND_PLANE_REVISION,LEG_IK_REVISION,LEG_IK_SOFT_RATIO,derive_leg_bind_axes,validate_native_finger_axes
from .batch import discover_batch_jobs,build_batch_entries
from .cli import parse_thread_count,calculate_bone_offsets,calculate_bone_rotation_compensations,write_generated_config,write_output_patch,verify_patch

REFERENCE_UNIT=0x4d1c334d294dfa97
REFERENCE_ARCHIVE='18235e0c9ec0e636'
PIPELINE_VERSION='1.0.22'
PROCESSING_PROFILE='standard-single-v3-normal-reference'
BIND_POLICY='hd2-source-sized-shared-bind-v1'
UNIFORM_ROOT_SCALE_POLICY='hd2-uniform-root-scale-grounded-v1'
BIND_POLICIES=(BIND_POLICY,UNIFORM_ROOT_SCALE_POLICY)
SCALE_MODE_BY_POLICY={BIND_POLICY:'source-sized-shared-bind',UNIFORM_ROOT_SCALE_POLICY:'uniform-root-scaled-grounded'}
HELMET_ALIGNMENT_POLICY='helmet-armor-world-positions-native-fingers-r2'
# The policy name is frozen for compatibility. The geometry donor is the real
# authoritative Helmet Unit; its current layer may be Armor or Undergarment.
HELMET_ALIGNMENT_ROLES=frozenset(('Helmet_Armor','Helmet_Undergarment'))
PATCH_BIND_FIELDS=('alignmentReferenceRole','alignmentReferenceSourceUnit','alignmentReferenceModelUnit','fingerAlignmentPolicy')
CONTROL_MARKERS={'attach_hand_l','attach_hand_r','weapon_aim','attach_weapon','aim_weapon','head_aim','boss_aim'}


def _progress(phase,done,total,message):
    # Same live protocol as mixed/native packaging. stdout is the final JSON report;
    # Hd2ModProcess consumes only stderr line-by-line while the child is running.
    text=str(message).replace('\r',' ').replace('\n',' ').strip()
    print(f'#progress {phase} {done} {total} {text}',file=sys.stderr,flush=True)


def model_units(folder):
    for path in sorted(Path(folder).glob('*.patch_*')):
        if not path.suffix.rsplit('_',1)[-1].isdigit():continue
        side=lambda s:Path(str(path)+s).read_bytes() if Path(str(path)+s).exists() else b''
        archive=TocArchive.parse_parts(path.read_bytes(),side('.gpu_resources'),side('.stream'))
        for entry in archive.entries.values():
            if entry.type_id==UNIT_TYPE_ID:yield entry.file_id,UnitData.parse(entry.toc_data)



def _model_files(folder):
    # Import appends a PhysBone compatibility trailer to GPU files after staging.
    # Fingerprint the actual referenced resource bytes, not that runtime metadata.
    files=[]
    for path in sorted(Path(folder).glob('*.patch_*')):
        if not path.suffix.rsplit('_',1)[-1].isdigit():continue
        side=lambda suffix:Path(str(path)+suffix).read_bytes() if Path(str(path)+suffix).exists() else b''
        archive=TocArchive.parse_parts(path.read_bytes(),side('.gpu_resources'),side('.stream'))
        files.append(dict(name=path.name,sha256=hashlib.sha256(path.read_bytes()).hexdigest()))
        entries=sorted(archive.entries.values(),key=lambda e:(e.file_id,e.type_id))
        for suffix,attribute in [('.gpu_resources','gpu_data'),('.stream','stream_data')]:
            external=Path(str(path)+suffix)
            if external.exists():
                digest=hashlib.sha256()
                for entry in entries:digest.update(getattr(entry,attribute))
                files.append(dict(name=external.name,sha256=digest.hexdigest()))
    return files


def _require_current_patch_alignment(folder,bind=None):
    folder=Path(folder)
    if bind is None:
        path=folder/'single-hd2-bind.json'
        bind=json.loads(path.read_text(encoding='utf-8-sig')) if path.exists() else {}
    if not isinstance(bind,dict):raise ValueError('Single HD2 bind certificate must be a JSON object')
    path=folder/'patch-skeleton-conversion.json'
    patch_bind=any(field in bind for field in PATCH_BIND_FIELDS)
    if not path.exists():
        if patch_bind:
            raise ValueError('Patch model bind requires patch-skeleton-conversion.json provenance: reconvert the original ZIP; do not reuse old animations/profile')
        return  # Existing VPK/native routes retain their accepted rules.
    provenance=json.loads(path.read_text('utf-8-sig'))
    if not isinstance(provenance,dict):raise ValueError('Patch model alignment certificate must be a JSON object')
    role=provenance.get('alignmentReferenceRole')
    if provenance.get('skeletonAlignmentPolicy')!=HELMET_ALIGNMENT_POLICY or role not in HELMET_ALIGNMENT_ROLES:
        raise ValueError('Patch model alignment certificate is obsolete or unsupported: reconvert the original ZIP with its authoritative Helmet Unit (Armor or Undergarment); do not reuse old animations/profile')
    if patch_bind:
        if provenance.get('sourceKind')!='patch' or provenance.get('identityPolicy')!='unit-id-authority':
            raise ValueError('Patch model provenance must use sourceKind=patch and identityPolicy=unit-id-authority')
        fingerprint=provenance.get('authorityFingerprint')
        if not isinstance(fingerprint,str) or not fingerprint.strip():
            raise ValueError('Patch model provenance requires a non-empty authorityFingerprint')
        if 'alignmentReferenceRole' in bind and bind['alignmentReferenceRole']!=role:
            raise ValueError('Patch model provenance alignmentReferenceRole differs from the bind certificate')
        for field in ('alignmentReferenceSourceUnit','alignmentReferenceModelUnit'):
            bind_unit=bind.get(field)
            if not isinstance(bind_unit,str) or not bind_unit.strip():
                raise ValueError(f'Patch model bind requires a non-empty {field}')
            if not isinstance(provenance.get(field),str) or provenance[field]!=bind_unit:
                raise ValueError(f'Patch model provenance {field} differs from the bind certificate')


def _validate_bind(folder,units):
    from .processor import _calculate_world_transforms
    from .math3d import matrix3_columns_to_quaternion
    path=Path(folder)/'single-hd2-bind.json'
    if not path.exists():
        raise ValueError('Legacy single model has no shared mesh/skeleton bind: reimport the VPK')
    bind=json.loads(path.read_text(encoding='utf-8-sig'))
    _require_current_patch_alignment(folder,bind)
    policy=bind.get('policy')
    if bind.get('version')!=1 or policy not in BIND_POLICIES or bind.get('meshOnlyPostprocessing') is not False:
        raise ValueError('Unsupported single HD2 mesh/skeleton bind policy: reimport the VPK')
    if policy==UNIFORM_ROOT_SCALE_POLICY and bind.get('scaleMode')!=SCALE_MODE_BY_POLICY[policy]:
        raise ValueError('Single HD2 bind scale mode does not match its policy')
    scale=bind.get('modelScale')
    if isinstance(scale,bool) or not isinstance(scale,(int,float)) or not math.isfinite(scale) or not 0<scale<=10:
        raise ValueError('Invalid single HD2 model scale')
    hashes=bind.get('driverHashes',[]);matrices=bind.get('driverWorld',[])
    if not hashes or len(set(hashes))!=len(hashes) or len(hashes)!=len(matrices):
        raise ValueError('Invalid single HD2 bind certificate')
    expected={}
    for h,row in zip(hashes,matrices):
        if len(row)!=16 or any(not math.isfinite(v) for v in row):raise ValueError('Non-finite single bind')
        columns=[row[0:3],row[4:7],row[8:11]]
        scales=[math.sqrt(sum(v*v for v in c)) for c in columns]
        if any(v<1e-8 for v in scales):raise ValueError('Singular single bind scale')
        expected[h]=(row[12:15],matrix3_columns_to_quaternion([[v/s for v in c] for c,s in zip(columns,scales)]),scales)
    for resource,u in units:
        if len(set(u.name_hashes))!=len(u.name_hashes):raise ValueError('Duplicate model node hashes')
        if not set(hashes).issubset(u.name_hashes):raise ValueError(f'Model {resource:016x} lacks the shared HD2 bind')
        if any(any(not math.isfinite(v) for v in t.position+t.rotation+t.scale) or
               any(v<=0 for v in t.scale) for t in u.transforms):
            raise ValueError('Single HD2 model contains non-finite or singular bone scale')
        worlds=_calculate_world_transforms(u.transforms,u.parents)
        for h,(position,rotation,scale) in expected.items():
            world=worlds[u.name_hashes.index(h)]
            if math.dist(position,world.position)>2e-5 or abs(sum(a*b for a,b in zip(rotation,world.rotation)))<1-1e-6 or max(abs(a-b) for a,b in zip(scale,world.scale))>1e-4:
                raise ValueError(f'Model {resource:016x} bind differs from the converted mesh at {h:08x}')
    return bind


def _validate_prepared_model(folder,marker):
    # Versions 2/3 describe a valid shared MESH bind, even though their cached
    # animation policy is obsolete. Re-derive calibration; never execute it.
    folder=Path(folder)
    if (folder/'source-skeleton.json').exists() or marker.get('sourceRigRetained') is True:
        raise ValueError('Single HD2 route cannot consume a dual Source rig')
    policy=marker.get('bindPolicy')
    if marker.get('version') not in (2,3,4) or policy not in BIND_POLICIES:
        raise ValueError('Legacy single model has no shared bind: reimport the VPK and rebuild both packages')
    if policy==UNIFORM_ROOT_SCALE_POLICY and marker.get('scaleMode')!=SCALE_MODE_BY_POLICY[policy]:
        raise ValueError('Single model manifest scale mode does not match its bind policy')
    if marker.get('attachmentLua') is True or marker.get('attachmentSwap') is True:
        raise ValueError('Single HD2 model cannot include a dual attachment policy')
    certificate=folder/'single-hd2-bind.json'
    if not certificate.exists() or hashlib.sha256(certificate.read_bytes()).hexdigest()!=marker.get('bindSha256'):
        raise ValueError('Single model bind certificate changed: reimport the VPK')
    if json.loads(certificate.read_text(encoding='utf-8-sig')).get('policy')!=policy:
        raise ValueError('Single model manifest bind policy differs from its certificate')
    if _model_files(folder)!=marker.get('modelFiles'):
        raise ValueError('Single model payload changed since calibration: reimport the VPK')
    _validate_bind(folder,list(model_units(folder)))


def _read_standard_config(config_path=None):
    candidates=[Path(config_path)] if config_path else [Path(__file__).resolve().parent.parent/'config.toml',Path(__file__).with_name('config.toml')]
    path=next((p.resolve() for p in candidates if p.is_file()),None)
    if path is None:raise FileNotFoundError('Standard config.toml is required for single HD2 animation')
    raw=path.read_bytes();data=tomllib.loads(raw.decode('utf-8-sig'))
    options=dict(rotate_multipliers=True,rotation_compensation=False,ik_correction=True,allow_additive=True,source_arm_constraints=True)
    supplied=data.get('single_skeleton',{})
    if not isinstance(supplied,dict) or set(supplied)-set(options) or any(not isinstance(v,bool) for v in supplied.values()):
        raise ValueError('Invalid single_skeleton processing switches')
    options.update(supplied)
    raw_chains=data.get('ik_chains')
    if not isinstance(raw_chains,dict):raise ValueError('Standard [ik_chains] must be present; no invented arm targets')
    from .processor import IKChainConfig
    chains={}
    for name,row in raw_chains.items():
        if not isinstance(row,dict) or not isinstance(row.get('chain'),list):raise ValueError('Invalid standard IK chain')
        if row.get('policy','fk-target')!='fk-target':raise ValueError('Single HD2 uses standard IK, not experimental/dual policies')
        chains[str(name)]=IKChainConfig(row['chain'],row.get('target_multiplier',1.0))
    return dict(path=path,raw=raw,data=data,options=options,chains=chains,sha256=hashlib.sha256(raw).hexdigest())


def _validate_standard_chains(standard,bone_count):
    if bone_count==90 and not {'l_hand','r_hand','l_foot','r_foot'}.issubset(standard['chains']):
        raise ValueError('Standard single HD2 config must provide both hand and foot IK chains')


def _derive_calibration(units,original,bones,certificate=None):
    policy=certificate.get('policy') if certificate else None
    uniform_scale=policy==UNIFORM_ROOT_SCALE_POLICY
    scale_factor=1.0
    if uniform_scale:
        value=certificate.get('modelScale')
        if isinstance(value,bool) or not isinstance(value,(int,float)) or not math.isfinite(value) or not 0<value<=10:
            raise ValueError('Invalid uniform root scale factor')
        if certificate.get('scaleMode')!=SCALE_MODE_BY_POLICY[UNIFORM_ROOT_SCALE_POLICY]:
            raise ValueError('Single HD2 bind scale mode does not match its policy')
        scale_factor=float(value)
    candidates=[u for _,u in units if set(bones.hashes).issubset(u.name_hashes)]
    if not candidates:raise ValueError('Converted model lacks the complete HD2 animation skeleton')
    helmet_aligned=certificate is not None and certificate.get('skeletonAlignmentPolicy')==HELMET_ALIGNMENT_POLICY
    if helmet_aligned:
        try:reference_id=int(certificate['alignmentReferenceModelUnit'],16)
        except (KeyError,ValueError,TypeError) as error:raise ValueError('Certified Helmet bind reference is missing/invalid') from error
        base=next((u for resource,u in units if resource==reference_id and u in candidates),None)
        if base is None:raise ValueError('The actual certified Helmet Unit is missing from the converted model')
    else:base=candidates[0]
    for u in candidates:
        for h in bones.hashes:
            a,b=base.transforms[base.name_hashes.index(h)],u.transforms[u.name_hashes.index(h)]
            if math.dist(a.position,b.position)>1e-5 or abs(sum(x*y for x,y in zip(a.rotation,b.rotation)))<1-1e-5 or max(abs(x-y) for x,y in zip(a.scale,b.scale))>1e-5:
                raise ValueError('Single model variants have incompatible HD2 binds')
    projected=copy.deepcopy(original)
    for i,h in enumerate(original.name_hashes):
        if h not in base.name_hashes:raise ValueError('Model is missing an original HD2 node')
        bi=base.name_hashes.index(h);bp=base.parents[bi];op=original.parents[i]
        if (None if bp is None else base.name_hashes[bp])!=(None if op is None else original.name_hashes[op]):
            raise ValueError('Single HD2 topology differs from the original batch skeleton')
        is_root=op is None
        if uniform_scale and is_root:
            expected=[v*scale_factor for v in original.transforms[i].scale]
            if max(abs(a-b) for a,b in zip(expected,base.transforms[bi].scale))>1e-5:
                raise ValueError('Uniform root scale changed a root by the wrong factor')
        elif max(abs(a-b) for a,b in zip(original.transforms[i].scale,base.transforms[bi].scale))>1e-5:
            raise ValueError('Single animation cannot compensate changed node scale')
        if h not in bones.hashes and not (uniform_scale and is_root) and (math.dist(original.transforms[i].position,base.transforms[bi].position)>1e-5 or abs(sum(a*b for a,b in zip(original.transforms[i].rotation,base.transforms[bi].rotation)))<1-1e-6):
            raise ValueError('Single batch cannot change an unanimated HD2 helper local bind')
        projected.transforms[i]=copy.deepcopy(base.transforms[bi])
    if uniform_scale:
        from .processor import _calculate_world_transforms
        native_world=_calculate_world_transforms(original.transforms,original.parents)
        model_world=_calculate_world_transforms(base.transforms,base.parents)
        for i,h in enumerate(original.name_hashes):
            bi=base.name_hashes.index(h)
            if any(abs(a*scale_factor-b)>2e-4 for a,b in zip(native_world[i].scale,model_world[bi].scale)):
                raise ValueError('Uniform root scale bind is not a uniform whole-rig scale')
    for name,h in zip(bones.names,bones.hashes):
        if name not in CONTROL_MARKERS:continue
        i=original.name_hashes.index(h)
        if uniform_scale and original.parents[i] is None:continue
        a,b=original.transforms[i],projected.transforms[i]
        if math.dist(a.position,b.position)>2e-5 or abs(sum(x*y for x,y in zip(a.rotation,b.rotation)))<1-1e-6:
            raise ValueError(f'Single HD2 control marker {name} has an incompatible local bind: reimport the VPK with the control-safe converter')
        projected.transforms[i]=copy.deepcopy(a)
    for side in ('l','r'):
        for name in (side+'_elbow',side+'_hand'):
            if name not in bones.names:continue
            i=original.name_hashes.index(bones.hashes[bones.names.index(name)])
            a,b=original.transforms[i].position,projected.transforms[i].position
            length=math.sqrt(sum(v*v for v in a)*sum(v*v for v in b))
            # Helmet_Armor preserves real WORLD positions; a legitimate local direction can differ from the avatar template.
            # Native rotations, finger axes, topology, helper/control locals and exact shared-bind checks remain mandatory.
            if not helmet_aligned and (length<1e-10 or sum(x*y for x,y in zip(a,b))/length<1-1e-6):
                raise ValueError(f'Single HD2 arm {name} is off the native animation axis: reimport the VPK with the axis-safe converter')
    offsets,deltas=calculate_bone_offsets(projected,bones,original,bones,1e-6)
    rotations=calculate_bone_rotation_compensations(projected,bones,original,bones,1e-6)
    validate_native_finger_axes(original,bones,ModConfig(offsets))
    for name,h in zip(bones.names,bones.hashes):
        if 'finger' not in name:continue
        i=original.name_hashes.index(h)
        if abs(sum(x*y for x,y in zip(original.transforms[i].rotation,projected.transforms[i].rotation)))<1-1e-6:
            raise ValueError(f'Single HD2 finger {name} has an incompatible bind rotation: reimport with the finger-safe converter')
    return offsets,deltas,rotations


def _compose_config(calibration,standard,original,bones,units=None):
    offsets,deltas,rotations=calibration;offsets=copy.deepcopy(offsets);deltas=copy.deepcopy(deltas)
    data=standard['data'];names=set(bones.names)
    required=str(data.get('filter',{}).get('required_bone','cape4'))
    if required not in names:raise ValueError('Standard required_bone is not in the single HD2 skeleton')
    distances=data.get('bone_distance_multipliers',{});rotates=data.get('bone_rotate_multipliers',{})
    if not isinstance(distances,dict) or not isinstance(rotates,dict):raise ValueError('Invalid standard multipliers')
    if (set(distances)|set(rotates))-names:raise ValueError('Single HD2 multipliers reference non-HD2 bones')
    for n in distances:
        offsets.setdefault(n,[0.,0.,0.]);deltas.setdefault(n,[0.,0.,0.])
    indices={n:original.name_hashes.index(h) for n,h in zip(bones.names,bones.hashes)}
    _validate_standard_chains(standard,len(bones.names))
    for target,chain in standard['chains'].items():
        if not set([target,*chain.chain]).issubset(names):raise ValueError('Standard IK references a missing single HD2 bone')
        r,m,h=[indices[n] for n in [*chain.chain,target]]
        if original.parents[m]!=r or original.parents[h]!=m:raise ValueError('Standard IK must be a direct two-bone HD2 chain')
    config=ModConfig(offsets,required_bone=required,distance_multipliers=dict(distances),rotate_multipliers=dict(rotates),rotation_compensations=rotations,ik_chains=copy.deepcopy(standard['chains']),finger_axis_policy=FINGER_AXIS_POLICY if any('finger' in n for n in bones.names) else None)
    if units is not None:
        model = next((u for _,u in units if set(bones.hashes).issubset(u.name_hashes)),None)
        if model is None:raise ValueError('Missing actual model bind for single leg IK')
        config.leg_ik_bind_axes = derive_leg_bind_axes(model,bones,config.ik_chains)
    return config,deltas


def _write_effective_config(path,config,deltas):
    if config.offsets or config.rotation_compensations:
        write_generated_config(path,config.offsets,deltas,distance_multipliers=config.distance_multipliers,rotation_compensations=config.rotation_compensations)
        text=path.read_text(encoding='utf-8').replace('required_bone = "cape4"','required_bone = '+json.dumps(config.required_bone))
    else:text='[filter]\nrequired_bone = '+json.dumps(config.required_bone)+'\n[bone_offsets]\n[bone_distance_multipliers]\n'
    for target,chain in sorted(config.ik_chains.items()):
        text+='\n[ik_chains.'+json.dumps(target)+']\nchain = '+json.dumps(chain.chain)+'\ntarget_multiplier = '+json.dumps(chain.target_multiplier)+'\n'
    if config.rotate_multipliers:
        text+='\n[bone_rotate_multipliers]\n'
        for name,value in sorted(config.rotate_multipliers.items()):text+=json.dumps(name)+' = '+repr(value)+'\n'
    if config.finger_axis_policy is not None:
        text+='\n[single_skeleton_contract]\nfinger_axis_policy = '+json.dumps(config.finger_axis_policy)+'\n'
    if config.leg_ik_bind_axes:
        text+='\n[single_leg_ik_bind_axes]\n'
        for name,axis in sorted(config.leg_ik_bind_axes.items()):text+=json.dumps(name)+' = '+json.dumps(axis)+'\n'
    path.write_text(text,encoding='utf-8')
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _chain_rows(config):
    return {n:dict(chain=c.chain,target_multiplier=c.target_multiplier) for n,c in sorted(config.ik_chains.items())}


def _standard_manifest(folder,certificate,units,bones,config,standard,config_sha):
    policy=certificate.get('policy')
    if policy not in BIND_POLICIES:raise ValueError('Unsupported single HD2 bind policy')
    scale_mode=certificate.get('scaleMode',SCALE_MODE_BY_POLICY[policy])
    if scale_mode!=SCALE_MODE_BY_POLICY[policy]:raise ValueError('Single HD2 bind scale mode does not match its policy')
    return dict(skeletonAlignmentPolicy=certificate.get('skeletonAlignmentPolicy'),alignmentReferenceRole=certificate.get('alignmentReferenceRole'),
        alignmentReferenceSourceUnit=certificate.get('alignmentReferenceSourceUnit'),alignmentReferenceModelUnit=certificate.get('alignmentReferenceModelUnit'),
        version=4,bindPolicy=policy,scaleMode=scale_mode,modelFingerprint='toc-and-referenced-payloads-v1',modelScale=certificate['modelScale'],
        bindSha256=hashlib.sha256((Path(folder)/'single-hd2-bind.json').read_bytes()).hexdigest(),modelFiles=_model_files(folder),
        pipelineVersion=PIPELINE_VERSION,fingerSegmentPolicy=FINGER_AXIS_POLICY,legIkRevision=LEG_IK_REVISION,legIkSoftReachRatio=LEG_IK_SOFT_RATIO,legIkBindAxes=config.leg_ik_bind_axes,processingProfile=PROCESSING_PROFILE,skeleton='hd2',sourceRigRetained=False,
        referenceUnit=f'0x{REFERENCE_UNIT:016x}',referenceArchive=REFERENCE_ARCHIVE,modelResources=[f'{i:016x}' for i,_ in units],
        boneCount=len(bones.names),config='single-config.toml',configSha256=config_sha,options=standard['options'],
        standardConfigPath=str(standard['path']),standardConfigSha256=standard['sha256'],ikChains=_chain_rows(config),
        preserveHandBendFrame=False,preserveSourceKeyTimes=False,preserveUnchangedBytes=True,preserveUnmodifiedChannels=False,preservePlaybackTiming=False,preserveReferencePlayback=True,playbackRevision=PLAYBACK_REVISION,frameTimePolicy=FRAME_TIME_POLICY,controlMarkerPolicy="original-hd2-local-v1",attachmentLua=False,attachmentSwap=False,configOrigin='model-bind-plus-standard-processing')


def prepare_model(folder,game_data,config_path=None):
    folder=Path(folder)
    if (folder/'source-skeleton.json').exists():raise ValueError('Single HD2 route cannot consume a dual Source rig')
    units=list(model_units(folder))
    if not units:raise ValueError('No converted HD2 model Units')
    certificate=_validate_bind(folder,units);standard=_read_standard_config(config_path)
    store=PackageStore(Path(game_data));index=ResourceIndex(store,folder/'single-resource-index.sqlite3',{UNIT_TYPE_ID,BONE_TYPE_ID})
    try:
        index.load_or_build();_,entry=index.resolve(REFERENCE_UNIT,UNIT_TYPE_ID);original=UnitData.parse(entry.toc_data)
        _,entry=index.resolve(original.bones_ref,BONE_TYPE_ID);bones=BonesData.parse(entry.toc_data)
        config,deltas=_compose_config(_derive_calibration(units,original,bones,certificate),standard,original,bones,units)
        digest=_write_effective_config(folder/'single-config.toml',config,deltas)
        marker=_standard_manifest(folder,certificate,units,bones,config,standard,digest)
        (folder/'single-skeleton.json').write_text(json.dumps(marker,ensure_ascii=False,indent=2),encoding='utf-8')
        return marker
    finally:
        index.close()
        for suffix in ('','-wal','-shm'):(folder/('single-resource-index.sqlite3'+suffix)).unlink(missing_ok=True)


def _compaction_results(entries,expected_channels,threads):
    if threads==1 or len(entries)<32:
        for entry in entries:
            original=bytes(entry.toc_data)
            candidate,metrics=compact_single_animation(original,expected_channels=expected_channels)
            yield entry,len(original),candidate,metrics
        return
    # Bounded, ordered IPC: do not eagerly pickle all 3180 payloads at once.
    remaining=iter(entries);pending=deque()
    with ProcessPoolExecutor(max_workers=threads) as executor:
        def submit_next():
            entry=next(remaining,None)
            if entry is None:return False
            original=bytes(entry.toc_data)
            pending.append((entry,len(original),executor.submit(compact_single_animation,original,expected_channels)))
            return True
        for _ in range(threads*2):
            if not submit_next():break
        while pending:
            entry,size,future=pending.popleft()
            candidate,metrics=future.result()
            yield entry,size,candidate,metrics
            submit_next()



def _compact_single_entries(entries,expected_channels,progress=None,threads=1):
    """Output-only pass AFTER the complete R2 pose bake. Dual/batch defaults stay unchanged."""
    if isinstance(threads,bool) or not isinstance(threads,int) or not 1<=threads<=16:raise ValueError("threads must be an integer between 1 and 16")
    animation_entries=[e for e in entries if e.type_id==ANIMATION_TYPE_ID]
    if len({e.file_id for e in animation_entries})!=len(animation_entries):raise ValueError("Duplicate single animation output ID")
    stats=dict(profile=OUTPUT_ENCODING_PROFILE,clips=len(animation_entries),normalClips=0,additiveClips=0,
        originalBytes=0,outputBytes=0,removedBytes=0,removedKeysOneBlock=0,
        boundaryFramesEachEnd=BOUNDARY_FRAMES_EACH_END,verified=True)
    rows={}
    for index,(entry,original_size,candidate,metrics) in enumerate(_compaction_results(animation_entries,expected_channels,threads),1):
        # The cutter validates both blocks, initial/header bytes, boundary anchors,
        # exact retained-record hashes and events before returning a candidate.
        entry.toc_data=bytearray(candidate)
        stats['additiveClips' if metrics['additive'] else 'normalClips']+=1
        stats['originalBytes']+=original_size;stats['outputBytes']+=len(candidate)
        stats['removedBytes']+=metrics['removed_bytes'];stats['removedKeysOneBlock']+=metrics['removed_keys_one_block']
        rows[entry.file_id]=dict(id=f'{entry.file_id:016x}',inputBytes=original_size,outputBytes=len(candidate),
            additiveBytePassthrough=metrics['additive'],removedKeysOneBlock=metrics['removed_keys_one_block'])
        if progress:progress('compact',index,len(animation_entries),f'保留播放边界，裁剪恒定轨道 {index}/{len(animation_entries)}')
    return stats,rows


def _output_compaction_contract():
    return dict(outputEncodingProfile=OUTPUT_ENCODING_PROFILE,preserveDenseFrames=False,
        preserveRetainedKeyBytes=True,preserveOriginalScaleRecords=True,additiveBytePassthrough=True,
        boundaryFramesEachEnd=BOUNDARY_FRAMES_EACH_END,constantTrackEquality='serialized-exact-no-epsilon-no-quaternion-sign-folding')


def independent_mode(sample_count,requested):
    """Full single builds are independent by default; samples remain diagnostics."""
    if requested is None:requested=sample_count is None
    if not isinstance(requested,bool):raise ValueError('independent_resources must be a boolean or None')
    if requested and sample_count is not None:raise ValueError('Independent FSM requires full bake; remove --sample-count')
    return requested


def build_project(folder,game_data,output,sample_count=None,threads=2,config_path=None,independent_resources=None,route_model_directory=None):
    independent_resources=independent_mode(sample_count,independent_resources)
    _progress('prepare',0,0,'正在校验单骨架绑定及标准IK配置')
    folder=Path(folder);output=Path(output)
    marker=json.loads((folder/'single-skeleton.json').read_text(encoding='utf-8-sig'))
    _validate_prepared_model(folder,marker)
    certificate=json.loads((folder/'single-hd2-bind.json').read_text(encoding='utf-8-sig'))
    standard=_read_standard_config(config_path);_validate_standard_chains(standard,marker.get('boneCount'))
    if output.exists() and any(output.iterdir()):raise FileExistsError('Single animation output must be empty')
    output.mkdir(parents=True,exist_ok=True)
    store=PackageStore(Path(game_data));index=ResourceIndex(store,output/'resource-index.sqlite3',{UNIT_TYPE_ID,BONE_TYPE_ID,STATE_MACHINE_TYPE_ID,ANIMATION_TYPE_ID})
    playback=None
    report=dict(status='building',legIkRevision=LEG_IK_REVISION,legIkSoftReachRatio=LEG_IK_SOFT_RATIO,pipelineVersion=PIPELINE_VERSION,fingerSegmentPolicy=FINGER_AXIS_POLICY,ikBendPlaneRevision=IK_BEND_PLANE_REVISION,processingProfile=PROCESSING_PROFILE,skeleton='hd2',processor='anim_batch_mod.batch.build_batch_entries',
        standardConfigPath=str(standard['path']),standardConfigSha256=standard['sha256'],options=standard['options'],
        skeletonAlignmentPolicy=certificate.get('skeletonAlignmentPolicy'),alignmentReferenceRole=certificate.get('alignmentReferenceRole'),
        alignmentReferenceModelUnit=certificate.get('alignmentReferenceModelUnit'),
        preserveHandBendFrame=False,preserveSourceKeyTimes=False,preserveUnchangedBytes=True,preserveUnmodifiedChannels=False,preservePlaybackTiming=False,preserveReferencePlayback=True,playbackRevision=PLAYBACK_REVISION,frameTimePolicy=FRAME_TIME_POLICY,controlMarkerPolicy="original-hd2-local-v1",attachmentLua=False,attachmentSwap=False,sourceRigRetained=False,
        inputModelManifestVersion=marker['version'],legacyModelConfigurationIgnored=marker['version']<4,animations=[],gameTested=False,progressProtocol='stderr-v1')
    try:
        _progress('index',0,1,'读取游戏资源索引')
        index.load_or_build(lambda done,total,label:_progress('index',done,total,f'读取游戏资源索引 {done}/{total}') if done%250==0 or done==total else None)
        _progress('index',1,1,'游戏资源索引已就绪')
        _,entry=index.resolve(REFERENCE_UNIT,UNIT_TYPE_ID);original=UnitData.parse(entry.toc_data)
        _,bones_entry=index.resolve(original.bones_ref,BONE_TYPE_ID);bones=BonesData.parse(bones_entry.toc_data)
        units=list(model_units(folder));config,deltas=_compose_config(_derive_calibration(units,original,bones,certificate),standard,original,bones,units)
        effective=output/'effective-single-config.toml';digest=_write_effective_config(effective,config,deltas)
        config=ModConfig.load(effective)
        report.update(configSha256=digest,legIkBindAxes=config.leg_ik_bind_axes,ikChains=_chain_rows(config),boneCount=len(bones.names))
        if independent_resources:
            report['bindSha256']=marker['bindSha256']
            from .independent_animation import route_layouts,resource_namespace
            _,machine=index.resolve(original.state_machine_ref,STATE_MACHINE_TYPE_ID)
            _,native_entry=index.resolve(REFERENCE_UNIT,UNIT_TYPE_ID)
            profile=resource_namespace(digest,marker['bindSha256'],bytes(machine.toc_data)).rsplit('/',1)[-1]
            _progress('route',0,1,'烘焙前校验当前模型与映射来源 Unit')
            certified_layouts=route_layouts(folder,Path(route_model_directory or folder),bones,profile)
            _progress('route',1,1,'模型/映射路由已认证')
        _progress('discover',0,0,'正在收集原生单骨架动画')
        discovery=discover_batch_jobs(store,index,[REFERENCE_ARCHIVE],config,requested_unit_id=REFERENCE_UNIT,include_ik_bones=standard['options']['ik_correction'],
            progress=lambda phase,done,total,label:_progress('discover',0,0,f'正在收集单骨架动画：{label}'))
        if discovery.fatal_issues:raise ValueError('Single animation discovery failed: '+repr(discovery.fatal_issues))
        jobs=discovery.jobs;report['available_animations']=len(jobs)
        playback=NormalPlaybackReference.bundled()
        playback.validate_ids([j.animation_id for j in jobs])
        report.update(playback.report())
        if sample_count is not None:
            if not 1<=sample_count<=len(jobs):raise ValueError('Invalid sample count')
            jobs=jobs[:sample_count];report['sampleOnly']=True
        report['expected_animations']=len(jobs);report['threads']=threads;report['executor']='process' if threads>1 else 'serial'
        _progress('animation',0,len(jobs),f'单骨架动画 0/{len(jobs)}')
        def progress(phase,done,total,label):_progress(phase,done,total,f'单骨架动画 {done}/{total}')
        o=standard['options']
        # The template overrides these native sparse/timing switches for normal
        # clips. Keep them enabled for the accepted additive byte-passthrough path.
        build=build_batch_entries(index,jobs,config,allow_additive=o['allow_additive'],progress=progress,apply_rotate_multipliers=o['rotate_multipliers'],
            apply_rotation_compensations=o['rotation_compensation'],apply_ik_correction=o['ik_correction'],add_unit=False,threads=threads,use_processes=True,
            preserve_hand_bend_frame=False,preserve_source_key_times=True,preserve_unmodified_channels=True,source_arm_constraints=o['source_arm_constraints'],preserve_playback_timing=True,preserve_unchanged_bytes=True,playback_reference_loader=playback.read,stabilize_leg_ik=True)
        if build.fatal_issues or len(build.animations)!=len(jobs):raise ValueError('Incomplete single batch build: '+repr(build.fatal_issues))
        compaction,compacted_rows=_compact_single_entries(build.entries,len(bones.names),_progress,threads=threads)
        if set(compacted_rows)!={r.animation_id for r in build.animations}:raise ValueError('Single compaction coverage differs from batch output')
        report.update(_output_compaction_contract());report['animationCompaction']=compaction;report['compactionThreads']=threads if threads>1 and len(build.animations)>=32 else 1
        _progress('package',0,0,'正在写入单骨架动画包')
        staging=output/'runtime-incomplete';staging.mkdir()
        if independent_resources:
            from .independent_animation import emit
            paths=emit(folder,Path(route_model_directory or folder),staging,build.entries,machine,native_entry,bones,report,index,certified_layouts=certified_layouts)
        else:
            paths=write_output_patch(store,SimpleNamespace(output=staging,patch_index=2,force=False),build.entries)
        _progress('verify',0,0,'正在校验单骨架动画包')
        ids=[r.animation_id for r in build.animations]
        if not independent_resources:verify_patch(paths[0],ids)
        counts={struct.unpack_from('<I',e.toc_data,4)[0] for e in build.entries if e.type_id==ANIMATION_TYPE_ID}
        if counts!={len(bones.names)}:raise ValueError('Single batch changed HD2 channel count')
        (staging/'single-config.toml').write_bytes(effective.read_bytes());(staging/'standard-input.toml').write_bytes(standard['raw'])
        certificate=json.loads((folder/'single-hd2-bind.json').read_text(encoding='utf-8-sig'))
        runtime_marker=_standard_manifest(folder,certificate,units,bones,config,standard,digest)
        runtime_marker.update(playback.report());runtime_marker.update(_output_compaction_contract());runtime_marker["ikBendPlaneRevision"]=IK_BEND_PLANE_REVISION
        runtime_marker.update(inputModelManifestVersion=marker['version'],inputModelConfigSha256=marker.get('configSha256'),legacyModelConfigurationIgnored=marker['version']<4)
        (staging/'single-skeleton.json').write_text(json.dumps(runtime_marker,ensure_ascii=False,indent=2),encoding='utf-8')
        staging.rename(output/'runtime')
        report.update(status='complete',legIkEvaluations=sum(r.modification.leg_ik_evaluations for r in build.animations),legIkMaxTargetDisplacement=max((r.modification.leg_ik_max_target_displacement for r in build.animations),default=0),armTargetProjections=sum(r.modification.arm_target_projections for r in build.animations),
            armRequestedTargetMaxDistance=max((r.modification.arm_requested_target_max_distance for r in build.animations),default=0),
            armTargetPolicy='source-angle-standard-ray-v1' if o['source_arm_constraints'] else 'legacy-world',ikEvaluations=sum(r.modification.ik_evaluations for r in build.animations),ikCorrections=sum(r.modification.ik_corrections for r in build.animations),
            ikMaxErrorBefore=max((r.modification.ik_max_error_before for r in build.animations),default=0),ikMaxErrorAfter=max((r.modification.ik_max_error_after for r in build.animations),default=0),
            animations=[compacted_rows[i] for i in ids],files=[dict(name=p.name,sha256=hashlib.sha256((output/'runtime'/p.name).read_bytes()).hexdigest()) for p in paths])
        return report
    except BaseException as error:
        report.update(status='failed',error=str(error));raise
    finally:
        if playback is not None:playback.archive.close()
        index.close();(output/'build-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
        if report['status']=='complete':_progress('complete',1,1,'单骨架动画打包完成')


def main(argv=None):
    p=argparse.ArgumentParser(description='Standard anim_batch_mod single HD2 skeleton packaging')
    p.add_argument('action',choices=['prepare-model','build']);p.add_argument('--model-directory',required=True,type=Path)
    p.add_argument('--game-data',required=True,type=Path);p.add_argument('--config',type=Path);p.add_argument('--output',type=Path);p.add_argument('--sample-count',type=int)
    p.add_argument('--threads',type=parse_thread_count,default=2)
    resources=p.add_mutually_exclusive_group()
    resources.add_argument('--independent-resources',action='store_true',default=None,help='Default for full builds: independent animation IDs + extra FSM + automatic Chef routing')
    resources.add_argument('--legacy-native-resources',dest='independent_resources',action='store_false',help='Explicit legacy diagnostic only: overrides native animation IDs; never use with other models')
    p.add_argument('--route-model-directory',type=Path,help='Model root including certified Overwrite aliases')
    a=p.parse_args(argv)
    if a.action=='prepare-model':report=prepare_model(a.model_directory,a.game_data,a.config)
    else:
        if a.output is None:p.error('build requires --output')
        report=build_project(a.model_directory,a.game_data,a.output,a.sample_count,a.threads,config_path=a.config,independent_resources=a.independent_resources,route_model_directory=a.route_model_directory)
    print(json.dumps(report,ensure_ascii=False));return 0
