"""Independent animation/FSM companions. No original-key overrides or game writes.
The full bake remains unchanged; only parsed FSM animation slots are rekeyed.
"""
from __future__ import annotations
import copy,hashlib,json,struct
from dataclasses import replace
from pathlib import Path
from .archive import TocArchive,InlinePatchWriter
from .constants import ANIMATION_TYPE_ID,STATE_MACHINE_TYPE_ID,UNIT_TYPE_ID
from .formats import UnitData,parse_state_machine_animation_ids
NATIVE_ID=0x4d1c334d294dfa97
NATIVE_NAME='content/fac_helldivers/cha_avatar/avatar_helldiver'
LUA_TYPE=0xa14e8dfa2cd117e2
MODULE='mods/hd2modmanager/independent_armor_animation_auto'
LEGACY_MODULE='mods/hd2modmanager/armor_animation_route_test_r1'
IMPORT_REVISION='independent-import-mapping-r1'
PROFILE_MAGIC='--[=[HD2-Route-Profile-v1\n'
CONTRACT='independent-animation-extra-fsm-v1'
def sha(raw):return hashlib.sha256(raw).hexdigest()
def hash64(text):
 data=text.encode('utf-8');m=0xc6a4a7935bd1e995;mask=(1<<64)-1;h=(len(data)*m)&mask
 for i in range(0,len(data)//8*8,8):
  k=int.from_bytes(data[i:i+8],'little');k=k*m&mask;k^=k>>47;k=k*m&mask;h=(h^k)*m&mask
 tail=data[len(data)//8*8:]
 if tail:h=(h^int.from_bytes(tail,'little'))*m&mask
 h^=h>>47;h=h*m&mask;h^=h>>47;return h

def animation_slots(raw):
 def bounds(at,size):
  if at<0 or size<0 or at+size>len(raw):raise ValueError('FSM table out of bounds')
 bounds(0,76);n,base=struct.unpack_from('<II',raw,4);bounds(base,4)
 if n>128 or struct.unpack_from('<I',raw,base)[0]!=n:raise ValueError('FSM layers invalid')
 bounds(base+4,n*4);slots=set()
 for i in range(n):
  layer=base+struct.unpack_from('<I',raw,base+4+4*i)[0];bounds(layer,12)
  count=struct.unpack_from('<I',raw,layer+8)[0];bounds(layer+12,count*4)
  for j in range(count):
   state=layer+struct.unpack_from('<I',raw,layer+12+4*j)[0];bounds(state,20)
   size,offset=struct.unpack_from('<II',raw,state+12);bounds(state+offset,size*8)
   slots.update(state+offset+8*k for k in range(size))
 return sorted(slots)

def clone_machine(raw,mapping):
 slots=animation_slots(raw);result=bytearray(raw)
 for at in slots:
  old=struct.unpack_from('<Q',raw,at)[0]
  if old not in mapping:raise ValueError(f'FSM dependency not baked: {old:016x}')
  struct.pack_into('<Q',result,at,mapping[old])
 restored=bytearray(result)
 for at in slots:restored[at:at+8]=raw[at:at+8]
 if restored!=raw:raise ValueError('FSM bytes changed outside parsed reference slots')
 if set(parse_state_machine_animation_ids(result))!={mapping[x] for x in parse_state_machine_animation_ids(raw)}:raise ValueError('FSM dependency closure differs')
 return bytes(result),slots

def layout(raw,bones,role,profile=None):
 u=UnitData.parse(raw);nodes=[]
 for name in ('root','boss','hips'):
  h=bones.hashes[bones.names.index(name)]
  if u.name_hashes.count(h)!=1:raise ValueError('Ambiguous/missing anchor '+name)
  i=u.name_hashes.index(h);nodes.append(dict(name=name,index=i+1,offlineIndex=i))
 result=dict(kind='native_avatar' if role=='native' else 'independent_model',role=role,count=len(u.parents),nodes=nodes,unitPayloadSha256=sha(raw))
 if profile:result['profile']=profile
 return result

def chef_patch_bytes(payload, module):
 total=(192+len(payload)+15)&~15;raw=bytearray(total)
 if len(payload)>4*1024*1024:raise ValueError('Chef Lua resource ceiling exceeded')
 struct.pack_into('<III',raw,0,0xf0000011,1,1);struct.pack_into('<Q',raw,32,total)
 struct.pack_into('<QQII',raw,80,LUA_TYPE,1,16,16);struct.pack_into('<QQQ',raw,104,hash64(module),LUA_TYPE,192)
 struct.pack_into('<I',raw,160,len(payload));struct.pack_into('<II',raw,172,16,16);raw[192:192+len(payload)]=payload
 if bytes(TocArchive.parse_parts(raw).get_entry(hash64(module),LUA_TYPE).toc_data)!=payload:
  raise ValueError('Profile registration patch readback differs')
 return bytes(raw)

def chef_patch(path,payload,module):
 if path.name.split('.')[0]!='9ba626afa44a3aa3':raise ValueError('Chef only discovers boot archive')
 path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(chef_patch_bytes(payload,module))
 paths=[path,Path(str(path)+'.gpu_resources'),Path(str(path)+'.stream')]
 for p in paths[1:]:p.write_bytes(b'')
 return paths


def lua(value):
 if value is None:return 'nil'
 if value is True:return 'true'
 if value is False:return 'false'
 if isinstance(value,(float,int)):return repr(value)
 if isinstance(value,str):return json.dumps(value,ensure_ascii=True)
 if isinstance(value,list):return '{'+','.join(map(lua,value))+'}'
 return '{'+','.join('['+lua(str(k))+']='+lua(v) for k,v in sorted(value.items()))+'}'

def _unit_skeleton_identity(raw):
 offset,=struct.unpack_from('<I',raw,52)
 count,=struct.unpack_from('<I',raw,offset)
 end=offset+16+136*count  # local/world transforms, parents and name hashes
 if offset<56 or not count or end>len(raw):raise ValueError('Invalid Unit transform table')
 return raw[8:16],raw[32:40],raw[offset:end]

def route_layouts(folder,route_root,bones,profile):
 sections=json.loads((folder/'sections.json').read_text('utf-8-sig'));roles={int(x['fileId'],16):x['slot'] for x in sections['units']}
 sources={};raw_by_id={};layouts={}
 def entries(directory):
  paths=sorted((p for p in directory.glob('*.patch_*') if p.name.rsplit('_',1)[-1].isdigit()),
               key=lambda p:(p.name.rsplit('_',1)[0],int(p.name.rsplit('_',1)[-1])))
  found={}
  for p in paths:
   for e in TocArchive.parse_parts(p.read_bytes(),load_external_data=False).entries_of_type(UNIT_TYPE_ID):
    found[e.file_id]=e
  return found.values()
 for e in entries(folder):
  if e.file_id in roles:
   raw=bytes(e.toc_data);sources[sha(raw)]=roles[e.file_id];raw_by_id[e.file_id]=raw
   layouts[f'{e.file_id:016x}']=layout(raw,bones,roles[e.file_id],profile)
 directory=route_root if route_root.name=='Overwrite' else route_root/'Overwrite'
 if directory.is_dir():
  compiled=entries(directory)
  if compiled:
   # SectionalCompiler writes target -> source, including Helmet geometry routed
   # into a Torso slot. Section disabling changes TOC but must not change the rig.
   map_path=directory/'sections.json'
   mapping={int(row['fileId'],16):int(row.get('sourceUnit') or row['fileId'],16)
            for row in json.loads(map_path.read_text('utf-8-sig'))['units']} if map_path.is_file() else {}
   mapped_torso=False
   for e in compiled:
    raw=bytes(e.toc_data);source=mapping.get(e.file_id)
    if source in raw_by_id:
     if _unit_skeleton_identity(raw)!=_unit_skeleton_identity(raw_by_id[source]):
      raise ValueError(f'Compiled Unit {e.file_id:016x} no longer matches the mapped source rig {source:016x}')
     role=roles[source]
    else:
     # Older compilers did not emit the map. Only accept exact payload aliases.
     role=sources.get(sha(raw))
    if role:
     layouts[f'{e.file_id:016x}']=layout(raw,bones,role,profile)
     if role=='Torso':mapped_torso=True
    else:
     layouts.pop(f'{e.file_id:016x}',None)
   if not mapped_torso:raise ValueError('Active Overwrite has no byte-certified torso alias or matching compiler provenance')
 if not any(x['role']=='Torso' for x in layouts.values()):raise ValueError('Route has no certified torso layout')
 return layouts

def resource_namespace(config_sha,bind_sha,machine_raw):
 return 'mods/hd2modmanager/single/'+sha((config_sha+bind_sha+sha(machine_raw)).encode())[:32]

def render_router(cfg):
 source=Path(__file__).parent/'runtime-lua';code=(source/'armor_animation_auto_entry.lua').read_text('utf-8-sig')
 if not code.startswith('-- HD2-Addon: '+LEGACY_MODULE):raise ValueError('Independent router entry header changed')
 for marker in ('-- INSERT AUTO ROUTER','-- INSERT ASSET GATE','-- INSERT AUTO PROFILE','local gate=Gate.new(cfg,emit)'):
  if code.count(marker)!=1:raise ValueError('Independent router template marker missing or duplicated: '+marker)
 code=code.replace('-- INSERT AUTO ROUTER',(source/'armor_animation_auto.lua').read_text('utf-8-sig')).replace('-- INSERT ASSET GATE',(source/'armor_animation_asset_gate.lua').read_text('utf-8-sig')).replace('-- INSERT AUTO PROFILE','return '+lua(cfg))
 code=code.replace('local gate=Gate.new(cfg,emit)',(source/'armor_animation_registry.lua').read_text('utf-8-sig')+'\nRegistry.discover(cfg,emit)\nlocal gate=Gate.new(cfg,emit)')
 # Production companions must not be shadowed by the static R1-R8 test addon.
 # Keep one common, byte-identical router across all independent model packages.
 code=code.replace(LEGACY_MODULE,MODULE).replace('__hd2_armor_animation_auto_r5','__hd2_independent_armor_animation_auto')
 code=code.replace('hd2_armor_animation_auto_R5_','hd2_armor_animation_auto_Independent_').replace('armor_animation_route_epoch_r5.txt','armor_animation_route_epoch_independent.txt')
 if '-- INSERT ' in code or not code.startswith('-- HD2-Addon: '+MODULE):raise ValueError('Incomplete independent router assembly')
 return code

def emit(folder,route_root,staging,entries,machine,native_entry,bones,report,index,certified_layouts=None,include_auto_lua=False):
 raw=bytes(machine.toc_data);namespace=resource_namespace(report['configSha256'],report['bindSha256'],raw)
 profile=namespace.rsplit('/',1)[-1];path=namespace+'/state_machine';mapping={e.file_id:hash64(namespace+f'/animations/{e.file_id:016x}') for e in entries if e.type_id==ANIMATION_TYPE_ID}
 if len(mapping)!=3180:raise ValueError('Independent companion requires full 3180 bake; sample stays legacy diagnostic')
 keys=[(n,ANIMATION_TYPE_ID)for n in mapping.values()]+[(hash64(path),STATE_MACHINE_TYPE_ID)]
 if len(keys)!=len(set(keys)) or set(mapping)&set(mapping.values()):raise ValueError('Independent ID collision')
 for fid,tid in keys:
  if index.connection.execute('select 1 from resources where file_id=? and type_id=? limit 1',(struct.pack('<Q',fid),struct.pack('<Q',tid))).fetchone():raise ValueError('Namespace collides with native resource')
 cloned,slots=clone_machine(raw,mapping)
 new_machine=replace(machine,file_id=hash64(path),toc_data=bytearray(cloned))
 arc=index.load_archive('18235e0c9ec0e636')
 writer=InlinePatchWriter(arc,staging/'18235e0c9ec0e636.patch_0',{ANIMATION_TYPE_ID:len(mapping)})
 try:
  for e in entries:
   if e.type_id==ANIMATION_TYPE_ID:
    # Metadata-only rekey + bounded streaming; no second full-bake buffer.
    writer.append(replace(e,file_id=mapping[e.file_id]))
  files=list(writer.finish())
 finally:writer.close()
 files+=list(arc.write_patch(staging/'18235e0c9ec0e636.patch_1',[new_machine]))
 cfg=dict(originalMachine=NATIVE_NAME,scanSeconds=.5,matchSeconds=.25,warmupSeconds=1,stableSeconds=1,sceneStableSeconds=1,maxActors=16,maxModels=64,detachSeconds=2,sampleSeconds=2,positionTolerance=.003,basisTolerance=.003,layerCount=struct.unpack_from('<I',raw,4)[0],assetCheckSeconds=5,variableNames=['speed','move_speed','movement_speed','movement_angle','move_x','move_y','locomotion_speed','stance','aim','aim_weight','crouch','prone','is_aiming','is_crouching','is_prone'],profiles={},layouts={},profileSummary=[],machineIds={NATIVE_NAME:f'{NATIVE_ID:016x}'})
 cfg['layouts'][f'{NATIVE_ID:016x}']=layout(bytes(native_entry.toc_data),bones,'native')
 full=copy.deepcopy(cfg);full['layouts'].update(certified_layouts if certified_layouts is not None else route_layouts(folder,route_root,bones,profile));full['profiles'][profile]=dict(machine=path,machineId=f'{hash64(path):016x}',animationIdsHex=''.join(f'{mapping[x]:016x}'for x in sorted(mapping)))
 full['machineIds'][path]=f'{hash64(path):016x}';full['profileSummary']=[dict(id=profile,bindSha256=report['bindSha256'],effectiveConfigSha256=report['configSha256'])]
 from .independent_profile_workflow import managed_resources,chef_patch_many,metadata_fields,mark_profile_data_only
 payload=lambda t:struct.pack('<II',len(t.encode()),2)+t.encode()
 if include_auto_lua:
  # Legacy/diagnostic only: new full builds intentionally ship no automatic Lua.
  files+=chef_patch_many(staging/'9ba626afa44a3aa3.patch_0',managed_resources())
 registration=PROFILE_MAGIC+json.dumps(full,separators=(',',':'),ensure_ascii=True)+'\n]=]\nreturn {}'
 files+=chef_patch(staging/'9ba626afa44a3aa3.patch_1',payload(registration),namespace+'/route_profile')
 meta=dict(contract=CONTRACT,namespace=namespace,independentAnimationCount=len(mapping),extraStateMachineCount=1,parsedReferenceSlots=len(slots),originalAnimationOverrides=0,originalStateMachineOverrides=0,extraSkeletonPatch='18235e0c9ec0e636.patch_1',profilePatch='9ba626afa44a3aa3.patch_1',importRevision=IMPORT_REVISION,routerModule=MODULE,routerResourceId=f'{hash64(MODULE):016x}',consumerFileNaming='archive-local-contiguous-v1',sourceUnitMappingSupported=True,legacyTestRoutersMutuallyExclusive=True,routeModelDirectory=str(route_root),bindSha256=report['bindSha256'],configSha256=report['configSha256'],baselineMachineSha256=sha(raw),payloadUnchanged=True,gameTested=False)
 meta.update(metadata_fields(profile,namespace))
 if include_auto_lua:
  meta['autoLuaEnabled']=True;meta['autoLuaPatch']='9ba626afa44a3aa3.patch_0';meta['routerMode']='managed-registry'
 else:
  mark_profile_data_only(meta)
 (staging/'independent-animation.json').write_text(json.dumps(meta,indent=2),encoding='utf-8');(staging/'animation-route-profile.json').write_text(json.dumps(full,indent=2),encoding='utf-8')
 report['independentResources']=meta
 inverse={new:old for old,new in mapping.items()};source_entries={e.file_id:e for e in entries if e.type_id==ANIMATION_TYPE_ID}
 for p in files:
  if p.suffix in ('.stream','.gpu_resources'):continue
  a=TocArchive.parse_parts(p.read_bytes(),Path(str(p)+'.gpu_resources').read_bytes(),Path(str(p)+'.stream').read_bytes())
  for e in a.entries_of_type(ANIMATION_TYPE_ID):
   old=inverse[e.file_id];original=source_entries[old]
   if bytes(e.toc_data)!=bytes(original.toc_data):raise ValueError('Rekey altered baked animation bytes')
 return files
