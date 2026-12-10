-- HD2-Addon: mods/hd2modmanager/physbone
-- HD2 物理骨骼运行时（外置包，单文件）
-- 由 HD2 Mod Manager 生成。compat 库已内联，直接放进 mod 库即可。
-- 需要游戏里已部署带物理参数的 patch（转换时 embed 过容器）。
-- 2026-11-05 拆分：挂点动态修正已独立为 hd2attachmentfix.lua，本包只负责物理。

local __hd2_loader = ...
local __hd2_chef = type(__hd2_loader) == 'table' and __hd2_loader.loader == 'Chef Shared Loader'
if __hd2_chef and HD2Runtime and type(HD2Runtime.mod)=='function' then
    pcall(HD2Runtime.mod,{id='hd2modmanager.native-first-physics-consumer'})
end
-- R18: lookup data lives in headerless LUA resources inside this Chef patch.
-- Only this bounded scanner/parser stays in the solver; no engine calls here.
local R18=(function()
 local CFG_IDS={ avatar='8cbef2a78d16aa28',
 physics='8148d8f52d4ff658',
 rules='a2673837423ae1c8',
 legacy='b2617acc15e40cba',
 catalog='7b944f343106e288' }
 local CFG_HEAD={ avatar="-- HD2-R18-Config: avatar v1",
 physics="-- HD2-R18-Config: physics v1",
 rules="-- HD2-R18-Config: rules v1",
 legacy="-- HD2-R18-Config: legacy v1",
 catalog="-- HD2-R18-Config: catalog v1" }
 local TYPE_LO,TYPE_HI=0x2CD117E2,0xA14E8DFA
 local function u32(s,i)
  local a,b,c,d=s:byte(i,i+3);if not d then return nil end
  return a+b*256+c*65536+d*16777216
 end
 local function off64(s,i)
  local lo=u32(s,i);local hi=u32(s,i+4)
  if not lo or not hi then return nil end
  return lo+hi*4294967296
 end
 local function raw64(hex)
  local out={};for at=15,1,-2 do out[#out+1]=string.char(tonumber(hex:sub(at,at+1),16))end
  return table.concat(out)
 end
 local WANTED={}
 for name,hex in pairs(CFG_IDS)do WANTED[raw64(hex)]=name end
 local function read_at(f,offset,count)
  local ok=f:seek('set',offset);if not ok then return nil end
  local good,data=pcall(f.read,f,count);if not good then return nil end
  return data
 end
 local function scan_file(file)
  local ok,f=pcall(io.open,file,'rb');if not ok or not f then return false end
  local function done(v)pcall(f.close,f);return true,v end
  local h=read_at(f,0,72)
  if not h or #h<72 or u32(h,1)~=0xF0000011 then return done(nil) end
  local nt,ne=u32(h,5),u32(h,9)
  if not nt or not ne or nt>64 or ne>200000 then return done(nil) end
  local block=read_at(f,72,nt*32+ne*80)
  if not block or #block<nt*32+ne*80 then return done(nil) end
  local got={}
  for i=0,ne-1 do
   local at=nt*32+i*80
   local name=WANTED[block:sub(at+1,at+8)]
   if name and not got[name]
      and u32(block,at+9)==TYPE_LO and u32(block,at+13)==TYPE_HI then
    local off=off64(block,at+17);local size=u32(block,at+57)
    if off and size and size>=8 and size<=4*1024*1024 then
     local body=read_at(f,off,size)
     if body and #body==size then
      local n=u32(body,1);local kind=u32(body,5)
      if kind==2 and n==size-8 then
       local code=body:sub(9);local head=CFG_HEAD[name]
       if code:sub(1,#head)==head then got[name]=code end
      end
     end
    end
   end
  end
  return done(got)
 end
 local cache,path={},nil
 local function locate(names)
  local want,left={},0
  for _,name in ipairs(names)do if not want[name]then want[name]=true;left=left+1 end end
  local found,have={},0
  for _,archive in ipairs({'9ba626afa44a3aa3','18235e0c9ec0e636'})do
   local misses=0
   for n=0,4095 do
    local file='data/'..archive..'.patch_'..n
    local exists,got=scan_file(file)
    if exists then
     misses=0
     if got and next(got)then path=path or file end
     if got then for name,code in pairs(got)do
      if want[name] and not found[name]then found[name]=code;have=have+1 end
     end end
     if have==left then return found end
    else
     misses=misses+1;if misses>=64 then break end
    end
   end
  end
  return nil
 end
 local function fields(code)
  local out={}
  for line in code:gmatch('[^\r\n]+')do
   if line:sub(1,1)~='-' then
    local row={}
    for field in (line..'|'):gmatch('([^|]*)|')do row[#row+1]=field end
    out[#out+1]=row
   end
  end
  return out
 end
 local function list(text)
  local out={}
  for item in ((text or '')..','):gmatch('([^,]*),')do
   if #item>0 then out[#out+1]=item end
  end
  return out
 end
 local function parse_avatar(code)
  local cfg={profiles={},layouts={},variants={},machineIds={},profileSummary={}}
  for _,row in ipairs(fields(code))do
   local tag=row[1]
   if tag=='V'then cfg.configVersion=tonumber(row[2])
   elseif tag=='B'then cfg[row[2]]=row[3]=='1'
   elseif tag=='N'then cfg[row[2]]=tonumber(row[3])
   elseif tag=='S'then cfg[row[2]]=row[3]
   elseif tag=='A'then cfg[row[2]]=list(row[3])
   elseif tag=='P'then
    local prof={machine=row[3],machineId=row[4],animCount=tonumber(row[5])or 0,
     samples=list(row[6]),bindSha256=row[7],effectiveConfigSha256=row[8],
     modelNodes=tonumber(row[9]),modelScale=tonumber(row[10]),animArchive=row[11]}
    cfg.profiles[row[2]]=prof
    cfg.profileSummary[row[2]]={bindSha256=prof.bindSha256,effectiveConfigSha256=prof.effectiveConfigSha256,
     machine=prof.machine,machineId=prof.machineId,modelNodes=prof.modelNodes,modelScale=prof.modelScale}
   elseif tag=='M'then cfg.machineIds[row[2]]=row[3]
   elseif tag=='L'then
    local nodes={}
    for _,item in ipairs(list(row[8]))do
     local name,index=item:match('^(.-):(%d+)$')
     if name then local n=tonumber(index);nodes[#nodes+1]={name=name,index=n,offlineIndex=n>0 and n-1 or -1} end
    end
    local spec={kind=row[3],role=row[4],count=tonumber(row[6]),unitPayloadSha256=row[7]}
    if row[6]=='*'then spec.anyCount=true end
    if row[5]~=''then spec.profile=row[5] end
    if #nodes>0 then spec.nodes=nodes end
    local base,count=row[2]:match('^([^:]+):(%d+)$')
    if base then
     cfg.variants[base]=cfg.variants[base]or{}
     cfg.variants[base][tonumber(count)]=spec
    else cfg.layouts[row[2]]=spec end
   end
  end
  return cfg
 end
 local function parse_physics(code)
  local cfg={layouts={},carriers={},skirts={},springAxes={}}
  local function numbers(text)
   local out={};for value in (text or ''):gmatch('[^,]+')do
    local n=tonumber(value);if not n or n~=n or math.abs(n)==math.huge then return nil end
    out[#out+1]=n
   end;return out
  end
  for _,row in ipairs(fields(code))do
   if row[1]=='V'then cfg.configVersion=tonumber(row[2])
   elseif row[1]=='J'then
    local axis,bind,anchorBind=numbers(row[8]),numbers(row[9]),numbers(row[10])
    local node,count,anchorNode=tonumber(row[4]),tonumber(row[5]),tonumber(row[7])
    if axis and #axis==3 and bind and #bind==12 and anchorBind and #anchorBind==12
       and node and count and anchorNode and node%1==0 and count%1==0 and anchorNode%1==0
       and node>=1 and node<=count and anchorNode>=1 and anchorNode<=count
       and row[2]:match('^%x%x%x%x%x%x%x%x%x%x%x%x%x%x%x%x$') then
     local rows=cfg.springAxes[row[2]]or{};cfg.springAxes[row[2]]=rows
     if rows[row[3]]==nil then rows[row[3]]={axis=axis,bind=bind,anchorBind=anchorBind,
      node=node,count=count,anchorNode=anchorNode,anchor=row[6]} end
    end
   elseif row[1]=='C'then cfg.carriers[#cfg.carriers+1]={label=row[2],spring=row[3],driver=row[4]}
   elseif row[1]=='S'then cfg.skirts[row[2]]={helper=row[3],child=row[4],control=row[5]}
   elseif row[1]=='L'then
    local spec={kind=row[3],count=tonumber(row[5]),unitPayloadSha256=row[7]}
    if row[4]~=''then spec.profile=row[4] end
    if row[6]~=''then spec.driverContractKey=row[6] end
    cfg.layouts[row[2]]=spec
   end
  end
  return cfg
 end
 local loaded={}
 local function load(names)
  local out={};local missing={}
  for _,name in ipairs(names)do
   if loaded[name]then out[name]=loaded[name]else missing[#missing+1]=name end
  end
  if #missing>0 then
   local need=locate(missing)
   if not need then
    return nil,'R18 config resources not found in data/*.patch_* (is this an R18 delivery patch?)'
   end
   for _,name in ipairs(missing)do
     local code=need[name]
     if not code then return nil,'missing R18 config resource: '..name end
     local parsed
     if name=='avatar'then parsed=parse_avatar(code)
     elseif name=='physics'then parsed=parse_physics(code)
     else
      local fn,err=loadstring(code,'@r18/'..name)
      if not fn then return nil,'R18 config compile failed: '..name..': '..tostring(err) end
      local ok,value=pcall(fn)
      if not ok or type(value)~='table'then return nil,'R18 config run failed: '..name..': '..tostring(value) end
      parsed=value
     end
     loaded[name]=parsed;out[name]=parsed
   end
  end
  return out,path
 end
 return {load=load,ids=CFG_IDS,headers=CFG_HEAD,path=function()return path end}
end)()
local R18cfg,R18why=R18.load({'physics','rules','legacy','catalog'})
if not R18cfg then
 pcall(print,'[R18] physical config unavailable: '..tostring(R18why))
 local function r18_unavailable()end
 return{version='2.3.40-r28.2.native-first-v22',update=r18_unavailable,render=r18_unavailable}
end
-- R15 R2: each Chef addon writes one control file. No cross-VM Lua tables.
local R15={physical=true,vrd=true,avatar=true,scanRequest=0,scanSerial=0,joinSerial=0,
 redeploySerial=0,skeletonSerial=0,vrdRequestSerial=0,vrdCancelSerial=0,stamp=0,alignments={}}
rawset(_G,'__HD2_R15_CONTROL',R15)
local function r15_time()
 local st=rawget(_G,'stingray');local a=type(st)=='table'and st.Application
 if a and type(a.time_since_launch)=='function'then
  local ok,t=pcall(a.time_since_launch);if ok and type(t)=='number'and t==t then return t end
 end
end
local function r15_quote(s)
 return '"'..tostring(s or''):gsub('[%z\1-\31\\"]',function(c)
  if c=='"'then return '\\"'end;if c=='\\'then return '\\\\'end
  return string.format('\\u%04x',string.byte(c))
 end)..'"'
end
local function r15_state(loader,event,detail)
 if type(loader)~='table'or not loader.log_directory or not R15.stateFile then return end
 local ok,h=pcall(io.open,loader.log_directory..'/'..R15.stateFile,'a');if not ok or not h then return end
 local line='{"t":'..tostring(r15_time()or-1)..',"event":'..r15_quote(event)
  ..',"detail":'..r15_quote(detail)..',"physical":'..tostring(R15.physical)
  ..',"vrd":'..tostring(R15.vrd)..',"avatar":'..tostring(R15.avatar)
  ..',"skeletonSerial":'..tostring(R15.skeletonSerial or 0)..',"stamp":'..tostring(R15.stamp or 0)..'}\n'
 pcall(function()h:write(line);h:close()end)
end
local function r15_path(loader,owner)
 if type(loader)~='table'or type(loader.log_directory)~='string'or not R15.controlFile then return end
 return loader.log_directory..'/'..R15.controlFile:gsub('%.json$','')..'-'..owner..'.json'
end
local function r15_read(loader,owner)
 local p=r15_path(loader,owner);if not p then return end
 local ok,h=pcall(io.open,p,'r');if not ok or not h then return end
 local good,s=pcall(function()local v=h:read(65536);h:close();return v end)
 if not good or type(s)~='string'or not s:find('format=HD2_R15_R2',1,true)then return end
 local d={raw=s};for line in s:gmatch('[^\r\n]+')do local k,v=line:match('^([%w_]+)=(.*)$');if k then d[k]=v end end
 if d.owner~=owner then return end;return d
end
local function r15_n(s)local n=tonumber(s);if n and n==n and n>=0 and n<1e12 then return n end;return 0 end
local function r15_control_write(loader)
 local p=r15_path(loader,R15.owner);if not p then return end
 -- Every writer owns the whole file. Peer flags, counters and rows are never copied back.
 local lines={'format=HD2_R15_R2','owner='..R15.owner,'started='..tostring(R15.started),
  'enabled='..(R15[R15.owner]and'1'or'0'),'stamp='..tostring(R15.stamp or 0)}
 if R15.owner=='vrd'then
  lines[#lines+1]='request='..tostring(R15.vrdRequestSerial or 0)
  lines[#lines+1]='cancel='..tostring(R15.vrdCancelSerial or 0)
 elseif R15.owner=='avatar'then
  lines[#lines+1]='routeSerial='..tostring(R15.skeletonSerial or 0)
  lines[#lines+1]='scene='..tostring(R15.scene or'')
  for i,a in ipairs(R15.alignments or{})do if i<=32 then
   lines[#lines+1]='P'..i..'='..table.concat({tostring(a.player),tostring(a.profile),
    tostring(a.scene),tostring(a.role),tostring(a.path),tostring(a.torso),a.native and'1'or'0'},'|')
  end end
 end
 local data=table.concat(lines,'\n')..'\n'
 if data==R15.ownRaw then return end
 local ok,h=pcall(io.open,p,'w');if not ok or not h then return end
 local good=pcall(function()h:write(data);h:close()end);if good then R15.ownRaw=data end
end
local function r15_control_sync(loader)
 R15.peerRaw=R15.peerRaw or{}
 for _,owner in ipairs({'physical','vrd','avatar'})do if owner~=R15.owner then
  local d=r15_read(loader,owner)
  if d and d.raw~=R15.peerRaw[owner]then
   R15.peerRaw[owner]=d.raw;R15[owner]=d.enabled=='1'
   if owner=='vrd'then R15.vrdRequestSerial=r15_n(d.request);R15.vrdCancelSerial=r15_n(d.cancel)
   elseif owner=='avatar'then
    if R15.avatarStarted~=d.started then R15.skeletonSerial=0;R15.avatarStarted=d.started end
    R15.skeletonSerial=r15_n(d.routeSerial);R15.scene=d.scene
    local rows={};for i=1,32 do local v=d['P'..i];if v then
     local p,pf,sc,role,path,torso,native=v:match('^([^|]*)|([^|]*)|([^|]*)|([^|]*)|([^|]*)|([^|]*)|([^|]*)$')
     if p then rows[#rows+1]={player=p,profile=pf,scene=sc,role=role,path=path,torso=torso,native=native=='1'}end
    end end;R15.alignments=rows
   end
  end
 end end
end
local function r15_control_poll(loader,force)
 local t=r15_time();if not t then return end
 local active=R15.physical or R15.vrd or R15.avatar
 local interval=active and(R15.controlPollSeconds or .25)or(R15.idleControlPollSeconds or 1)
 if not force and R15.controlPollAt and t>=R15.controlPollAt and t-R15.controlPollAt<interval then return end
 R15.controlPollAt=t;r15_control_sync(loader)
end
local function r15_toast(loader,text,seconds,red,green,blue)
 if R15.toastEnabled==false or type(loader)~='table'or type(loader.notify)~='function'then return end
 pcall(loader.notify,tostring(text):sub(1,80),seconds or R15.toastSeconds or 4,red or 210,green or 235,blue or 255)
end
local function r15_toast_alignment(loader,prefix)
 local parts={};for i,a in ipairs(R15.alignments or{})do if i<=2 then
  parts[#parts+1]=tostring(a.scene)..' P'..a.player..'='..(a.native and'native'or a.profile)
 end end
 if #parts>0 then r15_toast(loader,prefix..' '..table.concat(parts,' '))end
end
local function r15_schedule(key,delay,fn)
 if not(delay>0)then fn();return end
 local t=r15_time();if not t then fn();return end
 R15.pending=R15.pending or{};R15.pending[key]={at=t+delay,fn=fn}
end
local function r15_flush()
 local t=r15_time();if not t then return end
 for key,row in pairs(R15.pending or{})do if t>=row.at then R15.pending[key]=nil;row.fn()end end
end
rawset(_G,'__HD2_R15_STATE',r15_state)
rawset(_G,'__HD2_R15_TOAST',r15_toast)
rawset(_G,'__HD2_R15_TOAST_ALIGN',r15_toast_alignment)
-- R15 config defaults applied once per addon space; the file control plane
-- below reconciles the fields that must agree across nodes.
if R15.configured~=true then
 R15.physical=true
 R15.vrd=true
 R15.avatar=true
 R15.stateFile="hd2_r15_state.json"
 R15.controlFile="hd2_r15_control.json"
 R15.keyDebounceSeconds=0.25
 R15.toastEnabled=true
 R15.toastSeconds=4.0
 R15.physicalKey="7"
 R15.vrdKey="8"
 R15.avatarKey="9"
 R15.scanKey="6"
 R15.syncAvatarOnToggle=true
 R15.skeletonSyncEnabled=true
 R15.syncArmory=true
 R15.manualSyncWindowSeconds=6.0
 R15.manualSyncRetrySeconds=0.5
 R15.manualSyncIgnoreCooldown=true
 R15.physicalDelay=0.0
 R15.vrdDelay=0.0
 R15.avatarDelay=0.0
 R15.armorFallbackScanSeconds=5.0
 R15.firstScanDelay=0.0
 R15.sceneChangeScanDelay=0.0
 R15.playerJoinScanDelay=0.0
 R15.playerRedeployScanDelay=0.0
 R15.scanSerialScanDelay=0.0
 R15.configured=true
end
local function r15_key_edge(name,S_,owner)
 if type(name)~='string'or#name==0 then return false end
 local kb
 if type(S_)=='table'then local K=rawget(S_,'Keyboard');if type(K)=='table'then kb=K end end
 if kb==nil then local st=rawget(_G,'stingray');if type(st)=='table'then kb=rawget(st,'Keyboard')end end
 if type(kb)~='table'or type(kb.button)~='function'then return false end
 local slotKey=tostring(owner or'default')..'|'..name
 R15.slots=R15.slots or{};local slot=R15.slots[slotKey]
 if slot==nil then slot={};R15.slots[slotKey]=slot
  for _,sp in ipairs({name,string.lower(name),string.upper(name)})do
   if slot.mode==nil and type(kb.button_index)=='function'then
    local ok,code=pcall(kb.button_index,sp)
    if ok and code~=nil and pcall(kb.button,code)then slot.mode,slot.code,slot.sp='code',code,sp end
   end
   if slot.mode==nil and pcall(kb.button,sp)then slot.mode,slot.sp='name',sp end
  end
  if slot.mode==nil then slot.broken=true;return false end
 end
 if slot.broken then return false end
 local ok,v
 if slot.mode=='code'then ok,v=pcall(kb.button,slot.code)else ok,v=pcall(kb.button,slot.sp)end
 if not ok then slot.broken=true;return false end
 local down=(v==true)or(type(v)=='number'and v~=0);local was=slot.down==true;slot.down=down
 local edge=down and not was
 if edge then
  local t=r15_time()
  if t and slot.lastEdge and t-slot.lastEdge<(R15.keyDebounceSeconds or 0.25)then return false end
  if t then slot.lastEdge=t end
 end
 return edge
end
R15.owner='physical';R15.started=os.date('%Y%m%d_%H%M%S')
R15.controlPollSeconds=0.25;R15.idleControlPollSeconds=1.0
R15.signalPollSeconds=1.0;R15.signalWorldBudget=4
R15.deathGraceSeconds=0.5
R15.sceneEpoch=0
R15.vrdStaticSkip=true;R15.vrdNodeCache=true
R15.vrdStatsEnabled=false;R15.vrdStatsSeconds=10.0
R15.scanRequestFile="hd2_r15_scan.request"
r15_control_write(__hd2_loader)
local function r15_toggle(S_)
 if not r15_key_edge(R15.physicalKey,S_,'physical')then return end
 if R15.pending and R15.pending.toggle_physical then return end
 r15_schedule('toggle_physical',R15.physicalDelay or 0,function()
  R15.physical=not R15.physical;R15.stamp=R15.stamp+1
  r15_control_write(__hd2_loader);r15_state(__hd2_loader,'toggle_physical','physical='..tostring(R15.physical))
  r15_toast(__hd2_loader,'R15 PHYSICAL '..(R15.physical and'ON'or'OFF'))
 end)
end
if __hd2_chef and type(__hd2_loader.title)=='function' then
 pcall(__hd2_loader.title,'HD2 R15 物理骨骼(总开关:含VRD/同步)')
end
-- R15: container carriers embedded in this patch (Chef-safe, no disk read).
-- Only the accepted spring/driver rigs are carried; each is
-- matched to armour units by the existing node-name compatibility check.
local function r15_unbase64(s)
 if type(s)~='string'then return nil end
 local chars='ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/'
 local map={};for i=1,#chars do map[chars:sub(i,i)]=i-1 end
 local out={};local buf,bits=0,0
 for i=1,#s do
  local c=s:sub(i,i);if c=='='then break end
  local v=map[c];if v==nil then return nil end
  buf=buf*64+v;bits=bits+6
  if bits>=8 then bits=bits-8;out[#out+1]=string.char(math.floor(buf/(2^bits))%256);buf=buf%(2^bits)end
 end
 return table.concat(out)
end
local function r15_embedded_carriers(Compat)
 local out={}
 local function add(springB64,driverB64,label)
  if type(Compat.parse_rig)~='function'then return end
  local raw=r15_unbase64(springB64);local rig=raw and Compat.parse_rig(raw)or nil
  if rig==nil or type(rig.bones)~='table' or #rig.bones==0 then return end
  if driverB64 and type(Compat.parse_driver_rig)=='function'then
   local dr=r15_unbase64(driverB64);local drivers=dr and Compat.parse_driver_rig(dr)or nil
   if drivers then rig.drivers=drivers end
  end
  out[#out+1]={rig=rig,path='embedded:'..label,label=label}
 end
 -- R18: accepted containers are config rows (C|label|spring|driver).
 for _,row in ipairs(R18cfg.physics.carriers)do add(row.spring,row.driver,row.label)end
 return out
end
local R7Rules=R18cfg.rules.rules
local R7Contracts=R18cfg.rules.contracts
local R7Layouts=R18cfg.physics.layouts
for _,spec in pairs(R7Layouts)do if spec.driverContractKey then spec.driverRecords=R7Contracts[spec.driverContractKey]end end
local OriginalRigs = (function()
-- Original-format springs: the winning Unit TOC entry owns its same-patch
-- GPU container. Never assign rigs to units in other patches by name overlap.
local M = {}
local UNIT = string.char(0x3f,0x45,0xa7,0xe9,0x0b,0x8d,0xa4,0xe0)
local SPRING = 'hd2_spring_rig.bin'
local MAX_CONTAINER = 1024 * 1024
local MAX_PATCH, MAX_MISSES = 4095, 64 -- Same deployed archive window as Chef/R18.
local ARCHIVES = {'9ba626afa44a3aa3', '18235e0c9ec0e636'}

local function read_at(f, offset, length)
    if f:seek('set', offset) ~= offset then return nil end
    local data = f:read(length)
    if data and #data == length then return data end
end

local function with_file(path, reader, binary)
    local f = io.open(path, 'rb')
    if not f then return nil end
    local ok, result = pcall(reader, f, binary)
    f:close()
    return ok and result or false -- present but malformed
end

local function read_units(f, binary)
    local header = read_at(f, 0, 72)
    local u32, u64 = binary.u32, binary.u64
    if not header or u32(header, 1) ~= 0xf0000011 then return nil end
    local types, count = u32(header, 5), u32(header, 9)
    if types > 4096 or count > 200000 then return nil end
    local tocStart = 72 + types * 32
    local payloadStart = tocStart + count * 80
    local size = f:seek('end', 0)
    if not size or payloadStart > size then return nil end
    local units = {}
    if types == 0 or count == 0 then return units end
    local typeRows = read_at(f, 72, types * 32)
    if not typeRows then return nil end
    local hasUnits = false
    for at = 1, #typeRows, 32 do
        if typeRows:sub(at+8, at+15) == UNIT then hasUnits = true; break end
    end
    if not hasUnits then return units end
    -- Read only TOC descriptors; never read mesh or animation payloads.
    for first = 0, count-1, 512 do
        local rows = read_at(f, tocStart + 80 * first, 80 * math.min(512, count-first))
        if not rows then return nil end
        for at = 1, #rows, 80 do
            if rows:sub(at+8, at+15) == UNIT then
                local id = string.format('%08x%08x', u32(rows, at+4), u32(rows, at))
                local off, len = u64(rows, at+16), u32(rows, at+56)
                -- Zero-length replacement and duplicate keys still shadow earlier patches.
                units[id] = units[id] == nil and off >= payloadStart and len > 0 and off + len <= size
            end
        end
    end
    return units
end

local function read_spring(f, binary)
    local u16, u32, u64 = binary.u16, binary.u32, binary.u64
    local size = f:seek('end', 0)
    if not size or size < 104 then return nil end
    local footer = read_at(f, size-56, 56)
    if not footer or footer:sub(1,8) ~= 'HD2PBFT1' then return nil end
    local length = u64(footer, 17)
    if length < 104 or length > MAX_CONTAINER or length > size then return nil end
    local data = read_at(f, size-length, length)
    if not data or data:sub(1,8) ~= 'HD2PBX01' or u32(data, 9) ~= 1
        or u64(data, 17) ~= length or u64(data, 25) ~= 48 then return nil end
    local count, indexEnd = u32(data, 41), 48 + u64(data, 33)
    if count < 1 or count > 64 or indexEnd > length-56 then return nil end
    local at, spring = 49, nil
    for _ = 1, count do
        if at+55 > indexEnd then return nil end
        local n, offset, len = u16(data, at), u64(data, at+4), u64(data, at+12)
        if at+55+n > indexEnd or offset < indexEnd or offset+len > length-56 then return nil end
        if data:sub(at+56, at+55+n) == SPRING then
            if spring ~= nil then return nil end
            spring = data:sub(offset+1, offset+len)
        end
        at = at+56+n
    end
    if at ~= indexEnd+1 or not spring or #spring < 32 or spring:sub(1,8) ~= 'HD2SRG01'
        or u32(spring,9) ~= 2 then return nil end
    local bones, namesAt, namesLen, stride = u32(spring,13), u32(spring,17), u32(spring,21), u32(spring,25)
    if bones < 1 or bones > 4096 or stride < 148 or 32 + bones*stride > namesAt
        or namesLen < 1 or namesAt+namesLen > #spring then return nil end
    for i = 0, bones-1 do
        local boneAt = 33 + i*stride
        for s = boneAt+8, boneAt+12, 4 do
            local name = u32(spring, s)
            if name >= namesLen then return nil end
            local stop = spring:find('\0', namesAt+name+1, true)
            if not stop or stop > namesAt+namesLen then return nil end
        end
    end
    return spring
end

local function finite(value)
    return value == value and math.abs(value) < math.huge
end

local function carrier(path, Compat)
    local spring = with_file(path, read_spring, Compat._binary)
    if not spring then return nil end
    local rig = Compat.parse_rig(spring)
    if not rig then return nil end
    local names, indices = {}, {}
    for _, bone in ipairs(rig.bones) do
        if bone.name == '' or names[bone.name] or indices[bone.index] or bone.index == bone.parent then return nil end
        for _, v in ipairs(bone.pos) do if not finite(v) then return nil end end
        for _, v in pairs(bone.params) do if not finite(v) then return nil end end
        names[bone.name], indices[bone.index] = true, bone
    end
    local visited = {}
    for _, bone in ipairs(rig.bones) do
        local row = bone
        while row and not visited[row] do visited[row] = bone; row = indices[row.parent] end
        if row and visited[row] == bone then return nil end -- cycle
    end
    -- An original patch does not certify VRD, even if it carries a driver record.
    return {rig=rig, path=path}
end

function M.resource(S, unit)
    local ok, id = pcall(function() return S.IdString64.to_hex(S.Unit.resource_name(unit)) end)
    if ok and type(id) == 'string' then return id:lower() end
end

function M.matches_unit(S, unit, resource, nodeCount)
    if M.resource(S, unit) ~= resource then return false end
    local ok, count = pcall(S.Unit.num_scene_graph_items, unit)
    return ok and count == nodeCount
end

function M.matches_chain(S, unit, nodes, anchor, nodeCount)
    local get_parent = S.Unit.scene_graph_parent
    if type(get_parent) ~= 'function' then return false end
    local seen, expected = {[anchor] = true}, anchor
    for _, node in ipairs(nodes) do
        if seen[node] or node < 1 or node > nodeCount then return false end
        local ok, parent = pcall(get_parent, unit, node)
        if not ok or parent ~= expected then return false end
        seen[node], expected = true, node
    end
    return true
end

function M.scan(Compat, layouts, options, prefixes, logger)
    local effective, carriers, byUnit, count = {}, {}, {}, 0
    local last = math.min(MAX_PATCH, options.maxPatchIndex or MAX_PATCH)
    for _, archive in ipairs(ARCHIVES) do
        local prefix = Compat.detect_prefix(archive, prefixes) or prefixes[1]
        local misses = 0
        for index = 0, last do
            local path = prefix .. archive .. '.patch_' .. index
            local units = with_file(path, read_units, Compat._binary)
            if units == false then
                logger('[physbone][OriginalFormat] skipped: unreadable TOC %s', path)
                return {}
            elseif units then
                misses = 0
                for id, usable in pairs(units) do
                    if layouts[id] == nil then
                        local prior = effective[id]
                        if prior == nil or prior and prior.archive == archive then
                            effective[id] = {archive=archive, path=usable and path or nil}
                        else
                            effective[id] = false -- same key in multiple archives: no proven precedence
                        end
                    end
                end
            else
                misses = misses + 1
                if misses >= MAX_MISSES then break end
            end
        end
    end
    for id, picked in pairs(effective) do
        if picked and picked.path then
            local path = picked.path .. '.gpu_resources'
            if carriers[path] == nil then carriers[path] = carrier(path, Compat) or false end
            if carriers[path] then byUnit[id] = carriers[path]; count = count + 1 end
        end
    end
    if count > 0 then logger('[physbone][OriginalFormat] indexed %d Unit keys with same-patch spring containers', count) end
    return next(byUnit) and byUnit or nil
end
return M
end)()
local function r15_select_rig(S,units,carriers,Compat,originals)
 local u=units[1];if not u or Compat.unit_alive(S,u)~=true then return nil,{}end
 local ok,rid=pcall(function()return S.IdString64.to_hex(S.Unit.resource_name(u)):lower()end)
 local spec=ok and R7Layouts[rid]
 if not spec then
  local original=ok and originals and originals[rid]
  if not original then return nil,{} end
  local best,scored=Compat.select_rig(S,units,{original})
  if best and best.score>0 then best.originalResource=rid end
  return best,scored
 end
 if not spec.profile then return nil,{}end
 local good,n=pcall(S.Unit.num_scene_graph_items,u);if not good or n~=spec.count then return nil,{}end
 local allowed={};for _,c in ipairs(carriers)do if c.label==spec.profile then allowed[#allowed+1]=c end end
 if #allowed~=1 then return nil,{}end;return Compat.select_rig(S,units,allowed)
end
local R8Lifecycle=(function()
-- R8 candidate only: immutable per-instance VRD attach baselines.
-- No spring equations, authored parameters, profile tables, or pose setters here.
local M={VERSION='r8-swap-lifecycle-1'}
local function finite(v)return type(v)=='number'and v==v and math.abs(v)<1e12 end
local function vector(v,n)
 if type(v)~='table'or#v~=n then return nil end
 local out={};for i=1,n do if not finite(v[i])then return nil end;out[i]=v[i]end;return out
end
local function baseline(b)
 if type(b)~='table'then return nil end
 local r,q=vector(b.r,9),vector(b.bindQ,4)
 if not r or not q or not finite(b.px)or not finite(b.py)or not finite(b.pz)then return nil end
 return {r=r,bindQ=q,px=b.px,py=b.py,pz=b.pz}
end
local function same(a,b)
 if type(a)~=type(b)then return false end
 if type(a)~='table'then return a==b end
 for k,v in pairs(a)do if not same(v,b[k])then return false end end
 for k in pairs(b)do if a[k]==nil then return false end end
 return true
end
function M.new(S,layouts,opener)
 opener=opener or io.open;local U=S.Unit
 local self={indices=setmetatable({}, {__mode='k'}),matrixUnits=setmetatable({}, {__mode='k'}),layouts=layouts,lastPoll=nil,lastEpoch='',bases=setmetatable({}, {__mode='k'}),events=0,traceBytes=0}
 local function rid(u)
  local ok,r=pcall(function()return S.IdString64.to_hex(U.resource_name(u)):lower()end)
  return ok and r or nil
 end
 function self:trace(kind,body,now)
  if not self.directory or self.events>=4096 then return end
  local line=string.format('R8 t=%.6f event=%s %s\n',finite(now)and now or 0,kind,body or '')
  if self.traceBytes+#line>2097152 then return end
  local f=opener(self.tracePath or(self.directory..'/hd2_armor_physics_lifecycle_R8.log'),'a');if not f then return end
  local ok=pcall(function()f:write(line);f:flush();f:close()end)
  if ok then self.events=self.events+1;self.traceBytes=self.traceBytes+#line end
 end
 function self:inventory(world,units)
  self.liveWorld=world;self.liveUnits=type(units)=='table'and units or{}
 end
 function self:member(unit)
  local units=self.liveUnits;if not units then return false end
  local i=self.indices[unit];if i and units[i]==unit then return true end
  for n,u in ipairs(units)do if u==unit then self.indices[unit]=n;return true end end
  self.indices[unit]=nil;return false
 end
 function self:health(session,aliveVerified,originals)
  if not self:member(session.unit)then return 'gone'end
  -- R20: the caller may already have proven liveness with Unit.alive this frame.
  if aliveVerified~=true then local ok,v=pcall(U.alive,session.unit);if not ok or v~=true then return 'dead'end end
  local current=rid(session.unit);local old=session.r5Resource
  if old and old~=current and layouts[old]then return 'rebuilt'end
  local spec=current and layouts[current]
  local original=session.originalResource or (originals and originals[current] and current)
  if original and current~=original then return 'rebuilt'end
  if not original and (not spec or spec.kind=='native_avatar')then return 'ok'end
  session.r5Resource=current
  local counted,n=pcall(U.num_scene_graph_items,session.unit)
  local expected=original and session.nodeCount or (spec and spec.count)
  if not counted or n~=expected then return 'rebuilt'end
  if not(U.num_meshes and U.mesh and S.Mesh and S.Mesh.visibility)then return 'unconfirmed'end
  local good,visible=pcall(function()
   local n=U.num_meshes(session.unit);if not finite(n)or n%1~=0 or n<1 or n>128 then return false end
   for i=1,n do if S.Mesh.visibility(U.mesh(session.unit,i))==true then return true end end
   return false
  end)
  if not good or not visible then return 'hidden'end
  return 'ok'
 end
 function self:candidate(u,originals,nodes)return self:health({unit=u,nodeCount=nodes},nil,originals)=='ok'end
 function self:attach(session,now)
  if not self:member(session.unit)then return false end
  local aliveOk,isAlive=pcall(U.alive,session.unit)
  if not aliveOk or isAlive~=true then return false end
  local resource=rid(session.unit);local spec=resource and layouts[resource]
  if not spec or spec.kind=='native_avatar'then return true end
  if self:health(session)~='ok'then return false end
  local expected=spec.driverRecords
  if not expected then return true end
  if not session.rig or not session.rig.drivers or session.rig.drivers.version~=3 then
   session.vrdPolicyBlocked=true;session.r8BaselineRejected='driver-version'
   self:trace('baseline_rejected','resource='..resource..' reason=driver-version',now);return false
  end
  -- All records and all three indices come from this model's real Unit/rig.
  -- Refuse a changed contract rather than borrowing another model's old profile.
  local checked={}
  for _,row in ipairs(session.drivers or {})do
   local e=expected[row.name]
   if not e or row.node~=e.node or row.parentNode~=e.parentNode or row.controlNode~=e.controlNode
      or not same(row.controlBindQ,e.controlBindQ)or not same(row.rules,e.rules)or not baseline(row.base)then
    session.vrdPolicyBlocked=true;session.r8BaselineRejected='driver-contract-or-snapshot'
    self:trace('baseline_rejected','resource='..resource..' driver='..tostring(row.name),now);return false
   end
   checked[#checked+1]=row
  end
  local cached=self.bases[session.unit]
  if not cached or cached.resource~=resource or cached.unitSha~=spec.unitPayloadSha256 then
   cached={resource=resource,unitSha=spec.unitPayloadSha256,rows={}};self.bases[session.unit]=cached
  end
  local seeded,reused=0,0
  for _,row in ipairs(checked)do
   local b=cached.rows[row.name]
   if b then row.base=assert(baseline(b));reused=reused+1
   else cached.rows[row.name]=assert(baseline(row.base));seeded=seeded+1 end
   -- The immutable baseline is NOT row.lastWritten. A reattach cannot turn a
   -- previous driven helper rotation into its next bind and accumulate deltas.
   row.lastWritten,row.smoothedQ,row.controlQ0=nil,nil,nil
  end
  self.matrixUnits[session.unit]=true
  for _,row in ipairs(checked)do row.r8Observe=true end
  session.r8BaselineSeeded=seeded;session.r8BaselineReused=reused
  self:trace('attach',string.format('resource=%s profile=%s drivers=%d seeded=%d reused=%d unit_sha=%s',resource,tostring(spec.profile),#checked,seeded,reused,tostring(spec.unitPayloadSha256)),now)
  return true
 end
 function self:epoch(directory,now)
  self.directory=directory
  if not self.lastPeer or now<self.lastPeer or now-self.lastPeer>=1 then
   local f=opener(directory..'/armor_physics_peer_r8.txt','w')
   if f then f:write(string.format('HD2PHYSICS8 %.6f A21-R8\n',now));f:flush();f:close()end
   self.lastPeer=now
  end
  if not self.tracePath then self.tracePath=directory..'/hd2_armor_physics_lifecycle_R8_'..os.date('%Y%m%d_%H%M%S')..'.log' end
  if self.lastPoll and now>=self.lastPoll and now-self.lastPoll<.25 then return false end
  self.lastPoll=now
  local f=opener(directory..'/armor_animation_route_epoch_r8.txt','r');if not f then return false end
  local text=f:read(256);f:close()
  if type(text)~='string'then return false end
  local native,torso=text:match('^HD2ROUTE8 %d+%.%d+ (%x+) ([%x%-]+)\n$')
  if not native or#native~=16 or not layouts[native]or layouts[native].kind~='native_avatar'then return false end
  if torso~='-'and(#torso~=16 or not layouts[torso]or layouts[torso].kind=='native_avatar')then return false end
  local previous=self.lastEpoch;self.lastEpoch=text
  return previous~=nil and previous~=text
 end
 function self:sample(runtime,now)
  if self.lastSample and now>=self.lastSample and now-self.lastSample<2 then return end
  self.lastSample=now
  local count=0
  for _,session in ipairs(runtime.sessions or {})do
   local resource=session.r5Resource;local spec=resource and layouts[resource]
   if spec and spec.kind~='native_avatar'and self:member(session.unit)then
    count=count+1
    self:trace('vrd_sample',string.format('resource=%s profile=%s drivers=%d cumulative_writes=%d blocked=%s evaluate=%s seeded=%d reused=%d',resource,tostring(spec.profile),#(session.drivers or {}),session.driverWrites or 0,tostring(session.vrdPolicyBlocked==true),tostring(session.evaluateDrivers~=false),session.r8BaselineSeeded or 0,session.r8BaselineReused or 0),now)
    for _,row in ipairs(session.drivers or{})do
     local input=row.r8Delta;local q=row.smoothedQ or row.lastWritten
     local inputAngle=input and 2*math.acos(math.min(1,math.abs(input[4])))*180/math.pi or -1
     local outputAngle=q and row.base and row.base.bindQ and 2*math.acos(math.min(1,math.abs(q[1]*row.base.bindQ[1]+q[2]*row.base.bindQ[2]+q[3]*row.base.bindQ[3]+q[4]*row.base.bindQ[4])))*180/math.pi or -1
     local errorAngle=-1
     if q and self:health(session)=='ok'then
      local ok,values=pcall(function()return {S.Matrix4x4.to_elements(U.local_pose(session.unit,row.node))}end)
      if ok and#values==12 and S.Quaternion and S.Quaternion.from_elements then
       -- Packed9 readback comparison avoids claiming setter counts are rendered effects.
       local m=S.Matrix4x4.from_quaternion_position(S.Quaternion.from_elements(q[1],q[2],q[3],q[4]),S.Vector3(row.base.px,row.base.py,row.base.pz))
       local expected={S.Matrix4x4.to_elements(m)};errorAngle=0
       for i=1,12 do if finite(values[i])and finite(expected[i])then errorAngle=math.max(errorAngle,math.abs(values[i]-expected[i]))else errorAngle=-1;break end end
      end
     end
     self:trace('vrd_evidence',string.format('resource=%s driver=%s deltaDeg=%.6f outputDeg=%.6f support=%.9f localMatrixMaxError=%.9f writer=matrix-r8 consumer=%s',resource,row.name,inputAngle,outputAngle,row.r8Support or -1,errorAngle,tostring(session.consumerMode)),now)
    end
   end
  end
  if count==0 then self:trace('vrd_sample','certified_sessions=0',now)end
 end
 return self
end
return M

end)().new(stingray,R7Layouts)
if __hd2_chef then R8Lifecycle:epoch(__hd2_loader.log_directory,0)end
function R8Lifecycle:handoff(world, now)
    local wire = __hd2_chef and HD2NativeFirstPhysicsHandoffV1
    local proof = type(wire) == "table" and wire.version == 1 and wire.active
    if type(proof) ~= "table" or proof.world == nil or (world ~= nil and proof.world ~= world)
        or type(now) ~= "number" or type(proof.at) ~= "number" or not (now >= proof.at and now - proof.at <= 0.8)
        or proof.owner == nil or type(proof.parts) ~= "table" or #proof.parts < 1 or #proof.parts > 32 then return nil end
    return proof
end
function R8Lifecycle:owns_handoff(session, proof)
    if not proof or session.nativeFirst ~= proof or session.owner ~= proof.owner
        or session.world ~= proof.world or not self:member(proof.owner) then return false end
    local ok, alive = pcall(stingray.Unit.alive, proof.owner)
    return ok and alive == true
end
-- ==== physbone_compat.lua（内联） ====
local PhysBoneCompat = (function()
-- ============================================================================
-- HD2 PhysBone 兼容层运行时
--
-- 作用：从 patch 的 `.gpu_resources` 末尾读出 `HD2PBX01` 容器，
-- 取出 `hd2_spring_rig.bin`（源 mod 作者手调的 jigglebone 参数），
-- 然后每帧驱动护甲 Unit 上那些「新插入的、avatar 骨架里没有同名骨」的节点，
-- 把 L4D2 的手感复现出来。
--
-- 三条铁律（都是实测踩出来的，见交接文档 §13.3 / §15）：
--   1. 必须缓存基准姿态，每帧从基准算。这类节点不会被引擎每帧重置，
--      写「当前值 × delta」会逐帧累加 —— 表现为疯狂旋转。
--   2. 只替换旋转，必须保留原来的平移。简单做 pose×delta 会把平移一起转走。
--   3. 写完调 World.update_unit，否则这一帧渲染看不到。
--
-- 引擎侧已证实（§15）：父子链会自动合成，所以我们只需写每根骨的 local pose。
--
-- Lua 5.1 没有 string.unpack，所以下面自己解定长整数与 IEEE754 f32。
-- ============================================================================

local M = {}

M.version = "1.3.13-test.r9-cohort"

-- ---------------------------------------------------------------------------
-- 二进制读取（无 string.unpack 的替代）
-- ---------------------------------------------------------------------------

local function u8(s, at) return s:byte(at) or 0 end

local function u16(s, at)
	return u8(s, at) + u8(s, at + 1) * 256
end

local function u32(s, at)
	return u8(s, at) + u8(s, at + 1) * 256 + u8(s, at + 2) * 65536 + u8(s, at + 3) * 16777216
end

local function i32(s, at)
	local v = u32(s, at)
	if v >= 2147483648 then return v - 4294967296 end
	return v
end

local function u64(s, at)
	return u32(s, at) + u32(s, at + 4) * 4294967296
end

-- IEEE754 binary32。Lua 5.1 没有 unpack，手算比引 FFI 安全（FFI 可能被沙箱挡）。
local function f32(s, at)
	local b0, b1, b2, b3 = s:byte(at, at + 3)
	if b0 == nil then return 0 end
	local sign = 1
	if b3 >= 128 then
		sign = -1
		b3 = b3 - 128
	end
	local exponent = b3 * 2 + math.floor(b2 / 128)
	local mantissa = (b2 % 128) * 65536 + b1 * 256 + b0
	if exponent == 0 then
		if mantissa == 0 then return 0 end
		return sign * mantissa * 2 ^ -149
	end
	if exponent == 255 then
		if mantissa == 0 then return sign * math.huge end
		return 0 / 0
	end
	return sign * (1 + mantissa / 8388608) * 2 ^ (exponent - 127)
end

local function u32le(value)
	local b = {}
	for i = 1, 4 do
		b[i] = value % 256
		value = math.floor(value / 256)
	end
	return string.char(b[1], b[2], b[3], b[4])
end

M._binary = { u8 = u8, u16 = u16, u32 = u32, i32 = i32, u64 = u64, f32 = f32 }

-- ---------------------------------------------------------------------------
-- HD2PBX01 容器
-- ---------------------------------------------------------------------------

local CONTAINER_MAGIC = "HD2PBX01"
local FOOTER_MAGIC = "HD2PBFT1"
local FOOTER_SIZE = 56
local HEADER_SIZE = 48

--- 从一份"载体文件内容"里取出所有命名记录。
--- 先读 EOF 的 footer 得到容器长度，再回推起点——绝不用写入时的绝对偏移，
--- 因为 patch 可能被复制、重排、重新编号。
function M.parse_container(bytes)
	if type(bytes) ~= "string" or #bytes < HEADER_SIZE + FOOTER_SIZE then
		return nil, "文件太短，不可能是带容器的载体"
	end
	local footerAt = #bytes - FOOTER_SIZE + 1
	if bytes:sub(footerAt, footerAt + 7) ~= FOOTER_MAGIC then
		return nil, "末尾没有 HD2PBFT1 footer"
	end
	local containerLength = u64(bytes, footerAt + 16)          -- footer +0x10（0 基 16 → 1 基 +16）
	local start = #bytes - containerLength + 1
	if start < 1 then return nil, "footer 里的容器长度比文件还大" end
	if bytes:sub(start, start + 7) ~= CONTAINER_MAGIC then
		return nil, "算出来的起点不是 HD2PBX01"
	end

	local version = u32(bytes, start + 8)
	local count = u32(bytes, start + 40)                        -- header +0x28
	local indexOffset = u64(bytes, start + 24)                  -- header +0x18
	local indexLength = u64(bytes, start + 32)                  -- header +0x20

	local records = {}
	local at = start + indexOffset                               -- 0 基 → +1 由调用处处理
	for _ = 1, count do
		local recordAt = at                                       -- 游标每轮自己前移
		-- recordAt 已经是 1 基下标，下面的偏移直接是协议里的 0 基字段偏移。
		local nameLength = u16(bytes, recordAt)
		local dataOffset = u64(bytes, recordAt + 4)
		local dataLength = u64(bytes, recordAt + 12)
		local name = bytes:sub(recordAt + 56, recordAt + 55 + nameLength)
		records[#records + 1] = {
			name = name,
			data = bytes:sub(start + dataOffset, start + dataOffset + dataLength - 1),
			length = dataLength,
		}
		at = recordAt + 56 + nameLength
	end

	return {
		version = version,
		start = start,
		length = containerLength,
		indexLength = indexLength,
		records = records,
	}
end

--- 在容器记录里找某个名字。
function M.find_record(container, name)
	if container == nil then return nil end
	for _, record in ipairs(container.records) do
		if record.name == name then return record end
	end
	return nil
end

-- ---------------------------------------------------------------------------
-- hd2_spring_rig.bin
-- ---------------------------------------------------------------------------

local RIG_MAGIC = "HD2SRG01"
local RIG_HEADER_SIZE = 32
local PARAM_COUNT = 29

--- 参数名。顺序必须与 C# 侧 SourceJiggleBone 的声明一致。
M.parameterNames = {
	"length", "tipMass",
	"yawStiffness", "yawDamping",
	"pitchStiffness", "pitchDamping",
	"alongStiffness", "alongDamping",
	"angleLimit",
	"minYaw", "maxYaw", "yawFriction", "yawBounce",
	"minPitch", "maxPitch", "pitchFriction", "pitchBounce",
	"baseMass", "baseStiffness", "baseDamping",
	"baseMinLeft", "baseMaxLeft", "baseLeftFriction",
	"baseMinUp", "baseMaxUp", "baseUpFriction",
	"baseMinForward", "baseMaxForward", "baseForwardFriction",
}

--- 解析弹簧 rig。返回骨头数组，每项含 index / parent / name / flags / pos / params。
function M.parse_rig(bytes)
	if type(bytes) ~= "string" or #bytes < RIG_HEADER_SIZE then
		return nil, "rig 太短"
	end
	if bytes:sub(1, 8) ~= RIG_MAGIC then
		return nil, "rig magic 不对"
	end
	local version = u32(bytes, 9)
	if version ~= 2 then
		return nil, "不支持的 rig 版本 " .. tostring(version) .. "（本实现只认 v2）"
	end
	local count = u32(bytes, 13)
	local nameOffset = u32(bytes, 17)
	local nameSize = u32(bytes, 21)
	local recordSize = u32(bytes, 25)
	if recordSize < 148 then return nil, "recordSize 不合理" end

	local bones = {}
	for i = 0, count - 1 do
		local at = RIG_HEADER_SIZE + i * recordSize + 1
		local nameLocal = u32(bytes, at + 8)
		local nameStart = nameOffset + nameLocal + 1
		local nameEnd = bytes:find("\0", nameStart, true) or (nameStart + 1)
		local parentStart = nameOffset + u32(bytes, at + 12) + 1
		local parentEnd = bytes:find("\0", parentStart, true) or parentStart
		local params = {}
		for p = 1, PARAM_COUNT do
			params[M.parameterNames[p]] = f32(bytes, at + 32 + (p - 1) * 4)
		end
		bones[#bones + 1] = {
			index = u32(bytes, at),
			parent = i32(bytes, at + 4),
			name = bytes:sub(nameStart, nameEnd - 1),
			-- 父骨名字（v2 新增）：运行时靠它把链根锚到 HD2 的骨名表上。
			parentName = bytes:sub(parentStart, parentEnd - 1),
			flags = u32(bytes, at + 16),
			pos = { f32(bytes, at + 20), f32(bytes, at + 24), f32(bytes, at + 28) },
			params = params,
		}
	end
	return { version = version, bones = bones, nameTableSize = nameSize }
end

-- ---------------------------------------------------------------------------
-- hd2_driver_rig.bin（VRD QuatInterp driver 骨）
-- ---------------------------------------------------------------------------

local DRIVER_RIG_MAGIC = "HD2DRV01"
local DRIVER_RIG_HEADER_SIZE = 32
local DRIVER_RIG_RECORD_SIZE = 28      -- 3×u32 名字偏移 + u32 规则数 + 3×f32 bind 位置
local DRIVER_RIG_RULE_SIZE = 48        -- invTolerance f32 + trigger 4f + position 3f + rotation 4f

--- 解析 driver rig。每项含 name / parentName / controlName / bindPos / rules。
--- <para>
--- 布局与 C# 侧 <c>PhysBoneDriverRig</c> 一一对应；规则块与 MDL 的
--- <c>mstudioquatinterpinfo_t</c> 同构（48 字节），方便逐字段对回源文件。
--- 解析失败返回 nil + 原因——driver 是可选增强，读不出就退回"只有弹簧链"的现状。
--- </para>
function M.parse_driver_rig(bytes)
	if type(bytes) ~= "string" or #bytes < DRIVER_RIG_HEADER_SIZE then
		return nil, "driver rig 太短"
	end
	if bytes:sub(1, 8) ~= DRIVER_RIG_MAGIC then
		return nil, "driver rig magic 不对"
	end
	local version = u32(bytes, 9)
	-- v1：trigger/rotation 为**原始 Source 值**，输出按"绝对局部旋转"解释（仅保留 Source
	--      层级的路线适用；2026-11-07 之前的容器）。
	-- v2：trigger/rotation 为**烘焙值**——trigger 已按 CS0（控制骨 bind）与 M_p（帧映射）
	--      重定基，rotation 为 **bind 相对增量**；输出 = blend(δ′) · bindQ。两路线通用。
	-- v3 is single-only: canonical shipped control bind; legacy v1/v2 stay unchanged.
	if version ~= 1 and version ~= 2 and version ~= 3 then
		return nil, "不支持的 driver rig 版本 " .. tostring(version)
	end
	local count = u32(bytes, 13)
	local nameOffset = u32(bytes, 17)
	local nameSize = u32(bytes, 21)
	local recordSize = u32(bytes, 25)
	if recordSize ~= (version == 3 and 44 or DRIVER_RIG_RECORD_SIZE) then return nil, "recordSize 不合理" end
	if nameOffset + nameSize > #bytes + 1 then return nil, "名字表越界" end

	local function nameAt(offset)
		local start = nameOffset + offset + 1
		local stop = bytes:find("\0", start, true) or start
		return bytes:sub(start, stop - 1)
	end

	local bones = {}
	-- cursor 是 **1 基**下标（本记录第一个字节）；头 32 字节是 0 基尺寸，所以 +1。
	local cursor = DRIVER_RIG_HEADER_SIZE + 1
	for _ = 1, count do
		-- 记录头 28 字节：最后字节是 cursor+27，越界判据用"最后字节 > #bytes"。
		if cursor + recordSize - 1 > #bytes then return nil, "记录区越界" end
		local ruleCount = u32(bytes, cursor + 12)
		if ruleCount < 1 or ruleCount > 64 then return nil, "规则数量异常：" .. tostring(ruleCount) end
		if cursor + recordSize + ruleCount * DRIVER_RIG_RULE_SIZE > nameOffset + 1 then
			return nil, "规则数组越界"
		end
		local rules = {}
		for rule = 1, ruleCount do
			-- cursor 已是 1 基，规则区从"记录头之后"开始，不再 +1。
			local at = cursor + recordSize + (rule - 1) * DRIVER_RIG_RULE_SIZE
			rules[#rules + 1] = {
				invTolerance = f32(bytes, at),
				trigger = { f32(bytes, at + 4), f32(bytes, at + 8), f32(bytes, at + 12), f32(bytes, at + 16) },
				position = { f32(bytes, at + 20), f32(bytes, at + 24), f32(bytes, at + 28) },
				rotation = { f32(bytes, at + 32), f32(bytes, at + 36), f32(bytes, at + 40), f32(bytes, at + 44) },
			}
		end
        local controlBindQ
        if version == 3 then
            controlBindQ = { f32(bytes,cursor+28), f32(bytes,cursor+32), f32(bytes,cursor+36), f32(bytes,cursor+40) }
            local norm = 0
            for k=1,4 do
                local v=controlBindQ[k]
                if v ~= v or v == math.huge or v == -math.huge then return nil, "control bind 非有限" end
                norm=norm+v*v
            end
            if math.abs(norm-1)>0.0001 then return nil, "control bind 非单位" end
        end
		bones[#bones + 1] = {
			name = nameAt(u32(bytes, cursor)),
			parentName = nameAt(u32(bytes, cursor + 4)),
			controlName = nameAt(u32(bytes, cursor + 8)),
			bindPos = { f32(bytes, cursor + 16), f32(bytes, cursor + 20), f32(bytes, cursor + 24) },
			rules = rules,
			controlBindQ = controlBindQ,
		}
		cursor = cursor + recordSize + ruleCount * DRIVER_RIG_RULE_SIZE
	end
	return { version = version, bones = bones, nameTableSize = nameSize }
end
--- <para>
--- 输入 <paramref name="control"/> 是控制骨世界旋转转到 <b>driver 骨父级空间</b>后的四元数
--- （{x,y,z,w}）；每条规则的权重 = max(0, 1 − 2·acos(|dot|)·invTolerance)（半球对齐），
--- 以权重归一化混合各规则的 rotation（带半球符号对齐）。无规则覆盖时返回 nil，
--- 调用方回退 driver 的 bind 姿态——绝不输出零四元数。
--- </para>
--- <para>
--- 与 v11 的差异：返回四个分量而不是 {p,q} 表。position 的混合省略了——实测两套参考
--- 已接受的资产所有规则的 position 恒等于 bind 位置，混合是恒等操作；
--- 而"只写旋转、保留平移"正是这套运行时的铁律 2。哪天出现 position≠bind 的资产，
--- 再把平移写入补回来（届时必须走矩阵路径）。
--- </para>
--- <para>v1.2.0：rules 的语义按 rig 版本解释——v2 的 rotation 是 **bind 相对增量**
--- （写前乘 bindQ），v1 是绝对旋转（既有行为）。解析层不区分，写入层按版本分流。
--- </para>
function M.quatinterp(control, procedure)
	local rules = procedure.rules
	local weights, total, reference = {}, 0, nil
	for i, rule in ipairs(rules) do
		local dot = control[1] * rule.trigger[1] + control[2] * rule.trigger[2]
			+ control[3] * rule.trigger[3] + control[4] * rule.trigger[4]
		local weight = math.max(0, 1 - 2 * math.acos(math.min(1, math.abs(dot))) * rule.invTolerance)
		weights[i] = weight
		total = total + weight
		if weight > 0 and reference == nil then reference = rule.rotation end
	end
    if procedure.r8Observe then procedure.r8Support=total end
	if total < 1e-8 or reference == nil then return nil end
	local qx, qy, qz, qw = 0, 0, 0, 0
	for i, rule in ipairs(rules) do
		local weight = weights[i] / total
		local dot = reference[1] * rule.rotation[1] + reference[2] * rule.rotation[2]
			+ reference[3] * rule.rotation[3] + reference[4] * rule.rotation[4]
		local sign = dot < 0 and -1 or 1
		qx = qx + weight * sign * rule.rotation[1]
		qy = qy + weight * sign * rule.rotation[2]
		qz = qz + weight * sign * rule.rotation[3]
		qw = qw + weight * sign * rule.rotation[4]
	end
	local length = math.sqrt(qx * qx + qy * qy + qz * qz + qw * qw)
	if length < 1e-8 then return nil end
	qx, qy, qz, qw = qx / length, qy / length, qz / length, qw / length
    -- Single v3 only: normalized weights otherwise snap to bind at an uncovered cone edge.
    -- Feather the outermost 10% of total rule support; authored covered poses are unchanged.
    if procedure.fadeOutside and total < 0.1 then
        local t = total / 0.1
        t = t * t * (3 - 2 * t)
        if qw < 0 then qx,qy,qz,qw = -qx,-qy,-qz,-qw end
        qx,qy,qz,qw = qx*t,qy*t,qz*t,1-t+qw*t
        length = math.sqrt(qx*qx+qy*qy+qz*qz+qw*qw)
        qx,qy,qz,qw = qx/length,qy/length,qz/length,qw/length
    end
    return qx, qy, qz, qw
end

-- ---------------------------------------------------------------------------
-- 从磁盘找容器
-- ---------------------------------------------------------------------------

-- 为什么要在若干候选路径里试：Lua 拿不到"游戏安装目录"，
-- io.open 的基址是游戏进程的工作目录。不同安装方式下 data 目录的相对位置可能不同，
-- 所以宁可多试几个，失败也不抛。
function M.default_search_paths(archiveId, maxIndex)
	archiveId = archiveId or "9ba626afa44a3aa3"
	if maxIndex == nil then
		-- 不给上限就**按实际部署算**：patch 序号 = mod 在配置里的载入顺序，
		-- 装上百个 mod 时能到三位数，任何写死的窗口都会漏掉排在后面的容器。
		local prefix = M.detect_prefix(archiveId)
		local last = prefix and M.find_max_patch_index(prefix, archiveId) or -1
		maxIndex = last < 0 and 15 or (last + 5)
	end

	local paths = {}
	for index = 0, maxIndex do
		paths[#paths + 1] = string.format("data/%s.patch_%d.gpu_resources", archiveId, index)
		if not __hd2_chef then paths[#paths + 1] = string.format("./data/%s.patch_%d.gpu_resources", archiveId, index) end
		if not __hd2_chef then paths[#paths + 1] = string.format("../data/%s.patch_%d.gpu_resources", archiveId, index) end
	end
	return paths
end

--- 这个前缀下有没有 patch N（基文件或 `.gpu_resources` sidecar 都算"存在"）。
--- <para>
--- 只看"有没有文件"，不读内容：要用它做几十次探测，不能把几十个几十 MB 的包打开读。
--- 基文件与 sidecar 任一存在就算这个序号被占用——部署时一个 patch group 的三份文件
--- （base / .stream / .gpu_resources）共用同一个序号，所以按任一文件判断都不会漏。
--- </para>
function M.patch_exists(prefix, archiveId, index)
	local base = prefix .. archiveId .. ".patch_" .. index
	local handle = io.open(base, "rb")
	if handle ~= nil then
		handle:close()
		return true
	end
	handle = io.open(base .. ".gpu_resources", "rb")
	if handle ~= nil then
		handle:close()
		return true
	end
	return false
end

--- 找出部署里**最大的** patch 序号：倍增探上界 + 二分定位。
--- <para>
--- 为什么不能线性扫：序号上界是"这个玩家装了多少个带 patch 的 mod"，没有可信上限；
--- 按 0..N 全扫是 O(N) 次 io.open，装两百个 mod 就是两百次磁盘探测。
--- 倍增+二分是 O(log N)：N=200 时约二十次。
--- </para>
--- <para>
--- 部署序列是连续的（管理器每次先删掉 data 里所有旧 patch，再按载入顺序从 0 重新编号），
--- 所以"存在 ⇒ 之前的都存在"这个假设成立；万一哪天出现空洞，调用方还会按 +5 的余量补扫。
--- </para>
function M.find_max_patch_index(prefix, archiveId, cap)
	cap = cap or 4096
	if not M.patch_exists(prefix, archiveId, 0) then return -1 end

	local low, high = 0, 1
	while high <= cap and M.patch_exists(prefix, archiveId, high) do
		low, high = high, high * 2
	end
	if high > cap then high = cap end

	while low + 1 < high do
		local mid = math.floor((low + high) / 2)
		if M.patch_exists(prefix, archiveId, mid) then
			low = mid
		else
			high = mid
		end
	end
	return low
end

--- 找出"能打开 patch 的那个前缀"。
--- <para>
--- 运行时不知道 data 的绝对路径，只能挨个试；试准一个就够——再往下扫都用它，
--- 免得每个序号都把五个前缀试一遍（那是五倍的 io.open）。
--- 返回 <c>nil</c> 表示一个前缀都没有 patch_0，调用方按"没部署"处理。
--- </para>
function M.detect_prefix(archiveId, prefixes)
	prefixes = prefixes or (__hd2_chef and {"data/"} or { "data/", "data\\", "./data/", "../data/", "..\\data\\" })
	for _, prefix in ipairs(prefixes) do
		if M.patch_exists(prefix, archiveId, 0) then return prefix end
	end
	return nil
end

local function read_file(path)
	local handle = io.open(path, "rb")
	if handle == nil then return nil end
	local bytes = handle:read("*a")
	handle:close()
	return bytes
end

-- 只读末尾 N 字节。
-- 为什么必须这么做：`.gpu_resources` 动辄几十 MB，整读会让加载卡住好几秒
-- （实测 3~5 秒，玩家能明显感到卡顿）。而容器就在文件末尾、只有十来 KB，
-- 所以先 seek 到末尾拿大小，再按需回读——协议文档里也是这么要求的。
local function read_tail(path, count)
	local handle = io.open(path, "rb")
	if handle == nil then return nil end
	local size = handle:seek("end")
	if size == nil or size < count then
		handle:close()
		return nil, 0
	end
	handle:seek("set", size - count)
	local bytes = handle:read(count)
	handle:close()
	return bytes, size
end

--- 只取容器那一段（footer 56 字节 → 解析出容器长度 → 回读容器）。
--- 成功返回容器字节串与文件大小；失败返回 nil 与原因。
function M._read_container_bytes(path)
	-- 先拿 footer：它固定在 EOF 的 56 字节里。
	local footer, size = read_tail(path, FOOTER_SIZE)
	if footer == nil then
		return nil, "文件小于 56 字节或读不到"
	end
	if footer:sub(1, 8) ~= FOOTER_MAGIC then
		return nil, "末尾没有 HD2PBFT1 footer"
	end
	-- footer 串里 footer 从 1 开始，所以 0 基的 0x10 落在 1 基的 17。
	local containerLength = u64(footer, 17)
	if containerLength < HEADER_SIZE + FOOTER_SIZE or containerLength > size then
		return nil, "footer 里的容器长度不自洽"
	end

	-- 再只回读容器本身。
	local containerBytes = read_tail(path, containerLength)
	if containerBytes == nil then
		return nil, "回读容器失败"
	end
	if containerBytes:sub(1, 8) ~= CONTAINER_MAGIC then
		return nil, "容器起点不是 HD2PBX01"
	end
	return containerBytes, size
end

--- 扫候选路径，返回第一个能解析出弹簧 rig 的结果。
function M.load_rig(searchPaths, logger)
	searchPaths = searchPaths or M.default_search_paths()
	for _, path in ipairs(searchPaths) do
		-- 先看文件在不在（避免对每个候选路径都去 open 全文）。
		local probeHandle = io.open(path, "rb")
		if probeHandle ~= nil then
			probeHandle:close()
			-- 先认"裸 rig"（HD2SRG01）：热改参数时最常用这个形态，不必每次重新封容器。
			local magicHandle = io.open(path, "rb")
			local magic = magicHandle and magicHandle:read(8) or ""
			if magicHandle then magicHandle:close() end
			if magic == RIG_MAGIC then
				local fileHandle = io.open(path, "rb")
				local raw = fileHandle and fileHandle:read("*a") or nil
				if fileHandle then fileHandle:close() end
				local rig, reason = raw and M.parse_rig(raw) or nil, nil
				if rig ~= nil then
					if logger then
						logger(string.format("[physbone] 从 %s 读到裸 rig：%d 根骨", path, #rig.bones))
					end
					return rig, path
				end
				if logger then
					logger(string.format("[physbone] %s 是 HD2SRG01 但解析失败：%s", path, tostring(reason)))
				end
			end
			local containerBytes, sizeOrReason = M._read_container_bytes(path)
			local container = containerBytes and M.parse_container(containerBytes) or nil
			if container == nil and logger then
				logger(string.format("[physbone] %s 里没有可用容器（%s）", path, tostring(sizeOrReason)))
			end
			if container ~= nil then
				local record = M.find_record(container, "hd2_spring_rig.bin")
				if record ~= nil then
					local rig = M.parse_rig(record.data)
					if rig ~= nil then
						-- driver rig（VRD 姿态驱动）是**可选**第二条记录：
						-- 没有它（旧包 / 无 driver 骨的模型）就是现状行为；读坏了记日志并继续，
						-- 绝不让一条可选记录毁掉整份弹簧 rig。
						local driverRecord = M.find_record(container, "hd2_driver_rig.bin")
						if driverRecord ~= nil then
							local drivers, driverReason = M.parse_driver_rig(driverRecord.data)
							if drivers ~= nil then
								rig.drivers = drivers
								if logger then
									logger(string.format("[physbone] 从 %s 读到 %d 根 driver 骨（HD2DRV01）",
										path, #drivers.bones))
								end
							elseif logger then
								logger("[physbone] 容器里 hd2_driver_rig.bin 解析失败（忽略，仅弹簧链生效）：%s",
									tostring(driverReason))
							end
						end
						if logger then
							logger(string.format("[physbone] 从 %s 读到 %d 根骨（容器 %d 字节）",
								path, #rig.bones, container.length))
						end
						return rig, path
					end
					if logger then
						local _, reason = M.parse_rig(record.data)
						logger("[physbone] 容器里 hd2_spring_rig.bin 解析失败：" .. tostring(reason))
					end
				end
			end
		end
	end
	return nil, "所有候选路径都没找到可用的弹簧 rig"
end

-- ---------------------------------------------------------------------------
-- 链：把 jiggle 骨按父子关系串起来
-- ---------------------------------------------------------------------------

--- 返回链数组。链根 = 父骨不是 jiggle 骨的那些。
--- <para>
--- ⚠️ <b>不能把整棵树 DFS 摊平成一条链。</b>旧实现从链根出发一路走，于是<b>分叉节点的
--- 第二个子骨被当成第一个子骨的续节</b>：方向沿 `k-1` 传递时，兄弟分支的弯曲会串到另一条
--- 分支上。真实资产实测：骨 96→{97,98,100} 摊平后，"99→100"这一对人造折角是 <b>154.3°</b>，
--- 而生产日志里数千帧恒定不变的"偏离绑定峰值"恰好就是它（"闪电状折痕 / Z 字形扭曲"）。
--- </para>
--- <para>
--- 切法：一条路径从"链根"或"分叉节点的每个子骨"开始，沿<b>唯一子骨</b>一路走到底。
--- 分叉节点本身留在它所在的那条路径里（作为末节），子骨各自开新路径。
--- 这样每个骨恰好被一条路径驱动一次，不会有两个求解器抢写同一根骨。
--- </para>
--- <para>
--- 路径首节如果父骨也是 jiggle 骨（即它是某个分叉的孩子），它的"上一节"在别的路径里，
--- 拿不到那一条的模拟方向 ⇒ 用<b>静止方向</b>当基准（跨路径的耦合一律不做）。
--- 这是有意的降级：宁可让分叉处"不传递弯曲"，也不要造假折角。
--- </para>
---@return table chains 每条路径是一个骨记录数组；首节的 `isBranch` 为 true 表示它有 jiggle 父骨
---@return table byIndex 源骨下标 → 骨记录
function M.build_chains(bones)
	local byIndex = {}
	for _, bone in ipairs(bones) do byIndex[bone.index] = bone end

	local children = {}
	for _, bone in ipairs(bones) do
		local key = bone.parent
		children[key] = children[key] or {}
		children[key][#children[key] + 1] = bone
	end

	M.apply_world_segments(bones)

	-- 起点：① 父骨不是 jiggle 骨（真正的链根）② 父骨是 jiggle 骨但那个父骨有多个 jiggle 子骨
	local function isForkParent(bone)
		local kids = children[bone.index]
		return kids ~= nil and #kids > 1
	end

	local chains, visited = {}, {}
	local function walk(start)
		local path = {}
		local current = start
		local guard = 0
		while current ~= nil do
			-- 防成环：源数据里父子关系成环的话，这个 while 会永远转下去，
			-- 而它跑在游戏主线程上 —— 表现就是整局卡死（AppHang），不是报错。
			guard = guard + 1
			if guard > 10000 then break end
			if visited[current.index] then break end
			visited[current.index] = true
			path[#path + 1] = current
			local kids = children[current.index]
			if kids == nil or #kids == 0 then break end
			if #kids > 1 then break end       -- 分叉：当前节点收尾，子骨各自开新路径
			current = kids[1]
		end
		return path
	end

	-- 先按"源骨下标"把起点排好，保证同一份 rig 每次切出来的顺序一致
	-- （顺序影响日志与写节点顺序；不确定性会让"同样的资产两次表现不同"变成玄学问题）。
	local starts = {}
	for _, bone in ipairs(bones) do
		local parent = byIndex[bone.parent]
		if parent == nil or isForkParent(parent) then
			starts[#starts + 1] = bone
		end
	end
	table.sort(starts, function(a, b) return a.index < b.index end)

	for _, start in ipairs(starts) do
		local path = walk(start)
		if #path > 0 then
			path.isBranch = (byIndex[start.parent] ~= nil)
			path.parentRecord = path.isBranch and byIndex[start.parent] or nil
			chains[#chains + 1] = path
		end
	end

	-- 兜底：成环 / 自引用导致某些骨没有任何"起点"可达。按骨下标补成单节路径，
	-- 让它们至少还能被驱动（并且计数上不会凭空少一批）。
	for _, bone in ipairs(bones) do
		if not visited[bone.index] then
			chains[#chains + 1] = { bone, isBranch = byIndex[bone.parent] ~= nil,
				parentRecord = byIndex[bone.parent] }
		end
	end
	return chains, byIndex
end

-- ---------------------------------------------------------------------------
-- 尖端点簧核（Valve `jigglebones.cpp` 语义；纯数字，不碰引擎，可离线单测）
--
-- 为什么换内核：旧核是"每骨两个独立角度振子 + 锚点位置二阶差分 + 手调 MASS_BASE"。
-- 读 Valve 源码后确认三件事（见 docs/physbone-compat-design-consolidated.md §3）：
--   1. 弹簧作用在**尖端质点的世界位置**上：`a = k·e − c·v`，**没有质量除法**
--      ⇒ `ωn = √k`、`ζ = c/(2√k)`，**不需要任何自由常数**；
--   2. `tipMass` 不是质量，它是**重力加速度幅值**（源码 `tipAccel.z -= tipMass`）
--      ⇒ 静止下垂角 = `tipMass/(k·length)`，与单位无关；
--   3. 驱动来自 **goalTip 与 tipPos 的差**，不需要任何加速度输入
--      ⇒ 二阶差分、maxAccel 钳位、positionSmoothing 这一整类补丁全部可以删。
--
-- 本实现是 "Tier B"：额外读锚点的世界旋转，把 bind 偏移与切向轴旋到当前朝向，
-- 于是**转身/转头也会产生惯性**（旧核完全做不到，这正是"像钢板"的主因之一）。
-- 实测依据：E5（`world_rotation` 跟着动画变）、E5b（四元数是 xyzw）、
--          E1（上轴 = +Z）、E2（`to_elements` 是 packed9）、E3（轴必须自己归一化）。
-- ---------------------------------------------------------------------------

-- Source 的长度单位是 1 单位 ≈ 0.75 英寸 ≈ 1.905 cm。
-- ⚠️ 这个 local 必须在下面所有用到它的函数**之前**声明（Lua 是词法作用域，
-- 后声明的 local 对先定义的函数不可见 —— 会静默取到全局 nil）。
local SOURCE_UNIT_TO_METERS = 0.75 * 0.0254

local function qmul(ax, ay, az, aw, bx, by, bz, bw)	return aw * bx + ax * bw + ay * bz - az * by,
		aw * by - ax * bz + ay * bw + az * bx,
		aw * bz + ax * by - ay * bx + az * bw,
		aw * bw - ax * bx - ay * by - az * bz
end

local function qconj(x, y, z, w) return -x, -y, -z, w end

--- 用四元数旋转一个向量：v' = q · v · q*
local function qrot(qx, qy, qz, qw, vx, vy, vz)
	local tx = 2 * (qy * vz - qz * vy)
	local ty = 2 * (qz * vx - qx * vz)
	local tz = 2 * (qx * vy - qy * vx)
	return vx + qw * tx + (qy * tz - qz * ty),
		vy + qw * ty + (qz * tx - qx * tz),
		vz + qw * tz + (qx * ty - qy * tx)
end

--- 轴角 → 四元数。**轴必须自己归一化**（一致性电池 E3：引擎不会替你归一化）。
local function q_axis_angle(ax, ay, az, angle)
	local length = math.sqrt(ax * ax + ay * ay + az * az)
	if length < 1e-9 then return 0, 0, 0, 1 end
	local s = math.sin(angle * 0.5) / length
	return ax * s, ay * s, az * s, math.cos(angle * 0.5)
end

--- 从 f 转到 t 的最小旋转（都是单位向量）。
--- <para>
--- 返回 <c>轴 x, y, z, 角度</c>；<b>同向</b>时返回 nil（不需要转）。
--- ⚠️ <b>反平行也必须返回一个确定的轴</b>，不能返回 nil —— 调用方历史上把 nil 当成"零旋转"，
--- 于是 180° 的转弯变成 0°（离线实测：目标 179.95° / 180.0° 输出 0°，方向误差 179.95° / 180°）。
--- 180° 的旋转轴不唯一（任何垂直于 f 的轴都行），所以这里取一个**确定**的垂直轴，
--- 保证同一输入每次得到同一条轴（否则每帧随机翻，表现是抖动）。
--- </para>
local function swing_axis(fx, fy, fz, tx, ty, tz)
	local dot = fx * tx + fy * ty + fz * tz
	if dot > 0.9999995 then return nil end
	local cx, cy, cz = fy * tz - fz * ty, fz * tx - fx * tz, fx * ty - fy * tx
	local length = math.sqrt(cx * cx + cy * cy + cz * cz)
	if length < 1e-9 then
		if dot > 0 then return nil end
		-- 反平行：造一个与 f 垂直的确定轴。f 接近世界 up 时退到 +X，避免叉积退化。
		local ax, ay, az = 0, 0, 1
		if math.abs(fz) > 0.9 then ax, ay, az = 1, 0, 0 end
		cx, cy, cz = fy * az - fz * ay, fz * ax - fx * az, fx * ay - fy * ax
		length = math.sqrt(cx * cx + cy * cy + cz * cz)
		if length < 1e-9 then return 1, 0, 0, math.pi end
		return cx / length, cy / length, cz / length, math.pi
	end
	local clamped = math.max(-1, math.min(1, dot))
	return cx / length, cy / length, cz / length, math.acos(clamped)
end

M._q = { mul = qmul, conj = qconj, rot = qrot, axis_angle = q_axis_angle, swing = swing_axis }

--- 四元数 → 轴角（轴单位化，角度 0..π）。
--- 取「短弧」表示（先保证 w ≥ 0），否则相邻帧会在 q/−q 之间跳变。
local function q_to_axis_angle(qx, qy, qz, qw)
	if qw < 0 then qx, qy, qz, qw = -qx, -qy, -qz, -qw end
	local s2 = qx * qx + qy * qy + qz * qz
	local len = math.sqrt(s2)
	if len < 1e-9 then return 0, 0, 1, 0 end
	return qx / len, qy / len, qz / len, 2 * math.atan2(len, qw)
end
M._q.to_axis_angle = q_to_axis_angle

--- **曲率扩散**：把"相邻节的额外弯曲"沿链抹平。
--- <para>
--- 为什么非有不可（2026-11-03 实测）：每一节都是**独立的弹簧铰链**，相邻两节之间
--- 没有任何东西约束"曲率"。于是弯曲必然塌到某一个关节上，表现为**折线 / 多截棍**：
--- 例如 4 节链的相邻节夹角可能只有 9.4° / 42.2° / 9.6°，整条链的弯曲全集中在第 3 个关节。
--- 真实头发/布料是一根**弹性杆**：曲率沿长度铺开。这里把每节的"额外弯曲"
--- （相对 bind 的相对旋转）取出来，沿链做一次 1-2-1 加权平滑，再重建各节方向。
--- </para>
--- <para>
--- <b>对正常模型零影响</b>：额外弯曲全为 0（= 形状等于 bind 形状）时，平滑后仍是 0，
--- 重建出的方向与输入逐位相同；`blend = 0` 时直接返回。
--- </para>
---@param item table 需要 `dirs` / `restDir` / `segDirLocal` / `bones` / `tips`
---@param blend number 0..1，0 = 关闭（逐位不变），1 = 完全取邻居平均
---@param budget number|nil 整条链"额外弯曲总量"的弧度上限；超了就整体等比缩回（nil = 不限）
function M.relax_bending(item, blend, budget)
	local dirs = item.dirs
	local rest = item.restDir
	local count = #dirs
	if blend == nil or blend <= 0 or rest == nil then return false end
	if count < 3 then return false end     -- 两节只有一个关节，没有"曲率分布"可言

	-- ① 每节的额外弯曲，表达成**轴 × 角**的世界矢量（相邻节的轴基本同向，可以线性平均）
	local extra = item.bendExtra
	if extra == nil then extra = {}; item.bendExtra = extra end
	local smoothed = item.bendSmooth
	if smoothed == nil then smoothed = {}; item.bendSmooth = smoothed end

	local total = 0
	for index = 2, count do
		local sr, sc = rest[index - 1], rest[index]
		local ba, bb, bc, bAngle = swing_axis(sr[1], sr[2], sr[3], sc[1], sc[2], sc[3])
		local da, db, dc = dirs[index - 1], dirs[index]
		local ca, cb, cc, cAngle = swing_axis(da[1], da[2], da[3], db[1], db[2], db[3])

		local ex, ey, ez = 0, 0, 0
		if cAngle ~= nil then
			-- q_extra = q_cur · conj(q_bind)
			local curX, curY, curZ, curW = q_axis_angle(ca, cb, cc, cAngle)
			local bindX, bindY, bindZ, bindW = 0, 0, 0, 1
			if bAngle ~= nil then bindX, bindY, bindZ, bindW = q_axis_angle(ba, bb, bc, bAngle) end
			local qx, qy, qz, qw = qmul(curX, curY, curZ, curW, -bindX, -bindY, -bindZ, bindW)
			local ax, ay, az, angle = q_to_axis_angle(qx, qy, qz, qw)
			ex, ey, ez = ax * angle, ay * angle, az * angle
		end
		local slot = extra[index]
		if slot == nil then slot = {}; extra[index] = slot end
		slot[1], slot[2], slot[3] = ex, ey, ez
		total = total + math.sqrt(ex * ex + ey * ey + ez * ez)
	end

	-- ② 整链预算：弯曲总量超过预算就整体等比缩回。
	--    这一条治的是"7 节 × 每节都朝同一侧弯"累加成螺旋 —— 那种链在画面上会卷回去。
	local scale = 1
	if budget ~= nil and budget > 0 and total > budget then scale = budget / total end

	-- ③ 1-2-1 平滑（端点不动），再按 blend 与原值插值
	for index = 2, count do
		local cur = extra[index]
		local prev = extra[index - 1] or cur
		local next = extra[index + 1] or cur
		local avgX = (prev[1] + 2 * cur[1] + next[1]) * 0.25
		local avgY = (prev[2] + 2 * cur[2] + next[2]) * 0.25
		local avgZ = (prev[3] + 2 * cur[3] + next[3]) * 0.25
		local slot = smoothed[index]
		if slot == nil then slot = {}; smoothed[index] = slot end
		slot[1] = (cur[1] + (avgX - cur[1]) * blend) * scale
		slot[2] = (cur[2] + (avgY - cur[2]) * blend) * scale
		slot[3] = (cur[3] + (avgZ - cur[3]) * blend) * scale
	end

	-- ④ 从链首往后重建方向：dir_k = dir_{k-1} 依次转 q_bind · q_extra
	for index = 2, count do
		local sr, sc = rest[index - 1], rest[index]
		local ba, bb, bc, bAngle = swing_axis(sr[1], sr[2], sr[3], sc[1], sc[2], sc[3])
		local bindX, bindY, bindZ, bindW = 0, 0, 0, 1
		if bAngle ~= nil then bindX, bindY, bindZ, bindW = q_axis_angle(ba, bb, bc, bAngle) end
		local smooth = smoothed[index]
		local sx, sy, sz = smooth[1], smooth[2], smooth[3]
		local sa = math.sqrt(sx * sx + sy * sy + sz * sz)
		local exX, exY, exZ, exW = 0, 0, 0, 1
		if sa > 1e-12 then exX, exY, exZ, exW = q_axis_angle(sx / sa, sy / sa, sz / sa, sa) end
		local qx, qy, qz, qw = qmul(bindX, bindY, bindZ, bindW, exX, exY, exZ, exW)
		local d = dirs[index - 1]
		local nx, ny, nz = qrot(qx, qy, qz, qw, d[1], d[2], d[3])
		local len = math.sqrt(nx * nx + ny * ny + nz * nz)
		if len > 1e-9 then
			local slot = dirs[index]
			slot[1], slot[2], slot[3] = nx / len, ny / len, nz / len
		end
	end
	return true
end

--- 每帧一次：算出「静止方向」（bind 方向在当前锚点朝向下的样子）与「相邻节之间的绑定相对旋转」。
--- 只算一次，子步里复用；`step_tip` 与 `local_rotations` 都吃这一份，判据才一致。
--- <para>
--- 这是"头发不自然下垂 / 朝错误方向下垂"的修复点：旧实现里本节的"父段前向"直接抄上一节的
--- **模拟**方向，于是链的零力平衡态变成一条**直线**，作者在 bind 姿态里做出的下垂被当成
--- "要纠正的偏差"。正确关系是：本节目标 = 上一节的模拟方向经「上一节 → 本节」的
--- 绑定相对旋转转过去 —— 这样 `dirs[k-1] == rest[k-1]` 时目标正好等于 `rest[k]`。
--- </para>
local function ensure_rest_dirs(item, qx, qy, qz, qw)
	local gqx, gqy, gqz, gqw = qx, qy, qz, qw
	-- 世界朝向锚定（`item.goalQ`）：目标朝向用**绑定姿态**的锚点旋转来算，而不是当前动画旋转。
	-- 效果：父级（上臂）怎么转，只带动这条链**平移**，不改变它的朝向 —— 布料感的关键。
	-- 对应源数据里大袖子的 yaw/pitch 约束 flag（0x3d），头发（0x31）不启用。
	if item.goalQ ~= nil then
		gqx, gqy, gqz, gqw = item.goalQ[1], item.goalQ[2], item.goalQ[3], item.goalQ[4]
	end
	local count = #item.bones
	local rest = item.restDir
	if rest == nil then rest = {}; item.restDir = rest end
	local rel = item.relDev
	if rel == nil then rel = {}; item.relDev = rel end
	for index = 1, count do
		local s = item.segDirLocal[index]
		local slot = rest[index]
		if slot == nil then slot = {}; rest[index] = slot end
		slot[1], slot[2], slot[3] = qrot(gqx, gqy, gqz, gqw, s[1], s[2], s[3])
	end
	rel[1] = nil
	-- P0-4：相对旋转槽位原地复用。原来每帧每骨 `rel[index] = {ax,ay,az,angle}`，
	-- 一条 15 节的裙/发链在动画角色上就是每秒 900 个表——这些短命表全进 GC。
	-- 语义不变：`rel[index] == nil` 仍然表示"相邻两节静止方向相同，直接透传"。
	for index = 2, count do
		local a, b = rest[index - 1], rest[index]
		local ax, ay, az, angle = swing_axis(a[1], a[2], a[3], b[1], b[2], b[3])
		if ax == nil then
			rel[index] = nil
		else
			local slot = rel[index]
			if slot == nil then
				rel[index] = { ax, ay, az, angle }
			else
				slot[1], slot[2], slot[3], slot[4] = ax, ay, az, angle
			end
		end
	end
	item.restQx, item.restQy, item.restQz, item.restQw = qx, qy, qz, qw
end
M._ensure_rest_dirs = ensure_rest_dirs


--- 源骨的约束标志位（`mstudiojigglebone_t.flags` 的低 7 位，与 HD2SourceModel.SourceJiggleFlags 一致）。
M.FLAG_FLEXIBLE = 0x01
M.FLAG_RIGID = 0x02
M.FLAG_YAW_CONSTRAINED = 0x04
M.FLAG_PITCH_CONSTRAINED = 0x08
M.FLAG_ANGLE_CONSTRAINED = 0x10
M.FLAG_LENGTH_CONSTRAINED = 0x20
M.FLAG_BASE_SPRING = 0x40

--- 取 flags 的某一位。PUC Lua 5.1 没有位运算库，用整除取余。
local function flag_set(flags, bit)
	if type(flags) ~= "number" or flags <= 0 then return false end
	return math.floor(flags / bit) % 2 == 1
end

-- Source linear DOFs use the same acceleration equation as the angular springs.
-- Invalid authored linear parameters fail closed; inactive flag groups are not read.
local function linear_number(value, fallback)
 if value == nil then return fallback end
 if type(value) ~= "number" or value ~= value or value == math.huge or value == -math.huge then return nil end
 return value
end

local function linear_gains(gains, params, flags, lengthScale, gravityScale)
 if flags == nil then return end -- legacy numeric fixtures retain the old fixed-length contract
 local flexible = flag_set(flags, M.FLAG_FLEXIBLE)
 local rigid = flag_set(flags, M.FLAG_RIGID)
 gains.noTipFlex = not flexible and not rigid or nil
 gains.rigidTip = rigid and not flexible or nil
 if (flexible or rigid) and not flag_set(flags, M.FLAG_LENGTH_CONSTRAINED) then
  gains.freeLength = true
  if flexible then
   local k = linear_number(params.alongStiffness, 100)
   local c = linear_number(params.alongDamping, 0)
   if k == nil or c == nil or k < 0 or c < 0 then
    gains.freeLength = nil
    gains.invalidLinearParams = true
   else gains.kAlong, gains.cAlong = k, c end
  end
 end
 if flag_set(flags, M.FLAG_BASE_SPRING) then
  local k = linear_number(params.baseStiffness, 100)
  local c = linear_number(params.baseDamping, 0)
  local gravity = linear_number(params.baseMass, 0)
  local minNames = { "baseMinLeft", "baseMinUp", "baseMinForward" }
  local maxNames = { "baseMaxLeft", "baseMaxUp", "baseMaxForward" }
  local frictionNames = { "baseLeftFriction", "baseUpFriction", "baseForwardFriction" }
  local minimum, maximum, friction = {}, {}, {}
  local valid = k ~= nil and c ~= nil and gravity ~= nil and k >= 0 and c >= 0
  for axis = 1, 3 do
   local lo = linear_number(params[minNames[axis]], -100)
   local hi = linear_number(params[maxNames[axis]], 100)
   local f = linear_number(params[frictionNames[axis]], 0)
   if lo == nil or hi == nil or f == nil or lo > hi or f < 0 then valid = false
   else minimum[axis], maximum[axis], friction[axis] = lo * lengthScale, hi * lengthScale, f end
  end
  if valid then
   gains.baseSpring = { k = k, c = c, g = gravity * gravityScale,
    minimum = minimum, maximum = maximum, friction = friction }
  else gains.invalidLinearParams = true end
 end
end

--- 29 个源参数 → 求解器增益。
--- <para>
--- 关键：`k` 的量纲是 1/s²、`c` 是 1/s，**与长度单位无关**，所以 ωn/ζ 可以直用。
--- 但 `length` 和 `tipMass` **是两种不同的量，必须用两个不同的比例换算**：
---   `length` 是**长度**（源单位 → 米，×0.01905）；
---   `tipMass` 是 Valve 里的**重力加速度幅值**（源单位/s² → 米/s²，同样 ×0.01905）。
--- 只有在"rig 里的长度已经是米"的场合，长度比例才该是 1.0 —— 而重力比例**仍然**是 0.01905。
--- 2026-10-31 踩过：把同一个 scale 用在两者上（探针传 1.0），于是 g=200 而不是 3.81，
--- 静垂角算成 81.9°，远超 35° 限位 ⇒ 头发被重力顶死在限位上、"总是指向正下方"。
--- 旧版的 `MASS_BASE = 300` 把 `tipMass` 当惯性质量放进分母，等于给每个资产换了刚度，已删除。
--- </para>
---@param opts table|nil { normalize = false, flags = <源骨 flags> }
---   `flags` 决定"限位从哪来"：带 `angleCon` 就用锥；只有 `yawCon/pitchCon` 就由分轴范围外包成锥；
---   两者都没有才真的不限位。不给 flags 时保持旧行为（只看 `angleLimit`），便于纯数学测试。
function M.gains_of(params, lengthScale, gravityScale, opts)
	lengthScale = lengthScale or SOURCE_UNIT_TO_METERS
	gravityScale = gravityScale or SOURCE_UNIT_TO_METERS
	params = params or {}
	local kYaw = math.max(tonumber(params.yawStiffness) or 50, 1e-3)
	local cYaw = math.max(tonumber(params.yawDamping) or 0, 0)
	-- 源模型里 pitch 的刚度/阻尼常常与 yaw 不同；旧核只读 yaw，等于丢掉一半参数。
	local kPitch = math.max(tonumber(params.pitchStiffness) or kYaw, 1e-3)
	local cPitch = math.max(tonumber(params.pitchDamping) or cYaw, 0)
	local length = math.max(tonumber(params.length) or 30, 1e-3) * lengthScale
	-- 角度限位 ≥180° 等于**不限位**（袖子的 360° 就是这种情况）。
	-- 必须归一成 0：否则 cos(2π)=1 会让 step_tip 的 `dot < cosLimit` 几乎恒真，
	-- 每骨每帧白跑一次限位分支（swing_axis + q_axis_angle + qrot）。
	-- 行为等价：limit=2π 时 `angle > 2π` 永远不成立，和 limit=0 跳过分支完全一样。
	local angleLimit = math.abs(tonumber(params.angleLimit) or 0.6)
	if angleLimit >= math.pi then angleLimit = 0 end
	-- 没有锥（angleCon）时，退到 yaw/pitch **分轴**约束（每根骨相对自己的绑定方向各夹各的）。
	local limitSource = "cone"
	local flags = opts and opts.flags
	local limitYaw, limitPitch, axisLimits = 0, 0, false
	if angleLimit == 0 and flags ~= nil then
		if not flag_set(flags, M.FLAG_ANGLE_CONSTRAINED) then
			local yaw = math.max(math.abs(tonumber(params.minYaw) or 0), math.abs(tonumber(params.maxYaw) or 0))
			local pitch = math.max(math.abs(tonumber(params.minPitch) or 0), math.abs(tonumber(params.maxPitch) or 0))
			if yaw > 0 or pitch > 0 then
				-- 分轴：每根骨相对**自己绑定方向**各夹各的（见 step_tip 里的说明）。
				-- 存 sin(限位角)：后面比的是单位向量在轴上的分量，本来就是 sin。
				--
				-- `limitRelax` 把所有分轴限位按倍数放宽（1.0 = 完全尊重作者）。
				-- 存在的理由：有些资产作者给的 yaw 只有 ±15°，而实测摆动需求能到 ±57°
				-- （lime 的 Side.L/R、Back_S.L/R）——按作者值夹必然是"几乎不动的硬杆"。
				-- 尊重还是放宽是**产品选择**，不是对错，所以做成显式开关，不偷偷改。
				local relax = (opts and tonumber(opts.limitRelax)) or 1
				if relax ~= 1 and relax > 0 then
					yaw = yaw * relax
					pitch = pitch * relax
				end
				limitYaw = (yaw > 0 and yaw < math.pi) and math.sin(yaw) or 1
				limitPitch = (pitch > 0 and pitch < math.pi) and math.sin(pitch) or 1
				axisLimits = true
				limitSource = "yawPitchAxes"
				-- 外包锥只用来做诊断/兜底：两轴合成后的最大偏角。
				local combined = math.min(math.pi * 0.5, math.sqrt(yaw * yaw + pitch * pitch))
				angleLimit = combined
			else
				limitSource = "none"
			end
		else
			-- 带 angleCon 但限位写成了 0。严格讲这是"作者要求一点都不许转"，
			-- 但真按 0° 夹会让这根骨**完全冻住**，而"冻住一块布"比"它多晃两下"难看得多，
			-- 也更容易被误判成"物理没生效"。目前**不强制**，只在限位来源统计里标出来
			-- （`coneZero`），真遇到这样的资产再去决定要不要夹。扫过的四份 rig 里没有这种。
			limitSource = "coneZero"
		end
	end
	local gains = {
		kYaw = kYaw, cYaw = cYaw,
		kPitch = kPitch, cPitch = cPitch,
		L = length,                                        -- 虚拟杆长（米）
		g = (tonumber(params.tipMass) or 0) * gravityScale, -- 重力加速度幅值（米/秒²）
		limit = angleLimit,
		limitSource = limitSource,
		axisLimits = axisLimits,
		limitYaw = limitYaw,
		limitPitch = limitPitch,
		-- 预存 cos(limit)：step_tip 判断"是否超限"时只需 dot < cosLimit，
		-- 不用每骨每子步调一次 acos（省一次 C 库调用）。见 step_tip 的说明。
		cosLimit = math.cos(angleLimit),
		omegaYaw = math.sqrt(kYaw), zetaYaw = cYaw / (2 * math.sqrt(kYaw)),
		omegaPitch = math.sqrt(kPitch), zetaPitch = cPitch / (2 * math.sqrt(kPitch)),
	}
	-- ⚠️ **默认不再做频段归一化**（2026-11-03 反转了 2026-11-01 的决定）。
	--
	-- 理由：`yawStiffness` / `yawDamping` 就是作者用来区分"硬铰接 ↔ 软布料"的旋钮，
	-- 换成 ωn = √k 与 ζ = c/(2√k) 之后两族的差别是**量级**级别的（真实数据）：
	--   · 头发族   k=50, c=7  ⇒ ωn=7.07 rad/s, ζ=0.49  （弹、回位快、会回弹）
	--   · 大袖子族 k=1,  c=10 ⇒ ωn=1.00 rad/s, ζ=5.0   （沉、滞、不回弹、被重力主导）
	-- 旧策略把 ωn 夹进 [4,12]、ζ 夹进 [0.4,1.2]，等于把"很软很滞的布"改写成
	-- "中等硬、还有点弹的链" —— 那正是"多截棍感"的一部分来源。
	--
	-- 保留 `M.normalize_gains` 与两个频段常量：① 诊断脚本要报"哪些骨会被夹"；
	-- ② 想临时回到旧口径可传 `{ normalize = true }`。
	if opts and opts.normalize == true then
		M.normalize_gains(gains)
	else
		gains.normalized = false
	end
	linear_gains(gains, params, flags, lengthScale, gravityScale)
	return gains
end

--- 频段归一化：**保留作者的静垂角与阻尼比**，只把自然频率夹进"人眼当它是弹簧"的频段。
---
--- <para>
--- 为什么需要：源作者的数值是按 Source 的求解器调的。大袖子（`k=1, c=10, tipMass=500`）在那边是
--- **布料**手感；搬到我们的逐节尖端弹簧里，`ωn=√k=1 rad/s`（周期 6.3 秒）、`ζ=5`，
--- 结果就是"跟不上 1 Hz 的胳膊动作，整条链被拖着甩"。它在 L4D2 里没有旋转限制（`angleLimit=360°`），
--- 我们也不该给它加——要改的是刚度，不是限位。
--- </para>
--- <para>
--- 归一化只动 **超出频段** 的骨：头发 `ω=7.07, ζ=0.49` 本来就在频段内，输出与源参数逐位相同
--- （离线实测：末节角度 9–22° → 9–22°、尖端摆幅 0.20 → 0.19 m）。
--- 大袖子则从"40–56° 乱甩、尖端 0.28 m"变成"稳定垂落 7°、尖端 0.05 m"。
--- </para>
M.OMEGA_BAND = { min = 4, max = 12 }
-- 下界取 0.4 而不是 0.5：实测样本（Lunalice/Lilium 头发）ζ = c/(2√k) 落在 0.49 附近，
-- 用 0.5 当边界会把这批本来就正常的骨也推一下（离线可见：尖端摆幅 0.20 → 0.19 m）。
-- 0.4 让它们**逐位不变**，同时仍能把袖子的 ζ=5 拉回来。
M.ZETA_BAND = { min = 0.4, max = 1.2 }

function M.normalize_gains(gains)
	local k, c, g, L = gains.kYaw, gains.cYaw, gains.g, gains.L
	if k == nil or L == nil or L <= 0 then return gains end
	local omega = math.sqrt(math.max(k, 1e-9))
	local zeta = (c or 0) / (2 * omega)
	local newOmega = math.max(M.OMEGA_BAND.min, math.min(M.OMEGA_BAND.max, omega))
	local newZeta = math.max(M.ZETA_BAND.min, math.min(M.ZETA_BAND.max, zeta))
	gains.omegaRaw, gains.zetaRaw = omega, zeta
	if math.abs(newOmega - omega) < 1e-9 and math.abs(newZeta - zeta) < 1e-9 then
		gains.normalized = false
		return gains
	end

	-- 静垂角（作者的观感属性）：θ = atan(g / (k·L))。
	-- ⚠️ **不要**为了让 θ 守恒去放大 g。曾经这么做过（g = k·L·tanθ ⇒ 袖子 g=152 m/s²），
	-- 结果是重力压倒一切：尖端被定长约束死死压在球面最低点，胳膊怎么动它都不动 ——
	-- 实测"首节转角变化 0.0°"，玩家看到的就是一块被夹住的钢片。
	-- 保持作者的 g（袖子 9.5 m/s²），静垂角会从 89° 变成约 72°，但实测**世界空间里依然接近垂直**
	-- （7 节累加），同时首节有 16° 的可见摆动。
	local droop = math.atan((g or 0) / math.max(k * L, 1e-9))
	gains.droopRaw = droop
	local newK = newOmega * newOmega
	gains.kYaw = newK
	gains.cYaw = 2 * newZeta * newOmega
	local omegaPitch = math.sqrt(math.max(gains.kPitch or k, 1e-9))
	local newOmegaPitch = math.max(M.OMEGA_BAND.min, math.min(M.OMEGA_BAND.max, omegaPitch))
	gains.kPitch = newOmegaPitch * newOmegaPitch
	gains.cPitch = 2 * newZeta * newOmegaPitch
	gains.omegaYaw, gains.zetaYaw = newOmega, newZeta
	gains.omegaPitch, gains.zetaPitch = newOmegaPitch, newZeta
	gains.normalized = true
	return gains
end

--- 一步积分（纯数字）。anchor 位姿来自动画侧（我们从不写锚点，所以没有反馈）。
--- item 需要：bones[k].gains / .offLocal（锚点局部系里的 bind 偏移）/ .frameLocal（left/up）、
---            item.segDirLocal[k]（bind 时该节在锚点局部系里的方向）、item.tips[k]、item.dirs。
function M.step_tip(item, dt, apx, apy, apz, qx, qy, qz, qw)
	local bones, tips = item.bones, item.tips
	local prevX, prevY, prevZ
	-- 局部化标准库函数：PUC Lua 5.1 不会自动消掉重复的全局→字段查找。
	local sqrt, acos = math.sqrt, math.acos

	-- ── 每帧预算：静止方向 + 相邻节的"绑定相对旋转" ──────────────────────
	-- 旧实现里本节的"父段前向"直接抄上一节的**模拟**方向，于是链的零力平衡态是一条直线，
	-- 作者在 bind 姿态里做出的弯曲被当成"要纠正的偏差"，首帧就把整条链掰直。
	-- 正确关系（与 Valve 的 jigglebones.cpp 同构）：本节目标 = 上一节的模拟方向经
	-- 「上一节 → 本节」的绑定相对旋转转过去。这样 dirs[k-1] == rest[k-1] 时
	-- prev 正好等于 rest[k] ⇒ bind 形状就是平衡形状，而链式弯曲仍然保留。
	--
	-- 成本控制：q 在一帧内不变（update_tip 用同一个锚点跑多个子步），
	-- 所以静止方向与相对旋转**每帧只算一次**，子步里只剩 1 次 axis_angle + 1 次 qrot。
	if item.restQx ~= qx or item.restQy ~= qy or item.restQz ~= qz or item.restQw ~= qw then
		ensure_rest_dirs(item, qx, qy, qz, qw)
	end
	local restDirs, relDevs = item.restDir, item.relDev

	for k = 1, #bones do
		local bone, tip, gains = bones[k], tips[k], bones[k].gains
		-- 该节的基座：**动画基座** —— 只由锚点位姿决定，不含我们写出的姿态（⇒ 不会自激）。
		--
		-- 试过两种"串行基座"（基座取上一节算出来的位置），都**不要**：
		--   ① 基座 = 上一节模拟尖端 ⇒ 链被拉长、最大折返幅度显著恶化；
		--   ② 基座 = 上一节基座 + 真实骨距 ⇒ 折返占比反而更高。
		-- 结论：折线不是基座模型造成的，别在这条路上再试。
		local bx, by, bz
		do
			local ox, oy, oz = qrot(qx, qy, qz, qw, bone.offLocal[1], bone.offLocal[2], bone.offLocal[3])
			bx, by, bz = apx + ox, apy + oy, apz + oz
		end
		-- 父段前向 = 本节**静止方向**，再叠加上一节的实际偏差（见上面每帧预算的说明）。
		-- 路径首节（链根，或分叉节点下的分支起点）没有"同一路径里的上一节"可用
		-- ⇒ 直接用静止方向，不做跨路径耦合（宁可分叉处不传递弯曲，也不造假折角）。
		--
		-- ⚠️ `relDevs[k] == nil` 有**两种完全不同的含义**，必须靠 `k` 区分：
		--   ① k>1 且 rel 为 nil ⇒ 相邻两节的静止方向相同，相对旋转是单位阵
		--      ⇒ prev 必须是 `dirs[k-1]` 原样透传，**不能**退回静止方向 ——
		--      否则父节的偏差传不下来，多节链就变成"只有第一节会动"。
		--   ② k==1 ⇒ 真的没有父节。
		local rest, rel = restDirs[k], relDevs[k]
		if k == 1 then
			prevX, prevY, prevZ = rest[1], rest[2], rest[3]
		elseif rel == nil then
			local d = item.dirs[k - 1]
			prevX, prevY, prevZ = d[1], d[2], d[3]
		else
			local rqx, rqy, rqz, rqw = q_axis_angle(rel[1], rel[2], rel[3], rel[4])
			local d = item.dirs[k - 1]
			prevX, prevY, prevZ = qrot(rqx, rqy, rqz, rqw, d[1], d[2], d[3])
		end
		-- 分解轴（把 bind 时的正交基旋到当前朝向）
		local lx, ly, lz = qrot(qx, qy, qz, qw, bone.frameLocal[1], bone.frameLocal[2], bone.frameLocal[3])
		local ux, uy, uz = qrot(qx, qy, qz, qw, bone.frameLocal[4], bone.frameLocal[5], bone.frameLocal[6])
		local gx = bx + gains.L * prevX
		local gy = by + gains.L * prevY
		local gz = bz + gains.L * prevZ
		if not tip.ready then
            if tip.baseSpringState ~= nil then tip.baseSpringState.ready = false end
			tip.px, tip.py, tip.pz = gx, gy, gz
			tip.vx, tip.vy, tip.vz = 0, 0, 0
			tip.ready = true
		end
		local ex, ey, ez = gx - tip.px, gy - tip.py, gz - tip.pz
		local errYaw, errPitch = lx * ex + ly * ey + lz * ez, ux * ex + uy * ey + uz * ez
		-- ⚠️ Valve 用的是**绝对** tipVel（不是相对目标速度）——匀速走动时的持续滞后正是它给的
		local velYaw = lx * tip.vx + ly * tip.vy + lz * tip.vz
		local velPitch = ux * tip.vx + uy * tip.vy + uz * tip.vz
		local accYaw = gains.kYaw * errYaw - gains.cYaw * velYaw
		local accPitch = gains.kPitch * errPitch - gains.cPitch * velPitch
        if gains.rigidTip or gains.noTipFlex then accYaw, accPitch = 0, 0 end
		-- 重力：上的反面（一致性电池 E1 实测世界 +Z 朝上）
		local ax = accYaw * lx + accPitch * ux
		local ay = accYaw * ly + accPitch * uy
		local az = accYaw * lz + accPitch * uz - gains.g
        if gains.kAlong ~= nil then
            -- Complete the SAME orthonormal frame used by yaw/pitch. The chain
            -- goal can bend with its predecessor; projecting onto that goal instead
            -- would double-count components and break an isotropic 3D spring.
            local fx, fy, fz = ly * uz - lz * uy, lz * ux - lx * uz, lx * uy - ly * ux
            local errorAlong = ex * fx + ey * fy + ez * fz
            local velocityAlong = tip.vx * fx + tip.vy * fy + tip.vz * fz
            local alongAccel = gains.kAlong * errorAlong - gains.cAlong * velocityAlong
            ax, ay, az = ax + alongAccel * fx, ay + alongAccel * fy, az + alongAccel * fz
        end
        if gains.noTipFlex then
            tip.px, tip.py, tip.pz = gx, gy, gz
            tip.vx, tip.vy, tip.vz = 0, 0, 0
            ax, ay, az = 0, 0, 0
        end
		tip.vx, tip.vy, tip.vz = tip.vx + ax * dt, tip.vy + ay * dt, tip.vz + az * dt
		tip.px, tip.py, tip.pz = tip.px + tip.vx * dt, tip.py + tip.vy * dt, tip.pz + tip.vz * dt
        -- Source only projects a length-constrained tip. Free tips retain radial state;
        -- their displayed bone direction is still normalized (this is NOT mesh scaling).
        if gains.freeLength then
            local finite = tip.px == tip.px and tip.py == tip.py and tip.pz == tip.pz
                and tip.vx == tip.vx and tip.vy == tip.vy and tip.vz == tip.vz
                and math.abs(tip.px - bx) < 1e4 and math.abs(tip.py - by) < 1e4 and math.abs(tip.pz - bz) < 1e4
                and math.abs(tip.vx) < 1e6 and math.abs(tip.vy) < 1e6 and math.abs(tip.vz) < 1e6
            if not finite then
                tip.px, tip.py, tip.pz = gx, gy, gz
                tip.vx, tip.vy, tip.vz = 0, 0, 0
                tip.linearResets = (tip.linearResets or 0) + 1
            end
        end
		local dx, dy, dz = tip.px - bx, tip.py - by, tip.pz - bz
		local length = math.sqrt(dx * dx + dy * dy + dz * dz)
		if length < 1e-6 and not (gains.freeLength and gains.test16StableAngular) then
            if gains.freeLength then
                length = math.max(gains.L * 1e-6, 1e-7)
                dx, dy, dz = prevX * length, prevY * length, prevZ * length
            else dx, dy, dz, length = prevX, prevY, prevZ, 1 end
		end
        local axialSpan
        local nx, ny, nz
        if gains.freeLength and gains.test16StableAngular then
            -- TEST16-R1: an axial DOF is virtual spring state, not mesh scaling.
            -- Near zero/negative axial span its normalization is singular. Keep
            -- that authored DOF, but use authored rest length as angular lever.
            axialSpan = dx*prevX + dy*prevY + dz*prevZ
            local offset = gains.L - axialSpan
            local ax, ay, az = dx + offset*prevX, dy + offset*prevY, dz + offset*prevZ
            local angularSpan = math.sqrt(ax*ax + ay*ay + az*az)
            nx, ny, nz = ax/angularSpan, ay/angularSpan, az/angularSpan
        else
            nx, ny, nz = dx / length, dy / length, dz / length
        end
		if gains.axisLimits then
			-- 分轴限位（源骨 `yawCon`/`pitchCon`）：夹的是**这一节相对自己静止姿态**的偏转。
			--
			-- ⚠️ 为什么不能沿用下面那个锥（那是相对**父节**的）：锥会沿着链累加。
			-- 实测一份 3 节侧发（每节 30/20/20°），从下垂 18° 起能累到 70°，足够让它翘到水平以上。
			-- Valve 的 min/max yaw/pitch 是每根骨相对**自身静止姿态**的范围，不累加。
			--
			-- ⚠️⚠️ 三个轴必须取**同一个参考系**。这里曾经出过一次很严重的错：
			-- 绑定方向用 `goalQ`（绑定时锚点朝向）旋转，而 left/up 用**当前** `q` 旋转 ——
			-- 两个参考系一错开，`l·n` / `u·n` 就不再是"偏离多少"，而是一个随机数，
			-- 于是每帧都在被夹，角色一动（身体转向）头发就被钉在某个方向上：
			-- 实机表现是"跑起来头发向前翘起、特别僵硬"。
			-- 现在统一用静止参考系，而且**在 attach 时就算好**（goalQ 恒定）⇒ 每帧零成本。
			local lf = bone.limitFrame
			local blx, bly, blz, bux, buy, buz, bbx, bby, bbz
			if lf ~= nil then
				blx, bly, blz = lf[1], lf[2], lf[3]
				bux, buy, buz = lf[4], lf[5], lf[6]
				bbx, bby, bbz = lf[7], lf[8], lf[9]
			else
				-- 没有 goalQ（父级朝向会带着走）的链：静止参考系就是当前锚点朝向，逐帧算。
				local b = item.segDirLocal[k]
				local f = bone.frameLocal
				blx, bly, blz = qrot(qx, qy, qz, qw, f[1], f[2], f[3])
				bux, buy, buz = qrot(qx, qy, qz, qw, f[4], f[5], f[6])
				bbx, bby, bbz = qrot(qx, qy, qz, qw, b[1], b[2], b[3])
			end
			local devYaw = blx * nx + bly * ny + blz * nz
			local devPitch = bux * nx + buy * ny + buz * nz
			local overYaw, overPitch = 0, 0     -- 0 未超限；±1 = 从哪一侧超的
			if devYaw > gains.limitYaw then devYaw, overYaw = gains.limitYaw, 1
			elseif devYaw < -gains.limitYaw then devYaw, overYaw = -gains.limitYaw, -1 end
			if devPitch > gains.limitPitch then devPitch, overPitch = gains.limitPitch, 1
			elseif devPitch < -gains.limitPitch then devPitch, overPitch = -gains.limitPitch, -1 end
			if overYaw ~= 0 or overPitch ~= 0 then
				-- 用"静止方向 + 两个轴上的分量"重建，再**软一点**回夹。
				--
				-- ⚠️ 不要硬吸附到位（`n = normalize(clamped)`）。硬吸附有两个可看出来的后果：
				--   ① 撞墙那一下会把速度留在墙外，下一次释放时被甩出去 ⇒ 尖端"卡一下再弹开"；
				--   ② 3 节链每节各自贴在自己的边界上，形状变成一个折角点，看着"不自然弯折"。
				-- 做法：位置只往边界靠 kSoft（保留一点弹性余量），同时把**朝墙外**的速度分量去掉
				-- （非弹性约束）。这样贴着边界滑动是连续的，既不抖也不折。
				local vx = bbx + devYaw * blx + devPitch * bux
				local vy = bby + devYaw * bly + devPitch * buy
				local vz = bbz + devYaw * blz + devPitch * buz
				local vlen = math.sqrt(vx * vx + vy * vy + vz * vz)
				if vlen > 1e-9 then
					vx, vy, vz = vx / vlen, vy / vlen, vz / vlen
					local soft = bone.limitSoft or 0.4
					local mixX = nx + (vx - nx) * soft
					local mixY = ny + (vy - ny) * soft
					local mixZ = nz + (vz - nz) * soft
					local mlen = math.sqrt(mixX * mixX + mixY * mixY + mixZ * mixZ)
					if mlen > 1e-9 then
						nx, ny, nz = mixX / mlen, mixY / mlen, mixZ / mlen
					end
					-- 去掉朝墙外的那一份速度：否则它会一直堆着，等约束不再生效时一次性甩出来。
					local vyaw = tip.vx * blx + tip.vy * bly + tip.vz * blz
					if overYaw > 0 and vyaw > 0 then
						tip.vx, tip.vy, tip.vz = tip.vx - vyaw * blx, tip.vy - vyaw * bly, tip.vz - vyaw * blz
					elseif overYaw < 0 and vyaw < 0 then
						tip.vx, tip.vy, tip.vz = tip.vx - vyaw * blx, tip.vy - vyaw * bly, tip.vz - vyaw * blz
					end
					local vpitch = tip.vx * bux + tip.vy * buy + tip.vz * buz
					if overPitch > 0 and vpitch > 0 then
						tip.vx, tip.vy, tip.vz = tip.vx - vpitch * bux, tip.vy - vpitch * buy, tip.vz - vpitch * buz
					elseif overPitch < 0 and vpitch < 0 then
						tip.vx, tip.vy, tip.vz = tip.vx - vpitch * bux, tip.vy - vpitch * buy, tip.vz - vpitch * buz
					end
				end
			end
		end
		-- 角度限位：与该节动画方向的夹角不超过 limit（相对自己的 goal，不是相对世界）
		--
		-- ⚠️ 不要为了"判断是否超限"去算 acos：acos 是 C 库调用，而这里只需要比较大小。
		-- 预存 cosLimit = cos(limit)，判据变成 dot < cosLimit（dot 是单位向量点积 = cos 夹角）。
		-- 只有**真的超限**时才需要角度值（而且下面用的是 limit 本身，连 acos 都不用）。
		--
		-- 分轴约束的骨**不走这条**：锥是相对父节的，会累加（见上面 axisLimits 的说明）。
		local dot = nx * prevX + ny * prevY + nz * prevZ
		if not gains.axisLimits and gains.limit > 0 and dot < gains.cosLimit then
			local sx, sy, sz, _ = swing_axis(prevX, prevY, prevZ, nx, ny, nz)
			if sx ~= nil then
				local rqx, rqy, rqz, rqw = q_axis_angle(sx, sy, sz, gains.limit)
				local obx, oby, obz = nx, ny, nz
				nx, ny, nz = qrot(rqx, rqy, rqz, rqw, prevX, prevY, prevZ)
				-- 同上：把**朝墙外**的那份速度去掉。否则它会一直堆在墙外，
				-- 等约束不再生效时一次性甩出来 —— 实机上就是"卡一下再弹开"。
				local anx = obx - prevX * dot
				local any = oby - prevY * dot
				local anz = obz - prevZ * dot
				local alen = math.sqrt(anx * anx + any * any + anz * anz)
				if alen > 1e-9 then
					anx, any, anz = anx / alen, any / alen, anz / alen
					local outward = tip.vx * anx + tip.vy * any + tip.vz * anz
					if outward > 0 then
						tip.vx, tip.vy, tip.vz =
							tip.vx - outward * anx, tip.vy - outward * any, tip.vz - outward * anz
					end
				end
			else
				nx, ny, nz = prevX, prevY, prevZ
			end
		end
        if gains.freeLength then
            if axialSpan ~= nil then
                -- Reconstruct only the constrained angular component. Never
                -- discard or rectify signed axial position/velocity and never
                -- add damping to conceal an undamped author's spring.
                local forward = nx*prevX + ny*prevY + nz*prevZ
                local lever = gains.L / forward -- strict profile: 0 < cone < pi/2
                tip.px = bx + axialSpan*prevX + lever*(nx-forward*prevX)
                tip.py = by + axialSpan*prevY + lever*(ny-forward*prevY)
                tip.pz = bz + axialSpan*prevZ + lever*(nz-forward*prevZ)
                tip.signedAxialSpan = axialSpan
                local dx,dy,dz = tip.px-bx,tip.py-by,tip.pz-bz
                tip.span = math.sqrt(dx*dx + dy*dy + dz*dz)
            else
                tip.px, tip.py, tip.pz = bx + length * nx, by + length * ny, bz + length * nz
                tip.span = length
            end
        else
		    tip.px, tip.py, tip.pz = bx + gains.L * nx, by + gains.L * ny, bz + gains.L * nz
		    local radial = tip.vx * nx + tip.vy * ny + tip.vz * nz
		    tip.vx, tip.vy, tip.vz = tip.vx - radial * nx, tip.vy - radial * ny, tip.vz - radial * nz
        end
		-- 记录本帧最大尖端速度**的平方**：消费方只做阈值比较（< 1e-8），
		-- 所以这里不必开平方（每骨每子步省一次 sqrt）。
		-- ⚠️ 累加到 **item**（链容器）而不是 tip（本节）：update_tip 读的是 item.tip.maxSpeed2。
		-- 写到 tips[k] 上会让"尖端是否静止"恒为真（永远是 nil/0），运动门限就只剩锚点判据，
		-- 结果是还在摆动的链被冻结（2026-11-01 抓到）。
		local speed2 = tip.vx * tip.vx + tip.vy * tip.vy + tip.vz * tip.vz
		if speed2 > (item.maxSpeed2 or 0) then item.maxSpeed2 = speed2 end
		-- 复用缓冲，不每帧新建 table：375 fps × 每链每节一个 = 每秒几万个短命表，
		-- 光 GC 就能吃掉一截帧时间（性能优化 2026-11-01）。
		local slot = item.dirs[k]
		if slot == nil then slot = {}; item.dirs[k] = slot end
		slot[1], slot[2], slot[3] = nx, ny, nz
	end

	-- 曲率扩散：把"额外弯曲"沿链抹平，免得弯曲塌到某一个关节上（折线 / 多截棍）。
	-- `bendBlend` 为 nil 时逐位不变；见 M.relax_bending 的说明。
	if item.bendBlend ~= nil and item.bendBlend > 0 then
		M.relax_bending(item, item.bendBlend, item.bendBudget)
	end
    if item.hasBaseSpring then M.step_base_springs(item, dt, apx, apy, apz, qx, qy, qz, qw) end
end

--- 由"每节世界方向"反算**每节的 local 旋转**（父→子，累积）。
--- <para>
--- 推导：记锚点的世界旋转为 q，第 k 节的世界旋转为 `acc_k·…`。
--- 我们要的是"净旋转把本节的 bind 方向转到期望方向"，即
---   `acc_{k-1} · S_k · segLocal_k = q⁻¹ · dir_k`
--- ⇒ `S_k = swing(segLocal_k → acc_{k-1}⁻¹ · (q⁻¹ · dir_k))`，然后在父空间里累积 `acc_k = acc_{k-1}·S_k`。
--- ⚠️ 这里的顺序很容易写错：**不能**拿 `acc_{k-1}·segLocal_k` 去和 `q⁻¹·dir_k` 求增量 ——
--- 那是把"已经转过的方向"当起点，累下来的总弯曲会偏大（写错过一次，靠
--- `p2-solver-test.lua` 的"净旋转必须复现目标方向"断言抓出来）。
--- </para>
function M.local_rotations(item, qx, qy, qz, qw)
	local cqx, cqy, cqz, cqw = qconj(qx, qy, qz, qw)
	local ax, ay, az, aw = 0, 0, 0, 1
	-- 复用输出缓冲（见 step_tip 里的说明）：返回的是**同一个**表，调用方只能当帧用。
	local out = item.rotBuf
	if out == nil then out = {}; item.rotBuf = out end
	for k = 1, #item.bones do
		local dir = item.dirs[k] or item.segDirLocal[k]
		local dlx, dly, dlz = qrot(cqx, cqy, cqz, cqw, dir[1], dir[2], dir[3])
		-- 把目标方向换到**父空间**：acc_{k-1}⁻¹ · dLocal
		local ax2, ay2, az2, aw2 = qconj(ax, ay, az, aw)
		local tlx, tly, tlz = qrot(ax2, ay2, az2, aw2, dlx, dly, dlz)
		local seg = item.segDirLocal[k]
		local sx, sy, sz, angle = swing_axis(seg[1], seg[2], seg[3], tlx, tly, tlz)
		if sx == nil then sx, sy, sz, angle = 0, 0, 1, 0 end
		local slot = out[k]
		if slot == nil then slot = {}; out[k] = slot end
		slot[1], slot[2], slot[3], slot[4] = sx, sy, sz, angle
		local qx3, qy3, qz3, qw3 = q_axis_angle(sx, sy, sz, angle)
		ax, ay, az, aw = qmul(ax, ay, az, aw, qx3, qy3, qz3, qw3)
	end
	local acc = item.accQBuf
	if acc == nil then acc = {}; item.accQBuf = acc end
	acc[1], acc[2], acc[3], acc[4] = ax, ay, az, aw
	item.accQ = acc
	return out
end

-- ---------------------------------------------------------------------------
-- 旧核（角度振子）保留**作为对照基线**：仍可用 `options.solver = "angle"` 切换，
-- 方便在游戏里 A/B 看"哪一种更像头发"。它不是默认路径。
-- ---------------------------------------------------------------------------

-- L4D2 的那 29 个参数是**游戏调校增益**，不是 SI 单位；求解器闭源。
-- 这里用标准阻尼受迫振子，把它们映射成 ωn 与 ζ——这两个量决定"软硬"。
-- 末端质量的归一化基准是唯一的自由常数，取 300（校准到"不撞限位、观感合理"）。
local MASS_BASE = 300.0

-- Source 的长度单位是 1 单位 ≈ 0.75 英寸 ≈ 1.905 cm。
-- rig 里的段长是**源单位**，而运行时拿到的加速度是 **HD2 的米/秒²**。
-- 不换算就直接相除，drive 会小约 50 倍，弹簧几乎不动（实测只摆动 0.1°）。
-- （常量在上面的 P2 段落里已声明，这里不再重复声明以免遮蔽。）

function M.derive_gains(params)
	local stiffness = math.max(params.yawStiffness or 50, 1)
	local damping = params.yawDamping or 7
	local mass = math.max((params.tipMass or 200) / MASS_BASE, 0.05)
	local omega = math.sqrt(stiffness / mass)
	local zeta = damping / (2 * math.sqrt(stiffness * mass))
	if zeta < 0.05 then zeta = 0.05 elseif zeta > 1.5 then zeta = 1.5 end
	return omega, zeta
end

--- 给每根骨算出**真实段长**。
--- rig 里存的是世界 bind 位置（用来把新骨放到同一处），不是相对父骨的偏移，
--- 所以段长要自己求：优先用「到父骨世界位置的距离」，父骨不在 rig 里就退到
--- 「到第一个子骨的距离」，再不行给一个温和的默认值。
--- 段长决定加速度换算成角加速度的比例，用错会让弹簧明显偏硬或偏软。
function M.apply_world_segments(bones)
	local byIndex = {}
	for _, bone in ipairs(bones) do byIndex[bone.index] = bone end

	local function distance(a, b)
		local dx, dy, dz = a.pos[1] - b.pos[1], a.pos[2] - b.pos[2], a.pos[3] - b.pos[3]
		return math.sqrt(dx * dx + dy * dy + dz * dz)
	end

	for _, bone in ipairs(bones) do
		local length = nil
		local parent = byIndex[bone.parent]
		if parent ~= nil then
			length = distance(bone, parent)
		else
			for _, other in ipairs(bones) do
				if other.parent == bone.index then
					length = distance(bone, other)
					break
				end
			end
		end
		if length == nil or length < 0.01 then length = 10.0 end
		bone.segmentLength = length
	end
	return bones
end

--- 一根骨的弹簧状态。
---@param segmentUnitScale number 段长（rig 里的长度单位）→ 米 的比例。默认按源单位换算。
---  为什么做成参数：rig 有两种来源。从源模型（L4D2）导出的 rig 里长度是**源单位**，
---  而从 Unit 的 TransformInfo 反推出来的链位置是**米**。硬编码换算会把后者算小 52 倍，
---  弹簧会硬得像焊死（等同于"头发像钢板"）。
function M.new_spring(bone, segmentUnitScale)
	segmentUnitScale = segmentUnitScale or SOURCE_UNIT_TO_METERS
	local omega, zeta = M.derive_gains(bone.params)
	local dx, dy, dz = bone.pos[1], bone.pos[2], bone.pos[3]
	return {
		bone = bone,
		omega = omega,
		zeta = zeta,
		limit = math.abs(bone.params.angleLimit or 0.6),
	-- 段长用**米**：后面要拿它去除米/秒² 的加速度。
	-- 优先用源模型的**虚拟杆长**（length 参数），源模型 length=30（≈0.57 m）远大于
	-- 真实骨距（≈0.14 m）——作者刻意拉长，为的就是软、甩得开。
	--
	-- ⚠️ 单位换算必须同时作用在**两条来源**上。旧写法是
	-- `(params.length) or (segmentLength) * scale`，因为 `or` 的优先级更高，
	-- 只要 params.length 存在，scale 就被整个绕过 —— 实测 segmentLength=30 而不是 0.5715，
	-- 驱动小了 52 倍（2026-10-31 离线复现）。现在整个表达式一起乘。
	segmentLength = math.max(
		((bone.params and bone.params.length) or
			(bone.segmentLength or math.sqrt(dx * dx + dy * dy + dz * dz))) * segmentUnitScale,
		1e-3),
		yaw = 0, pitch = 0,
		yawVelocity = 0, pitchVelocity = 0,
	}
end

--- 一步积分。accel 是该骨枢轴在父空间里的加速度（三个分量）。
function M.step_spring(spring, dt, accelX, accelY, accelZ)
	-- P0-4：原来是 axes/state/velocity 三个短命表。旧核按 4 链 × 20 骨 × 20 套算，
	-- 每帧 ≈ 4800 个表，全部进 GC；现在纯标量，算术顺序与旧实现逐位一致。
	local length = spring.segmentLength
	local limit = spring.limit
	local w2 = spring.omega * spring.omega
	local c2 = 2 * spring.zeta * spring.omega
	local yaw, pitch = spring.yaw, spring.pitch
	local vy, vp = spring.yawVelocity, spring.pitchVelocity

	local accel = -w2 * yaw - c2 * vy + accelY / length
	vy = vy + accel * dt
	yaw = yaw + vy * dt
	if limit > 0 and math.abs(yaw) > limit then
		yaw = (yaw > 0) and limit or -limit
		vy = vy * -0.25   -- 触顶时保留一点回弹，避免"贴死在极限"
	end

	accel = -w2 * pitch - c2 * vp + accelZ / length
	vp = vp + accel * dt
	pitch = pitch + vp * dt
	if limit > 0 and math.abs(pitch) > limit then
		pitch = (pitch > 0) and limit or -limit
		vp = vp * -0.25
	end

	spring.yaw, spring.pitch = sane_scalar(yaw), sane_scalar(pitch)
	spring.yawVelocity, spring.pitchVelocity = sane_scalar(vy), sane_scalar(vp)
	if limit > 0 then
		if spring.yaw > limit then spring.yaw = limit end
		if spring.yaw < -limit then spring.yaw = -limit end
		if spring.pitch > limit then spring.pitch = limit end
		if spring.pitch < -limit then spring.pitch = -limit end
	end
end
M.MASS_BASE = MASS_BASE

-- ---------------------------------------------------------------------------
-- 运行时：挂到 Unit 上并每帧驱动
-- ---------------------------------------------------------------------------

-- 源骨名 → HD2 骨名。只覆盖"链根挂在哪"这个用途——链内部的父子关系不需要映射，
-- 因为链上每一节都是我们自己新插的节点。
-- 这几个对应关系与仓库里的 hd2_style.py 一致（Spine→spine1、Spine4→chest、Head1→head）。
M.default_anchor_map = {
	["ValveBiped.Bip01_Head1"] = "head",
	["Bip01_Head1"] = "head",
	["Head1"] = "head",
	["ValveBiped.Bip01_Spine4"] = "chest",
	["Spine4"] = "chest",
	["ValveBiped.Bip01_Spine2"] = "spine2",
	["Spine2"] = "spine2",
	["ValveBiped.Bip01_Spine1"] = "spine1",
	["Spine1"] = "spine1",
	["ValveBiped.Bip01_Spine"] = "spine1",
	["Spine"] = "spine1",
	["ValveBiped.Bip01_Pelvis"] = "hips",
	["Pelvis"] = "hips",
	["ValveBiped.Bip01_L_Calf"] = "l_knee",
	["L_Calf"] = "l_knee",
	["ValveBiped.Bip01_R_Calf"] = "r_knee",
	["R_Calf"] = "r_knee",
	-- 手臂/腿/手：Lilium 的缎带骨锚在 UpperArm 上，缺这几条会被记「缺锚点」而整链跳过。
	-- 对应关系与 HD2SourceMigration/SourceToHd2RigMap.cs 完全一致（L_UpperArm→l_shoulder，
	-- **不是** l_clavicle —— 源侧锁骨骨太短）。
	["ValveBiped.Bip01_L_UpperArm"] = "l_shoulder",
	["L_UpperArm"] = "l_shoulder",
	["ValveBiped.Bip01_R_UpperArm"] = "r_shoulder",
	["R_UpperArm"] = "r_shoulder",
	["ValveBiped.Bip01_L_Forearm"] = "l_elbow",
	["L_Forearm"] = "l_elbow",
	["ValveBiped.Bip01_R_Forearm"] = "r_elbow",
	["R_Forearm"] = "r_elbow",
	["ValveBiped.Bip01_L_Hand"] = "l_hand",
	["L_Hand"] = "l_hand",
	["ValveBiped.Bip01_R_Hand"] = "r_hand",
	["R_Hand"] = "r_hand",
	["ValveBiped.Bip01_L_Thigh"] = "l_thigh",
	["L_Thigh"] = "l_thigh",
	["ValveBiped.Bip01_R_Thigh"] = "r_thigh",
	["R_Thigh"] = "r_thigh",
	["ValveBiped.Bip01_L_Foot"] = "l_foot",
	["L_Foot"] = "l_foot",
	["ValveBiped.Bip01_R_Foot"] = "r_foot",
	["R_Foot"] = "r_foot",
	["ValveBiped.Bip01_Neck1"] = "neck",
	["Neck1"] = "neck",
}

--- 从源骨名推出应有的 HD2 锚点骨名。
--- <para>
--- 兼容：占位骨名可能带命名空间前缀（<c>j&lt;12hex&gt;/source_extra_72</c>）。
--- 映射表里只有"有真名的源骨"，所以带前缀的先按原样查一次，查不到再拆掉前缀查。
--- </para>
function M.anchor_name(sourceParentName, anchorMap)
	anchorMap = anchorMap or M.default_anchor_map
	local mapped = anchorMap[sourceParentName]
	if mapped ~= nil then return mapped end
	local stripped = M.bone_name_aliases(sourceParentName)[2]
	if stripped ~= nil then return anchorMap[stripped] end
	return nil
end

--- 骨名的**候选写法**：带命名空间的原名，以及去掉命名空间后的名字。
--- <para>
--- 为什么要这一步：转换器给占位骨名加了按来源模型派生的命名空间
--- （<c>j&lt;12hex&gt;/source_extra_72</c>，见 HD2SourceModel 的 SourceBone.DisplayName），
--- 目的是让两个模型的骨名不再重名。但**旧 patch 里的节点名没有前缀**，
--- 而容器可能来自任一侧（新容器 + 旧 patch、旧容器 + 新 patch 都会出现）。
--- 所以判定一律走"两种写法都试"，这样新旧产物可以互相兼容。
--- </para>
---@return table 1~2 个候选名（第一个永远是原名）
function M.bone_name_aliases(name)
	if type(name) ~= "string" or #name == 0 then return {} end
	-- 前缀形如 j 后面跟十六进制（长度不限），再接 `/`
	local stripped = name:match("^j%x+/(.+)$")
	if stripped ~= nil and #stripped > 0 then
		return { name, stripped }
	end
	return { name }
end

--- 把 local pose 变成**纯数字**快照。
--- <para>
--- 为什么不能缓存 `Unit.local_pose` 返回的句柄：2026-10-31 一致性电池实测（E6），
--- 缓存句柄和"当场重读"在 **0.10 秒**后就分叉，而且差值是 `inf` —— 引擎的
--- Matrix4x4 / Vector3 / Quaternion 是**临时对象**，连一帧都留不住（早先记的"约 8 秒"偏乐观）。
--- 所以：任何句柄都必须**当场**转成数字。
--- </para>
---
--- ⚠️ 布局是实测定死的（一致性电池 E2，2026-10-31）：
--- `Matrix4x4.to_elements` 返回 **packed9**：旋转在 1..9（连续 9 个），平移在 10..12。
--- 而且这 9 个数按**行主序**读出来是 R 的**转置**（引擎内部按列主序存）。
--- 旧版这里按"每行 3 旋转 + 1 平移"取 1,2,3/5,6,7/9,10,11，两处都错 —— 已删除。
--- 另外 `Matrix4x4.rotation(pose)` 这条路**不可用**（实测它返回的不是 3×3 旋转矩阵，
--- 两种解释的误差都是 1.0），所以不再从 pose 反解旋转，直接读 pose 自己的 12 个数。
local function snapshot_pose(S, pose)
	if pose == nil then return nil end
	local ok, e = pcall(function() return { S.Matrix4x4.to_elements(pose) } end)
	if not ok or type(e) ~= "table" or #e < 12 then return nil end
	for index = 1, 12 do
		local value = e[index]
		if type(value) ~= "number" or value ~= value then return nil end
	end
	return {
		px = e[10], py = e[11], pz = e[12],
		-- 存**引擎原样**的 9 个旋转数（列为主序、当作行主序读就是 Rᵀ）。
		-- 这样写回时不需要做任何转置推理：谁读谁负责解释，见 rebuild_pose。
		r = { e[1], e[2], e[3], e[4], e[5], e[6], e[7], e[8], e[9] },
	}
end

--- 把"引擎原样 9 个数"解释成轴角。返回单位轴 + 角度；单位旋转返回 nil。
--- <para>
--- 为什么绕轴角而不是直接四元数：`Quaternion.from_elements` 虽然存在（E0），
--- 但参数顺序/表还是多参从未验证；而 `axis_angle` + `from_quaternion_position`
--- 是实测可靠的唯一构造链（E2/E3 误差 1e-8）。
--- </para>
--- ⚠️ E3 的结论：引擎**不会**自己归一化轴，所以这里必须自己归一化。
local function stored9_quaternion(r)
	local a,b,c,d,e,f,g,h,i = r[1],r[4],r[7],r[2],r[5],r[8],r[3],r[6],r[9]
	local x,y,z,w,s
	if a+e+i > 0 then
		s=math.sqrt(1+a+e+i)*2; x=(h-f)/s; y=(c-g)/s; z=(d-b)/s; w=s/4
	elseif a>e and a>i then
		s=math.sqrt(math.max(0,1+a-e-i))*2; x=s/4; y=(b+d)/s; z=(c+g)/s; w=(h-f)/s
	elseif e>i then
		s=math.sqrt(math.max(0,1+e-a-i))*2; x=(b+d)/s; y=s/4; z=(f+h)/s; w=(c-g)/s
	else
		s=math.sqrt(math.max(0,1+i-a-e))*2; x=(c+g)/s; y=(f+h)/s; z=s/4; w=(d-b)/s
	end
	local n=math.sqrt(x*x+y*y+z*z+w*w)
	return x/n,y/n,z/n,w/n
end

local function quaternion_axis_angle(x,y,z,w)
	if w<0 then x,y,z,w=-x,-y,-z,-w end
	local n=math.sqrt(x*x+y*y+z*z)
	if n<1e-10 then return 0,0,1,0 end
	return x/n,y/n,z/n,2*math.atan2(n,w)
end

local function stored9_to_axis_angle(r)
	return quaternion_axis_angle(stored9_quaternion(r))
end

-- The solver reports an incremental swing in the anchor bind axes. Convert it
-- to the parent bone axes, then apply the bone's original local bind rotation.
function M.compose_bind_rotation(rotation, base)
	local x,y,z,w=q_axis_angle(rotation[1],rotation[2],rotation[3],rotation[4])
	local p=base.bindParentQ or {0,0,0,1}
	local b=base.bindQ or {0,0,0,1}
	x,y,z,w=qmul(x,y,z,w,p[1],p[2],p[3],p[4])
	x,y,z,w=qmul(-p[1],-p[2],-p[3],p[4],x,y,z,w)
	return qmul(x,y,z,w,b[1],b[2],b[3],b[4])
end

-- Root springs run AFTER tip flex, just like Source. Goals come from the numeric
-- parent/bind hierarchy, never by reading back our own poses. A parent's displacement
-- propagates once; each child spring then adds only its own parent-local displacement.
function M.step_base_springs(item, dt, apx, apy, apz, qx, qy, qz, qw)
 local basePoses = item.basePoses
 if basePoses == nil or type(dt) ~= "number" or dt ~= dt or dt <= 0 then return false end
 local rotations = M.local_rotations(item, qx, qy, qz, qw)
 local px, py, pz, pqx, pqy, pqz, pqw = apx, apy, apz, qx, qy, qz, qw
 local positions = item.localPositions
 if positions == nil then positions = {}; item.localPositions = positions end
 item.maxBaseOffset = 0
 for index = 1, #item.bones do
  local base, tip = basePoses[index], item.tips[index]
  if base == nil then return false end
  local ox, oy, oz = qrot(pqx, pqy, pqz, pqw, base.px, base.py, base.pz)
  local gx, gy, gz = px + ox, py + oy, pz + oz
  local gains = item.bones[index].gains.baseSpring
  if gains ~= nil then
   local bq = base.bindQ or { 0, 0, 0, 1 }
   local bqx, bqy, bqz, bqw = qmul(pqx, pqy, pqz, pqw, bq[1], bq[2], bq[3], bq[4])
   local st = tip.baseSpringState
   if st == nil then st = { ready = false }; tip.baseSpringState = st end
   if not st.ready then
    st.px, st.py, st.pz = gx, gy, gz
    st.vx, st.vy, st.vz, st.fx, st.fy, st.fz = 0, 0, 0, 0, 0, 0
    st.ready = true
   end
   local lastX, lastY, lastZ = st.px, st.py, st.pz
   local ax = gains.k * (gx - st.px) - gains.c * st.vx + st.fx
   local ay = gains.k * (gy - st.py) - gains.c * st.vy + st.fy
   local az = gains.k * (gz - st.pz) - gains.c * st.vz + st.fz - gains.g
   st.vx, st.vy, st.vz = st.vx + ax * dt, st.vy + ay * dt, st.vz + az * dt
   st.px, st.py, st.pz = st.px + st.vx * dt, st.py + st.vy * dt, st.pz + st.vz * dt
   local ex, ey, ez = qrot(-bqx, -bqy, -bqz, bqw, st.px - gx, st.py - gy, st.pz - gz)
   local lvx, lvy, lvz = qrot(-bqx, -bqy, -bqz, bqw, st.vx, st.vy, st.vz)
   local values, velocities, contact = st.values, st.velocities, st.contact
   if values == nil then
    values, velocities, contact = {}, {}, {}
    st.values, st.velocities, st.contact = values, velocities, contact
   end
   values[1], values[2], values[3] = ex, ey, ez
   velocities[1], velocities[2], velocities[3] = lvx, lvy, lvz
   contact[1], contact[2], contact[3] = 0, 0, 0
   local valid = true
   for axis = 1, 3 do
    local value = values[axis]
    if value ~= value or math.abs(value) > 1e4 or velocities[axis] ~= velocities[axis] or math.abs(velocities[axis]) > 1e6 then valid = false end
    if value < gains.minimum[axis] or value > gains.maximum[axis] then
     values[axis] = math.max(gains.minimum[axis], math.min(gains.maximum[axis], value))
     -- Contact friction is a tangential acceleration carried to the next step.
     for other = 1, 3 do
      if other ~= axis then contact[other] = contact[other] - gains.friction[axis] * velocities[other] end
     end
    end
   end
   if not valid then
    st.px, st.py, st.pz = gx, gy, gz
    st.vx, st.vy, st.vz, st.fx, st.fy, st.fz = 0, 0, 0, 0, 0, 0
    values[1], values[2], values[3] = 0, 0, 0
    tip.linearResets = (tip.linearResets or 0) + 1
   else
    local dx, dy, dz = qrot(bqx, bqy, bqz, bqw, values[1], values[2], values[3])
    st.px, st.py, st.pz = gx + dx, gy + dy, gz + dz
    st.vx, st.vy, st.vz = (st.px - lastX) / dt, (st.py - lastY) / dt, (st.pz - lastZ) / dt
    st.fx, st.fy, st.fz = qrot(bqx, bqy, bqz, bqw, contact[1], contact[2], contact[3])
   end
   local dx, dy, dz = st.px - gx, st.py - gy, st.pz - gz
   local lpx, lpy, lpz = qrot(-pqx, -pqy, -pqz, pqw, dx, dy, dz)
   local position = positions[index]
   if position == nil then position = {}; positions[index] = position end
   position[1], position[2], position[3] = base.px + lpx, base.py + lpy, base.pz + lpz
   local offset = math.sqrt(dx * dx + dy * dy + dz * dz)
   if offset > item.maxBaseOffset then item.maxBaseOffset = offset end
   local speed2 = st.vx * st.vx + st.vy * st.vy + st.vz * st.vz
   if speed2 > (item.maxSpeed2 or 0) then item.maxSpeed2 = speed2 end
   px, py, pz = st.px, st.py, st.pz
  else
   positions[index] = nil
   px, py, pz = gx, gy, gz
  end
  local lqx, lqy, lqz, lqw = M.compose_bind_rotation(rotations[index], base)
  pqx, pqy, pqz, pqw = qmul(pqx, pqy, pqz, pqw, lqx, lqy, lqz, lqw)
 end
 return true
end

-- A resync/release clears only the newly-owned linear state. Fixed-length angular
-- sessions keep the accepted legacy reset contract; dead units are never touched.
function M.reset_linear_state(tip)
 if tip == nil or not tip.hasLinearDofs then return end
 for index = 1, #tip.tips do
  local state = tip.tips[index]
  state.ready = false
  state.baseSpringState = nil
  state.span = nil
  state.vx, state.vy, state.vz = 0, 0, 0
 end
 tip.localPositions, tip.maxBaseOffset, tip.maxSpeed2 = nil, nil, 0
end

--- 用已验证的原语重建一个 local pose：轴角 → from_quaternion_position。
--- 单位旋转时用 `axis_angle(z, 0)`（它给出的就是单位四元数）。
local function rebuild_pose(S, snapshot)
	if snapshot == nil then return nil end
	local ax, ay, az, angle = stored9_to_axis_angle(snapshot.r)
	local q
	if ax == nil then
		q = S.Quaternion.axis_angle(S.Vector3(0, 0, 1), 0)
	else
		q = S.Quaternion.axis_angle(S.Vector3(ax, ay, az), angle)
	end
	if q == nil then return nil end
	return S.Matrix4x4.from_quaternion_position(q, S.Vector3(snapshot.px, snapshot.py, snapshot.pz))
end

--- 读一个世界坐标并**当场**转成三个数字。读不出返回 nil。
local function read_vec3(S, vector)
	if vector == nil then return nil end
	local ok, x, y, z = pcall(function() return S.Vector3.to_elements(vector) end)
	if ok and type(x) == "number" and x == x then return x, y, z end
	return nil
end

--- 读一个节点的世界旋转，**当场**转成 xyzw 四个数字并归一化（E5b：顺序是 xyzw）。
local function read_quat4(S, unit, node)
	if unit == nil or node == nil then return nil end
	if type(S.Quaternion) ~= "table" or type(rawget(S.Quaternion, "to_elements")) ~= "function" then
		return nil
	end
	local ok, x, y, z, w = pcall(function()
		local q = S.Unit.world_rotation(unit, node)
		if q == nil then return nil end
		return S.Quaternion.to_elements(q)   -- 必须与上一步同一次调用内完成
	end)
	if not ok or type(x) ~= "number" or type(w) ~= "number" then return nil end
	local length = math.sqrt(x * x + y * y + z * z + w * w)
	if length < 1e-9 then return nil end
	return x / length, y / length, z / length, w / length
end

--- 写进引擎之前的硬检查。
--- `Matrix4x4.is_valid` 只查 NaN/inf，**拦不住 1e14**（实测就是被它放过去的），
--- 所以这里额外要求：12 个元素都是有限且不大，且旋转部行列式 ≈ 1。
--- 退化（det=0）会把网格塌成一点再拉成针；超大量级会把整束头发甩到天边。
local function pose_sane(S, pose)
	local ok, e = pcall(function() return { S.Matrix4x4.to_elements(pose) } end)
	if not ok or e == nil then return false end
	for index = 1, 12 do
		local value = e[index]
		if type(value) ~= "number" or value ~= value or value > 1e6 or value < -1e6 then return false end
	end
	-- ⚠️ 布局：`Matrix4x4.to_elements` 返回 **12 个数 = 列主序 3×4**：
	--    旋转连着占前 9 个（c0 c1 c2 各 3 个），平移在最后 3 个。
	-- 实测样本：`1 0 0  0 1 0  0 0 1  -0.0746 0.1910 0.0955`（单位旋转 + 一个平移）。
	-- 曾经按"行主序"取 1,2,3 / 5,6,7 / 9,10,11 当旋转，把平移混了进去 ⇒ det 算成 0，
	-- 于是**好矩阵被判成坏矩阵**、一根骨都写不进去。行列式对转置不变，所以直接取前 9 个即可。
	local a, b, c = e[1], e[2], e[3]
	local d, f1, g = e[4], e[5], e[6]
	local h, i, j = e[7], e[8], e[9]
	local det = a * (f1 * j - g * i) - b * (d * j - g * h) + c * (d * i - f1 * h)
	if det < 0.5 or det > 1.5 then return false end
	return true
end

-- ---------------------------------------------------------------------------
-- 生命周期闸（K1/K2：军械库 / 空投仓闪退）
--
-- 事实（2026-11-01 定稿）：
--   · 军械库页面会**另起一套玩家模型**，换甲时旧 Unit 被销毁、新的被创建，
--     整个过程持续若干帧；空投仓的换甲页同理。切图/切场景更是整世界换掉。
--   · 我们的 session 里存的是 `unit` userdata + **节点下标**。Unit 一旦被销毁，
--     这两个东西都变成野指针；再调 `Unit.world_position` / `set_local_pose`
--     就是原生 AV —— **pcall 拦不住**（进程直接没了，连 Lua 错误都没有）。
--   · 所以判据必须**事前**："这个 Unit 现在还活着吗"，而不是"出错了再捕获"。
--
-- 关键前提（让"每帧查一次"就足够严密）：
--   Lua 跑在主线程上，引擎不可能在我们一次 update 的**中途**销毁 Unit。
--   因此"帧首活着"⇒"这一帧内都活着"。所有引擎调用都必须在通过这道闸之后。
--
-- 可用原语：`stingray.Unit.alive(unit) -> boolean`（HD2 在线；两条独立证据：
--   本仓库 HD2RuntimeArmorOverride 的 world probe 实机调过 577 次全部返回布尔，
--   MDL3 的 engine_counts 也用 `stingray.Unit.alive` 判活。对已销毁 Unit 返回 false，不抛错。）
-- ---------------------------------------------------------------------------

--- 这个 Unit 还活着吗。**任何**引擎调用之前都要先过这里。
--- 没有 `Unit.alive` 的引擎版本退回"乐观为真"（至少不比原来更差）。
--- <para>
--- 第二个返回值只在"判死原因是调用本身抛错"时给出文本。它不改变判死口径（仍然只有
--- `Unit.alive` 一条路），只是让日志能区分**真的销毁**和**签名不对/引擎换了**——
--- 这两种在观测上都表现为 `alive == false`，但修法完全相反。
--- </para>
---@return boolean alive
---@return string|nil 抛错文本
function M.unit_alive(S, unit)
	if unit == nil then return false, "unit 为 nil" end
	if type(S) ~= "table" or type(S.Unit) ~= "table" then return true end
	local alive = rawget(S.Unit, "alive")
	if type(alive) ~= "function" then return true end
	local ok, value = pcall(alive, unit)
	if not ok then return false, "Unit.alive 抛错：" .. tostring(value) end
	-- 只信明确的 false；nil / 非布尔（老引擎或签名不同）按"活着"处理，
	-- 免得一次误判就把正常驱动永久关掉。
	if value == false then return false end
	return true
end

--- 会话身份诊断：**只观察，不据此停驱动**。
--- 返回 { nodes = 当前场景图节点数, has = 抽样骨名是否还能解析 }。
--- <para>
--- 2026-11-01 实机教训：把"节点数变了 / 抽样骨名解析不到"直接当成"Unit 被重建"是**错的** ——
--- 7 个会话在驱动 7 帧后全部被判 rebuilt，于是 attach → 驱动几帧 → 丢弃 → 再 attach 无限循环，
--- 表现就是"头发竖着但冻结，并在垂直和原样之间来回切"。
--- 所以：判死只信 `Unit.alive`；身份漂移先当**观测**记日志，确认了真正的判据再开 strictIdentity。
--- </para>
function M.session_identity(session)
	local S = session.S
	local unit = session.unit
	local now = { nodes = nil, has = nil }
	local okCount, count = pcall(function() return S.Unit.num_scene_graph_items(unit) end)
	if okCount and type(count) == "number" then now.nodes = count end
	if session.identityNode ~= nil then
		local okHas, has = pcall(M.has_named_node, S, unit, session.identityNode)
		if okHas then now.has = has end
	end
	return now
end

--- 当前帧号。调用方每帧调一次 `M.begin_frame(n)`；用于"同一帧只做一次"的去重。
--- 不调也不影响正确性（只是少了去重）。
M.frame = nil

--- R20：完整 R8 健康检查的间隔帧数（0 = 恢复每帧全检的旧行为）。
M.healthFullEvery = 10

--- 标记进入新的一帧。传引擎帧号或任意自增整数即可。
function M.begin_frame(stamp)
	M.frame = stamp
end

--- 会话健康度。返回 "ok" / "dead"（Unit 没了）/ "rebuilt"（**仅** strictIdentity 时可能出现）。
--- <para>
--- 判死只信 `Unit.alive`：这是唯一有实机证据（577 次调用全返回布尔、对已销毁 Unit 返回 false）的原语。
--- 身份漂移默认只记录，不参与判定 —— 理由见 M.session_identity 的注释。
--- </para>
--- <para>
--- R20 成本模型（R19 审查 P1）：每帧只有 1 次引擎调用（`Unit.alive`）。
--- 昂贵的 R8 检查（成员表、资源 ID、场景图节点数、`num_meshes` + Mesh 可见性扫描）
--- 按 `healthFullEvery` 帧做一次（默认 10 帧 ≈ 0.17 s@60fps），而不是每帧。
--- 每帧的存活检查仍先于任何写入，所以"对已销毁 Unit 写姿态"这条铁律不受影响；
--- 隐藏/换装/资源变化这类布局信号最迟 `healthFullEvery` 帧被发现，仍早于原来的身份采样（30 帧）。
--- </para>
function M.session_health(session, stamp)
	if session == nil then return "dead" end
	if session.dead ~= nil then return session.dead end
	-- 同一帧只判一次：探针的 prune_sessions 和 update_tip 都会问，不去重就是每帧 2 次引擎调用/会话。
	if stamp ~= nil and session.healthStamp == stamp then return "ok" end
	-- ① 每帧：唯一必须每次确认的引擎原语。
	session.healthCalls = 1
	local aliveNow, aliveError = M.unit_alive(session.S, session.unit)
	if not aliveNow then
		session.dead = "dead"
		session.deadReason = aliveError
		return "dead"
	end
	-- An unregistered scene graph must prove its resource and size before any
	-- frame can write cached node indices, not only on the periodic mesh check.
	if session.originalResource then
		session.healthCalls = session.healthCalls + 2
		if not OriginalRigs.matches_unit(session.S, session.unit, session.originalResource, session.nodeCount) then
			session.dead, session.deadReason = "rebuilt", "original-unit-identity"
			return "rebuilt"
		end
	end
	local frames = (session.healthFrames or 0) + 1
	session.healthFrames = frames
	if stamp ~= nil then session.healthStamp = stamp end
	-- ② 低频：完整 R8 布局/资源/可见性检查（每帧做等于每帧扫一遍 Mesh 列表）。
	local fullEvery = session.healthFullEvery or M.healthFullEvery
	if fullEvery > 0 and frames > 1 and session.healthFullFrame ~= nil
		and (frames - session.healthFullFrame) < fullEvery then
		return "ok"
	end
	session.healthFullFrame = frames
	local r7Health = R8Lifecycle:health(session, true)
	-- member + resource + node count + num_meshes + visibility ≈ 4 + 可见 Mesh 数
	session.healthCalls = session.healthCalls + 4
	if r7Health ~= 'ok' then
		session.dead = r7Health
		session.deadReason = 'R8-layout-resource-visibility'
		R8Lifecycle:trace('invalidate','reason='..r7Health..' resource='..tostring(session.r5Resource),0)
		return r7Health
	end
	-- R20: 身份采样保留自己的 30 帧节拍，不能再用 frames%every
	-- （完整检查现在是 1,11,21… 帧，永不被 30 整除）。挂载后第一帧全检后立即采一次。
	local every = session.identityEvery or 30
	if session.identityFrame == nil or (frames - session.identityFrame) >= every then
		session.identityFrame = frames
		local now = M.session_identity(session)
		session.identityNow = now
		-- ★ 节点数变化 = 场景图被重建（换装 / 切换 LOD）⇒ 我们缓存的**节点下标**可能越界。
		-- 对越界下标调 set_local_rotation 是写野内存：轻则崩溃、重则引擎卡死（2026-11-01 实测挂起）。
		-- ⚠️ 判据**只用 num_scene_graph_items**，绝不用 has_node：
		-- 实测 has_node 会对同一根骨从 true 翻成 false（而 nodes 171→171 不变），拿它判"重建"会误杀，
		-- 表现就是"每秒 attach 一次、头发在垂直和原样之间来回切"。节点数没出现过这种假信号。
		if now.nodes ~= nil and session.nodeCount ~= nil and now.nodes ~= session.nodeCount then
			if not session.rebuildLogged then
				session.rebuildLogged = true
				local logger = session.logger or function() end
				logger("[physbone][LIFECYCLE] 场景图节点数 %s→%s ⇒ 判定为重建，停止驱动该 Unit（等重挂）",
					tostring(session.nodeCount), tostring(now.nodes))
			end
			session.dead = "rebuilt"
			return "rebuilt"
		end
		-- has_node 漂移**仅记录**（理由见上，它不可靠）。
		if now.has ~= nil and now.has ~= true and not session.identityDriftLogged then
			session.identityDriftLogged = true
			local logger = session.logger or function() end
			logger("[physbone][IDENTITY] 抽样骨名 has_node=false（nodes %s→%s）——仅观察，不停止驱动",
				tostring(session.nodeCount), tostring(now.nodes))
		end
		if session.strictIdentity and (now.has ~= nil and now.has ~= true) then
			session.dead = "rebuilt"
			return "rebuilt"
		end
	end
	return "ok"
end

--- 从多份候选 rig 里选出**属于当前这套护甲**的那一份。
---
--- 为什么需要它：多个带物理的 mod 同时安装时，每个 patch 尾部都有自己的容器，
--- 运行时会读到好几份 rig。选错 = 用别的模型的骨名去驱动 → 0 条链，或者更糟：
--- 骨名恰好撞上（`source_extra_*` 是按源模型骨骼下标生成的，不同模型会重名）→ 写到错的骨上。
---
--- 判据（按优先级）：
---   1. **全命中**（该 rig 的每根骨名都能在候选 unit 上解析）优先于部分命中；
---   2. 同为全命中时，命中数多的（骨更全的那份）优先；
---   3. 再打平则取**先出现**的（调用方按 patch 序号传进来，序号小的更可能是目标）。
---
--- ⚠️ 两个必须遵守的前提：
---   · 判据只能用 `Unit.has_node(unit, id) == true`，**不能**用 `Unit.node` ——
---     后者对不存在的名字也会返回一个数字（2026-10-31 实测），会把错 rig 刷成满分。
---   · 打分对象要传**多个**候选 unit（节点数最多的前几个），不能只传 `armorList[1]`：
---     人台 / 队友的护甲件对谁都 0 命中，只打它会让所有 rig 打平、于是选中序号最小那份。
---
---@param S table stingray 命名空间
---@param units table 候选 unit 数组（会对每个 unit 取最大命中数）
---@param candidates table { { rig = <parse_rig 结果>, path = <string> }, ... }
---@return table|nil best { rig, path, score, total, full }
---@return table scored 排序后的完整打分表
-- Stable bone names first (upstream 4236f42). Only strings may cross frames.
-- The fallback is for older ID-only bindings; its factory token is used immediately,
-- never cached and never reconstructed from a serialized numeric hash.
local namedNodeStrings = setmetatable({}, { __mode = "k" })
function M.has_named_node(S, unit, name)
    if type(name) ~= "string" or #name == 0 or type(S) ~= "table"
        or type(S.Unit) ~= "table" or type(S.Unit.has_node) ~= "function" then return false end
    local ok, has = pcall(S.Unit.has_node, unit, name)
    if ok and has == true then namedNodeStrings[S] = true; return true, name end
    if namedNodeStrings[S] == true then return false end
    local factory = type(S.Application) == "table" and S.Application.string_to_id32
    if type(factory) ~= "function" then return false end
    local made, id = pcall(factory, name)
    if not made or id == nil then return false end
    local found, value = pcall(S.Unit.has_node, unit, id)
    if found and value == true then return true, id end
    return false
end

function M.resolve_named_node(S, unit, name, nodeCount)
    if type(name) ~= "string" or type(nodeCount) ~= "number" then return nil end
    for _, alias in ipairs(M.bone_name_aliases(name)) do
        local has, ref = M.has_named_node(S, unit, alias)
        if has then
            local ok, node = pcall(S.Unit.node, unit, ref)
            -- has_node must succeed before node; node() alone can return a bogus root.
            if ok and type(node) == "number" and node >= 1 and node <= nodeCount
                and node % 1 == 0 then return node end
        end
    end
    return nil
end

local boneNamesByRig = setmetatable({}, { __mode = "k" })
function M.shared_physics_nodes(S, avatar, rig)
	local shared = 0
	for _, bone in ipairs(rig.bones) do
		if M.has_named_node(S, avatar, bone.name) then shared = shared + 1 end
	end
	return shared
end

function M.select_rig(S, units, candidates)
	if type(candidates) ~= "table" or #candidates == 0 then return nil, {} end
	units = units or {}
	local function bone_names(rig)
		local cached = boneNamesByRig[rig]
		if cached ~= nil then return cached end
		local names = {}
		for index = 1, #rig.bones do
			names[index] = M.bone_name_aliases(rig.bones[index].name)
		end
		boneNamesByRig[rig] = names
		return names
	end

	local scored = {}
	for order, candidate in ipairs(candidates) do
		local rig = candidate.rig
		if rig ~= nil and type(rig.bones) == "table" and #rig.bones > 0 then
			local aliases = bone_names(rig)
			local total = #rig.bones
			local score = 0
			for _, unit in ipairs(units) do
				if M.unit_alive(S, unit) then
					local hits = 0
					for _, names in ipairs(aliases) do
						for _, name in ipairs(names) do
							if M.has_named_node(S, unit, name) then
								hits = hits + 1
								break
							end
						end
						if hits >= total then break end
					end
					if hits > score then score = hits end
				end
			end
			scored[#scored + 1] = {
				rig = rig, path = candidate.path, order = order,
				score = score, total = total, full = (score == total),
			}
		end
	end
	if #scored == 0 then return nil, scored end

	-- 排序：全命中 → 命中多 → 骨更多 → 先出现的（order 保证确定性；Lua 的 sort 不稳定）。
	table.sort(scored, function(a, b)
		if a.full ~= b.full then return a.full end
		if a.score ~= b.score then return a.score > b.score end
		if a.total ~= b.total then return a.total > b.total end
		return a.order < b.order
	end)
	return scored[1], scored
end

--- 生成"同一套护甲"的缓存键：**资源哈希 + 节点数**。
--- <para>
--- 为什么要它：多人同屏时可能有好几个玩家穿**同一套** mod 护甲，它们是同一个资源的不同实例，
--- 场景图节点下标**完全一样**。而 attach 最贵的那一段（每根骨 `has_node` + `node`，
--- 231 根骨 ≈ 460 次引擎调用）对每个实例都会重跑一遍。
--- 有了这个键，第 2 个玩家起直接复用下标表，attach 成本从 N× 降到 1× + (N-1)×(读姿态)。
--- </para>
--- 拿不到资源哈希时返回 nil（退回不缓存，行为与优化前一致）。
function M.attach_cache_key(S, unit, nodeCount)
	local ok, value = pcall(function() return S.Unit.name_hash(unit) end)
	if not ok or type(value) ~= "string" or #value < 8 then return nil, nil end
	local cache = M._attachCache
	if cache == nil then cache = {}; M._attachCache = cache end
	return value .. "|" .. tostring(nodeCount), cache
end

--- 清空 attach 缓存。换关卡 / 换模型后可以调一次（不清也不会错，只是多占一点内存）。
function M.clear_attach_cache()
	M._attachCache = {}
end

-- Single v3 front-skirt contract. This is intentionally NOT a global cloth policy:
-- native v1/v2, accepted FL/FR/BL/BR and arm sleeves retain their old anchor.
-- Match all four semantic names and the two-node parent chain; absent/ambiguous
-- driver facts fail closed instead of guessing from flags or a substring.
-- R20: the contract lives in the `physics` config resource as `S|root|helper|child|control`
-- rows (parsed by the R18 config scan above), so the solver keeps no model bone name.
-- Missing rows simply disable the policy (fail closed, never guessed from flags).
local SINGLE_FRONT_SKIRTS = (R18cfg.physics and R18cfg.physics.skirts) or {}
function M.single_front_skirt_anchor_policy(rig, chain)
    if type(rig) ~= "table" or type(rig.drivers) ~= "table" or rig.drivers.version ~= 3
        or type(rig.drivers.bones) ~= "table" or type(chain) ~= "table" or #chain ~= 2 then return nil end
    local root, child = chain[1], chain[2]
    if type(root) ~= "table" or type(child) ~= "table" then return nil end
    local expected = SINGLE_FRONT_SKIRTS[root.name]
    if expected == nil or root.parentName ~= expected.helper or child.name ~= expected.child
        or child.parentName ~= root.name then return nil end
    local count = 0
    for _, driver in ipairs(rig.drivers.bones) do
        if driver.name == expected.helper then
            if driver.parentName ~= "hips" or driver.controlName ~= expected.control then return nil end
            count = count + 1
        end
    end
    if count ~= 1 then return nil end
    return "single-front-skirt-driver-v1", expected.control
end

-- Native/dual front skirts retain authored Source nodes. Accept only the
-- exported naming contract (one 12-hex namespace, phys -> aux -> anim roles),
-- never a loose suffix match across two models. VRD v1/v2 evaluation is untouched.
local function native_node_name(name)
    if type(name) ~= "string" then return nil end
    local namespace, role, index, label = name:match("^(hd2n_%x+)_(%a+)_(%d+)_(.+)$")
    if namespace == nil or #namespace ~= 17 then return nil end
    return namespace, role, label
end
-- Wrist QuatInterp helpers must not compete with the animated grip. Match
-- parent/control semantics, not helper labels (handl, wrist_L, zhandtwist_l...).
-- Native rows must belong to one exported namespace; ordinary hand/finger bones
-- and unrelated cloth drivers remain untouched. Parsing keeps every rig record.
function M.is_wrist_driver(bone)
    if type(bone) ~= "table" or type(bone.name) ~= "string"
        or type(bone.parentName) ~= "string" or type(bone.controlName) ~= "string" then return false end
    local name, parent, control = bone.name:lower(), bone.parentName:lower(), bone.controlName:lower()
    if name:match("^hd2n_") or parent:match("^hd2n_") or control:match("^hd2n_") then
        local namespace, role = native_node_name(name)
        local parentNs, parentRole, parentLabel = native_node_name(parent)
        local controlNs, controlRole, controlLabel = native_node_name(control)
        if namespace == nil or role ~= "aux" or parentNs ~= namespace or parentRole ~= "anim"
            or controlNs ~= namespace or controlRole ~= "anim" then return false end
        parent, control = parentLabel, controlLabel
    elseif name == control or name == "l_hand" or name == "r_hand" then
        return false
    end
    return (control == "l_hand" and (parent == "l_elbow" or parent == "l_forearm"))
        or (control == "r_hand" and (parent == "r_elbow" or parent == "r_forearm"))
end

-- R20: the test06/native-v2 shipped-bind repair was removed on request.
-- Those drivers now use the legacy library path (lazily captured control pose),
-- which is what every other v2 rig already used: no model-specific contract,
-- no fixed bind quaternion, no per-row setter frame.
function M.native_front_skirt_anchor_policy(rig, chain)
    if type(rig) ~= "table" or type(rig.drivers) ~= "table"
        or (rig.drivers.version ~= 1 and rig.drivers.version ~= 2)
        or type(rig.drivers.bones) ~= "table" or type(chain) ~= "table" or #chain ~= 2 then return nil end
    local root, child = chain[1], chain[2]
    if type(root) ~= "table" or type(child) ~= "table" then return nil end
    if not flag_set(root.flags, 0x04) or not flag_set(root.flags, 0x08)
        or not flag_set(root.flags, 0x10) then return nil end
    local namespace, role, label = native_node_name(root.name)
    local expected = role == "phys" and SINGLE_FRONT_SKIRTS[label] or nil
    if expected == nil then return nil end
    local childNs, childRole, childLabel = native_node_name(child.name)
    local helperNs, helperRole, helperLabel = native_node_name(root.parentName)
    if childNs ~= namespace or childRole ~= "phys" or childLabel ~= expected.child
        or child.parentName ~= root.name or helperNs ~= namespace or helperRole ~= "aux"
        or helperLabel ~= expected.helper then return nil end
    local count, controlName = 0, nil
    for _, driver in ipairs(rig.drivers.bones) do
        if driver.name == root.parentName then
            local parentNs, parentRole, parentLabel = native_node_name(driver.parentName)
            local controlNs, controlRole, controlLabel = native_node_name(driver.controlName)
            if parentNs ~= namespace or parentRole ~= "anim" or parentLabel ~= "hips"
                or controlNs ~= namespace or controlRole ~= "anim" or controlLabel ~= expected.control then return nil end
            count, controlName = count + 1, driver.controlName
        end
    end
    if count ~= 1 then return nil end
    return "native-front-skirt-driver-v1", controlName
end
function M.front_skirt_anchor_policy(rig, chain)
    local policy, control = M.single_front_skirt_anchor_policy(rig, chain)
    if policy ~= nil then return policy, control end
    return M.native_front_skirt_anchor_policy(rig, chain)
end

--- 把 rig 挂到一个 Unit 上。
--- 只做"解析节点 + 缓存基准姿态"，不做任何写入——失败要能在进入逐帧循环前暴露。
---@param S table stingray 命名空间
---@param unit userdata 护甲 Unit
---@param rig table parse_rig 的结果
---@param options table { logger, anchorMap, boneNamePrefix, maxChains }
-- Production VRD ownership is opt-in only for an exported skeleton contract.
-- No engine calls: original-format / absent / unknown records never acquire drivers.
function M.vrd_skeleton_contract(rig)
    local dr = type(rig) == "table" and rig.drivers or nil
    if type(dr) ~= "table" or type(dr.bones) ~= "table" or #dr.bones == 0 then
        return false, "original-or-no-driver-record"
    end
    if dr.version == 3 then
        -- v3 control binds are emitted only by the single-HD2 conversion route.
        for _, bone in ipairs(dr.bones) do
            if type(bone) ~= "table" or type(bone.name) ~= "string" or #bone.name == 0
                or type(bone.parentName) ~= "string" or #bone.parentName == 0
                or type(bone.controlName) ~= "string" or #bone.controlName == 0
                or type(bone.controlBindQ) ~= "table" or #bone.controlBindQ ~= 4 then
                return false, "unverified-single-control-bind"
            end
            local norm = 0
            for k = 1, 4 do
                local v = bone.controlBindQ[k]
                if type(v) ~= "number" or v ~= v or v == math.huge or v == -math.huge then
                    return false, "unverified-single-control-bind"
                end
                norm = norm + v * v
            end
            if math.abs(norm - 1) > .0001 then return false, "unverified-single-control-bind" end
        end
        return true, "single-control-bind-v3"
    end
    if dr.version ~= 1 and dr.version ~= 2 then return false, "unknown-driver-format" end
    local function named(name)
        if type(name) ~= "string" then return nil end
        local ns, role = name:match("^hd2n_(%x+)_(%a+)_%d+_.+$")
        if ns == nil or #ns ~= 12 or (role ~= "aux" and role ~= "anim" and role ~= "phys") then return nil end
        return ns, role
    end
    local namespace
    for _, bone in ipairs(dr.bones) do
        if type(bone) ~= "table" then return false, "original-or-unverified-native" end
        local ns, role = named(bone.name)
        local parent = named(bone.parentName)
        local control, controlRole = named(bone.controlName)
        if ns == nil or role ~= "aux" or parent ~= ns or control ~= ns or controlRole ~= "anim"
            or (namespace ~= nil and namespace ~= ns) then return false, "original-or-unverified-native" end
        namespace = ns
    end
    if type(rig.bones) ~= "table" or #rig.bones == 0 then return false, "unverified-native-springs" end
    for _, bone in ipairs(rig.bones) do
        local ns, role = named(type(bone) == "table" and bone.name or nil)
        if ns ~= namespace or role ~= "phys" then return false, "unverified-native-springs" end
    end
    return true, "native-namespaced-v" .. tostring(dr.version)
end

-- Explicit Source-axis metadata is model data, not a name-based solver rule.
-- Synthetic single-skeleton nodes deliberately have identity bind rotations.
local function r25_source_axis(S,unit,nodeCount,node,anchorNode,bone,base)
 local all=R18cfg.physics.springAxes
 if not all or not next(all)then return nil end
 local ok,id=pcall(function()return S.IdString64.to_hex(S.Unit.resource_name(unit)):lower()end)
 local spec=ok and all[id]and all[id][bone.name]
 if not spec or spec.count~=nodeCount or spec.node~=node or spec.anchorNode~=anchorNode
    or spec.anchor~=bone.parentName then return nil end
 local function close(actual,expected)
  if not actual or not expected then return false end
  for i=1,9 do if actual.r[i]~=actual.r[i]or math.abs(actual.r[i]-expected[i])>1e-5 then return false end end
  return math.abs(actual.px-expected[10])<=1e-5 and math.abs(actual.py-expected[11])<=1e-5
     and math.abs(actual.pz-expected[12])<=1e-5
 end
 if not close(base,spec.bind)then return nil end
 -- The anchor is animated: never compare its live pose against a static bind.
 -- Resource/count/resolved anchor plus the synthetic node's full bind gate identity.
 local x,y,z=spec.axis[1],spec.axis[2],spec.axis[3]
 local n=math.sqrt(x*x+y*y+z*z)
 if n~=n or n<1e-6 or n==math.huge then return nil end
 return x/n,y/n,z/n
end

function M.attach(S, unit, rig, options)
	-- 第一行就落日志：只要这行没出现，就说明死在进入 attach 的路上。
	-- 2026-10-31 就是靠"这行没出现"把范围锁到了唯一那句引擎调用上。
	options = options or {}
	local logger = options.logger or function() end
	logger("[physbone] attach 进入：rig %d 根骨", #rig.bones)
	-- 生命周期闸：attach 本身要发上百次引擎调用（每根骨 has_node / node / local_pose /
	-- world_position）。Unit 在 attach 途中被销毁同样是 AV，所以进门先验一次。
	if not M.unit_alive(S, unit) then
		logger("[physbone] attach 放弃：目标 Unit 已销毁（alive=false）")
		return { S = S, world = options.world, unit = unit, rig = rig, sessions = {}, dead = "dead" }
	end

	-- ⚠️ **绝不能试探性调用引擎的构造器**。2026-10-31 实测：`S.Quaternion(0,0,0,1)`
	-- 直接把游戏进程打死（日志停在上一行，连 Lua 错误都没有 —— 进程已经没了）。
	-- 所以能力判断只做**类型检查**，一次引擎调用都不发。
	M._quatFromElements = type(S.Quaternion) == "table"
		and type(rawget(S.Quaternion, "from_elements")) == "function"
	logger("[physbone] 四元数 from_elements=%s（仅类型检查）", tostring(M._quatFromElements))
	-- 快路径自检：确认 from_elements 的参数顺序 + set_local_rotation 可用（每个进程只跑一次）。
	if options.fastWrite ~= false then M.probe_fast_write(S, logger) end

	logger("[physbone] attach 开始：rig %d 根骨", #rig.bones)
	local chains = M.build_chains(rig.bones)
	logger("[physbone] 链数 %d", #chains)
	local sessions, skippedNoNode, skippedNoAnchor = {}, 0, 0

	-- 节点总数：下面用它把"看起来是数字但越界"的返回值挡掉。
	-- 教训（2026-10-31）：`Unit.node` 对**不存在的名字**也会返回一个数字，
	-- 拿它去调 local_pose/set_local_pose 会直接 AV 崩溃（不是抛 Lua 错误，pcall 拦不住）。
	-- 所以这里必须自己验边界，不能只信返回值的类型。
	local okCount, nodeCount = pcall(function() return S.Unit.num_scene_graph_items(unit) end)
	if not okCount or type(nodeCount) ~= "number" then
		logger("[physbone] 拿不到节点总数，放弃 attach")
		return { S = S, world = options.world, unit = unit, rig = rig, sessions = {} }
	end

	--- 解析一个节点下标；不可用时返回 nil（绝不返回可疑数字）。
	local function resolveNode(text)
		return M.resolve_named_node(S, unit, text, nodeCount)
	end

	-- 多玩家穿同一套护甲时，节点下标完全一样（同一个资源的不同实例）。
	-- 缓存"链 → 节点下标"，第 2 个玩家起就不用再跑几百次 has_node/node。
	local cacheKey, attachCache
	if not options.originalResource then cacheKey, attachCache = M.attach_cache_key(S, unit, nodeCount) end
	local cachedChains = cacheKey and attachCache[cacheKey]
	if cachedChains ~= nil then
		logger("[physbone] 复用同款护甲的节点解析缓存（%d 条链，省掉约 %d 次引擎调用）",
			#chains, #chains * 2 * 3)
	end

	-- 用**下标循环**而不是 ipairs：ipairs 遇到 nil 洞就停，
	-- 而 `#chains` 报表长度时可能仍然算上洞后面的元素 ——
	-- 两者不一致的表现就是"日志说 2 条链，实际只处理 1 条"（2026-10-31 实测踩到）。
	for chainIndex = 1, #chains do
		local chain = chains[chainIndex]
		-- attach 整段跑在同一帧里，正常情况引擎不可能中途销毁 Unit（单线程）。
		-- 这条是保险：万一某个引擎调用内部把它弄失效了（懒加载失败、资源回收），
		-- 我们宁愿少挂几条链，也不要在失效 Unit 上继续读 local_pose / world_position。
		if not M.unit_alive(S, unit) then
			logger("[physbone] attach 中断：第 %d/%d 条链时目标 Unit 已销毁", chainIndex, #chains)
			return { S = S, world = options.world, unit = unit, rig = rig,
				sessions = {}, dead = "dead", partialSessions = sessions }
		end
		logger("[physbone] 链 #%d/%d：首节=%s 节数=%s", chainIndex, #chains,
			tostring(chain and chain[1] and chain[1].name),
			tostring(chain and #chain))
		if chain == nil then
			skippedNoNode = skippedNoNode + 1
		elseif options.maxChains and #sessions >= options.maxChains then
			break
		else

		-- 1) 链上每一节都必须是真实存在的节点
		--    同款护甲复用缓存时，抽第一根骨做一次 has_node 抽查：万一实例的节点布局不同
		--    （理论上不会），抽查失败就退回逐根解析。
		local cached = cachedChains and cachedChains[chainIndex]
		local nodes, allFound = nil, true
		if cached ~= nil and cached.nodes ~= nil then
			local firstBone = chain[1]
			local firstNode = firstBone ~= nil and resolveNode(firstBone.name) or nil
			if firstNode ~= nil and firstNode == cached.nodes[1] then nodes = cached.nodes end
		end
		if nodes == nil then
			nodes = {}
			for _, bone in ipairs(chain) do
				local node = resolveNode(bone.name)
				if node == nil then allFound = false break end
				nodes[#nodes + 1] = node
			end
		end
		if not allFound then
			skippedNoNode = skippedNoNode + 1
		else
			-- 2) 锚点：链根挂在哪根 HD2 骨上（用它的世界位置算加速度）
			local anchorNode = cached and cached.anchorNode or nil
			if anchorNode == nil then
				-- rig v2 直接带父骨名字，所以这里能跨到 HD2 的骨名表上。
				-- 映射表没命中时**把名字本身当成 HD2 骨名**再试一次：链是我们自己插进 Unit 的，
				-- 那时父骨名本来就写成 HD2 的名字（如 "head"），没有"源→HD2"这层要转。
				-- 这样做是安全的：名字不存在时 resolveNode 返回 nil，只会计进"缺锚点"。
				-- Native rigs retain the actual Source parent. Prefer it over a
				-- similarly named HD2 driver, whose position/scale may differ.
				if chain[1].parentName ~= nil then
					anchorNode = resolveNode(chain[1].parentName)
				end
				if anchorNode == nil then
					local anchorName = M.anchor_name(chain[1].parentName, options.anchorMap)
					if anchorName ~= nil then anchorNode = resolveNode(anchorName) end
				end
			end

			if anchorNode == nil then
				skippedNoAnchor = skippedNoAnchor + 1
			elseif options.originalResource and not OriginalRigs.matches_chain(S, unit, nodes, anchorNode, nodeCount) then
				skippedNoAnchor = skippedNoAnchor + 1
				logger("[physbone][OriginalFormat] parent chain mismatch: %s", tostring(chain[1].name))
			else
				local springs, basePoses = {}, {}
				-- 链内角度预算：链上每节的偏角会**逐级叠加**。
				-- 三节各吃满 35° ⇒ 末梢合计 105°，吊坠会被折到完全相反的方向
				-- （玩家看到的就是"反重力指着上方，而且不动"）。
				-- 所以把源参数给的单节限位按节数摊开，保证整条链的总偏离不超预算。
				local share = 1 / math.max(#chain, 1)
				local snapshotFailed = false
				local bindParentQ = {0,0,0,1}
				for index, bone in ipairs(chain) do
					springs[index] = M.new_spring(bone, options.segmentUnitScale)
					-- 源模型三节都是原始 35°（angleLimit），不按链长摊开。摊开正是"根部带动"的原因之一。
					local ok, pose = pcall(function() return S.Unit.local_pose(unit, nodes[index]) end)
					-- 存**数字**，不存句柄：实测缓存句柄 0.1 秒就变 inf（一致性电池 E6）。
					-- 以前这里还留了 snap.pose / snap.rot 两条"句柄退路"，现已全删 ——
					-- 它们不是退路，它们是把坏矩阵引入节点的唯一入口。
					local snap = (ok and pose ~= nil) and snapshot_pose(S, pose) or nil
					if snap then
						snap.bindQ = {stored9_quaternion(snap.r)}
						snap.bindParentQ = bindParentQ
						local b = snap.bindQ
						bindParentQ = {qmul(bindParentQ[1],bindParentQ[2],bindParentQ[3],bindParentQ[4],b[1],b[2],b[3],b[4])}
					end
					basePoses[index] = snap
					if basePoses[index] == nil then snapshotFailed = true end
				end

				-- P2：采一遍每节的 bind 世界位置 + 锚点 bind 旋转，算出尖端点簧要的几何量。
				-- 全部**当场**转成数字（E6：句柄 0.1 秒就变 inf）。
				--
				-- ⚠️ 长度与重力是**两种量，必须分开给比例**（详见 M.gains_of 的说明）：
				--   从源模型导出的 rig，`length` 是源单位（1 单位 ≈ 0.01905 m）；
				--   运行时从 Unit 反推的合成 rig，长度已经是**米**（比例 1.0），
				--   但 `tipMass` 始终是 Valve 的单位/s²，比例**仍然是** 0.01905。
				local lengthScale = options.lengthScale
					or options.segmentUnitScale
					or ((options.rigLengthUnit == "meter") and 1.0 or SOURCE_UNIT_TO_METERS)
				local gravityScale = options.gravityScale or SOURCE_UNIT_TO_METERS
				local tipData = nil
				if not snapshotFailed then
					local bindWorld, okWorld = {}, true
					for index = 1, #nodes do
						local wx, wy, wz = read_vec3(S, S.Unit.world_position(unit, nodes[index]))
						if wx == nil then okWorld = false break end
						bindWorld[index] = { wx, wy, wz }
					end
					local qbx, qby, qbz, qbw = read_quat4(S, unit, anchorNode)
					if okWorld and qbx ~= nil then
						-- 锚点 bind 世界位置（用它把每节的 bind 位置换成锚点局部系）
						local awx, awy, awz = read_vec3(S, S.Unit.world_position(unit, anchorNode))
						local cqx, cqy, cqz, cqw = qconj(qbx, qby, qbz, qbw)
						local bonesNew, tipsNew, segDirLocal = {}, {}, {}
						for index = 1, #chain do
							local world = bindWorld[index]
							local ox, oy, oz = world[1] - awx, world[2] - awy, world[3] - awz
							local lx, ly, lz = qrot(cqx, cqy, cqz, cqw, ox, oy, oz)
							local gains = M.gains_of(chain[index].params, lengthScale, gravityScale,
								{ flags = chain[index].flags, limitRelax = options.limitRelax })
							bonesNew[index] = {
								gains = gains,
								offLocal = { lx, ly, lz },
								frameLocal = { 0, 0, 1, 0, 1, 0 },  -- 占位，下面按 segDir 重算
							}
							tipsNew[index] = { ready = false, px = 0, py = 0, pz = 0, vx = 0, vy = 0, vz = 0 }
						end
						-- 先量一下这条链的真实骨距，判断"杆长是否离谱"。
						-- ⚠️ 有些资产的 jiggle 骨在骨架里挤成一团（实测 Lilium 的头发：相邻两骨只差 1.2 源单位
						-- ≈ 2 cm，而源参数 `length` 是 30 单位 ≈ 57 cm）。这种链的"节间方向"纯粹是噪声，
						-- 却会被当作 57 cm 杆子的方向 → 一节正、一节反，侧面看就是**锯齿/闪电形折弯**
						-- （2026-10-31 用户实测：大袖子 7 节不折、头发 2 节折，因为袖子骨距 8~16 单位、杆长 10）。
						local spacingSum, spacingCount, spacingMin = 0, 0, math.huge
						for index = 1, #chain - 1 do
							local a, b = bindWorld[index], bindWorld[index + 1]
							local dx, dy, dz = b[1] - a[1], b[2] - a[2], b[3] - a[3]
							local distance = math.sqrt(dx * dx + dy * dy + dz * dz)
							if distance > 1e-9 then
								spacingSum = spacingSum + distance
								spacingCount = spacingCount + 1
								if distance < spacingMin then spacingMin = distance end
							end
						end
						-- 关于"杆长 ≫ 真实骨距"的链（Lilium 头发）：**暂不做任何夹取**。
						-- 2026-10-31 试过"杆长收到骨距 + 限位收到 14°"，实测反而更糟：
						--   · 限位 14° ⇒ 摆动被压死，头发像钢棍；
						--   · 杆长收到骨距 ⇒ 静垂角从 atan(g/(k·0.57))=7.6° 变成 27°，静止姿态前翘；
						--   · 而"闪电折痕"照旧。
						-- 结论：折痕不是杆长/限位造成的。保留原始参数，先取数据（见 [diag] 行）再动手。
						local spacingAvg = spacingCount > 0 and (spacingSum / spacingCount) or nil
						local straightX, straightY, straightZ

						-- 每节的 bind 方向（世界）→ 锚点局部系
						-- ⚠️ 末节没有"下一节"可用。曾经写成 `bindWorld[min(i+1,#chain)]`（取到自己）→ 差值为 0
						-- → 退回一个**任意**方向 (0,0,-1)。后果是末节在开局就带一个大角度错转：
						-- 3 节马尾表现为"末端向内扭曲"，而**单节链**（背后两大片飘带）整片都错转
						-- （2026-10-31 用户实机看到的就是这个）。
						-- 正确取法：末节用"上一节 → 本节"的入射方向；单节链用"锚点 → 本节"。
						for index = 1, #chain do
							local a = bindWorld[index]
							local sx, sy, sz
							-- R25: a single-node jiggle chain has no child or incoming segment; its
							-- anchor offset is a placement vector, not the authored spring axis.  Use the
							-- explicit Source axis when bind-verified; otherwise node bind +Z. Applies to every
							-- single-node chain (hair, bust, skirt); multi-node chains keep R24 geometry.
							if #chain == 1 then
								local base = basePoses[1]
								local bq = base and base.bindQ or nil
								if bq ~= nil then
									local hx, hy, hz = r25_source_axis(S,unit,nodeCount,nodes[index],anchorNode,chain[index],base)
                                    if hx == nil then hx, hy, hz = qrot(bq[1], bq[2], bq[3], bq[4], 0, 0, 1) end
									local hn = math.sqrt(hx * hx + hy * hy + hz * hz)
									if hn > 1e-6 and hx == hx and hy == hy and hz == hz then
										sx, sy, sz = qrot(qbx, qby, qbz, qbw, hx / hn, hy / hn, hz / hn)
									end
								end
							end
							if sx == nil then
								if index < #chain then
									local b = bindWorld[index + 1]
									sx, sy, sz = b[1] - a[1], b[2] - a[2], b[3] - a[3]
								elseif index > 1 then
									local previous = bindWorld[index - 1]
									sx, sy, sz = a[1] - previous[1], a[2] - previous[2], a[3] - previous[3]
								else
									sx, sy, sz = a[1] - awx, a[2] - awy, a[3] - awz
								end
							end
							local length = math.sqrt(sx * sx + sy * sy + sz * sz)
							if length < 1e-6 then
								logger("[physbone] 链 %s 第 %d 节方向退化（长度 %.2e），退回 +Y 占位",
									tostring(chain[1] and chain[1].name), index, length)
								sx, sy, sz, length = 0, 1, 0, 1
							end
							local wx, wy, wz = sx / length, sy / length, sz / length
							local lx, ly, lz = qrot(cqx, cqy, cqz, cqw, wx, wy, wz)
							segDirLocal[index] = { lx, ly, lz }
							if #chain == 1 or index == #chain then
								logger("[physbone] 链 %s 第 %d/%d 节 bind 方向=(%.2f %.2f %.2f) 段长=%.3f m",
									tostring(chain[1] and chain[1].name), index, #chain,
									wx, wy, wz, length)
							end
						end
						-- 每节的正交基：forward = 该节方向；left/up 由它叉出来（避免与世界 up 退化）
						for index = 1, #chain do
							local f = segDirLocal[index]
							local hintX, hintY, hintZ = 0, 0, 1
							if math.abs(f[3]) > 0.9 then hintX, hintY, hintZ = 0, 1, 0 end
							local cx, cy, cz = hintY * f[3] - hintZ * f[2], hintZ * f[1] - hintX * f[3], hintX * f[2] - hintY * f[1]
							local length = math.sqrt(cx * cx + cy * cy + cz * cz)
							if length < 1e-6 then cx, cy, cz, length = 1, 0, 0, 1 end
							cx, cy, cz = cx / length, cy / length, cz / length
							local ux = f[2] * cz - f[3] * cy
							local uy = f[3] * cx - f[1] * cz
							local uz = f[1] * cy - f[2] * cx
							bonesNew[index].frameLocal = { cx, cy, cz, ux, uy, uz }
						end
						-- 世界朝向锚定：源数据里同时带 **yaw 约束(0x04) + pitch 约束(0x08)** 的骨，
						-- 按"布料式"处理 —— 父级旋转只带动平移，不改变朝向。
						--
						-- ⚠️ 还必须**同时带 angleCon(0x10)**，这条是 2026-11-01 补的。
						-- 原判据只查 0x04+0x08，样本恰好是"大袖子 0x3d（有 0x10）"和"头发 0x31（没有 0x04/0x08）"，
						-- 于是看着能把两者分开。但真实资产里还有第三类：**纯 yaw/pitch 的头发（0x2d，
						-- 0x01|0x04|0x08|0x20，没有 0x10）**——它被误判成"布料"，于是头怎么转头发都不跟，
						-- 相对头就是扭了整整一个转头角。实机看着就是"跑起来（身体转向）头发向前翘起、特别僵硬"。
						-- 袖子是挂在手臂上的布，世界锚定合理；头发是长在头上的，必须跟着头走（只是滞后）。
						local anchorPolicy, anchorControl = M.front_skirt_anchor_policy(rig, chain)
						local worldAnchored = anchorPolicy == nil
							and flag_set(chain[1].flags or 0, 0x04)
							and flag_set(chain[1].flags or 0, 0x08)
							and flag_set(chain[1].flags or 0, 0x10)
						if anchorPolicy ~= nil then
							-- The front helper is the VRD leg-avoidance anchor. A fixed world goal
							-- cancels its rotation in the child skirt; follow its current frame instead.
							-- step_tip/local_rotations already share that frame; no extra engine flush.
							logger("[physbone] chain %s anchor=%s helper=%s control=%s",
								tostring(chain[1].name), anchorPolicy, tostring(chain[1].parentName), anchorControl)
						end
						if worldAnchored then
							logger("[physbone] 链 %s：flags=0x%02x 含 yaw/pitch 约束 ⇒ 世界朝向锚定（父级只带动平移）",
								tostring(chain[1] and chain[1].name), chain[1].flags or 0)
						end
						tipData = {
							bones = bonesNew, tips = tipsNew, segDirLocal = segDirLocal,
							dirs = {}, anchorBindQ = { qbx, qby, qbz, qbw },
							goalQ = worldAnchored and { qbx, qby, qbz, qbw } or nil,
							anchorPolicy = anchorPolicy,
						}
                        local baseCount, alongCount = 0, 0
                        for index = 1, #bonesNew do
                            local gains = bonesNew[index].gains
                            if gains.baseSpring ~= nil then baseCount = baseCount + 1 end
                            if gains.freeLength then alongCount = alongCount + 1 end
                            if gains.invalidLinearParams then
                                logger("[physbone] %s: invalid linear parameters; affected DOF disabled", tostring(chain[index].name))
                            end
                        end
                        if baseCount > 0 then
                            tipData.hasBaseSpring = true
                            tipData.basePoses = basePoses
                        end
                        if baseCount > 0 or alongCount > 0 then
                            tipData.hasLinearDofs = true
                            tipData.hasFreeLength = alongCount > 0
                        end
						-- 曲率扩散默认开（1.0）：多节链的弯曲沿长度铺开，而不是塌到一个关节上。
						tipData.bendBlend = options.bendBlend == nil and 1.0 or options.bendBlend
						-- 分轴限位的**静止参考系**：右/上/前三个轴一次性在 goalQ 里算好。
						--
						-- ⚠️ 必须和"绑定方向"用同一个参考系。曾经混用过（方向用 goalQ、轴用当前 q），
						-- 于是 `l·n` 不再是"偏离多少"而是随机数，每帧都被夹 ⇒ 一动就僵硬/向前翘。
						-- goalQ 是绑定时锚点朝向、恒定，所以这里能预计算，每帧零成本。
						if tipData.goalQ ~= nil then
							local gq = tipData.goalQ
							for index = 1, #bonesNew do
								if bonesNew[index].gains ~= nil and bonesNew[index].gains.axisLimits then
									local f = bonesNew[index].frameLocal
									local b = segDirLocal[index]
									local l1, l2, l3 = qrot(gq[1], gq[2], gq[3], gq[4], f[1], f[2], f[3])
									local u1, u2, u3 = qrot(gq[1], gq[2], gq[3], gq[4], f[4], f[5], f[6])
									local b1, b2, b3 = qrot(gq[1], gq[2], gq[3], gq[4], b[1], b[2], b[3])
									bonesNew[index].limitFrame = { l1, l2, l3, u1, u2, u3, b1, b2, b3 }
								end
							end
						end
					else
						logger("[physbone] 链 %s：拿不到 bind 世界位置/锚点旋转，退回旧核", tostring(chain[1] and chain[1].name))
					end
				end
				logger("[physbone] 链 %s：%d 节，节点 %d 个，基准姿态=%s", tostring(chain[1] and chain[1].name), #chain, #nodes, snapshotFailed and "失败" or "成功")
				if snapshotFailed then
					logger("[physbone] 0x%x 有一条链读不出基准姿态，整条链跳过（宁可不驱动，也不写坏矩阵）",
						chain[1] and chain[1].index or 0)
				else
					-- 护栏用的 bind 末节世界坐标（数字），用于"节点飞走"检测。
					-- 护栏必须以**相对锚点**的位移度量：角色走动时整个世界坐标都在变，
					-- 用绝对世界坐标会把"人走了 1.5 m"误判成"姿态崩了"（2026-10-31 实测撞过）。
					local bindAnchor = nil
					local okA, aPos = pcall(function() return S.Unit.world_position(unit, anchorNode) end)
					if okA and aPos ~= nil then
						local okAX, ax, ay, az = pcall(function() return S.Vector3.to_elements(aPos) end)
						if okAX and type(ax) == "number" then bindAnchor = { ax, ay, az } end
					end
					local bindTip = nil
					local okTip, tipPos = pcall(function() return S.Unit.world_position(unit, nodes[#nodes]) end)
					if okTip and tipPos ~= nil then
						local okX, tx, ty, tz = pcall(function() return S.Vector3.to_elements(tipPos) end)
						if okX and type(tx) == "number" then bindTip = { tx, ty, tz } end
					end
					sessions[#sessions + 1] = {
						chain = chain,
						nodes = nodes,
						springs = springs,
						basePoses = basePoses,
						bindTip = bindTip,
						bindAnchor = bindAnchor,
						anchorNode = anchorNode,
						tip = tipData,
					previousPosition = nil,
					previousVelocity = { 0, 0, 0 },
					lastAccel = { 0, 0, 0 },
				}
				-- 记进缓存：同款护甲的下一个实例直接复用这两个下标表。
				if cacheKey ~= nil then
					if cachedChains == nil then
						cachedChains = {}
						attachCache[cacheKey] = cachedChains
					end
					cachedChains[chainIndex] = { nodes = nodes, anchorNode = anchorNode }
				end
			end
		end
		end
	end   -- 收尾：if chain == nil
	-- 收尾：for chainIndex 循环。⚠️ 这个 end 以前被放到 return 之后，
	-- 于是「logger + return」整体落进了循环体 —— 第一轮迭代就 return，
	-- 第 2 条链永远处理不到（日志表现为「链数 2」但只有「链 #1/2」）。
	-- 2026-10-31 离线复现：tmp/lua-check/attach-loop-test.lua
	end

	-- VRD driver 骨（QuatInterp）：解析"自身/父级/控制骨"三个节点 + 缓存 bind 姿态。
	-- 逐根降级：缺任何一环就跳过那一根并记账，绝不影响弹簧链（它们是独立的节点集合）。
	-- 与链缓存同理：同款护甲的第二个实例直接复用三个下标。
    local drivers, skippedDrivers, excludedWristDrivers = {}, 0, 0
    local vrdAllowed, vrdContract = true, "legacy-library-call"
    if options.vrdSkeletonOnly == true then vrdAllowed, vrdContract = M.vrd_skeleton_contract(rig) end
    local vrdBlocked = not vrdAllowed or options.deferVrdToScopedSolver == true
    if options.vrdSkeletonOnly == true then
        logger("[physbone][VRD-policy] contract=%s legacyAllowed=%s recordBones=%d springs=%d",
            vrdContract, tostring(not vrdBlocked), rig.drivers and rig.drivers.bones and #rig.drivers.bones or 0, #rig.bones)
    end
    if not vrdBlocked and rig.drivers ~= nil and type(rig.drivers.bones) == "table" and #rig.drivers.bones > 0 then
        local driverCacheKey = cacheKey and (cacheKey .. "|drv") or nil
        local cachedDrivers = driverCacheKey and attachCache[driverCacheKey] or nil
        for driverIndex = 1, #rig.drivers.bones do
            local bone = rig.drivers.bones[driverIndex]
            -- Accepted wrist exclusion stays before ALL cache/engine accesses.
            if M.is_wrist_driver(bone) then
                excludedWristDrivers = excludedWristDrivers + 1
            else
                local node, parentNode, controlNode
                local cachedRow = cachedDrivers ~= nil and cachedDrivers[driverIndex] or nil
                if cachedRow ~= nil then
                    local resolved = resolveNode(bone.name)
                    if resolved ~= nil and resolved == cachedRow[1] then
                        node, parentNode, controlNode = cachedRow[1], cachedRow[2], cachedRow[3]
                    end
                end
                if node == nil then
                    node = resolveNode(bone.name)
                    if node ~= nil then
                        parentNode = resolveNode(bone.parentName)
                        controlNode = resolveNode(bone.controlName)
                    end
                end
                -- Never access an engine pose with a nil node.
                local okPose, pose
                if node ~= nil then okPose, pose = pcall(function() return S.Unit.local_pose(unit, node) end) end
                local snap = (okPose and pose ~= nil) and snapshot_pose(S, pose) or nil
                local canonicalOk = rig.drivers.version ~= 3 or (type(bone.controlBindQ) == "table" and #bone.controlBindQ == 4)
                if node == nil or parentNode == nil or controlNode == nil or snap == nil or not canonicalOk then
                    skippedDrivers = skippedDrivers + 1
                else
                    snap.bindQ = { stored9_quaternion(snap.r) }
                    drivers[#drivers + 1] = {
                        name = bone.name, node = node, parentNode = parentNode, controlNode = controlNode,
                        base = snap, rules = bone.rules, controlBindQ = bone.controlBindQ,
                        fadeOutside = rig.drivers.version == 3, lastWritten = nil,
                    }
                    if driverCacheKey ~= nil then
                        if cachedDrivers == nil then
                            cachedDrivers = {}
                            attachCache[driverCacheKey] = cachedDrivers
                        end
                        cachedDrivers[driverIndex] = { node, parentNode, controlNode }
                    end
                end
            end
        end
        logger("[physbone] driver：可驱动 %d 根（主动排除手腕 %d、缺节点/控制骨/bind %d）",
            #drivers, excludedWristDrivers, skippedDrivers)
    end

	logger(string.format("[physbone] attach：可用链 %d 条（缺节点 %d、缺锚点 %d）",
		#sessions, skippedNoNode, skippedNoAnchor))
	-- 限位来源统计：源模型里有三种约束形式（锥 / 偏航 / 俯仰），这里把"实际用了哪一种"摊开。
	-- 这条能直接看出"某个 mod 的头发为什么甩得离谱"：如果 `不限位` 的骨很多，
	-- 说明它用的是 yaw/pitch 约束而我们没读（历史 bug），而不是参数本身有问题。
	do
		local tally, bySource = 0, {}
		for _, item in ipairs(sessions) do
			local tip = item.tip
			if tip ~= nil and tip.bones ~= nil then
				for index = 1, #tip.bones do
					local gains = tip.bones[index].gains
					if gains ~= nil then
						tally = tally + 1
						local key = gains.limitSource or "cone"
						if gains.limit <= 0 then key = "不限位" end
						bySource[key] = (bySource[key] or 0) + 1
					end
				end
			end
		end
		if tally > 0 then
			local keys = {}
			for key in pairs(bySource) do keys[#keys + 1] = key end
			table.sort(keys)
			local parts = {}
			for _, key in ipairs(keys) do
				parts[#parts + 1] = string.format("%s×%d", key, bySource[key])
			end
			logger("[physbone] 限位来源：%s（共 %d 根骨）", table.concat(parts, " "), tally)
		end
	end
	-- 身份指纹：之后每帧靠它判断"这个 Unit 还是我当初挂的那个吗"。
	--   nodeCount    —— 场景图节点数，变了说明 Unit 被重建/换装（**这是唯一可靠的判据**）；
	--   identityNode —— 第一条链第一节的稳定骨名字符串，仅用于观测（has_node 会假翻，不能据此判死）。
	local identityNode = nil
	if #sessions > 0 and sessions[1].chain ~= nil and sessions[1].chain[1] ~= nil then
		identityNode = sessions[1].chain[1].name
	end
	-- 快路径的写入语义校验：拿到真实节点后做一次（非破坏性，把同一个旋转写回去比对）。
	if #sessions > 0 and sessions[1].nodes ~= nil and sessions[1].nodes[1] ~= nil then
		M.verify_fast_write(S, unit, sessions[1].nodes[1], logger)
	end
	return {
		S = S,
		world = options.world,      -- 写姿态后要 update_unit；缺它就只写不刷新
		unit = unit,
		rig = rig,
		sessions = sessions,
		drivers = drivers,          -- VRD QuatInterp driver 行（不含手腕）；update/release 同链一起处理
        vrdPolicyBlocked = vrdBlocked,
        vrdContract = vrdContract,
		excludedWristDrivers = excludedWristDrivers,
		logger = logger,     -- update 也要能打日志（update 里没有 options）
		nodeCount = nodeCount,          -- 生命周期闸：场景图节点数（仅用于漂移观测）
		identityNode = identityNode,    -- 生命周期闸：抽样骨名字符串（仅用于漂移观测）
		identityEvery = options.identityEvery or 30,
		-- 身份漂移是否参与"停驱动"判定。默认 **false**：只有实机确认了正确判据才打开。
		-- 2026-11-01：开着它导致每秒一次 attach/丢弃循环（头发冻结并来回切）。
		strictIdentity = options.strictIdentity == true,
		-- 驱动强度与鲁棒性参数。默认值是照"真实走路头部加速度 3~8 m/s²"定的：
		-- 上限 20 留了余量，但远小于位置跳变能产生的量级。
		maxAccel = options.maxAccel or 10,   -- 走路 3~8 m/s²；留一点余量
		positionSmoothing = options.positionSmoothing or 0.2,
		jumpThreshold = options.jumpThreshold or 0.25,   -- 米；一帧移动 25cm 只可能是跳变
		jumpCooldown = options.jumpCooldown or 30,        -- 跳变后静默帧数
		chainBudget = options.chainBudget or 0.55,        -- 整条链的累计偏角上限（rad，约 31°）
		solver = options.solver or "tip",                -- P2：默认尖端点簧；"angle" 可切回旧核做 A/B
		-- R28 热路径开关。默认**全关**：固定步长已整体移除；驱动门控会改变 driver 的
		-- 求解时序（实机 VRD 有异常），改为显式 opt-in 做 A/B。
		driverInputGate = options.driverInputGate == true,    -- P0-1 驱动骨输入版本门（opt-in）
		debugPoseCheck = options.debugPoseCheck == true,      -- P0-3 逐骨 is_valid/pose_sane（opt-in）
	}
end   -- M.attach 的收尾（缺它会连 M.update 一起吞掉，§24 踩过）

--- P0-2：固定步长累加器（尖端核与旧核共用）。
--- <para>
--- 旧写法 `steps = min(4, ceil(dt/(1/60))); h = dt/steps` 不保留余量 ⇒ 帧率一晃，
--- 每帧步长就在 1/60、1/45、1/120 之间漂，弹簧的等效刚度/阻尼跟着漂；dt>0.25 时
--- 整帧直接被替换成 1/60，等于丢掉这一帧的时间。现在余量跨帧结转、h 恒为 1/60：
---   · dt < 1/60 会出现"0 步帧"——那一帧照旧算旋转、照旧走去重写入（姿态沿用上一帧），
---     不会闪；这也正是 IAS 的 `s.acc` 写法（见对照文档 P0-2）。
---   · 一帧最多补 4 步，超出部分丢弃（硬塞进积分只会把弹簧打飞）。
--- </para>
local FIXED_STEP = 1 / 60

--- 帧末的 World.update_unit 冲刷。P0-4：提到模块级，`pcall(flush_world, ...)`
--- 不再为每帧建一个闭包；world 为 nil 时调用方必须不进来（那是原生 AV）。
local function flush_world(S, world, unit)
	S.World.update_unit(world, unit)
end
--- 本帧的子步数与步长。
--- <para>
--- 2026-12-09 回退。R28 第一版照搬了 IAS 的固定步长累加器（acc 结转、h 恒为 1/60），
--- 实机在 144 Hz、以及 60 Hz 下 dt 略小于 1/60 时会出现"0 步帧"。0 步帧的后果是：
---   `step_item` 先把 `tip.maxSpeed2` 清零 → `for _=1,0` 不执行、stepTip 没跑 → 速度信号留 0
---   → 下一帧 static 门限看到 `maxSpeed2 < 1e-8` 且锚点位移小于 1 mm，判成"静止"
---   → 整链最多冻结 `staticSkipLimit`(120) 帧。
--- 表现就是**头发/裙摆不动**；同时 VRD 父骨照常被驱动、子骨 local 冻结，子骨被父骨带着
--- **逐帧上抬**。弹簧-质点链的刚度按弧度/秒写，h 漂 10% 的代价远小于"冻结 120 帧"，
--- 所以回到"把这一帧的 dt 平均拆成 steps 份"：物理时间严格守恒，永不出 0 步帧。
--- </para>
local function frame_steps(dt)
	local steps = 1
	if dt > FIXED_STEP then steps = math.min(4, math.ceil(dt / FIXED_STEP)) end
	return steps, dt / steps
end

--- P0-3/P0-4：旧核（角度振子）的单链求解 + 写入体。
--- <para>
--- 从 M.update 里提出来，是为了把"每根骨一个闭包 + 每根骨一次 pcall"换成"整链一次 pcall"：
--- 函数是模块级的，参数全部显式传入，热路径上不再产生闭包；计数走 counts 表，
--- 这样链中途抛错时调用方仍能读到已经写成功的根数（用于诊断，不会凭空多算）。
--- 逐骨 pcall 对最危险的越界写入（原生 AV）本来就拦不住，收粗之后单根骨的 Lua 错误
--- 会升级成"整链停用"——这正是我们要的语义，`session.debugPoseCheck` 仍可打开逐骨校验。
--- </para>
local function angle_step_chain(session, S, unit, item, logger, h, steps, ax, ay, az,
	maxWrite, writtenBefore, counts)
	local springs, basePoses, nodes = item.springs, item.basePoses, item.nodes
	local debugCheck = session.debugPoseCheck == true
	local budget = session.chainBudget
	local stepSpring = M.step_spring

	for index = 1, #springs do
		if maxWrite ~= nil and (writtenBefore + counts.written) >= maxWrite then break end
		local spring = springs[index]
		-- P0-2：子步走固定 h；旧核原来一步吃 dt。
		for _ = 1, steps do stepSpring(spring, h, ax, ay, az) end

		-- 二次保险：把整条链的累计偏角封在 session.chainBudget 内。
		-- 单节限位已经按节数摊开，这里再兜一次，防止参数/节数变化时又叠成反重力。
		if budget ~= nil and budget > 0 then
			local accumulated = 0
			for k = 1, index do
				accumulated = accumulated + math.abs(springs[k].yaw) + math.abs(springs[k].pitch)
			end
			if accumulated > budget and accumulated > 0 then
				local scale = budget / accumulated
				for k = 1, index do
					springs[k].yaw = springs[k].yaw * scale
					springs[k].pitch = springs[k].pitch * scale
				end
			end
		end
		-- 不再逐级衰减：源模型每节的参数完全相同，累加弯曲来自层级，而不是靠衰减。

		local base = basePoses[index]
		if base ~= nil and not item.disabled then
			-- 每一步失败都带一句原因返回。为什么：整条链有 6 个引擎调用，
			-- 任何一环坏掉都只表现为"什么都没写"，光看结果永远分不清是
			-- API 失效、姿态非法、还是句柄过期（2026-10-31 实测：写了 8 秒后突然开始 0 写入）。
			local yx, yy, yz, yw = q_axis_angle(0, 0, 1, spring.yaw)
			local ux, uy, uz, uw = q_axis_angle(0, 1, 0, spring.pitch)
			local rx, ry, rz, ra = quaternion_axis_angle(qmul(yx, yy, yz, yw, ux, uy, uz, uw))
			-- P0-4：复用 4 元缓冲，不再每骨建一个 {ax,ay,az,angle}。
			local rot = item.rotScratch
			if rot == nil then rot = { 0, 0, 0, 0 }; item.rotScratch = rot end
			rot[1], rot[2], rot[3], rot[4] = rx, ry, rz, ra
			rx, ry, rz, ra = quaternion_axis_angle(M.compose_bind_rotation(rot, base))
			local combined = S.Quaternion.axis_angle(S.Vector3(rx, ry, rz), ra)
			local scratch = S.Matrix4x4.from_quaternion_position(combined, S.Vector3(base.px, base.py, base.pz))
			-- P0-3：`is_valid` / `pose_sane` 是结构校验，不是热路径守卫 —— 收到 debug 开关下。
			-- 剩下的 `scratch == nil` 是构造失败，默认路径也必须拦。
			local reason
			if scratch == nil then
				reason = "scratch=nil"
			elseif debugCheck and not S.Matrix4x4.is_valid(scratch) then
				reason = "scratch_invalid"
			elseif debugCheck and not pose_sane(S, scratch) then
				reason = "scratch_insane"
			end
			if reason == nil then
				if not session.scratchDiag then
					session.scratchDiag = true
					logger("[physbone][构造] 从零构造成功：yaw=%.2f 度 pitch=%.2f 度",
						spring.yaw * 180 / math.pi, spring.pitch * 180 / math.pi)
				end
				S.Unit.set_local_pose(unit, nodes[index], scratch)
				counts.written = counts.written + 1
			else
				-- 计数必须按**实际写没写**算。以前这里只看 pcall 成功与否，
				-- 于是"姿态不合法被 is_valid 挡掉"也会算成"写入成功"——日志会撒谎，
				-- 排查"画面不动"时会被带偏。
				counts.skipped = counts.skipped + 1
				if session.firstFailReason == nil then
					session.firstFailReason = string.format("node#%d %s", index, reason)
					logger("[physbone][失败] 第一次写入失败：%s", session.firstFailReason)
				end
			end
		else
			counts.skipped = counts.skipped + 1
			if item.disabled ~= true and session.firstFailReason == nil then
				session.firstFailReason = string.format("node#%d base=nil", index)
				logger("[physbone][失败] basePose 为空：%s", session.firstFailReason)
			end
		end
	end

	-- 3) 护栏：末节世界坐标飞出去就说明姿态已经坏到不可逆 —— 立刻把这条链清零并停掉。
	-- 为什么必须有这一层：`is_valid` 与行列式检查都在"写出之前"，一旦哪一帧漏过去，
	-- 网格会被拉成一根针，而且**肉眼看见时已经发生**（2026-10-31 用户实拍）。
	-- 这里用"末节离 bind 位置多远"当最终判据，代价是每链每帧一次 world_position。
	if item.bindTip ~= nil and item.bindAnchor ~= nil and not item.disabled
		and (writtenBefore + counts.written) > 0 then
		local okTip, tipPos = pcall(function() return S.Unit.world_position(unit, item.nodes[#item.nodes]) end)
		local okDep, depPos = pcall(function() return S.Unit.world_position(unit, item.anchorNode) end)
		if okTip and tipPos ~= nil and okDep and depPos ~= nil then
			-- ⚠️ 以前写的是 `local tx, ty, tz = pcall(...)`：`tx` 拿到的是**成功布尔**，
			-- 于是 `type(tx)=="number"` 永远为假 —— 这道"防头发拉成针"的护栏
			-- 从写下的第一天起就没执行过一次（2026-10-31 离线复现并修正）。
			local okTip2, tx, ty, tz = pcall(function() return S.Vector3.to_elements(tipPos) end)
			local okDep2, anx, any, anz = pcall(function() return S.Vector3.to_elements(depPos) end)
			if okTip2 and okDep2 and type(tx) == "number" and type(anx) == "number" then
				-- 相对锚点的偏移，角色整体移动被抵消
				local nx, ny, nz = tx - anx, ty - any, tz - anz
				local bx = item.bindTip[1] - item.bindAnchor[1]
				local by = item.bindTip[2] - item.bindAnchor[2]
				local bz = item.bindTip[3] - item.bindAnchor[3]
				local dx, dy, dz = nx - bx, ny - by, nz - bz
				local drift = math.sqrt(dx * dx + dy * dy + dz * dz)
				if drift ~= drift or drift > 1.5 then
					for index = 1, #item.springs do
						item.springs[index].yaw, item.springs[index].pitch = 0, 0
						item.springs[index].yawVelocity, item.springs[index].pitchVelocity = 0, 0
					end
					item.disabled = true
					logger("[physbone][护栏] 相对锚点偏离 %.2f m，这条链已被停用（姿态不可信）", drift)
				end
			end
		end
	end
end

--- 每帧调用。dt 用引擎时间；返回本次实际写入的骨数（便于测成本）。
function M.update(session, dt, maxWrite)
	if session == nil or #session.sessions == 0 then return 0 end
	-- P2：默认走尖端点簧核。`options.solver = "angle"` 可切回旧核，仅用于游戏内 A/B 对照。
	if session.solver ~= "angle" then return M.update_tip(session, dt, maxWrite) end
	-- 生命周期闸（同 update_tip）：旧核也在碰 Unit，一样必须先验活。
	local health = M.session_health(session)
	if health ~= "ok" then
		if not session.deadLogged then
			session.deadLogged = true
			local logger = session.logger or function() end
			logger("[physbone][LIFECYCLE] 会话失效（%s）：停止驱动该 Unit（旧核）", health)
		end
		return 0
	end
	local logger = session.logger or function() end   -- update 里没有 options.logger，必须自己取；否则失败路径那句日志本身会抛错，把真原因一起吞掉
	-- driver 骨同样先于链；帧中不再单独 update_unit（见 update_tip 内 1.1.1 注释），
	-- driver 写入由旧核末尾的 update_unit 冲刷（旧核自身 written>0 才刷——driver-only 帧暂不刷，
	-- 旧核仅 A/B 对照用，可接受）。
	if session.evaluateDrivers ~= false then M.update_drivers(session, dt) end
	-- 进门自检（只打一次）：这里数到的链数与 attach 报的条数对不上，就是 bug 所在。
	if session ~= nil and session.logger ~= nil and not session.entryDiag then
		session.entryDiag = true
		local first = session.sessions and session.sessions[1]
		session.logger("[physbone] update 入口：sessions=%s 首链节数=%s 首节base=%s",
			tostring(session.sessions and #session.sessions or -1),
			tostring(first and first.chain and #first.chain or -1),
			tostring(first and first.basePoses and type(first.basePoses[1])))
	end
	local S = session.S
	local unit = session.unit
	-- 数值稳定性：dt 异常（首帧、卡顿）时夹住，否则弹簧会被一个大步长打飞。
	if dt == nil or dt <= 0 or dt > 0.1 then dt = FIXED_STEP end
	-- 子步数/步长：每帧至少 1 步（固定步长已回退，见 frame_steps）。
	local steps, h = frame_steps(dt)
	-- P0-3：链级计数常驻，pcall 中途抛错时已写成功的根数仍然有效。
	local counts = session.angleCount
	if counts == nil then counts = { written = 0, skipped = 0 }; session.angleCount = counts end

	local written = 0
	for _, item in ipairs(session.sessions) do
		-- 1) 锚点的世界位置 → 二阶差分得到加速度（这是"引擎侧做不到、必须我们算"的那一步）
		local okPos, worldPosition = pcall(function() return S.Unit.world_position(session.unit, item.anchorNode) end)
		local px, py, pz = nil, nil, nil
		if okPos and worldPosition ~= nil then
			pcall(function() px, py, pz = S.Vector3.to_elements(worldPosition) end)
		end

		-- P0-4：加速度缓冲常驻并原地清零。旧实现每链每帧新建 accel/smoothedPosition/
		-- previousPosition/previousVelocity/velocity 至少 5 个表。
		local accel = item.lastAccel
		if accel == nil then accel = { 0, 0, 0 }; item.lastAccel = accel end
		accel[1], accel[2], accel[3] = 0, 0, 0
		if item.skipFrames ~= nil and item.skipFrames > 0 then
			item.skipFrames = item.skipFrames - 1
			px = nil        -- 静默期内不施力，弹簧自己回到 0
		end

		if px ~= nil then
			-- ① 低通：位置先做指数平滑再差分。
			-- 世界坐标本身只有 float32 精度，直接二阶差分会把 1e-3 的抖动放大成几十 m/s²。
			local smooth = item.smoothedPosition
			if smooth == nil then
				smooth = { px, py, pz }
				item.smoothedPosition = smooth
			else
				local alpha = session.positionSmoothing
				smooth[1] = smooth[1] + alpha * (px - smooth[1])
				smooth[2] = smooth[2] + alpha * (py - smooth[2])
				smooth[3] = smooth[3] + alpha * (pz - smooth[3])
			end
			px, py, pz = smooth[1], smooth[2], smooth[3]

			-- ② 跳变检测：一帧内位移超过阈值，说明是"单位被重新定位 / 切 LOD / 换场景"，
			-- 不是角色在做加速运动。这种情况必须当作**不连续**：清空速度、跳过这一帧，
			-- 否则弹簧会被这个假加速度持续打满（实测导致吊坠被折到指向上方并卡死）。
			local prevPos, prevVel = item.previousPosition, item.previousVelocity
			local jumped = false
			if prevPos ~= nil then
				local dx = px - prevPos[1]
				local dy = py - prevPos[2]
				local dz = pz - prevPos[3]
				if math.sqrt(dx * dx + dy * dy + dz * dz) > session.jumpThreshold then
					jumped = true
				end
			end

			if jumped then
				if prevPos == nil then prevPos = { 0, 0, 0 }; item.previousPosition = prevPos end
				prevPos[1], prevPos[2], prevPos[3] = px, py, pz
				if prevVel == nil then prevVel = { 0, 0, 0 }; item.previousVelocity = prevVel end
				prevVel[1], prevVel[2], prevVel[3] = 0, 0, 0
				item.skipFrames = session.jumpCooldown
			elseif prevPos ~= nil then
				if prevVel == nil then prevVel = { 0, 0, 0 }; item.previousVelocity = prevVel end
				local vx = (px - prevPos[1]) / dt
				local vy = (py - prevPos[2]) / dt
				local vz = (pz - prevPos[3]) / dt
				accel[1] = (vx - prevVel[1]) / dt
				accel[2] = (vy - prevVel[2]) / dt
				accel[3] = (vz - prevVel[3]) / dt
				prevVel[1], prevVel[2], prevVel[3] = vx, vy, vz

				-- 钳位是必需的，不是保险丝：世界坐标的 float32 精度有限，
				-- 二阶差分会把 1e-3 级别的位置噪声放大成几十上百的加速度，
				-- 结果弹簧被噪声顶死在角度限位上（实测峰值一路 35.0°）。
				--
				-- 但钳位本身必须防 NaN/inf：`inf * 0` 是 NaN，而 NaN 会顺着
				-- 弹簧 → 四元数 → 节点矩阵一路污染下去，节点塌成一个点、
				-- 网格直接消失，而且**再也不会恢复**（2026-10-31 实测的"挂饰消失"）。
				-- P0-4：finite 已提到模块级（原来每链每帧建一个同名闭包）。
				if not (finite(accel[1]) and finite(accel[2]) and finite(accel[3])) then
					accel[1], accel[2], accel[3] = 0, 0, 0
				else
					local magnitude = math.sqrt(accel[1] ^ 2 + accel[2] ^ 2 + accel[3] ^ 2)
					local limit = session.maxAccel
					if magnitude > limit and magnitude > 0 then
						local scale = limit / magnitude
						accel[1], accel[2], accel[3] = accel[1] * scale, accel[2] * scale, accel[3] * scale
					end
					if magnitude > (item.peakAccel or 0) then item.peakAccel = magnitude end
				end
			end
			if prevPos == nil then prevPos = { 0, 0, 0 }; item.previousPosition = prevPos end
			prevPos[1], prevPos[2], prevPos[3] = px, py, pz
		end

		-- 2) 逐节积分 + 写 local pose（顺序天然是父→子，因为 link 里就是这么排的）。
		-- P0-3：整链只包一层 pcall。旧实现是**每根骨**一个闭包 + 一次 pcall，
		-- 一帧 300+ 骨就是 300+ 次 setjmp 加 300 个短命闭包。
		counts.written, counts.skipped = 0, 0
		local okChain, chainErr = pcall(angle_step_chain, session, S, unit, item, logger,
			h, steps, accel[1], accel[2], accel[3], maxWrite, written, counts)
		written = written + counts.written
		if counts.skipped > 0 then
			session.skippedWrites = (session.skippedWrites or 0) + counts.skipped
		end
		if not okChain then
			item.disabled = true
			if session.firstFailReason == nil then
				session.firstFailReason = "chain error: " .. tostring(chainErr)
				logger("[physbone][失败] 链级异常，已停用该链：%s", session.firstFailReason)
			end
		end
	end

	-- 铁律 3：写完让引擎重算世界变换。
	-- 代价说明：world 为 nil 时**必须不调**——update_unit(nil, unit) 是一次 AV 崩溃，
	-- 而不是能靠 pcall 拦住的 Lua 错误（2026-10-31 实测踩过）。
	if written > 0 and session.world ~= nil then
		pcall(flush_world, S, session.world, unit)
	end
	return written
end

--- 把链上每根骨**写回基准姿态**并清空弹簧。
--- <para>
--- 为什么需要它：调试时经常要"把头发交还给引擎"，比如改完参数想对比原样、
--- 或者要换一条链重新挂。直接停掉 update 会把最后一帧的偏角**冻在**头上，
--- 看起来像头发被掰弯了不会再动（2026-10-31 用户报的第一个现象就是这个形状）。
--- 停用必须显式写回基准姿态，才算真的交还。
--- </para>
function M.release(session)
	if session == nil or session.sessions == nil then return 0 end
	-- A scene graph may be recycled between the last sampled health check
	-- and disable/shutdown. Never restore an original rig on the new handle.
	if session.originalResource then
		if not R8Lifecycle:member(session.unit) or not M.unit_alive(session.S, session.unit)
			or not OriginalRigs.matches_unit(session.S, session.unit, session.originalResource, session.nodeCount) then return 0 end
	end
	local S = session.S
	local unit = session.unit
	-- 生命周期闸：Unit 已经没了的话，"写回基准姿态"就是在写野指针。
	-- 这时唯一正确的动作是**忘掉它**（弹簧数值清零，不碰引擎）。
	if not M.unit_alive(S, unit) then
		for _, item in ipairs(session.sessions) do
            M.reset_linear_state(item.tip)
			for index = 1, #item.springs do
				local spring = item.springs[index]
				spring.yaw, spring.pitch = 0, 0
				spring.yawVelocity, spring.pitchVelocity = 0, 0
			end
		end
		session.dead = "dead"
		return 0
	end
	local restored = 0
	for _, item in ipairs(session.sessions) do
        M.reset_linear_state(item.tip)
		item.lastWritten = nil   -- 交还姿态后脏标记必须失效，否则下次驱动会以为"没变"而不写
		for index = 1, #item.chain do
			local base = item.basePoses[index]
			if base ~= nil then
				pcall(function()
					-- 只用**数字**重建。以前这里优先用 attach 时缓存的 pose 句柄，
					-- 而实测该句柄 0.1 秒后就是 inf —— 那不是"退路"，那是必然写坏。
					local pose = rebuild_pose(S, base)
					if pose ~= nil and pose_sane(S, pose) then
						S.Unit.set_local_pose(unit, item.nodes[index], pose)
						restored = restored + 1
					end
				end)
			end
		end
		for index = 1, #item.springs do
			local spring = item.springs[index]
			spring.yaw, spring.pitch = 0, 0
			spring.yawVelocity, spring.pitchVelocity = 0, 0
		end
	end
	-- driver 骨同样要写回 bind 才算交还（它们与链一样是"我们改过的 local pose"）。
	if session.drivers ~= nil and session.singleRemoteVrdExcluded ~= true then
		for _, row in ipairs(session.drivers) do
			row.lastWritten = nil
			pcall(function()
				local pose = rebuild_pose(S, row.base)
				if pose ~= nil and pose_sane(S, pose) then
					S.Unit.set_local_pose(unit, row.node, pose)
					restored = restored + 1
				end
			end)
		end
	end
	if restored > 0 and session.world ~= nil then
		pcall(function() S.World.update_unit(session.world, unit) end)
	end
	return restored
end

-- ---------------------------------------------------------------------------
-- P2 驱动：尖端点簧核的引擎侧
--
-- 唯一碰引擎的地方。每链每帧只做三件事：读锚点世界位置、读锚点世界旋转、写每节 local pose。
-- 没有加速度差分，也没有任何引擎侧矩阵/四元数乘法 —— 合成全在 Lua 数字域完成。
-- ---------------------------------------------------------------------------
--- 写一个 local pose。**模块级函数**，这样热路径可以用 `pcall(write_pose, ...)`
--- 而不是 `pcall(function() ... end)` —— 后者每根骨每帧都新建一个闭包（315 个/帧 × 375 fps）。
--- <para>
--- 两条路径：
---   快路径（`M._fastWrite`）：四元数在 Lua 里算好，引擎只做 `from_elements` + `set_local_rotation`
---     = **每骨 2 次引擎调用**；
---   矩阵路径（默认/回退）：`Vector3` + `axis_angle` + `Vector3` + `from_quaternion_position` + `set_local_pose`
---     = 每骨 5 次。
--- 无 base_spring 的骨仍只写旋转并保留平移；有该标志时用矩阵路径输出已求解的局部位置。
--- </para>
local function write_pose(S, unit, node, rotation, base, position)
	local qx, qy, qz, qw = M.compose_bind_rotation(rotation, base)
	if M._fastWrite == true and position == nil then
		local q = S.Quaternion.from_elements(qx, qy, qz, qw)
		if q == nil then return false end
		S.Unit.set_local_rotation(unit, node, q)
		return true
	end
	local ax,ay,az,angle=quaternion_axis_angle(qx,qy,qz,qw)
	local q = S.Quaternion.axis_angle(S.Vector3(ax,ay,az), angle)
	if q == nil then return false end
    local px, py, pz = base.px, base.py, base.pz
    if position ~= nil then px, py, pz = position[1], position[2], position[3] end
	local pose = S.Matrix4x4.from_quaternion_position(q, S.Vector3(px, py, pz))
	if pose == nil then return false end
	S.Unit.set_local_pose(unit, node, pose)
	return true
end

--- 快路径的**写入语义**校验（只在拿到真实节点后做一次，非破坏性）。
--- <para>
--- 前面的 `probe_fast_write` 只验证了 `from_elements` 的参数顺序；它**没有**验证
--- `Unit.set_local_rotation(unit, node, quat)` 到底做了什么。这里补上：
--- 读出某根骨当前的 local_pose 和 local_rotation，把**同一个**旋转写回去，再读 local_pose 比对
--- —— 12 个元素必须逐位不变（尤其是 10/11/12 三个平移）。
--- </para>
--- 为什么要查平移：如果 `set_local_rotation` 会把平移清零（或签名不同），骨头会塌到原点，
--- 蒙皮矩阵退化 → 法线/包围体出 NaN → 引擎的剔除或空间划分可能**死循环**（实测挂起）。
--- 不通过就永久回退到矩阵路径（每骨 5 次调用，但那是被长期验证过的）。
function M.verify_fast_write(S, unit, node, logger)
	if M._fastWrite ~= true or M._fastWriteVerified then return M._fastWrite end
	M._fastWriteVerified = true
	logger = logger or function() end
	local ok, good = pcall(function()
		if node == nil then return false end
		local beforePose = S.Unit.local_pose(unit, node)
		if beforePose == nil then return false end
		local before = { S.Matrix4x4.to_elements(beforePose) }
		if #before < 12 then return false end
		local q = S.Unit.local_rotation(unit, node)
		if q == nil then return false end
		local qx, qy, qz, qw = S.Quaternion.to_elements(q)
		if type(qx) ~= "number" or type(qw) ~= "number" then return false end
		local same = S.Quaternion.from_elements(qx, qy, qz, qw)
		if same == nil then return false end
		S.Unit.set_local_rotation(unit, node, same)
		local afterPose = S.Unit.local_pose(unit, node)
		if afterPose == nil then return false end
		local after = { S.Matrix4x4.to_elements(afterPose) }
		if #after < 12 then return false end
		for index = 1, 12 do
			local a, b = before[index], after[index]
			if type(a) ~= "number" or type(b) ~= "number" then return false end
			if a ~= a or b ~= b then return false end
			if math.abs(a - b) > 1e-4 then return false end
		end
		return true
	end)
	if ok and good == true then
		logger("[physbone] 快路径写入校验通过：set_local_rotation 保留平移、旋转原样写回")
		return true
	end
	M._fastWrite = false
	logger("[physbone] ⚠️ 快路径写入校验未通过（%s）⇒ 永久回退到矩阵路径（每骨 5 次调用）",
		tostring(ok and good or good))
	return false
end

--- 快路径自检（每个引擎命名空间只跑一次，结果缓存在 `M._fastWrite`）。
--- <para>
--- 为什么要自检：`Quaternion.from_elements` 存在，但**参数顺序从未验证**（E0 只确认了它存在）。
--- 用错的顺序不会崩，只会得到错误旋转 —— 那是最难查的一类问题。
--- 做法：用已经验证过的 `axis_angle` 造一个参考四元数，读出它的 4 个分量，
--- 再用 `from_elements` 按同样的 4 个数造一个，比较两者。一致 ⇒ 顺序就是 `to_elements` 的顺序。
--- </para>
--- 任一步不满足就返回 false，热路径继续走已验证的矩阵路径（不会更差）。
function M.probe_fast_write(S, logger)
	if M._fastWrite ~= nil then return M._fastWrite end
	M._fastWrite = false
	logger = logger or function() end
	if type(rawget(S.Unit, "set_local_rotation")) ~= "function" then
		logger("[physbone] 快路径不可用：没有 Unit.set_local_rotation ⇒ 用矩阵路径")
		return false
	end
	if type(rawget(S.Quaternion, "from_elements")) ~= "function"
		or type(rawget(S.Quaternion, "axis_angle")) ~= "function"
		or type(rawget(S.Quaternion, "to_elements")) ~= "function" then
		logger("[physbone] 快路径不可用：四元数构造/读取缺函数 ⇒ 用矩阵路径")
		return false
	end
	local ok, same = pcall(function()
		-- (1,2,3) 归一化后的轴 + 0.7 rad：三个分量都非零，顺序错了必然对不上。
		local axis = S.Vector3(0.2672612, 0.5345225, 0.8017837)
		local reference = S.Quaternion.axis_angle(axis, 0.7)
		if reference == nil then return false end
		local x, y, z, w = S.Quaternion.to_elements(reference)
		if type(x) ~= "number" or type(w) ~= "number" then return false end
		local copy = S.Quaternion.from_elements(x, y, z, w)
		if copy == nil then return false end
		local cx, cy, cz, cw = S.Quaternion.to_elements(copy)
		local function close(a, b) return type(a) == "number" and math.abs(a - b) < 1e-4 end
		return close(x, cx) and close(y, cy) and close(z, cz) and close(w, cw)
	end)
	if ok and same == true then
		M._fastWrite = true
		logger("[physbone] 快路径已启用：每骨 2 次引擎调用（from_elements + set_local_rotation）")
	else
		logger("[physbone] 快路径自检未通过（%s）⇒ 继续用矩阵路径（每骨 5 次调用）",
			tostring(ok and same or same))
	end
	return M._fastWrite
end

--- 调试版：额外做 `is_valid` + `pose_sane` 回读校验。**只在 debugPoseCheck 打开时用**。
local function write_pose_checked(S, unit, node, rotation, base, position)
	local ax,ay,az,angle=quaternion_axis_angle(M.compose_bind_rotation(rotation, base))
	local q = S.Quaternion.axis_angle(S.Vector3(ax,ay,az), angle)
	if q == nil then return false end
    local px, py, pz = base.px, base.py, base.pz
    if position ~= nil then px, py, pz = position[1], position[2], position[3] end
	local pose = S.Matrix4x4.from_quaternion_position(q, S.Vector3(px, py, pz))
	if pose == nil then return false end
	if not S.Matrix4x4.is_valid(pose) then return false end
	if not pose_sane(S, pose) then return false end
	S.Unit.set_local_pose(unit, node, pose)
	return true
end

--- 纯 Lua 的**输入**自检，替代热路径上的 `is_valid` + `pose_sane` 回读。
--- <para>
--- 原来每根骨写完再回读 12 个数验一遍（`Matrix4x4.is_valid` + `Matrix4x4.to_elements`），
--- 那是 2 次引擎调用/骨/帧。而坏矩阵只可能来自坏的**输入**（轴未归一化、角度 NaN、位置发疯），
--- 所以在这里把输入验掉就够了，等价但零引擎调用。
--- 真正的回读校验保留在 `write_pose_checked`，`debugPoseCheck` 打开时使用。
--- </para>
local function rotation_sane(rotation, base, position)
	local angle = rotation[4]
	if angle ~= angle or angle < 0 or angle > 6.2832 then return false end
	local ax, ay, az = rotation[1], rotation[2], rotation[3]
	if ax ~= ax or ay ~= ay or az ~= az then return false end
	local norm = ax * ax + ay * ay + az * az
	if norm < 0.5 or norm > 1.5 then return false end       -- 轴必须接近单位长度
	local px, py, pz = base.px, base.py, base.pz
    if position ~= nil then px, py, pz = position[1], position[2], position[3] end
	if px ~= px or py ~= py or pz ~= pz then return false end
	if math.abs(px) > 1e4 or math.abs(py) > 1e4 or math.abs(pz) > 1e4 then return false end
	return true
end

--- 写 driver 骨的 local rotation。与 write_pose 的差别：driver 的 quatinterp 给的是
--- **绝对** local rotation（相对父级的完整姿态），不是"bind × 增量"——所以不走
--- compose_bind_rotation，直接写四元数本身。平移两条路径都保留（铁律 2）。
local function write_driver_pose(S, unit, node, qx, qy, qz, qw, base, live)
    if R8Lifecycle.matrixUnits[unit]then
        -- R20: update_drivers proves membership/liveness once per pass and passes it in;
        -- a per-write Unit.alive cost one engine call per driver bone per frame.
        if live == nil then live = R8Lifecycle:member(unit) and M.unit_alive(S, unit) end
        if not live then return false end
        local q=S.Quaternion.from_elements(qx,qy,qz,qw)
        local pose=S.Matrix4x4.from_quaternion_position(q,S.Vector3(base.px,base.py,base.pz))
        S.Unit.set_local_pose(unit,node,pose);return true
    end

	if M._fastWrite == true then
		local q = S.Quaternion.from_elements(qx, qy, qz, qw)
		if q == nil then return false end
		S.Unit.set_local_rotation(unit, node, q)
		return true
	end
	local ax, ay, az, angle = quaternion_axis_angle(qx, qy, qz, qw)
	local q = S.Quaternion.axis_angle(S.Vector3(ax, ay, az), angle)
	if q == nil then return false end
	local pose = S.Matrix4x4.from_quaternion_position(q, S.Vector3(base.px, base.py, base.pz))
	if pose == nil then return false end
	S.Unit.set_local_pose(unit, node, pose)
	return true
end

--- P0-1：driver 输入版本门。
--- <para>
--- IAS 的 `sample()` 在**算之前**逐位比较 7 个 float，全等就返回上一帧 pose；
--- 本工程原来只在写入口比 `dot > 0.99999`，数学照跑。这里补上"算之前"那一层：
--- driver 骨的输出是 (parentQ, controlQ) 的纯函数，两个源四元数逐位不变 ⇒ 输出必然不变。
--- 读是省不掉的（要省读得先做"会话级全静早退"），省的是 qconj/qmul/quatinterp/
--- 球面过渡/归一化这一整段。
--- </para>
--- <para>
--- v3 有 540°/s 限速 + 指数过渡，输入没变但滤波尚未收敛时跳帧会把过渡冻在半路，
--- 所以只有"上一次已经收敛"（`row.smoothSettled`）的行才允许跳过。
--- `row.r8Observe` 要为观测层写 `r8Delta`，同样不跳。
--- </para>
local function driver_input_same(row, px, py, pz, pw, cx, cy, cz, cw, version)
	if row.inQReady ~= true then return false end
	local inQ = row.inQ
	if inQ[1] ~= px or inQ[2] ~= py or inQ[3] ~= pz or inQ[4] ~= pw
		or inQ[5] ~= cx or inQ[6] ~= cy or inQ[7] ~= cz or inQ[8] ~= cw then
		return false
	end
	if version >= 3 and row.smoothSettled ~= true then return false end
	if row.r8Observe then return false end
	return true
end

local function driver_remember_input(row, px, py, pz, pw, cx, cy, cz, cw)
	if px == nil or cx == nil then
		row.inQReady = false   -- 读失败时不缓存，下一帧必须重算
		return
	end
	local inQ = row.inQ
	if inQ == nil then inQ = { 0, 0, 0, 0, 0, 0, 0, 0 }; row.inQ = inQ end
	inQ[1], inQ[2], inQ[3], inQ[4] = px, py, pz, pw
	inQ[5], inQ[6], inQ[7], inQ[8] = cx, cy, cz, cw
	row.inQReady = true
end

--- 单根 driver 骨的求解 + 写入体。
--- <para>
--- P0-1 的版本门要"在算之前"返回，而 Lua 5.1 没有 `goto`；把这段提成模块级函数
--- 既能提前 return，又避免热路径上出现每骨一个闭包。返回值：1 = 写成功，0 = 没写。
--- </para>
local function driver_step_row(session, S, unit, row, px, py, pz, pw, cx, cy, cz, cw,
	version, live, dt)
	local qx, qy, qz, qw
	if px ~= nil and cx ~= nil then
		local ax, ay, az, aw = qconj(px, py, pz, pw)
		local cqx, cqy, cqz, cqw = qmul(ax, ay, az, aw, cx, cy, cz, cw)
		if version >= 2 then
			-- Only scoped test06 uses shipped canonical bind; legacy v2 still lazily captures its first control pose.
			if row.controlQ0 == nil then row.controlQ0 = { cqx, cqy, cqz, cqw } end
			local b = version >= 3 and row.controlBindQ or row.controlQ0
			local dx, dy, dz, dw = qmul(cqx, cqy, cqz, cqw, qconj(b[1], b[2], b[3], b[4]))
			if row.r8Observe then row.r8Delta = { dx, dy, dz, dw } end
			qx, qy, qz, qw = M.quatinterp({ dx, dy, dz, dw }, row)
		else
			qx, qy, qz, qw = M.quatinterp({ cqx, cqy, cqz, cqw }, row)
		end
	end
	if qx == nil then
		-- 控制骨读不到（瞬时失效）或无规则覆盖：v2 保留旧的不写入行为；
		-- v1 写回 bind（旧行为）。都不做增量累积（铁律 1）。
		if version >= 3 then
			-- No match returns to zero delta, never leave the last driven rotation latched.
			qx, qy, qz, qw = 0, 0, 0, 1
		elseif version < 2 then
			local bind = row.base.bindQ
			qx, qy, qz, qw = bind[1], bind[2], bind[3], bind[4]
		end
	end
	if qx == nil then return 0 end
	-- v2：bind 相对增量 → 绝对 = δ′ · bindQ；v1：qx..qw 已是绝对值。
	if version >= 2 then
		local bind = row.base.bindQ
		qx, qy, qz, qw = qmul(qx, qy, qz, qw, bind[1], bind[2], bind[3], bind[4])
	end
	-- 输入自检：四元数必须有限且接近单位长度，坏输入绝不写（同链的 rotation_sane 口径）。
	local norm = math.sqrt(qx * qx + qy * qy + qz * qz + qw * qw)
	if qx ~= qx or norm < 0.5 or norm > 1.5 then
		session.skippedWrites = (session.skippedWrites or 0) + 1
		if session.firstFailReason == nil then
			session.firstFailReason = string.format("driver %s 输入自检未通过", tostring(row.name))
		end
		return 0
	end
	-- v3 only: frame-rate independent transition and a 540 deg/s safety slew.
	-- The filter state advances even when tiny writes are deduplicated.
	if version >= 3 then
		local h = dt or 1/60
		if h ~= h or h <= 0 then h = 1/60 end
		h = math.min(h,0.25)
		local previousQ = row.smoothedQ or row.base.bindQ
		local dot = previousQ[1]*qx+previousQ[2]*qy+previousQ[3]*qz+previousQ[4]*qw
		if dot < 0 then qx,qy,qz,qw=-qx,-qy,-qz,-qw;dot=-dot end
		dot=math.min(1,dot)
		local halfAngle=math.acos(dot)
		local t=1-math.exp(-24*h)
		if halfAngle>1e-8 then t=math.min(t,(3*math.pi*h)/(2*halfAngle)) end
		local a,b=1-t,t
		if halfAngle>1e-6 then
			local sn=math.sin(halfAngle)
			a=math.sin((1-t)*halfAngle)/sn;b=math.sin(t*halfAngle)/sn
		end
		qx,qy,qz,qw=a*previousQ[1]+b*qx,a*previousQ[2]+b*qy,a*previousQ[3]+b*qz,a*previousQ[4]+b*qw
		local n=math.sqrt(qx*qx+qy*qy+qz*qz+qw*qw)
		qx,qy,qz,qw=qx/n,qy/n,qz/n,qw/n
		row.smoothedQ={qx,qy,qz,qw}
		-- P0-1：只有过渡真的走完才允许下一帧按"输入未变"跳过。
		-- 阈值取 1e-5 rad（0.0006°）：远低于写入去重门限（v3 为 dot>0.9999999 ≈ 9e-4 rad），
		-- 因此跳过期间"本来也不会写"，写序列与不跳完全相同（差分测试逐帧比对过）。
		row.smoothSettled = halfAngle <= 1e-5
	else
		row.smoothSettled = true
	end
	local previous = row.lastWritten
	local same = false
	if previous ~= nil then
		local dot = previous[1] * qx + previous[2] * qy + previous[3] * qz + previous[4] * qw
		if dot < 0 then dot = -dot end
		same = dot > (version >= 3 and 0.9999999 or 0.99999)
	end
	if same then return 0 end
	local okWrite, didWrite = pcall(write_driver_pose, S, unit, row.node, qx, qy, qz, qw, row.base, live)
	if okWrite and didWrite == true then
		if previous == nil then previous = {}; row.lastWritten = previous end
		previous[1], previous[2], previous[3], previous[4] = qx, qy, qz, qw
		return 1
	end
	session.skippedWrites = (session.skippedWrites or 0) + 1
	if session.firstFailReason == nil then
		session.firstFailReason = string.format("driver %s 写入失败 %s",
			tostring(row.name), tostring(didWrite))
	end
	return 0
end

--- VRD QuatInterp driver 骨的每帧求解 + 写入。
--- <para>
--- 控制骨世界旋转转到 driver 骨父级空间 → 触发规则半球对齐加权 → 写入。**按 rig 版本分流**：
---   · v2（烘焙值）：先算物理增量 <c>D = controlQ(t) · controlQ(bind)⁻¹</c>（bind 姿态差
---     被 D 的定义吸收，两套骨架 rest 姿态不同也不影响），权重对 D 匹配烘焙触发区，
---     写入 = blend(δ′) · bindQ——bind 增量语义，合成节点（bindQ=I）与 Source 段节点
---     （bindQ=原始局部 bind）统一。无规则覆盖 → 保留既有不写入策略（可能保留上次输出；本轮不改回位策略）。
---   · v1（旧容器）：controlQ 直接对原始触发区匹配，写入 blend(绝对 rotation)，
---     无覆盖回写 bind——v11 既有行为，一个字节都不变。
--- </para>
--- <para>
--- ⚠️ 调用方（update_tip / update）必须保证：本函数在**弹簧链之前**执行——裙摆链的
--- 锚点就是 driver 骨（BL1 / skirt_*_helper 这类）。1.1.1 起不再帧中 update_unit，
--- 链读到的是上一帧 driver 姿态（由帧末统一冲刷，1 帧滞后弹簧可平滑）。
--- </para>
--- <returns>本次实际写入的 driver 骨数</returns>
function M.update_drivers(session, dt)
    if session == nil or session.vrdPolicyBlocked == true or session.singleRemoteVrdExcluded == true then return 0 end
	local drivers = session.drivers
	if drivers == nil or #drivers == 0 then return 0 end
	local S = session.S
	local unit = session.unit
	local version = (session.rig ~= nil and session.rig.drivers ~= nil)
		and session.rig.drivers.version or 1
	local gate = session.driverInputGate ~= false
	local written, skippedInput = 0, 0
	-- R20: one liveness/membership proof per pass (matrix-path units only).
	local live
	if R8Lifecycle.matrixUnits[unit] then live = (R8Lifecycle:member(unit) and M.unit_alive(S, unit)) or false end
	for index = 1, #drivers do
		local row = drivers[index]
		-- 两次读取照旧：省的是数学，不是读（见 driver_input_same 的说明）。
		local px, py, pz, pw = read_quat4(S, unit, row.parentNode)
		local cx, cy, cz, cw = read_quat4(S, unit, row.controlNode)
		-- P0-1：逐位相同的输入 ⇒ 输出必然相同，整段求解跳过。
		if gate and driver_input_same(row, px, py, pz, pw, cx, cy, cz, cw, version) then
			skippedInput = skippedInput + 1
		else
			driver_remember_input(row, px, py, pz, pw, cx, cy, cz, cw)
			written = written + driver_step_row(session, S, unit, row,
				px, py, pz, pw, cx, cy, cz, cw, version, live, dt)
		end
	end
	if written > 0 then session.driverWrites = (session.driverWrites or 0) + written end
	if skippedInput > 0 then session.driverInputSkips = (session.driverInputSkips or 0) + skippedInput end
	return written
end

-- R28.2: skip a small angular-only output change, never a solver step.
-- For unit axes u,v and angles a,b >= 0, 4||qa-qb||^2 <=
-- (a-b)^2 + 2*a*b*(1-u.v), by sin(x) <= x. Compare this bound to
-- (4*sin(maxAngle/4))^2; the actual relative rotation is at most maxAngle.
-- Normalize the axis dot just as q_axis_angle does for the actual setter.
local R28_WRITE_BUDGET2 = (4 * math.sin(0.003 / 4)) ^ 2
local function r28_small_write_delta(prev, rotation, delta2, axisDot, budget2)
	local a, b = prev[4], rotation[4]
	if a == 0 or b == 0 then return delta2 <= budget2 end
	local ax, ay, az = prev[1], prev[2], prev[3]
	local bx, by, bz = rotation[1], rotation[2], rotation[3]
	local normA = ax * ax + ay * ay + az * az
	local normB = bx * bx + by * by + bz * bz
	local dot = math.min(1, axisDot / math.sqrt(normA * normB))
	return delta2 + 2 * a * b * (1 - dot) <= budget2
end

--- P0-3：单链的求解 + 写入体（模块级 ⇒ 零闭包、零 UpVal）。
--- <para>
--- 原生优先 v22 原来是**每根骨**一个 `pcall`；R28 第一版把整链提成了 `M.update_tip`
--- 内部的闭包，结果每帧照样新建一个闭包和十几个 UpVal（PUC Lua 5.1 会把被捕获的局部
--- 变量提升成 UpVal 对象），实机 GC 反而比原来更频繁 —— 这就是"优化没效果"的来源。
--- 现在彻底提到模块级：依赖全部显式传参，计数走常驻的 `counts` 表，热路径零分配。
--- 每链仍然只包一层 `pcall`；链中途抛错时，已写成功的根数留在 `counts.written` 里。
--- </para>
local function tip_step_chain(session, S, unit, item, tip, logger, steps, h,
	apx, apy, apz, qx, qy, qz, qw, lastQ, maxWrite, counts,
	epsilon, writeEpsilonNeg, positionEpsilon2, jumpEps2, stepTip, localRotations)
	item.staticFrames = 0
	tip.maxSpeed2 = 0
	if lastQ == nil then lastQ = {}; item.lastAnchorQ = lastQ end
	lastQ[1], lastQ[2], lastQ[3] = apx, apy, apz
	lastQ[4], lastQ[5], lastQ[6], lastQ[7] = qx, qy, qz, qw
	-- 位置跳变（换装 / 切 LOD / 瞬移）：让尖端直接对齐目标，比"静默 N 帧"恢复得快
	local jumped = false
	if item.lastAnchor ~= nil then
		local dx = apx - item.lastAnchor[1]
		local dy = apy - item.lastAnchor[2]
		local dz = apz - item.lastAnchor[3]
		jumped = (dx * dx + dy * dy + dz * dz) > jumpEps2
	end
	local tips = tip.tips
	if jumped then
		M.reset_linear_state(tip)
		for index = 1, #tips do tips[index].ready = false end
		item.lastWritten = nil   -- 跳变后必须整条重写（否则脏标记会让我们以为"没变"）
		item.jumps = (item.jumps or 0) + 1
		if item.jumps <= 3 then
			logger("[physbone][RESYNC] 锚点跳变，%d 个尖端已对齐目标（第 %d 次）",
				#tips, item.jumps)
		end
	end
	local lastAnchor = item.lastAnchor
	if lastAnchor == nil then lastAnchor = {}; item.lastAnchor = lastAnchor end
	lastAnchor[1], lastAnchor[2], lastAnchor[3] = apx, apy, apz

	for _ = 1, steps do stepTip(tip, h, apx, apy, apz, qx, qy, qz, qw) end
	local rotations = localRotations(tip, qx, qy, qz, qw)
	item.lastRotations = rotations   -- 给观测层读（探针按它打"各节转角"）

	local writePose = session.debugPoseCheck and write_pose_checked or write_pose
	local maxAngle = 0
	local lastWritten = item.lastWritten
	if lastWritten == nil then lastWritten = {}; item.lastWritten = lastWritten end
	local basePoses, nodeIds = item.basePoses, item.nodes
	local boneCount = #tip.bones
	local perWrite = counts.perWrite
	local angularBudget2 = not tip.hasLinearDofs and counts.angularBudget2
	local written, skippedSame, calls = counts.written, counts.skippedSame, counts.calls
	for index = 1, boneCount do
		if maxWrite and written >= maxWrite then break end
		local base = basePoses[index]
		local rotation = rotations[index]
		local position = tip.localPositions and tip.localPositions[index]
		if base ~= nil and rotation ~= nil then
			if rotation[4] > maxAngle then maxAngle = rotation[4] end
			if rotation_sane(rotation, base, position) then
				-- 和上次写进去的值比：几乎没变就跳过（引擎里那一份还在）。
				-- 用两次比较代替 math.abs（省一次标准库 C 调用）。
				local prev = lastWritten[index]
				local same = false
				if prev ~= nil then
					local d = prev[4] - rotation[4]
					local angleSame = d >= writeEpsilonNeg and d <= epsilon
					local delta2 = angularBudget2 and position == nil and d * d
					local extra = delta2 and delta2 <= angularBudget2
					if angleSame or extra then
						local axisDot = prev[1] * rotation[1] + prev[2] * rotation[2] + prev[3] * rotation[3]
						same = (angleSame and axisDot > 0.99999)
							or (extra and r28_small_write_delta(prev, rotation, delta2, axisDot, angularBudget2))
					end
				end
				if same and position ~= nil then
					if prev[5] == nil then same = false
					else
						local dx, dy, dz = prev[5] - position[1], prev[6] - position[2], prev[7] - position[3]
						same = dx * dx + dy * dy + dz * dz <= positionEpsilon2
					end
				end
				if same then
					skippedSame = skippedSame + 1
				else
					-- P0-3：这里**不再逐骨 pcall**。整链由外层一个 pcall 包住；
					-- 逐骨 setjmp 对越界写入那种原生 AV 本来就拦不住，抛错 ⇒ 整链停用。
					local didWrite = writePose(S, unit, nodeIds[index], rotation, base, position)
					if didWrite == true then
						written = written + 1
						calls = calls + ((position ~= nil and 5) or perWrite)
						if prev == nil then prev = {}; lastWritten[index] = prev end
						prev[1], prev[2], prev[3], prev[4] =
							rotation[1], rotation[2], rotation[3], rotation[4]
						if position ~= nil then prev[5], prev[6], prev[7] = position[1], position[2], position[3] end
					else
						session.skippedWrites = (session.skippedWrites or 0) + 1
						if session.firstFailReason == nil then
							session.firstFailReason = string.format("tip node#%d %s", index, tostring(didWrite))
							logger("[physbone][失败] 尖端核写入失败：%s", session.firstFailReason)
						end
					end
				end
			else
				-- 输入自检没过：绝不写，也不静默（坏输入只可能是上游算错）
				session.skippedWrites = (session.skippedWrites or 0) + 1
				if session.firstFailReason == nil then
					session.firstFailReason = string.format("tip node#%d 输入自检未通过", index)
					logger("[physbone][失败] 尖端核输入异常：%s（angle=%.3f）",
						session.firstFailReason, rotation[4])
				end
			end
		end
	end
	counts.written, counts.skippedSame, counts.calls = written, skippedSame, calls

	-- G4 活度：连"数值全合法、写入全成功、但一直不动"的钢板状态也要能报出来。
	-- 这是旧三道闸（写前 / 写后 / 零写入）全都抓不到的一类失败。
	local angleDeg = maxAngle * 180 / math.pi
	if angleDeg > (item.maxAngleDeg or 0) then item.maxAngleDeg = angleDeg end
	item.frames = (item.frames or 0) + 1
	local linearMoving = (tip.maxBaseOffset or 0) > 0.00005
	if not linearMoving and tip.hasFreeLength then
		for index = 1, #tip.tips do
			local span = tip.tips[index].span
			if span ~= nil and math.abs(span - tip.bones[index].gains.L) > 0.00005 then linearMoving = true break end
		end
	end
	if angleDeg > 0.5 or linearMoving then item.lastMoveFrame = item.frames end
	if (item.frames - (item.lastMoveFrame or 0)) > 600 and not item.frozenLogged then
		item.frozenLogged = true
		logger("[physbone][G4] 连续 600 帧最大偏角只有 %.2f° ⇒ 求解器活着但冻结（查输入为 0 / 增益映射）",
			angleDeg)
	end
end

function M.update_tip(session, dt, maxWrite)
	if session == nil or #session.sessions == 0 then return 0 end
	-- ⚠️ 生命周期闸必须在**任何**引擎调用之前（K1/K2）。这条一旦跳过，
	-- 军械库/空投仓换甲时就是对已销毁 Unit 调 world_position/set_local_pose ⇒ 原生 AV。
	local health = M.session_health(session, M.frame)
	if health ~= "ok" then
		if not session.deadLogged then
			session.deadLogged = true
			local logger = session.logger or function() end
			logger("[physbone][LIFECYCLE] 会话失效（%s）：停止驱动该 Unit（%d 条链）",
				health, #session.sessions)
		end
		return 0
	end
	local logger = session.logger or function() end
	local S = session.S
	local unit = session.unit
	-- dt：Valve 自己夹 [0.001, 0.0333]；半隐式积分的稳定域是 k·h² + 2c·h < 4，
	-- 所以大 dt 必须拆子步，不能硬塞（旧核只把 >0.1 的换成 1/60，等于掩盖问题）。
	if dt == nil or dt <= 0 or dt > 0.25 then dt = 1 / 60 end
	if dt < 0.001 then dt = 0.001 end
	-- 子步数/步长：每帧至少 1 步（固定步长已回退，见 frame_steps）。
	local steps, h = frame_steps(dt)

	local writePose = session.debugPoseCheck and write_pose_checked or write_pose
	-- "姿态没变就别写"的阈值（弧度）。**这是性能上最划算的一个旋钮**：
	-- 每次写入要 2 次引擎调用（`Quaternion.from_elements` + `set_local_rotation`），
	-- 而实机实测 ~1000 次引擎调用 ≈ 2.8 ms（341~418 条链）。把几乎没变的姿态跳过，
	-- 直接按比例省引擎调用。
	--
	-- 取值依据：0.0015 rad ≈ 0.086°。对一根 10 cm 的骨，是 0.15 mm 的末端位移 ——
	-- 肉眼与动画分辨率都吃不出差别。旧值 0.0004（0.023°）过于保守：慢速摆动时
	-- 绝大多数骨每帧都在"刚刚超一点点"，于是每帧照写。
	local epsilon = session.writeEpsilon or 0.0015
	-- ── 按"离相机多远"加权 ─────────────────────────────────────────────
	-- 判据是 `|Δθ| > 阈值`，所以**放大阈值 = 要求更大的变化才值得写**：
	--   · 自己的护甲（order=1）权重 1.0 ⇒ 阈值 0.086°，一分不省、观感不变；
	--   · 队友/远处的护甲权重递减 ⇒ 阈值放大 2~3 倍 ⇒ 只有明显动了才写。
	--
	-- 距离按**套护甲**算，不按每根骨算：运行时本来就按相机距离给玩家排过序，
	-- `ownerOrder` 就是它（按套算，距离信息免费）。
	local order = session.ownerOrder or 1
	local weight = 1.0
	if order == 2 then
		weight = 0.55
	elseif order == 3 then
		weight = 0.40
	elseif order >= 4 then
		weight = 0.30
	end
	if session.remoteWriteWeight ~= nil and order > 1 then
		weight = session.remoteWriteWeight
	end
	epsilon = epsilon / weight
    local positionEpsilon = (session.positionWriteEpsilon or 0.00005) / weight
    local positionEpsilon2 = positionEpsilon * positionEpsilon
	-- 保险：每 refreshEvery 帧无条件全量写一次。
	-- 脏标记假设"我们上次写的姿态引擎会保留"——这条实测成立，但万一某条路径把节点重置了
	-- （切 LOD / 引擎重算 bind），没有这次全量刷新就会永久停在错的位置上。
	session.refreshCounter = (session.refreshCounter or 0) + 1
	if session.refreshCounter >= (session.refreshEvery or 240) then
		session.refreshCounter = 0
		for _, item in ipairs(session.sessions) do item.lastWritten = nil end
	end

	-- ★ VRD driver 骨先于弹簧链：裙摆链的锚点就是 driver 骨（BL1 / skirt_*_helper），
	-- 链的锚点世界姿态必须读到**这一帧**的 driver 结果。
	-- ⚠️ 2026-11-07（compat 1.1.1）：帧中的 World.update_unit 已撤销——
	-- 它强制整 Unit 世界矩阵重算，实测疑似引发 Source 段姿态双重求值（头发锚点逐帧振荡，
	-- 表现为"一抖一抖"）。driver 写入改由帧末的**同一次** update_unit 统一冲刷；
	-- 代价是裙链锚点读到的是上一帧的 driver 姿态（1 帧滞后，弹簧天然平滑，不可感知）。
	local driverWritten = (session.evaluateDrivers == false) and 0 or M.update_drivers(session, dt)
	session.driverWrittenFrame = driverWritten

	-- ★ 锚点读数**按节点缓存**：一条护甲的 15 条头发链往往都挂同一个 head 节点，
	-- 原来每条链都读一遍 world_position + world_rotation（2 次引擎调用），15 条就是 30 次。
	-- 现在每个**不同的**锚点节点每帧只读一次。
	--
	-- 缓存记录**常驻**、用"帧序号"标记有效，不再每帧 pairs 清空 + 重建 table：
	-- 那会每秒产生上万个短命 table（PUC Lua 5.1 是标记清扫，这些都会进 GC）。
	-- 记录布局：[1..3]=位置 [4..7]=四元数 [8]=最后采样的帧序号
	session.anchorEpoch = (session.anchorEpoch or 0) + 1
	local epoch = session.anchorEpoch
	local anchors = session.anchorCache
	if anchors == nil then anchors = {}; session.anchorCache = anchors end

	local items = session.sessions
	local itemCount = #items
	-- 运动门限：锚点**自上次真正求解以来**移动/转动小于这个量，且尖端已静止 ⇒ 整条链跳过。
	-- ⚠️ 和"逐位相等"的区别：人台/待机角色会有极小的动画抖动，逐位相等抓不到，
	-- 于是它们每帧都在跑完整求解（实测 20 个 unit 里一大半是这种）。用容差才能真正省下来。
	-- 因为比较的是"上次求解时"的锚点，缓慢持续移动会累积超过门限、自然触发一次求解，不会漏。
	local motionEps2 = session.motionEpsilon or 0.001
	motionEps2 = motionEps2 * motionEps2
	local motionDot = session.motionCosAngle or 0.99999887   -- cos(0.0015 rad) ≈ 0.086°
	local staticLimit = session.staticSkipLimit or 120
	local jumpThreshold = session.jumpThreshold or 0.25
	local jumpEps2 = jumpThreshold * jumpThreshold
	local writeEpsilonNeg = -epsilon
	-- 局部化热点引用：PUC Lua 5.1 不会自动消掉重复的 table 链式查找。
	local stepTip, localRotations = M.step_tip, M.local_rotations

	local written, skippedSame = 0, 0
	-- 本帧**引擎调用次数**（估算但可核对）：
	--   每个不同锚点 = world_position + Vector3.to_elements + world_rotation + Quaternion.to_elements = 4
	--   每根写成功的骨 = from_elements + set_local_rotation（快路径 2）或矩阵路径 5
	--   外加 1 次 Unit.alive + 最多 1 次 World.update_unit
	-- 为什么不用计时：`Application.time_since_launch` 每帧只更新一次，块内首尾差值恒为 0；
	-- `os.clock()` 又会把引擎其它线程的占用算进来（实测同工作量 1.58 ms vs 5.21 ms）。
	-- 调用次数是唯一不会被环境噪声污染的口径。
	local calls = 1 + (session.healthCalls or 0)   -- R20: 健康检查的引擎调用也算进来
	local perWrite = (M._fastWrite == true) and 2 or 5
	-- P0-3：链级计数常驻（每 session 一个），热路径上不分配任何新表。
	local tipCount = session.tipCount
	if tipCount == nil then
		tipCount = { written = 0, skippedSame = 0, calls = 0, perWrite = 2 }
		session.tipCount = tipCount
	end
	tipCount.perWrite = perWrite
	-- NativeFirst angular-only fast writes with the default tolerance. Explicit
	-- tuning, debug/matrix writes, and budgeted calls retain R28.1 behavior.
	tipCount.angularBudget2 = session.nativeFirst and M._fastWrite == true
		and not session.debugPoseCheck and session.writeEpsilon == nil and maxWrite == nil
		and R28_WRITE_BUDGET2 or nil

	for si = 1, itemCount do
		local item = items[si]
		local tip = item.tip
		if not item.disabled and tip ~= nil then
			local anchorNode = item.anchorNode
			local cached = anchors[anchorNode]
			if cached == nil then
				cached = { 0, 0, 0, 0, 0, 0, 1, 0 }
				anchors[anchorNode] = cached
			end
			if cached[8] ~= epoch then
				local apx, apy, apz = read_vec3(S, S.Unit.world_position(unit, anchorNode))
				local qx, qy, qz, qw = read_quat4(S, unit, anchorNode)
				if apx ~= nil and qx ~= nil then
					cached[1], cached[2], cached[3] = apx, apy, apz
					cached[4], cached[5], cached[6], cached[7] = qx, qy, qz, qw
					cached[8] = epoch
					calls = calls + 4
				else
					cached = nil
					calls = calls + 4
				end
			end
			if cached ~= nil then
				local apx, apy, apz = cached[1], cached[2], cached[3]
				local qx, qy, qz, qw = cached[4], cached[5], cached[6], cached[7]
				-- 与**上次真正求解时**的锚点比：位移平方 + 四元数点积（|dot| 接近 1 = 转得很少）
				local lastQ = item.lastAnchorQ
				local static = false
				if lastQ ~= nil and (tip.maxSpeed2 or 0) < 1e-8
					and (item.staticFrames or 0) < staticLimit then
					local dx, dy, dz = apx - lastQ[1], apy - lastQ[2], apz - lastQ[3]
                    local itemMotionEps2 = tip.hasLinearDofs and math.min(motionEps2, positionEpsilon2) or motionEps2
					if (dx * dx + dy * dy + dz * dz) < itemMotionEps2 then
						local d = lastQ[4] * qx + lastQ[5] * qy + lastQ[6] * qz + lastQ[7] * qw
						if d < 0 then d = -d end
						if d > motionDot then static = true end
					end
				end
				if static then
					item.staticFrames = (item.staticFrames or 0) + 1
					-- 这些骨这帧"处理过但没写"，计入 handled，否则上层会误判成"驱动失效"。
					skippedSame = skippedSame + #tip.bones
				else
					-- P0-3：整链一层 pcall，计数走常驻表（跨 pcall 仍能读到已写成功的根数）。
					tipCount.written, tipCount.skippedSame, tipCount.calls = written, skippedSame, calls
					local okChain, chainErr = pcall(tip_step_chain, session, S, unit, item, tip,
						logger, steps, h, apx, apy, apz, qx, qy, qz, qw, lastQ, maxWrite, tipCount,
						epsilon, writeEpsilonNeg, positionEpsilon2, jumpEps2, stepTip, localRotations)
					written, skippedSame, calls = tipCount.written, tipCount.skippedSame, tipCount.calls
					if not okChain then
						item.disabled = true
						session.skippedWrites = (session.skippedWrites or 0) + #tip.bones
						if session.firstFailReason == nil then
							session.firstFailReason = "tip chain error: " .. tostring(chainErr)
							logger("[physbone][失败] 尖端核链级异常，已停用该链：%s", session.firstFailReason)
						end
					end
				end   -- 收尾：静态链跳过分支的 else
			end
		end
	end

	if (written + (session.driverWrittenFrame or 0)) > 0 and session.world ~= nil then
		pcall(flush_world, S, session.world, unit)
		calls = calls + 1
	end
	session.driverWrittenFrame = nil
	session.engineCalls = calls
	session.skippedSame = skippedSame
	session.tipApplied = (session.tipApplied or 0) + 1
	return written
end

-- Scoped Source-order solver. The generic solver remains unchanged.
-- R15.test1201Source = false -> use the generic solver only.
local function t1201_enabled() return R15.test1201Source ~= false end
-- Numeric Source/HLMV reference; not a claim of proprietary L4D2 binary parity.
local T1201=R18cfg.legacy.t1201
local function sQ(a,b) return {qmul(a[1],a[2],a[3],a[4],b[1],b[2],b[3],b[4])} end
local function sInv(a) return {-a[1],-a[2],-a[3],a[4]} end
local function sV(q,v) return {qrot(q[1],q[2],q[3],q[4],v[1],v[2],v[3])} end
local function sAdd(a,b) return {a[1]+b[1],a[2]+b[2],a[3]+b[3]} end
local function sSub(a,b) return {a[1]-b[1],a[2]-b[2],a[3]-b[3]} end
local function sMul(a,k) return {a[1]*k,a[2]*k,a[3]*k} end
local function sDot(a,b) return a[1]*b[1]+a[2]*b[2]+a[3]*b[3] end
local function sNorm(a) local n=math.sqrt(sDot(a,a));if n<1e-12 then return nil end;return sMul(a,1/n) end
local function sCross(a,b) return {a[2]*b[3]-a[3]*b[2],a[3]*b[1]-a[1]*b[3],a[1]*b[2]-a[2]*b[1]} end
local function sNormalizeQ(q) local n=math.sqrt(q[1]^2+q[2]^2+q[3]^2+q[4]^2);return {q[1]/n,q[2]/n,q[3]/n,q[4]/n} end
local function sClose(a,b,eps)
 if type(a)~=type(b) then return false end
 if type(b)=='table' then for k,v in pairs(b) do if not sClose(a[k],v,eps) then return false end end;return true end
 if type(b)=='number' then return a==a and math.abs(a-b)<(eps or 1e-6) end
 return a==b
end
local function sRead(S,u,n)
 local x,y,z=read_vec3(S,S.Unit.world_position(u,n));local a,b,c,d=read_quat4(S,u,n)
 if x==nil or a==nil then return nil end
 return {p={x,y,z},q={a,b,c,d}}
end
local function sRawInterp(control,rules,scratch)
 control=sNormalizeQ(control)
 -- R20: reuse a per-record weight buffer (no table per driver bone per frame).
 local weights=(scratch and scratch.wBuf and scratch.wBuf[rules]) or {}
 if scratch then if scratch.wBuf==nil then scratch.wBuf={} end;scratch.wBuf[rules]=weights end
 local total=0
 for i,r in ipairs(rules) do
  local dot=math.min(1,math.abs(control[1]*r.trigger[1]+control[2]*r.trigger[2]+control[3]*r.trigger[3]+control[4]*r.trigger[4]))
  local w=math.max(0,1-2*math.acos(dot)*r.invTolerance);weights[i]=w;total=total+w
 end
 if total<=.001 then return sNormalizeQ(rules[1].rotation),{unpack(rules[1].position)},true end
 local q,p={0,0,0,0},{0,0,0}
 for i,r in ipairs(rules) do if weights[i]>0 then
  local w=weights[i]/total
  local dot=q[1]*r.rotation[1]+q[2]*r.rotation[2]+q[3]*r.rotation[3]+q[4]*r.rotation[4]
  if dot<0 then for k=1,4 do q[k]=-q[k] end end
  for k=1,4 do q[k]=q[k]+w*r.rotation[k] end
  for k=1,3 do p[k]=p[k]+w*r.position[k] end
 end end
 return sNormalizeQ(q),p,false
end
M.test1201_raw_interp=sRawInterp
-- C++ operation order: gravity/lateral forces, Euler, signed planes, cone,
-- rod length, tangent velocity, roll, then independent base spring/next-step friction.
local function sJiggle(state,goal,rec,dt,now,alignQ)
 local p,flags=rec.params,rec.flags;local scale=T1201.unitScale
 local left,up,forward=sV(goal.q,{1,0,0}),sV(goal.q,{0,1,0}),sV(goal.q,{0,0,1})
 local length=p.length*scale;local goalTip=sAdd(goal.p,sMul(forward,length));local gravity=sV(alignQ or T1201.alignQ,{0,0,-1})
 if state.tip==nil or now-(state.lastUpdate or now)>.5 then
  state.tip={unpack(goalTip)};state.vel={0,0,0};state.base={unpack(goal.p)};state.baseVel={0,0,0};state.baseLast={unpack(goal.p)};state.baseAccel={0,0,0};state.lastUpdate=now;state.jiggleCount=16;state.goalCount=0
 end
 local h=now-state.lastUpdate;local useGoal=h>1/20
 if useGoal then state.goalCount=32 elseif state.goalCount>0 then useGoal=true;state.goalCount=state.goalCount-1 else state.jiggleCount=32 end
 if state.jiggleCount>0 then state.jiggleCount=state.jiggleCount-1;state.goalCount=0;useGoal=false end
 if h<.001 then h=.001 elseif useGoal then state.cutoff=(state.cutoff or 0)+1;return {p={unpack(goal.p)},q={unpack(goal.q)}} end
 state.lastUpdate=now
 local result={p={unpack(goal.p)},q={unpack(goal.q)}}
 if flag_set(flags,1) or flag_set(flags,2) then
  local accel=sMul(gravity,p.tipMass*scale)
  if flag_set(flags,1) then
   local err=sSub(goalTip,state.tip)
   accel=sAdd(accel,sMul(left,p.yawStiffness*sDot(left,err)-p.yawDamping*sDot(left,state.vel)))
   accel=sAdd(accel,sMul(up,p.pitchStiffness*sDot(up,err)-p.pitchDamping*sDot(up,state.vel)))
   if not flag_set(flags,32) then accel=sAdd(accel,sMul(forward,p.alongStiffness*sDot(forward,err)-p.alongDamping*sDot(forward,state.vel))) end
  end
  state.vel=sAdd(state.vel,sMul(accel,h));state.tip=sAdd(state.tip,sMul(state.vel,h))
  local along=sSub(state.tip,goal.p);local x,y,z=sDot(left,along),sDot(up,along),sDot(forward,along)
  if flag_set(flags,4) then
   local angle=math.atan2(x,z);local limit=nil
   if angle<p.minYaw then limit=p.minYaw elseif angle>p.maxYaw then limit=p.maxYaw end
   if limit~=nil then local sn,cs=math.sin(limit),math.cos(limit);local a=x*sn+z*cs;x,z=a*sn,a*cs;state.tip=sAdd(goal.p,sAdd(sMul(up,y),sAdd(sMul(left,x),sMul(forward,z))));state.vel={0,0,0};state.contacts=(state.contacts or 0)+1 end
  end
  if flag_set(flags,8) then
   local angle=math.atan2(y,z);local limit=nil
   if angle<p.minPitch then limit=p.minPitch elseif angle>p.maxPitch then limit=p.maxPitch end
   if limit~=nil then local sn,cs=math.sin(limit),math.cos(limit);local a=y*sn+z*cs;y,z=a*sn,a*cs;state.tip=sAdd(goal.p,sAdd(sMul(left,x),sAdd(sMul(up,y),sMul(forward,z))));state.vel={0,0,0};state.contacts=(state.contacts or 0)+1 end
  end
  local f=sNorm(sSub(state.tip,goal.p)) or forward
  if flag_set(flags,16) then
   local dot=math.max(-1,math.min(1,sDot(f,forward)));local angle=math.acos(dot);if dot<0 then angle=2*math.pi-angle end
   if angle>p.angleLimit then
    local d=sNorm(sSub(goalTip,state.tip)) or forward
    state.tip=sSub(goalTip,sMul(d,length*math.sin(p.angleLimit)));f=sNorm(sSub(state.tip,goal.p)) or forward
   end
  end
  if flag_set(flags,32) then state.tip=sAdd(goal.p,sMul(f,length));state.vel=sSub(state.vel,sMul(f,sDot(state.vel,f))) end
  local l=sNorm(sCross(up,f))
  if l==nil then state.degenerate=(state.degenerate or 0)+1;l=left;f=forward end
  local u=sCross(f,l)
  result.q={stored9_quaternion({l[1],l[2],l[3],u[1],u[2],u[3],f[1],f[2],f[3]})}
 end
 if flag_set(flags,64) then
  local accel=sAdd(state.baseAccel,sAdd(sMul(gravity,p.baseMass*scale),sSub(sMul(sSub(goal.p,state.base),p.baseStiffness),sMul(state.baseVel,p.baseDamping))))
  state.baseVel=sAdd(state.baseVel,sMul(accel,h));state.base=sAdd(state.base,sMul(state.baseVel,h));state.baseAccel={0,0,0}
  local err=sSub(state.base,goal.p);local axes={left,up,forward};local lo={p.baseMinLeft,p.baseMinUp,p.baseMinForward};local hi={p.baseMaxLeft,p.baseMaxUp,p.baseMaxForward};local friction={p.baseLeftFriction,p.baseUpFriction,p.baseForwardFriction};local components={sDot(left,err),sDot(up,err),sDot(forward,err)}
  for k=1,3 do
   local value=components[k];components[k]=math.max(lo[k]*scale,math.min(hi[k]*scale,value))
   if components[k]~=value then local tangent=sSub(state.baseVel,sMul(axes[k],sDot(axes[k],state.baseVel)));state.baseAccel=sSub(state.baseAccel,sMul(tangent,friction[k])) end
  end
  state.base=sAdd(goal.p,sAdd(sMul(left,components[1]),sAdd(sMul(up,components[2]),sMul(forward,components[3]))))
  state.baseVel=sMul(sSub(state.base,state.baseLast),1/h);state.baseLast={unpack(state.base)};result.p={unpack(state.base)}
 end
 return result
end
M.test1201_jiggle=sJiggle
local function sRig(r) return r~=nil and r.version==2 and r.drivers~=nil and r.drivers.version==3 and #r.bones==49 and #r.drivers.bones==11 and sClose(r,T1201.rig) end
M.test1201_matches_rig=sRig

-- Unit.name_hash is the scene instance/name identity, NOT the resource identity.
-- Use the same real-engine contract as the production attachment/FP modules.
local function sResourceId(S,unit)
 if type(S.Unit.resource_name)~='function' or type(S.IdString64)~='table' or type(S.IdString64.to_hex)~='function' then return nil,'missing-resource-api' end
 local ok,raw=pcall(S.Unit.resource_name,unit);if not ok or raw==nil then return nil,'resource-name-failed' end
 local converted,hex=pcall(S.IdString64.to_hex,raw)
 if not converted or type(hex)~='string' then return nil,'resource-to-hex-failed' end
 hex=hex:lower():gsub('^0x','')
 if #hex~=16 or not hex:match('^%x+$') then return nil,'invalid-resource-hex' end
 return hex,'Unit.resource_name',type(raw)
end
M.test1201_resource_id=sResourceId
local old1201Attach,old1201Update,old1201Release=M.attach,M.update,M.release
function M.attach(S,unit,rig,options)
 -- With production gating, this exact scoped rig must pass its full unit/bind
 -- preflight before owning VRD. A rejected original-format instance must not
 -- fall back to legacy driver rows or resurrect a cached driver record.
 if not t1201_enabled() then return old1201Attach(S,unit,rig,options) end
 if options~=nil and options.vrdSkeletonOnly==true and sRig(rig) then
  local deferred={};for k,v in pairs(options) do deferred[k]=v end
  deferred.deferVrdToScopedSolver=true;options=deferred
 end
 local session=old1201Attach(S,unit,rig,options)
 if not sRig(rig) or session==nil or session.dead~=nil then return session end
 local rid=sResourceId(S,unit)
 local profile=rid and T1201.units[rid] or nil
 if profile==nil or session.nodeCount~=T1201.nodeCount then
  return session
 end
 local st={time=0,frames=0,records={},saved={},last={},profile=profile,resource=rid,
  plan={},virtual={},target={},gBuff={},aBuff={}};local seen={}
 local okPrepare,reason=pcall(function()
  assert(type(S.Quaternion.from_elements)=="function" and type(S.Matrix4x4.from_quaternion_position)=="function" and type(S.Unit.set_local_pose)=="function","missing-source-writer-api")
  -- All 60 physical nodes, canonical nodes and initial writable/pre-bind frames
  -- are validated before the scoped path can write anything.
  for _,rec in ipairs(profile.canonical) do
   assert(M.resolve_named_node(S,unit,rec.targetName,T1201.nodeCount)==rec.node,'canonical-node')
  end
  for _,rec in ipairs(profile.records) do if not rec.excludedWrist then
   assert(not seen[rec.node] and rec.node>=1 and rec.node<=T1201.nodeCount,'duplicate/index');seen[rec.node]=true
   assert(M.resolve_named_node(S,unit,rec.name,T1201.nodeCount)==rec.node,'physical-node')
   local before=snapshot_pose(S,S.Unit.local_pose(unit,rec.node));assert(before~=nil,'local-pose');local localQ={stored9_quaternion(before.r)};local localP={before.px,before.py,before.pz}
   local parent,own=sRead(S,unit,rec.parentNode),sRead(S,unit,rec.node);assert(parent~=nil and own~=nil,'world-read')
   local relQ=sQ(sInv(parent.q),own.q);local preQ=sQ(relQ,sInv(localQ));local relP=sV(sInv(parent.q),sSub(own.p,parent.p));local preP=sSub(relP,sV(preQ,localP))
   -- Source extras use a shipped bind contract. Accept full-local or the measured
   -- engine pre-bind contract, never a first-frame guess at Source's rest axes.
   local d1=math.abs(preQ[4]);local d2=math.abs(preQ[1]*rec.targetLocalQ[1]+preQ[2]*rec.targetLocalQ[2]+preQ[3]*rec.targetLocalQ[3]+preQ[4]*rec.targetLocalQ[4])
   assert(d1>0.999999 or d2>0.999999,string.format('unknown-pre-bind bone=%s node=%d identityDot=%.9f bindDot=%.9f localQ=(%.6f,%.6f,%.6f,%.6f)',rec.name,rec.node,d1,d2,localQ[1],localQ[2],localQ[3],localQ[4]))
   local expectedQ=sQ(preQ,localQ);assert(math.abs(expectedQ[1]*rec.targetLocalQ[1]+expectedQ[2]*rec.targetLocalQ[2]+expectedQ[3]*rec.targetLocalQ[3]+expectedQ[4]*rec.targetLocalQ[4])>.999999,string.format('changed-rest bone=%s node=%d relativeQ=(%.6f,%.6f,%.6f,%.6f)',rec.name,rec.node,expectedQ[1],expectedQ[2],expectedQ[3],expectedQ[4]))
   assert(sDot(sSub(relP,rec.targetLocalP),sSub(relP,rec.targetLocalP))<1e-8,string.format('changed-position bone=%s node=%d errorM=%.9f world=(%.3f,%.3f,%.3f)',rec.name,rec.node,math.sqrt(sDot(sSub(relP,rec.targetLocalP),sSub(relP,rec.targetLocalP))),own.p[1],own.p[2],own.p[3]))
   st.records[rec.source]={preQ=preQ,preP=preP};st.saved[#st.saved+1]={node=rec.node,pose=before}
  end end
 end)
 if not okPrepare then return session end
 session.test1201Source=st;session.excludedWristDrivers=2;session.vrdPolicyBlocked=false;session.vrdContract="test1201-source-full-bind"
 return session
end
function M.update(session,dt,maxWrite)
 if session==nil or session.test1201Source==nil then return old1201Update(session,dt,maxWrite) end
 if M.session_health(session,M.frame)~='ok' then return 0 end
 local S,unit,st=session.S,session.unit,session.test1201Source
 local profile=st.profile
 local validCount=S.Unit.num_scene_graph_items(unit);if validCount~=T1201.nodeCount then session.dead='rebuilt';return 0 end
 if M.frame~=nil and st.frame==M.frame then return 0 end;st.frame=M.frame
 if type(dt)~='number' or dt~=dt or dt<=0 or dt==math.huge then dt=1/60 end
 st.time=st.time+dt;st.frames=st.frames+1
 -- R20: reuse the per-frame work tables instead of allocating three fresh ones every frame.
 local virtual,target,plan=st.virtual,st.target,st.plan;local planN=0;local calls=2
 -- Only animated/non-physical canonical nodes are read. Never consume the
 -- previous frame's helper/spring output as this frame's animation target.
 for _,rec in ipairs(profile.canonical) do
  local actual=sRead(S,unit,rec.node);calls=calls+4
  if actual==nil then session.dead='source-canonical-read';return 0 end
  target[rec.source]=actual
  virtual[rec.source]={p={unpack(actual.p)},q=sQ(sQ(actual.q,sInv(rec.targetBindQ)),rec.virtualBindQ)}
 end
 for _,rec in ipairs(profile.records) do
  if rec.kind==2 and session.singleRemoteVrdExcluded==true then
   local actual=sRead(S,unit,rec.node);calls=calls+4
   if actual==nil then session.dead='source-remote-helper-read';return 0 end
   target[rec.source]=actual
   virtual[rec.source]={p={unpack(actual.p)},q=sQ(sQ(actual.q,sInv(rec.targetBindQ)),rec.virtualBindQ)}
  else
  local parent=virtual[rec.parent]
  local goal=st.gBuff[rec.source];if goal==nil then goal={};st.gBuff[rec.source]=goal end
  goal.p=sAdd(parent.p,sV(parent.q,rec.offset));goal.q=sQ(parent.q,rec.localQ);local result
  if rec.kind==2 then
   local control=sQ(sInv(virtual[rec.controlParent].q),virtual[rec.control].q)
   local q,p,outside=sRawInterp(control,rec.rules,rec);goal.q=sQ(parent.q,q);goal.p=sAdd(goal.p,sV(parent.q,sMul(sSub(p,rec.sourceLocalP),T1201.unitScale)))
   result=goal;if outside then st.outside=(st.outside or 0)+1 end
  else result=sJiggle(st.records[rec.source],goal,rec,dt,st.time,profile.alignQ) end
  virtual[rec.source]=result
  local actual=st.aBuff[rec.source];if actual==nil then actual={};st.aBuff[rec.source]=actual end
  actual.p=result.p;actual.q=sQ(sQ(result.q,sInv(rec.virtualBindQ)),rec.targetBindQ);target[rec.source]=actual
  if rec.excludedWrist then
   local pt=target[rec.parent];target[rec.source]={p=sAdd(pt.p,sV(pt.q,rec.targetLocalP)),q=sQ(pt.q,rec.targetLocalQ)}
  else
  local pt=target[rec.parent];local localQ=sQ(sInv(pt.q),actual.q);local localP=sV(sInv(pt.q),sSub(actual.p,pt.p));local pre=st.records[rec.source]
  local outputQ=sQ(sInv(pre.preQ),localQ);local outputP=sV(sInv(pre.preQ),sSub(localP,pre.preP))
  for k=1,4 do if outputQ[k]~=outputQ[k] or math.abs(outputQ[k])>1.001 then session.dead='source-invalid-quaternion';return 0 end end
  for k=1,3 do if outputP[k]~=outputP[k] or math.abs(outputP[k])>100 then session.dead='source-invalid-position';return 0 end end
  local slot=plan[planN+1];if slot==nil then slot={};plan[planN+1]=slot end
  slot.node,slot.q,slot.p,slot.source,slot.kind=rec.node,outputQ,outputP,rec.source,rec.kind
  planN=planN+1
  end
  end -- remote VRD gate; springs keep their original solver
 end
 local written,driverWritten=0,0
 for pi=1,planN do local out=plan[pi]
  local last=st.last[out.node];local same=last~=nil and sClose(out.q,last.q,1e-6) and sClose(out.p,last.p,1e-6)
  if not same then
   local q=S.Quaternion.from_elements(out.q[1],out.q[2],out.q[3],out.q[4]);local pose=S.Matrix4x4.from_quaternion_position(q,S.Vector3(out.p[1],out.p[2],out.p[3]));S.Unit.set_local_pose(unit,out.node,pose)
   st.last[out.node]={q=out.q,p=out.p};written=written+1;calls=calls+3;if out.kind==2 then driverWritten=driverWritten+1 end
  end
 end
 if written>0 and session.world~=nil then S.World.update_unit(session.world,unit);calls=calls+1 end

 session.engineCalls=calls;session.skippedSame=58-written;session.driverWrites=(session.driverWrites or 0)+driverWritten;session.tipApplied=(session.tipApplied or 0)+1
 st.virtual,st.target=virtual,target
 return written
end
function M.release(session)
 if session==nil or session.test1201Source==nil then return old1201Release(session) end
 local st=session.test1201Source;session.test1201Source=nil
 if not M.unit_alive(session.S,session.unit) then return 0 end
 if session.S.Unit.num_scene_graph_items(session.unit)~=T1201.nodeCount then return 0 end
 local n=0
 for _,row in ipairs(st.saved) do if not (session.singleRemoteVrdExcluded==true and session.singleRemoteDriverNodes and session.singleRemoteDriverNodes[row.node]) then local pose=rebuild_pose(session.S,row.pose);if pose~=nil then session.S.Unit.set_local_pose(session.unit,row.node,pose);n=n+1 end end end
 if n>0 and session.world~=nil then session.S.World.update_unit(session.world,session.unit) end
 return n
end


-- R19 generic free-axis stability: authored DOF only, no resource whitelist.
-- Eligibility is decided per bone from the author's own rig parameters:
--   freeLength (flexible/rigid without lengthCon), a real cone (0<limit<pi/2),
--   no split yaw/pitch limits, and positive authored rest length.
-- Everything else is unchanged from the accepted test16 R1 repair: the same
-- stable-angular reconstruction, the same signed axial state reset, the same
-- optional bounded diagnostics. Authored k/c/g/L/limits are never modified.
local T16=R18cfg.legacy.t16
local old16Attach, old16UpdateTip, old16Reset = M.attach, M.update_tip, M.reset_linear_state
M.test16Revision = T16.revision
M.freeAxisRevision = 'r19-generic-authored-dof-v1'
local function freeAxisEligible(g)
 return type(g)=='table' and g.freeLength == true and not g.axisLimits
  and type(g.limit)=='number' and g.limit > 0 and g.limit < math.pi/2
  and type(g.L)=='number' and g.L > 0
end
function M.attach(S,unit,rig,options)
 local result,reason=old16Attach(S,unit,rig,options)
 if result==nil or result.solver=='angle' then return result,reason end
 local logger=result.logger or function()end
 local rid,why=sResourceId(S,unit)
 local roots,eligible={},0
 for _,item in ipairs(result.sessions or {}) do
  local hit=false
  for k,bone in ipairs(item.chain or {}) do
   local g=item.tip and item.tip.bones and item.tip.bones[k] and item.tip.bones[k].gains
   if freeAxisEligible(g) then
    g.test16StableAngular=true
    eligible=eligible+1
    if k==1 then hit=true end
   end
  end
  if hit then roots[#roots+1]=item end
 end
 result.test16Resource=rid
 result.test16Roots=roots
 result.test16EligibleBones=eligible
 result.test16Diagnostics=options and options.test16Diagnostics==true
 if eligible>0 then
 end
 return result,reason
end
function M.reset_linear_state(tip)
 old16Reset(tip)
 if tip~=nil then
  for k,bone in ipairs(tip.bones or {}) do
   if bone.gains and bone.gains.test16StableAngular then tip.tips[k].signedAxialSpan=nil end
  end
 end
end
function M.update_tip(session,dt,maxWrite)
 return old16UpdateTip(session,dt,maxWrite)
end

-- Optional session-scoped A/B gates. Nil/false preserves every accepted route.
-- No rig, authored parameter, bind/profile, or shared driver-table mutation.
local function remote_reset_numeric(session)
 for _, item in ipairs(session.sessions or {}) do
  M.reset_linear_state(item.tip)
  item.lastWritten, item.lastRotations, item.disabled, item.staticFrames = nil, nil, nil, 0
  item.previousPosition, item.previousVelocity, item.lastAccel = nil, {0,0,0}, {0,0,0}
  for _, spring in ipairs(item.springs or {}) do spring.yaw, spring.pitch, spring.yawVelocity, spring.pitchVelocity = 0,0,0,0 end
 end
 local st = session.test1201Source
 if st then
  local records = {}
  for source, row in pairs(st.records) do records[source] = {preQ = row.preQ, preP = row.preP} end
  st.records, st.last, st.frame, st.time, st.frames = records, {}, nil, 0, 0
  st.virtual, st.target, st.lastHipP = nil, nil, nil
 end
 session.pendingDt, session.engineCalls, session.skippedSame, session.driverWrittenFrame = 0, 0, 0, 0
end
local function remote_restore_driver_frames(session)
 local st, frames, driverNodes = session.test1201Source, {}, {}
 if st then
  for _, rec in ipairs(st.profile.records) do if rec.kind == 2 and not rec.excludedWrist then driverNodes[rec.node] = true end end
  for _, row in ipairs(st.saved) do
   if driverNodes[row.node] and st.last[row.node] then frames[#frames+1] = {node = row.node, base = row.pose} end
  end
 else
  for _, row in ipairs(session.drivers or {}) do
   driverNodes[row.node] = true
   if row.lastWritten then frames[#frames+1] = {node = row.node, base = row.base} end
  end
 end
 session.singleRemoteDriverNodes = driverNodes
 local restored = 0
 if #frames > 0 and M.session_health(session, M.frame) == "ok" then
  for _, row in ipairs(frames) do
   local ok, wrote = pcall(function()
    local pose = rebuild_pose(session.S, row.base)
    if pose ~= nil and pose_sane(session.S, pose) then session.S.Unit.set_local_pose(session.unit, row.node, pose); return true end
    return false
   end)
   if ok and wrote then restored = restored + 1 end
  end
  if restored > 0 and session.world then pcall(session.S.World.update_unit, session.world, session.unit) end
 end
 for _, row in ipairs(session.drivers or {}) do row.lastWritten, row.smoothedQ = nil, nil end
 if st then for node in pairs(driverNodes) do st.last[node] = nil end end
 return restored
end
function M.single_remote_policy_transition(session, physicsOff, vrdOff)
 if not session or session.singleMainline ~= true then return 0 end
 local wasPhysics, wasVrd = session.singleRemotePhysicsExcluded == true, session.singleRemoteVrdExcluded == true
 local restored = 0
 if physicsOff and not wasPhysics then
  -- One-time ownership hand-back only if this session actually ran. The steady
  -- excluded path performs NO Compat.update, VRD, pose writes, or dt catch-up.
  if session.singleRemoteHadUpdate then
   local st = session.test1201Source
   session.singleRemoteVrdExcluded = false
   restored = M.release(session) or 0
   session.test1201Source = st
  end
  remote_reset_numeric(session)
  session.singleRemoteHadUpdate = false
 elseif not physicsOff and wasPhysics then
  remote_reset_numeric(session)
 end
 if vrdOff and not wasVrd and not physicsOff then restored = restored + remote_restore_driver_frames(session) end
 if not vrdOff and wasVrd then
  for _, row in ipairs(session.drivers or {}) do row.lastWritten, row.smoothedQ = nil, nil end
 end
 session.singleRemotePhysicsExcluded, session.singleRemoteVrdExcluded = physicsOff, vrdOff
 return restored
end
local remoteOriginalUpdate, remoteOriginalRelease = M.update, M.release
function M.update(session, dt, maxWrite)
 if session and session.singleRemotePhysicsExcluded == true then return 0 end
 return remoteOriginalUpdate(session, dt, maxWrite)
end
function M.release(session)
 if session and session.nativeFirst and (not R8Lifecycle:owns_handoff(session, R8Lifecycle:handoff(session.world, r15_time()))
    or R8Lifecycle:health(session) ~= 'ok') then return 0 end
 -- Transition already returned the previously owned frames. Never write poses
 -- on excluded remote actors again during prune/uninstall/preview cleanup.
 if session and session.singleRemotePhysicsExcluded == true then return 0 end
 return remoteOriginalRelease(session)
end

-- Streaming SHA-256. Bounded verification work; no shell/helper process.
local ConsumerHash = (function()
 local H, MOD = {}, 4294967296
 local bitlib=rawget(_G,"bit") or rawget(_G,"bit32")
 if type(bitlib)~="table" and type(require)=="function" then local ok,b=pcall(require,"bit");if ok then bitlib=b end end
 local band,bxor,bnot,shr,ror
 if type(bitlib)=="table" and type(bitlib.band)=="function" and type(bitlib.bxor)=="function" then
  band,bxor,bnot,shr=bitlib.band,bitlib.bxor,bitlib.bnot,bitlib.rshift
  ror=bitlib.ror or bitlib.rrotate
  local native=true
  for _,fn in ipairs({band,bxor,bnot,shr})do
   local ok,info=pcall(function()return debug.getinfo(fn,"S")end)
   if not ok or not info or info.what~="C"then native=false end
  end
  local jitlib=rawget(_G,"jit");local enabled=false
  if type(jitlib)=="table"and type(jitlib.status)=="function"then local ok,on=pcall(jitlib.status);enabled=ok and on==true end
  H.nativeBit=native;H.fast=native and enabled;H.backend=H.fast and"native-jit"or(native and"native-interpreter"or"lua-bit")
 else
  local and4,xor4={},{}
  for a=0,15 do for b=0,15 do local x,y,aa,bb=0,0,a,b;local p=1
   for i=1,4 do local av,bv=aa%2,bb%2;if av~=bv then x=x+p end;if av==1 and bv==1 then y=y+p end;aa,bb=math.floor(aa/2),math.floor(bb/2);p=p*2 end
   xor4[a*16+b],and4[a*16+b]=x,y
  end end
  local function op(a,b,t) a,b=a%MOD,b%MOD;local v,p=0,1;for i=1,8 do v=v+t[(a%16)*16+b%16]*p;a,b,p=math.floor(a/16),math.floor(b/16),p*16 end;return v end
  band=function(a,b)return op(a,b,and4)end
  bxor=function(a,b,c)local v=op(a,b,xor4);if c~=nil then v=op(v,c,xor4)end;return v end
  bnot=function(a)return MOD-1-a%MOD end
  shr=function(a,n)return math.floor((a%MOD)/2^n)end
  H.fast=false;H.nativeBit=false;H.backend="lua-arithmetic"
 end
 if type(ror)~="function" then ror=function(a,n)a=a%MOD;return math.floor(a/2^n)+(a%2^n)*2^(32-n)end end
 local K={1116352408,1899447441,3049323471,3921009573,961987163,1508970993,2453635748,2870763221,3624381080,310598401,607225278,1426881987,1925078388,2162078206,2614888103,3248222580,3835390401,4022224774,264347078,604807628,770255983,1249150122,1555081692,1996064986,2554220882,2821834349,2952996808,3210313671,3336571891,3584528711,113926993,338241895,666307205,773529912,1294757372,1396182291,1695183700,1986661051,2177026350,2456956037,2730485921,2820302411,3259730800,3345764771,3516065817,3600352804,4094571909,275423344,430227734,506948616,659060556,883997877,958139571,1322822218,1537002063,1747873779,1955562222,2024104815,2227730452,2361852424,2428436474,2756734187,3204031479,3329325298}
 local function block(c,s,at)
  local w=c.w
  for i=1,16 do local p=at+(i-1)*4;local a,b,d,e=s:byte(p,p+3);w[i]=((a*256+b)*256+d)*256+e end
  for i=17,64 do local x,y=w[i-15],w[i-2];local s0=bxor(ror(x,7),ror(x,18),shr(x,3));local s1=bxor(ror(y,17),ror(y,19),shr(y,10));w[i]=(w[i-16]+s0+w[i-7]+s1)%MOD end
  local h=c.h;local a,b,d,e,f,g,j,k=h[1],h[2],h[3],h[4],h[5],h[6],h[7],h[8]
  for i=1,64 do local s1=bxor(ror(f,6),ror(f,11),ror(f,25));local ch=bxor(j,band(f,bxor(g,j)));local t1=(k+s1+ch+K[i]+w[i])%MOD;local s0=bxor(ror(a,2),ror(a,13),ror(a,22));local maj=bxor(band(a,b),band(a,d),band(b,d));local t2=(s0+maj)%MOD;k,j,g,f,e,d,b,a=j,g,f,(e+t1)%MOD,d,b,a,(t1+t2)%MOD end
  h[1],h[2],h[3],h[4]=(h[1]+a)%MOD,(h[2]+b)%MOD,(h[3]+d)%MOD,(h[4]+e)%MOD
  h[5],h[6],h[7],h[8]=(h[5]+f)%MOD,(h[6]+g)%MOD,(h[7]+j)%MOD,(h[8]+k)%MOD
 end
 function H.new()return{h={1779033703,3144134277,1013904242,2773480762,1359893119,2600822924,528734635,1541459225},w={},buf="",bytes=0}end
 function H.update(c,s)
  if c.done then error("SHA already finalized")end
  c.bytes=c.bytes+#s;s=c.buf..s;local n=#s-#s%64
  for at=1,n,64 do block(c,s,at)end;c.buf=s:sub(n+1);return c
 end
 local function be(v)return string.char(math.floor(v/16777216)%256,math.floor(v/65536)%256,math.floor(v/256)%256,v%256)end
 function H.finish(c)
  if c.done then return c.done end
  local bits=c.bytes*8;local pad="\128"..string.rep("\0",(55-c.bytes)%64)..be(math.floor(bits/MOD))..be(bits%MOD)
  H.update(c,pad);local out={};for i=1,8 do out[i]=string.format("%08x",c.h[i])end;c.done=table.concat(out);return c.done
 end
 function H.digest(s)local c=H.new();H.update(c,s);return H.finish(c)end
 return H
end)()

-- Consumer data is produced from real registered Units, not guessed bone masks.
local Consumers = (function()
 local catalog=R18cfg.catalog
 local CP={revision="single-toc-palette-consumers-v2",hash=ConsumerHash,proofMode="toc-exact-palette-v2"}
 local modelProof={};for _,m in ipairs(catalog.models or{})do modelProof[m.modelName]=m end
 local rawRigs,rawDrivers=setmetatable({},{__mode="k"}),setmetatable({},{__mode="k"})
 local oldParseRig,oldParseDrivers=M.parse_rig,M.parse_driver_rig
 function M.parse_rig(bytes)local r,e=oldParseRig(bytes);if r then rawRigs[r]=bytes;return r end;return nil,e end
 function M.parse_driver_rig(bytes)local r,e=oldParseDrivers(bytes);if r then rawDrivers[r]=bytes;return r end;return nil,e end
 local byResource={}
 for _,p in ipairs(catalog.units or{})do byResource[p.resource]=byResource[p.resource]or{};table.insert(byResource[p.resource],p)end
 local function hex64(s,at)local a={};for i=7,0,-1 do a[#a+1]=string.format("%02x",s:byte(at+i))end;return table.concat(a)end
 local function num64(s,at)local n=0;for i=7,0,-1 do n=n*256+(s:byte(at+i)or 0)end;if n>9007199254740991 then return nil end;return n end
 local function close_job(j)if j.handle then pcall(j.handle.close,j.handle);j.handle=nil end end
 function CP.close(ctx)if not ctx then return end;for _,j in ipairs(ctx.jobs or{})do close_job(j)end;ctx.closed=true end
 local function note(ctx,fmt,...)if ctx.logger then ctx.logger("[physbone][CONSUMERS] "..fmt,...)end end
 function CP.new(files,logger)
  local ctx={files=files or{},jobs={},jobByKey={},rigJobs=setmetatable({},{__mode="k"}),requests={},descriptors={},serial=0,logger=logger,scan=1,closed=false}
  table.sort(ctx.files,function(a,b)return(a.index or 0)<(b.index or 0)end)
  return ctx
 end
 local function file_index(ctx,row)
  local p=row.tocPath or row.path;if type(p)~="string"then return end
  p=p:gsub("%.gpu_resources$","")
  local f=io.open(p,"rb");if not f then ctx.scanFailed=true;note(ctx,"inventory unavailable path=%s",p);return end
  local ok,why=pcall(function()
   local h=f:read(72);if not h or#h~=72 then error("short patch header")end
   local nt,count=u32(h,5),u32(h,9)
   if nt>4096 or count>4096 then error("patch counts")end
   local start=72+32*nt;local size=f:seek("end");if not size or start+count*80>size then error("patch table range")end
   assert(f:seek("set",start));local entries=f:read(count*80);if not entries or#entries~=count*80 then error("patch table read")end
   for i=0,count-1 do local at=1+i*80
    if hex64(entries,at+8)=="e0a48d0be9a7453f"then
     local rid=hex64(entries,at);local old=ctx.descriptors[rid];local index=row.index or 0
     if not old or index>old.index then
      local toc,gpu,stream=num64(entries,at+16),num64(entries,at+32),num64(entries,at+24)
      local ts,ss,gs=u32(entries,at+56),u32(entries,at+60),u32(entries,at+64)
      if not toc or not gpu or not stream or toc+ts>size or ts<128 then error("Unit payload range")end
      ctx.descriptors[rid]={index=index,tocPath=p,tocOffset=toc,tocSize=ts,gpuPath=p..".gpu_resources",gpuOffset=gpu,gpuSize=gs,streamPath=p..".stream",streamOffset=stream,streamSize=ss}
     elseif index==old.index and old.tocPath~=p then old.ambiguous=true end
    end
   end
  end)
  pcall(f.close,f);if not ok then ctx.scanFailed=true;note(ctx,"inventory rejected path=%s reason=%s",p,tostring(why))end
 end
 -- v2 proves the COMPLETE TOC byte-for-byte using native string comparison.
 -- Its ALL-RealIndices skin-palette upper bound is valid for every legal GPU
 -- weight/index under this TOC, unlike v1's positive-weight-only mask.
 -- No SHA, emulated bit operations, vertex scan, or GPU contents in render.
 local function payload_job(ctx,d,expected)
  local key=d.tocPath..":"..tostring(d.tocOffset)..":"..tostring(d.tocSize)
  local j=ctx.jobByKey[key]
  if j then if j.expected~=expected then j.failed="ambiguous-exact-TOC"end;return j end
  j={kind="file",path=d.tocPath,start=d.tocOffset,offset=0,length=d.tocSize,expected=expected,priority=0}
  ctx.jobs[#ctx.jobs+1]=j;ctx.jobByKey[key]=j;return j
 end
 local function valid_range(ctx,path,offset,length)
  if length==0 then return true end
  local key=path..":"..tostring(offset)..":"..tostring(length)
  if ctx.rangeResults==nil then ctx.rangeResults={}end
  if ctx.rangeResults[key]~=nil then return ctx.rangeResults[key]end
  local f=io.open(path,"rb");local good=false
  if f then local ok,size=pcall(f.seek,f,"end");pcall(f.close,f);good=ok and type(size)=="number"and offset>=0 and length>=0 and offset+length<=size end
  ctx.rangeResults[key]=good;return good
 end
 local function resource(session)return M.test1201_resource_id(session.S,session.unit)end
 function CP.request(ctx,s)
  if not ctx or ctx.closed or s.singleMainline~=true then return nil,"not-single"end
  local rid=s.consumerResource or resource(s);s.consumerResource=rid
  local list=rid and byResource[rid];if not list then return nil,"unregistered-resource"end
  local rb,db=rawRigs[s.rig],s.rig.drivers and rawDrivers[s.rig.drivers]
  if not rb or not db then return nil,"unverified-rig-source"end
  local req=ctx.requests[rid..":"..tostring(s.rig)]
  if not req then
   req={rid=rid,list=list,pair={r={bytes=rb},d={bytes=db}},status="pending"}
   ctx.requests[rid..":"..tostring(s.rig)]=req;ctx.done=false
  end
  return req,"pending"
 end
 local function reject(ctx,r,reason)r.status="rejected";r.reason=reason;ctx.serial=ctx.serial+1 end
 local function advance_request(ctx,r)
  if r.status~="pending"or ctx.scan<=#ctx.files then return end
  if ctx.scanFailed then reject(ctx,r,"inventory-incomplete");return end
  local d=ctx.descriptors[r.rid]
  if not d or d.ambiguous then reject(ctx,r,"no-unique-winning-Unit");return end
  if not r.candidates then
   r.candidates={}
   for _,p in ipairs(r.list)do local m=modelProof[p.model]
    if p.proofMode==CP.proofMode and m and m.rigExact==r.pair.r.bytes and m.driverExact==r.pair.d.bytes and
       type(p.tocExact)=="string"and#p.tocExact==p.tocBytes and p.tocBytes==d.tocSize and p.gpuBytes==d.gpuSize and p.streamBytes==d.streamSize then
     r.candidates[#r.candidates+1]=p
    end
   end
   if#r.candidates==0 then reject(ctx,r,"rig-exact-or-payload-size");return end
   -- Multiple registered shapes with this resource cannot share an unproved mask.
   local expected=r.candidates[1].tocExact
   for _,p in ipairs(r.candidates)do if p.tocExact~=expected then reject(ctx,r,"ambiguous-exact-profile");return end end
   r.toc=payload_job(ctx,d,expected)
  end
  if r.toc.failed then reject(ctx,r,"winning-Unit-exact-bytes");return end
  if not r.toc.matched then return end
  local p=r.candidates[1]
  if not valid_range(ctx,d.gpuPath,d.gpuOffset,d.gpuSize)or not valid_range(ctx,d.streamPath,d.streamOffset,d.streamSize)then reject(ctx,r,"geometry-range");return end
  r.profile=p;r.status="ready";r.reason="Unit-exact+all-palette+rig-exact";ctx.serial=ctx.serial+1
 end
 function CP.tick(ctx,budget)
  if not ctx or ctx.closed or ctx.done then return end
  if ctx.scan<=#ctx.files then file_index(ctx,ctx.files[ctx.scan]);ctx.scan=ctx.scan+1;if ctx.scan>#ctx.files then ctx.serial=ctx.serial+1 end;return end
  for _,r in pairs(ctx.requests)do advance_request(ctx,r)end
  local chosen
  for _,j in ipairs(ctx.jobs)do if not j.matched and not j.failed then chosen=j;break end end
  if chosen then local j=chosen;local n=math.min(math.max(64,math.min(budget or 8192,8192)),j.length-j.offset)
   local ok,why=pcall(function()
    if n>0 then
     if not j.handle then j.handle=assert(io.open(j.path,"rb"),"payload-open");local size=j.handle:seek("end");if not size or j.start+j.length>size then error("payload-size")end;assert(j.handle:seek("set",j.start))end
     local bytes=j.handle:read(n)
     if not bytes or#bytes~=n then error("payload-short-read")end
     if bytes~=j.expected:sub(j.offset+1,j.offset+n)then error("exact-TOC-mismatch")end
     j.offset=j.offset+n
    end
    if j.offset==j.length then j.matched=true;j.expected=nil;close_job(j);ctx.serial=ctx.serial+1 end
   end)
   if not ok then close_job(j);j.failed=tostring(why);j.expected=nil;ctx.serial=ctx.serial+1;note(ctx,"proof read rejected reason=%s",tostring(why))end
  end
  for _,r in pairs(ctx.requests)do advance_request(ctx,r)end
  if not chosen then local pending=false;for _,r in pairs(ctx.requests)do if r.status=="pending"then pending=true;break end end;ctx.done=not pending end
 end
 local function roots(s)
  s.consumerFullSessions=s.consumerFullSessions or s.sessions
  s.consumerFullDrivers=s.consumerFullDrivers or s.drivers or{}
  return s.consumerFullSessions,s.consumerFullDrivers
 end
 local function validate(s,p)
  if p.proofMode~=CP.proofMode or p.palettePolicy~="all-toc-RealIndices-v1"or type(p.skinPaletteNodes)~="table"then return nil,"not-palette-v2"end
  if s.nodeCount~=p.nodeCount or s.test1201Source~=nil then return nil,"node-count-or-source-route"end
  if s.test16EligibleBones and s.test16EligibleBones>0 and s.test16Resource~=p.resource then return nil,"freeaxis-resource-gate"end
  if #p.parents~=p.nodeCount or #p.nodeHashes~=p.nodeCount then return nil,"full-node-tables"end
  for i=1,p.nodeCount do local seen={};local n=i;for step=1,p.nodeCount+1 do if seen[n]then return nil,"parent-cycle"end;seen[n]=true;local v=p.parents[n];if type(v)~="number"or v%1~=0 or v< -1 or v>=p.nodeCount then return nil,"parent-index"end;if v<0 then break end;n=v+1 end end
  if M.session_health(s,M.frame)~="ok"then return nil,"not-live"end
  local chains,drivers=roots(s);local allNodes={};local count=0
  for _,item in ipairs(chains)do for k,b in ipairs(item.chain)do
   local e=p.bindings[b.name];local n=item.nodes[k];local base=item.basePoses[k]
   if k==1 then local anchor=p.bindings[b.parentName];if not anchor or anchor.node~=item.anchorNode then return nil,"chain-anchor-layout"end end
   if not e or e.node~=n or not base or not sClose({p={base.px,base.py,base.pz},q=base.r},{p=e.p,q=e.q},1e-5)then return nil,"full-spring-bind"end
   if allNodes[n]then return nil,"duplicate-spring-node"end;allNodes[n]=true;count=count+1
  end end
  if count~=#s.rig.bones then return nil,"incomplete-full-spring-layout"end
  local expectedDrivers=0;local driverByName={};for _,b in ipairs(s.rig.drivers and s.rig.drivers.bones or{})do if not M.is_wrist_driver(b)then expectedDrivers=expectedDrivers+1;driverByName[b.name]=b end end
  if #drivers~=expectedDrivers then return nil,"incomplete-full-driver-layout"end
  -- The original attach decides wrist policy. Validate every surviving driver,
  -- never query or restore an excluded wrist to fill a consumer table.
  for _,d in ipairs(drivers)do local raw=driverByName[d.name];local ep=raw and p.bindings[raw.parentName];local ec=raw and p.bindings[raw.controlName]
   if not ep or not ec or ep.node~=d.parentNode or ec.node~=d.controlNode then return nil,"driver-control-or-parent-layout"end
   local e=p.bindings[d.name]
   if not e or e.node~=d.node or not d.base or not sClose({p={d.base.px,d.base.py,d.base.pz},q=d.base.r},{p=e.p,q=e.q},1e-5)then return nil,"full-driver-bind"end
  end
  local needed={};for _,list in ipairs({p.skinPaletteNodes,p.nativeNodes,p.nonMeshNodes})do for _,n in ipairs(list or{})do if n<0 or n>=p.nodeCount then return nil,"consumer-index"end;needed[n+1]=true end end
  local function parent_close()
   local add=false;for n in pairs(needed)do local v=p.parents[n];if type(v)~="number"or v>=p.nodeCount then return nil end;if v>=0 and not needed[v+1]then needed[v+1]=true;add=true end end;return add
  end
  local cs,ds={},{}
  for pass=1,p.nodeCount+1 do
   local changed=parent_close();if changed==nil then return nil,"parent-table"end
   for i,item in ipairs(chains)do local use=false;for _,n in ipairs(item.nodes)do if needed[n]then use=true end end
    if use then if not cs[i]then cs[i]=true;changed=true end;for _,n in ipairs(item.nodes)do if not needed[n]then needed[n]=true;changed=true end end;if not needed[item.anchorNode]then needed[item.anchorNode]=true;changed=true end end
   end
   for i,d in ipairs(drivers)do if needed[d.node]then if not ds[i]then ds[i]=true;changed=true end;for _,n in ipairs({d.node,d.parentNode,d.controlNode})do if not needed[n]then needed[n]=true;changed=true end end end end
   if not changed then return{chains=cs,drivers=ds,needed=needed}end
  end
  return nil,"cyclic-dependencies"
 end
 local beforeRelease=M.release
 function CP.unapply(s)
  if s.consumerFullSessions then s.sessions=s.consumerFullSessions;s.drivers=s.consumerFullDrivers end
  s.consumerMode=nil;s.consumerApplied=nil;s.consumerPending=true
 end
 local function apply(s,p,selection)
  local full,drivers=roots(s);local keep,drop,kd,dd={},{},{},{}
  for i,item in ipairs(full)do if selection.chains[i]then keep[#keep+1]=item else drop[#drop+1]=item end end
  for i,d in ipairs(drivers)do if selection.drivers[i]then kd[#kd+1]=d else dd[#dd+1]=d end end
  local restored=0
  if s.consumerDidUpdate and(#drop>0 or#dd>0)then
   local partial={};for k,v in pairs(s)do partial[k]=v end;partial.sessions,partial.drivers=drop,dd
   restored=beforeRelease(partial)or 0
  else
   for _,item in ipairs(drop)do M.reset_linear_state(item.tip);item.lastWritten=nil end
   for _,d in ipairs(dd)do d.lastWritten,d.smoothedQ=nil,nil end
  end
  s.sessions,s.drivers=keep,kd;s.consumerMode=#keep==0 and(#kd==0 and"empty"or"drivers")or"active"
  s.consumerApplied=p;s.consumerPending=false;s.consumerReason="verified";s.pendingDt=0
  return restored
 end
 function CP.bind(ctx,s)
  if not s or s.singleMainline~=true then return false end
  if s.consumerContext~=ctx then CP.unapply(s);s.consumerContext=ctx;s.consumerRequest=nil;s.consumerPending=true end
  if not s.consumerPending then return s.consumerMode~=nil end
  local req,why=CP.request(ctx,s);s.consumerRequest=req
  if not req then s.consumerPending=false;s.consumerReason=why;return false end
  if req.status=="rejected"then s.consumerPending=false;s.consumerReason=req.reason;note(ctx,"full fallback resource=%s reason=%s",s.consumerResource,tostring(req.reason));return false end
  if req.status~="ready"then return false end
  local selection,error=validate(s,req.profile)
  if not selection then s.consumerPending=false;s.consumerReason=error;note(ctx,"full bind fallback resource=%s reason=%s",s.consumerResource,tostring(error));return false end
  local restored=apply(s,req.profile,selection)
  note(ctx,"selected resource=%s mode=%s chains=%d/%d drivers=%d/%d handback=%d proof=Unit-exact+all-TOC-palette+rig-exact+geometry-range;render-SHA=0",s.consumerResource,s.consumerMode,#s.sessions,#s.consumerFullSessions,#s.drivers,#s.consumerFullDrivers,restored)
  return true
 end
 function CP.hasWork(s)return s.consumerMode~="empty"and(s.consumerMode~="drivers"or(s.evaluateDrivers~=false and#(s.drivers or{})>0))end
 CP.catalog=catalog
 return CP
end)()
M.consumer_api=Consumers
M.CONSUMER_REVISION=Consumers.revision
local consumerUpdate=M.update
function M.update(session,dt,maxWrite)
 if session and session.consumerMode=="empty"then session.pendingDt,session.engineCalls,session.skippedSame=0,0,0;return 0 end
 if session and session.consumerMode=="drivers"then
  if session.singleRemotePhysicsExcluded or session.evaluateDrivers==false then return 0 end
  if M.session_health(session,M.frame)~="ok"then return 0 end
  if session.consumerDriverFrame==M.frame and M.frame~=nil then return 0 end;session.consumerDriverFrame=M.frame
  local wrote=M.update_drivers(session,dt);session.skippedSame=math.max(0,#session.drivers-wrote)
  if wrote>0 and session.world then session.S.World.update_unit(session.world,session.unit)end
  session.consumerDidUpdate=true;return wrote
 end
 if session and session.singleMainline and not session.singleRemotePhysicsExcluded then session.consumerDidUpdate=true end
 return consumerUpdate(session,dt,maxWrite)
end

return M

end)()
-- ==== physbone_runtime.lua ====
local SkeletonRuntime = (function()
-- HD2 物理骨骼运行时（生产入口）
--
-- 这是**真正部署给玩家**的那一份。调试探针（tmp/lua-boot/probe.lua）保留在开发侧，
-- 两者共用同一个求解器库 `physbone_compat.lua`，区别只在"发现目标 + 调度"这一层。
--
-- 两种部署形态，同一个文件：
--
--   A. 内置 lua（独占 boot）
--      管理器的 boot 文档 `require` 本模块并调用 `install()`。此时我们**拥有** boot，
--      init/update/render 都是我们的。
--
--   B. 外置 lua 兼容（独立 patch 模块）
--      本文件作为一个普通 Lua 资源投放，由第三方加载器 `require` 或直接执行。
--      此时我们**不拥有**任何东西：`update`/`render` 可能是别人包装过的，
--      也可能被调用多次。所以：
--        · 绝不假设 `_G` 是我们的（不写全局，除一个安装标记）；
--        · 挂钩子一律"接在已有函数后面"，并把已有函数还回去；
--        · 所有状态挂在模块表上，重复 install 直接返回同一个实例。
--
-- 设计约束（都是实机踩出来的，改之前先看 docs/physbone-status.md）：
--   · 引擎调用是主要成本 ⇒ 每帧只做必要的事，姿态没变就不写；
--   · 不能缓存引擎返回的句柄（0.1 秒就变 inf）；
--   · 对已销毁 Unit 调任何方法 = 原生 AV ⇒ 每帧先 `Unit.alive`；
--   · 场景图重建只看 `num_scene_graph_items`（`has_node` 会假翻）。
--
-- 观测（v1.1.0 起）：这一层必须能自证"我到底做了什么"。
-- 2026-11-01 那次"物理完全没生效"排查了整整两轮，卡点全在"日志里没有事实"：
-- 分不清是没进驱动块、进了但没写、写了但写错骨、还是根本没挂上。
-- 所以下面每一处"静默 return"都配了一条原因日志，并且**只在原因变化时**落盘
-- （每 20 帧一条同样的等待原因是刷屏，不是信息）。

local M = {}

-- 2.0.0：**多人局**。以前整条调度只认"一个玩家 avatar"，多出来的候选一律当成尸体；
--        于是队友一出现就被判成"玩家换人了"，会话全丢、重新挂到队友身上，自己身上反而没物理。
--        现在按玩家分组：每个活动玩家各自持有自己的会话，谁死了只收谁。
--        附：`World.units_by_resource` 直接列出所有玩家 avatar（一次调用，替代扫 2290 个 unit）；
--        `World.debug_camera_pose` 给出相机位置，用来排序（最近的那个就是自己）；
--        链数超预算时非首位玩家按 2 帧一次驱动（dt 累积补偿，不丢时间）。
--
-- 1.9.1：容器扫描窗口改成"按实际部署的最大 patch 序号 + 5"（以前写死 0..63，
--        装一堆 mod 时排在 63 之后的物理 mod 会被漏掉，日志还误报成"没做 embed"）。
-- 2.1.1：外置导出声明 Chef 的 render/shutdown/on_stop，日志走加载器允许的目录。
-- 2.1.2：从独立 VPK 参考骨选择挂点姿态，保留原生瞄准控制节点。
-- 2.1.3：按最终模型布局识别护甲；配置影子链先融合再映射挂点，记录 render 回读与双手诊断。
-- 2.3.1: test06 native v2 shipped-bind / setter-frame repair; scheduling unchanged.
-- 2.3.6: stable-name lookup, fair incremental scoring, live-world membership.
-- 2.3.7: single-v3 discovery/identity/scheduler port; legacy/dual stays 2.3.6.
-- 2.3.38: four hot-path cuts ported from R28 (IAS 2.0 comparison, P0-1..P0-4).
-- 2.3.39: game test of 2.3.38 found the four cuts were not all safe here:
--         * P0-2 fixed-step accumulator produced 0-step frames at 144 Hz and at 60 Hz
--           when dt arrived a hair below 1/60. A 0-step frame zeroed tip.maxSpeed2
--           without running stepTip, so the motion gate saw "static" next frame and
--           froze the chain for up to 120 frames: hair/skirt stopped moving, and VRD
--           child bones were carried upward by their still-driven parent each frame.
--           P0-2 is removed; frame_steps() always runs >= 1 substep (h = dt/steps).
--         * P0-3 was implemented as a closure inside M.update_tip, which allocated one
--           Closure + ~17 UpVal objects per unit per frame - GC got worse than the
--           baseline. It is now a module-level function (tip_step_chain) with a
--           resident counter table: still one pcall per chain, zero allocation.
--         * P0-1 driver input gate changes driver timing, so it is now opt-in
--           (options.driverInputGate, default false).
--         P0-4 (preallocated scratch, scalar step_spring, resident rel slots) stays.
-- Solvers, authored parameters, bind profiles and direct-v1 remain local.
M.VERSION = "2.3.40-r28.2.native-first-v22"

--- 安装标记用的全局键。只写这一个全局，且值就是模块本身（便于外部检查是否已装）。
local INSTALL_KEY = "__hd2physbone_runtime"

local Compat          -- physbone_compat 模块（require 或注入）
local S               -- stingray 命名空间
local state = nil     -- 运行状态；nil = 未安装
local originalRender  -- 挂载前的 render（链式调用，不吞掉别人）

-- ---------------------------------------------------------------------------
-- 小工具
-- ---------------------------------------------------------------------------

--- 默认日志路径。`options.logPath` 可覆盖，`options.log == false` 可彻底静默。
--- <para>
--- 2026-11-07 多路径回退：部署的 Chef 1.4.1 包内运行时身份是 `CowboyBingusModLoader`，
--- 旧组合器只认 `'Chef Shared Loader'` 字符串 ⇒ logPath 没传 ⇒ 回退 `%LOCALAPPDATA%`
--- ⇒ **被 loader 的 io 沙箱（lock_files/WDIR 白名单）静默拦截，游戏内零日志**。
--- 现在按顺序试：options.logPath → loader.log_directory（任何 loader，只要给了）→
--- LOCALAPPDATA。哪个能打开用哪个，并把实际路径记进首行。
--- </para>
local function defaultLogPath(options)
	if options and options.log == false then return nil end
	local candidates = {}
	if options and type(options.logPath) == "string" and #options.logPath > 0 then
		candidates[#candidates + 1] = options.logPath
	end
	-- 任何提供 log_directory 的 loader（Chef / Bingus / 其它同族）都在其白名单内。
	local loader = rawget(_G, "__hd2_loader")
	if type(loader) == "table" and type(rawget(loader, "log_directory")) == "string"
		and #rawget(loader, "log_directory") > 0 then
		candidates[#candidates + 1] = rawget(loader, "log_directory") .. "/hd2physbone_compact.log"
	end
	local base = os.getenv("LOCALAPPDATA")
	if type(base) == "string" and #base > 0 then candidates[#candidates + 1] = base .. "\\hd2physbone_compact.log" end
	for _, path in ipairs(candidates) do
		local ok, handle = pcall(io.open, path, "a")
		if ok and handle ~= nil then
			pcall(function() handle:close() end)
			return path
		end
	end
	return nil
end

--- 造一个 logger。返回 `log, context`。
--- <para>
--- 最新会话独立compact文件，90秒活动驱动窗口/128KiB上限。
--- 旧hd2physbone.log不改写；逐帧求解不受录制停止影响，错误限流。
local function makeLogger(options)
	local handle = nil
	local path = defaultLogPath(options)
	if path then
		local ok, h = pcall(io.open, path, "w")
		if ok then handle = h end
	end
	local debugEnabled = options ~= nil and options.debug == true
	local context = { frame = 0, bytes = 0, suppressed = 0, active = false }
    local maxSeconds=options.logRecordSeconds or 90
    local maxBytes=options.logMaxBytes or 131072
    assert(type(maxSeconds)=='number' and maxSeconds==maxSeconds and maxSeconds>=0 and maxSeconds<=3600,'invalid_log_duration')
    assert(type(maxBytes)=='number' and maxBytes==maxBytes and maxBytes>=8192 and maxBytes<=10485760,'invalid_log_size')
    local lastError={}
    local function now()
        local ok,v=pcall(function()return S.Application.time_since_launch()end)
        return ok and type(v)=='number' and v==v and v or 0
    end
	context.activate=function()if not context.started then context.started=now() end end
    local function emit(text,tail)
        if context.bytes+#text+1>(tail and maxBytes or maxBytes-1024) then context.suppressed=context.suppressed+1;return end
        context.bytes=context.bytes+#text+1
		if handle ~= nil then
			pcall(function() handle:write(text, "\n") handle:flush() end)
		end
		if debugEnabled then
			local real = rawget(_G, "print")
			if type(real) == "function" then pcall(real, text) end
		end
	end
	-- 会话头：实际落盘路径 + 版本，一眼分清"哪次会话、写到了哪"。
	-- 保留"时间戳 + 帧号"前缀（日志格式契约：runtime-harness 首行断言 + 时序可读性）。
	emit(string.format("%s f%-7d ==== 会话开始 %s | 运行时 %s | 日志路径: %s",
		os.date("%H:%M:%S"), 0, os.date("%Y-%m-%d %H:%M:%S"), M.VERSION or "?", path or "(无——所有候选路径都打不开)"))
	local function log(fmt, ...)
		if handle == nil and not debugEnabled then return end
        local t=now()
        if context.active and not context.started then context.started=t end
        local critical=fmt:find('[错误]',1,true) or fmt:find('[失败]',1,true) or fmt:find('[警告]',1,true)
        local expired=context.started and t-context.started>=maxSeconds
        if not critical and (expired or context.bytes>maxBytes-4096) then
            context.suppressed=context.suppressed+1
            if not context.stopped then
                context.stopped=true;emit(string.format('%s f%d pb log_stop seconds=%g bytes=%d',os.date('%H:%M:%S'),context.frame,maxSeconds,context.bytes))
            end
            return
        end
        if critical then
            local last=lastError[fmt]
            if last and t>=last and t-last<(options.logErrorIntervalSeconds or 2) then context.suppressed=context.suppressed+1;return end
            lastError[fmt]=t
        end
        local body = select("#", ...) > 0 and string.format(fmt, ...) or fmt
        body=body:gsub('%[physbone%]','pb')
        if #body>2048 then body='pb long_record bytes='..#body end
        emit(string.format("%s f%d %s", os.date("%H:%M:%S"), context.frame, body))
	end
	context.close=function()
        emit(string.format('%s f%d pb log_summary bytes=%d suppressed=%d',os.date('%H:%M:%S'),context.frame,context.bytes,context.suppressed),true)
        if handle then pcall(function()handle:flush();handle:close()end);handle=nil end
    end
    return log, context
end

local function try(...)
	local ok, a, b, c = pcall(...)
	if ok then return a, b, c end
	return nil, tostring(a)
end


local function readVector(S_, vector)
	if vector == nil then return nil end
	local ok, x, y, z = pcall(function() return S_.Vector3.to_elements(vector) end)
	if ok and type(x) == "number" and x == x then return x, y, z end
	return nil
end

local function hasNamedNode(S_, unit, name)
	if type(Compat.has_named_node) == "function" then return Compat.has_named_node(S_, unit, name) end
	local ok, has = pcall(S_.Unit.has_node, unit, name)
	if ok and has == true then return true end
	local made, id = pcall(function() return S_.Application.string_to_id32(name) end)
	if not made or id == nil then return false end
	local found, value = pcall(S_.Unit.has_node, unit, id)
	return found and value == true
end

--- `Unit.debug_name` 返回形如 `#ID[a0cc3d2318d9e237]` 的**实例**标识。
--- 这是运行时唯一可靠的"是不是同一个 unit"判据（`Unit.id` 对大量 unit 返回 nil）。
--- ⚠️ 只能对活着的 unit 调：销毁之后再读就是原生 AV，所以挂载时就要记下来。
local function unit_tag(S_, unit)
	local text = try(S_.Unit.debug_name, unit)
	if type(text) ~= "string" then return "?" end
	return text
end

--- 记一条"还没挂上"的原因。
--- 只在**原因变化**时落盘，重复次数留给心跳报——这样"一直卡在同一步"和"来回变"能区分开。
--- `detail` 里的数字会变（分数、节点数…），所以只在变化时打一次，不参与去重键。
local function note_wait(runtime, reason, detail)
	if runtime.waitReason == reason then
		runtime.waitRepeat = (runtime.waitRepeat or 0) + 1
		return
	end
	runtime.logger("[physbone][等待] %s%s", reason, detail ~= nil and ("：" .. detail) or "")
	runtime.waitReason = reason
	runtime.waitRepeat = 0
end

-- ---------------------------------------------------------------------------
-- 世界发现
-- ---------------------------------------------------------------------------

--- 主世界 + 它的 unit 列表。优先用上次记住的下标（省掉遍历所有世界）。
local function pickWorld(S_, cache)
	local worlds = try(S_.Application.worlds)
	if type(worlds) ~= "table" or #worlds == 0 then return nil, nil end
	local chosen, chosenUnits, chosenIndex
	-- A world index may now refer to a different preview/mission world. Compare the
	-- actual world handle in the fresh list before ever calling World.units on it.
	if cache.world ~= nil then
		for index = 1, #worlds do
			if worlds[index] == cache.world then
				local units = try(S_.World.units, worlds[index])
				if type(units) == "table" and #units >= 64 then
					chosen, chosenUnits, chosenIndex = worlds[index], units, index
				end
				break
			end
		end
	end
	if chosen == nil then
		local bestCount = -1
		for index = 1, #worlds do
			local units = try(S_.World.units, worlds[index])
			local count = type(units) == "table" and #units or -1
			if count > bestCount then
				chosen, chosenUnits, chosenIndex, bestCount = worlds[index], units, index, count
			end
		end
	end
	if cache.world ~= chosen then
		cache.settle, cache.readyWorld = nil, nil
		cache.cameraUsable, cache.cameraLogged, cache.cameraRetryAt = nil, nil, nil
	end
	cache.world, cache.worldIndex = chosen, chosenIndex
	return chosen, chosenUnits
end

--- 玩家 avatar 的资源路径。同一个角色的所有玩家共用这一个资源，所以
--- `World.units_by_resource(world, 路径)` **一次调用**就能把场上所有玩家列出来，
--- 不必再"扫 2290 个 unit 猜谁有动画状态机"。
---
--- 这也是"多人局只给一个人挂物理"的正解：我们从来不需要知道**哪个是我**，
--- 需要的是**哪些是玩家**——这个资源名就是那个答案。谁是第一位（自己）交给相机距离。
local DEFAULT_AVATAR_RESOURCE = "content/fac_helldivers/cha_avatar/avatar_helldiver"

--- 相机位置。只用于两件事：给玩家排序（最近的那个＝自己）、给驱动预算定优先级。
--- 读不到**不影响功能**（只是"谁是第一位"退回按 unit 顺序），所以任何一步失败都安静返回 nil，
--- 并记住别再试——每帧问一次注定失败的引擎调用纯属浪费。
local function cameraPosition(S_, world, cache)
	local frame = cache.frame or 0
	if cache.cameraUsable == false and frame < (cache.cameraRetryAt or 0) then return nil end
	local function unavailable()
		cache.cameraUsable, cache.cameraRetryAt = false, frame + 60
		return nil
	end
	local matrix = S_.Matrix4x4
	if type(matrix) ~= "table" or type(matrix.translation) ~= "function" then
		return unavailable()
	end
	local pose = try(S_.World.debug_camera_pose, world)
	if pose == nil then
		return unavailable()
	end
	local ok, value = pcall(matrix.translation, pose)
	if not ok then
		return unavailable()
	end
	local x, y, z = readVector(S_, value)
	if x == nil then
		return unavailable()
	end
	cache.cameraUsable, cache.cameraRetryAt = true, nil
	return x, y, z
end

--- 场上**所有**玩家 avatar。判据两级：
---   ① `World.units_by_resource(world, avatar 资源路径)` —— 精确、一次调用。
---   ② 拿不到（老版本没这个函数 / 资源路径变了）才退回全量扫描"有动画状态机 + 带 support_mg"。
--- 两种都要求"带 support_mg"：那是玩家 avatar 的挂点骨，人台/敌人没有。
local function findAvatars(S_, world, units, count, supportMg, minNodes, options, cache)
	local resource = options.avatarResource or DEFAULT_AVATAR_RESOURCE
	local live = {}
	for index = 1, #units do live[units[index]] = true end
	local byResource = nil
	if type(S_.World) == "table" and type(S_.World.units_by_resource) == "function" then
		byResource = try(S_.World.units_by_resource, world, resource)
	end

	local function collect(candidates, requireAnim)
		local list, seen, noAnim = {}, {}, 0
		for index = 1, #candidates do
			local unit = candidates[index]
			if unit ~= nil and live[unit] and seen[unit] == nil then
				seen[unit] = true
				if Compat.unit_alive(S_, unit) then
					local nodes = try(S_.Unit.num_scene_graph_items, unit)
					local animated = try(S_.Unit.has_animation_state_machine, unit) == true
					if type(nodes) == "number" and nodes >= minNodes
						and (supportMg == nil or hasNamedNode(S_, unit, supportMg)) then
						if requireAnim and not animated then
							noAnim = noAnim + 1
						else
							list[#list + 1] = { unit = unit, nodes = nodes }
						end
					end
				end
			end
		end
		return list, noAnim
	end

	local list, dropped = nil, 0
	if type(byResource) == "table" and #byResource > 0 then
		cache.avatarSource = "units_by_resource"
		-- 先要求"有动画状态机"：载具/人台这类同资源的东西通常没有状态机，这一条把它们挡在外面。
		list, dropped = collect(byResource, true)
		-- 但绝不因为这一条把所有人都挡掉：退回"只要有 support_mg 就算"。
		if #list == 0 then list, dropped = collect(byResource, false) end
	else
		cache.avatarSource = "scan"
		local scanned = {}
		for index = 1, count do
			local unit = units[index]
			if Compat.unit_alive(S_, unit) and try(S_.Unit.has_animation_state_machine, unit) == true then
				scanned[#scanned + 1] = unit
			end
		end
		list = collect(scanned, true)
	end
	-- 把"同资源但没有动画状态机"的数量报出来：实机里"某个队友没挂上"到底是没找到、
	-- 还是被这一条挡掉了，只有这个数字能分辨。
	cache.avatarDroppedNoAnim = dropped
	return list
end

--- 一趟扫完：**所有**玩家 avatar + 候选护甲件（存活、节点数够），
--- 每个护甲件归属到"离它最近的那个玩家"，按玩家顺序排序。
--- 返回 nil + 原因 表示"还没准备好"（场景在变 / 找不到目标），调用方下一拍再来。
local function discover(S_, cache, options, logger, runtime)
	local world, units = pickWorld(S_, cache)
	if world == nil or units == nil then return nil, nil, nil, nil, "读不到世界或 unit 列表" end
	local count = #units
	-- Enemies, effects and projectiles churn continuously in a multiplayer mission.
	-- Settle the target Unit layout below, never demand a stable global Unit count.
	cache.lastUnitCount = count
	local supportMg = "support_mg"
	local minNodes = options.minNodes or 90
	local maxAvatars = options.maxAvatars or 4

	-- ① 找全所有玩家。
	local avatars = findAvatars(S_, world, units, count, supportMg, minNodes, options, cache)
	if #avatars == 0 then
		cache.worldIndex = nil   -- 可能选错了世界，下一拍重新挑
		return nil, nil, nil, nil, string.format("没找到玩家 avatar（%d 个 unit，判据=%s%s）",
			count, tostring(cache.avatarSource),
			(cache.avatarDroppedNoAnim or 0) > 0
				and string.format("，另有 %d 个同资源 unit 因没有动画状态机被跳过", cache.avatarDroppedNoAnim)
				or "")
	end
	if (cache.avatarDroppedNoAnim or 0) > 0 and cache.avatarDroppedLogged ~= true then
		cache.avatarDroppedLogged = true
		logger(string.format(
			"[physbone][玩家] 找到 %d 个玩家；另有 %d 个同资源 unit 没有动画状态机，按载具/人台处理（跳过）",
			#avatars, cache.avatarDroppedNoAnim))
	end

	-- ② 位置 + 排序。相机距离最近的那个＝自己（第一人称时相机就在自己头上）。
	local camX, camY, camZ = cameraPosition(S_, world, cache)
	if cache.cameraLogged ~= true then
		cache.cameraLogged = true
		-- 这条只打一次：实机排查时"第一个到底是不是我"完全取决于它，
		-- 而 debug_camera_pose 在某些版本上返回的是开发自由相机，那种情况下排序会退化。
		logger(string.format("[physbone] 玩家排序依据：%s",
			camX ~= nil and "相机位置（最近的那个＝自己）" or "读不到相机 ⇒ 只按节点数排（功能不受影响）"))
	end
	for index = 1, #avatars do
		local avatar = avatars[index]
		local ax, ay, az = readVector(S_, try(S_.Unit.world_position, avatar.unit, 1))
		avatar.x, avatar.y, avatar.z = ax, ay, az
		if camX ~= nil and ax ~= nil then
			local dx, dy, dz = ax - camX, ay - camY, az - camZ
			avatar.cameraDistance = dx * dx + dy * dy + dz * dz
		end
	end
	table.sort(avatars, function(a, b)
		local da, db = a.cameraDistance, b.cameraDistance
		if da ~= nil and db ~= nil then return da < db end
		if da ~= nil then return true end
		if db ~= nil then return false end
		return (a.nodes or 0) > (b.nodes or 0)
	end)
	if #avatars > maxAvatars then
		-- 上限只防"某个场景里有几十个 avatar 资源实例"把预算吃光；正常对局是 1~4。
		for index = #avatars, maxAvatars + 1, -1 do table.remove(avatars, index) end
	end
	for index = 1, #avatars do
		avatars[index].order = index
		avatars[index].tag = nil   -- 实例名等真要挂载时再读（每个 unit 一次引擎调用）
	end

	-- ③ 护甲候选：扫一遍 unit。avatar 自己不进候选（它们是骨架，不是护甲件）。
	local avatarUnits = {}
	for index = 1, #avatars do avatarUnits[avatars[index].unit] = avatars[index] end

	-- Once per runtime; only inspect deployment files after finding a player.
	if R15.physical and not runtime.originalInventoryScanned then
		runtime.originalInventoryScanned = true
		local prefixes = __hd2_chef and {"data/"} or {"data/", "./data/", "../data/"}
		runtime.originalRigs = OriginalRigs.scan(Compat, R7Layouts, options, prefixes, logger)
	end
	local originals = R15.physical and runtime.originalRigs
	local withMg, withoutMg = {}, {}
	for index = 1, count do
		local unit = units[index]
		if avatarUnits[unit] == nil and Compat.unit_alive(S_, unit) then
			local nodes = try(S_.Unit.num_scene_graph_items, unit)
			local compactOriginal = type(nodes) == "number" and nodes >= 2 and nodes < minNodes
				and originals and originals[OriginalRigs.resource(S_, unit)] ~= nil
			if type(nodes) == "number" and (nodes >= minNodes or compactOriginal) then
				if hasNamedNode(S_, unit, supportMg) then
					withMg[#withMg + 1] = { unit = unit, nodes = nodes, mg = true, compactOriginal = compactOriginal }
				else
					withoutMg[#withoutMg + 1] = { unit = unit, nodes = nodes, mg = false, compactOriginal = compactOriginal }
				end
			end
		end
	end
	local armorList = withMg
	for _, candidate in ipairs(withoutMg) do
		armorList[#armorList + 1] = candidate
	end
	if #armorList == 0 then
		return nil, nil, nil, nil, string.format("没有候选护甲件（%d 个 unit，节点数门槛 %d）", count, minNodes)
	end

	-- ④ 归属：每个候选件属于**离它最近的那个玩家**。
	--    玩家那套护甲挂在 avatar 骨架上，位置几乎重合；队友的在队友身上；尸体/人台离谁都远。
	--    这一个不等式就是全部事实来源——不需要问"谁是主件"，也不会因为"多出来一个候选"就误判换人。
	for _, candidate in ipairs(armorList) do
		local ux, uy, uz = readVector(S_, try(S_.Unit.world_position, candidate.unit, 1))
		if ux ~= nil then
			local best, bestDistance = avatars[1], math.huge
			for index = 1, #avatars do
				local avatar = avatars[index]
				if avatar.x ~= nil then
					local dx, dy, dz = ux - avatar.x, uy - avatar.y, uz - avatar.z
					local distance = dx * dx + dy * dy + dz * dz
					if distance < bestDistance then best, bestDistance = avatar, distance end
				end
			end
			candidate.owner = best
			candidate.distance = bestDistance
		else
			candidate.owner = avatars[1]
			candidate.distance = math.huge
		end
	end
	table.sort(armorList, function(a, b)
		local oa = a.owner ~= nil and a.owner.order or 99
		local ob = b.owner ~= nil and b.owner.order or 99
		if oa ~= ob then return oa < ob end
		if a.mg ~= b.mg then return a.mg end
		return (a.distance or math.huge) < (b.distance or math.huge)
	end)
	return world, units, avatars, armorList
end

--- 从部署后的 patch 尾部读物理容器。返回 { { rig = ..., path = ... }, ... }。
--- 路径是"猜"的（运行时不知道 data 的绝对路径），所以多前缀都试一遍，成功后按相对名去重。
---
--- **扫描窗口按实际部署算，不写死。** patch 序号 = 这个 mod 在配置里的载入顺序：
--- 单独装一个物理 mod 时它是 `patch_0`，装了一大堆之后它可能是 `patch_87`。
--- 以前这里写死 `0..63`，于是"装一堆 mod 就找不到任何容器"——排在 63 之后的容器全被漏掉，
--- 日志还写着"来源模型可能没做 embed"，把问题指到了完全错误的方向。
---
--- 现在：先定出能打开的前缀 → 用倍增+二分问出最大序号（O(log N) 次探测）→ 扫 `0..最大+5`。
--- 那 +5 是余量：万一部署序列中间出现空洞（理论上不会，管理器每次从 0 连续重编），
--- 二分可能低估，多探五格兜住。
-- Registered-model consumer integration. Existing discovery/owner safety stays on.
local ConsumerRuntime={}
function ConsumerRuntime.close(runtime)
 local cp=Compat and Compat.consumer_api
 if cp and runtime.consumerContext then cp.close(runtime.consumerContext)end
 runtime.consumerContext=nil;runtime.consumerSerial=nil
end
function ConsumerRuntime.reset(runtime)
 local cp=Compat and Compat.consumer_api
 if not cp or runtime.options.consumerPlans==false then return end
 ConsumerRuntime.close(runtime)
 local files={};for _,f in ipairs(runtime.cache.consumerFiles or runtime.options.consumerFiles or{})do files[#files+1]={tocPath=f.tocPath or f.path,index=f.index or 0}end
 local ctx=cp.new(files,runtime.logger);ctx.world=runtime.world;runtime.consumerContext=ctx;runtime.consumerSerial=-1
 for _,s in ipairs(runtime.sessions or{})do if s.singleMainline then cp.unapply(s);s.consumerContext=nil end end
end
function ConsumerRuntime.watch(runtime)
 if runtime.consumerContext and runtime.consumerContext.world~=runtime.world then ConsumerRuntime.close(runtime)end
end
function ConsumerRuntime.bind(runtime,s)
 if not s.singleMainline or runtime.options.consumerPlans==false or not Compat.consumer_api then return end
 if not runtime.consumerContext then ConsumerRuntime.reset(runtime)end
 local ok,why=pcall(Compat.consumer_api.bind,runtime.consumerContext,s)
 if not ok then Compat.consumer_api.unapply(s);s.consumerPending=false;s.consumerReason="bind-error";runtime.logger("[physbone][CONSUMERS] full fallback bind-error=%s",tostring(why))end
end
function ConsumerRuntime.tick(runtime)
 local cp=Compat and Compat.consumer_api;if not cp then return end
 if runtime.options.consumerPlans==false then
  if runtime.consumerContext then for _,s in ipairs(runtime.sessions or{})do if s.singleMainline then cp.unapply(s);s.consumerPending=false end end;ConsumerRuntime.close(runtime)end
  return
 end
 local ctx=runtime.consumerContext
 if not ctx then
  ConsumerRuntime.reset(runtime);ctx=runtime.consumerContext;if not ctx then return end
  for _,s in ipairs(runtime.sessions or{})do if s.singleMainline then ConsumerRuntime.bind(runtime,s)end end
 end
 local ok,why=pcall(cp.tick,ctx,runtime.options.consumerHashBytesPerFrame)
 if not ok then
  runtime.logger("[physbone][CONSUMERS] full fallback proof-error=%s",tostring(why))
  for _,s in ipairs(runtime.sessions or{})do if s.singleMainline then cp.unapply(s);s.consumerPending=false end end
  ConsumerRuntime.close(runtime);return
 end
 if runtime.consumerSerial~=ctx.serial then
  runtime.consumerSerial=ctx.serial
  for _,s in ipairs(runtime.sessions or{})do if s.singleMainline and s.consumerPending then ConsumerRuntime.bind(runtime,s)end end
 end
end
function ConsumerRuntime.legitimate(s)return s.consumerMode=="empty"or s.consumerMode=="drivers"end
function ConsumerRuntime.hasWork(s)return not Compat.consumer_api or Compat.consumer_api.hasWork(s)end

local function loadCarriers(S_, cache, options, logger, runtime_)
	local archive = options.archiveId or "9ba626afa44a3aa3"
	-- R15: exponential backoff after a failed carrier discovery.
	local rt=runtime_ or{};local cp=rt.carrierProbe
	if cp==nil then cp={fails=0,next=0,carriers={}};rt.carrierProbe=cp end
	local f=rt.frame or 0
	if f<(cp.next or 0)then return cp.carriers or{}end
	cp.fails=(cp.fails or 0)+1;local probeFail=cp.fails

	local carriers = {}
	local seen = {}

	-- 老版本 compat 没有探测函数（外置包里两个文件总是一起生成，但玩家可能只更新了其中一个）。
	-- 缺了它就退回原来的固定窗口，至少不至于整条物理链路报错。
	local canProbe = type(Compat.detect_prefix) == "function"
		and type(Compat.find_max_patch_index) == "function"

	local prefixes = __hd2_chef and { "data/" } or { "data/", "data\\", "./data/", "../data/", "..\\data\\" }
	local poked = {}
	local consumerFiles, consumerSeen = {}, {}
	local scannedTo = -1
	for _, prefix in ipairs(prefixes) do
		if not canProbe or Compat.detect_prefix(archive, { prefix }) ~= nil then
			local maxIndex = options.maxPatchIndex
			if maxIndex == nil then
				local last = canProbe and Compat.find_max_patch_index(prefix, archive) or -1
				if last < 0 then
					maxIndex = canProbe and 5 or 63     -- 探不到就用老的固定窗口
				else
					maxIndex = last + 5
				end
			end
			if maxIndex > scannedTo then scannedTo = maxIndex end

			for index = 0, maxIndex do
				local toc = archive .. ".patch_" .. index
				if not consumerSeen[toc] then
					local handle = io.open(prefix .. toc, "rb")
					if handle ~= nil then
						handle:close(); consumerSeen[toc] = true
						consumerFiles[#consumerFiles + 1] = { tocPath = prefix .. toc, index = index }
					end
				end
				local relative = toc .. ".gpu_resources"
				if seen[relative] == nil then
					local handle = io.open(prefix .. relative, "rb")
					if handle ~= nil then
						handle:close()
						seen[relative] = true
						poked[#poked + 1] = prefix .. relative
						if not consumerSeen[toc] then
							consumerSeen[toc] = true
							consumerFiles[#consumerFiles + 1] = { tocPath = prefix .. toc, index = index }
						end
						local rig = Compat.load_rig({ prefix .. relative })
						if rig ~= nil and type(rig.bones) == "table" and #rig.bones > 0 then
							carriers[#carriers + 1] = { rig = rig, path = prefix .. relative }
						end
					end
				end
			end
		end
	end

	cache.consumerFiles = consumerFiles
	if #carriers > 0 then
		logger(string.format("[physbone] 读到 %d 份物理容器（扫了 patch 0..%d）", #carriers, scannedTo))
	elseif scannedTo >= 0 then if probeFail==1 or probeFail%8==0 then
		-- **把"扫了多大范围"写进日志。** 以前只有一句"可能没做 embed"，而真正的原因
		-- 往往在"扫的窗口不够大"：说了范围，下一次一眼就能分辨是哪种。
		logger(string.format(
			"[physbone] 没找到任何物理容器（扫了 patch 0..%d，%d 个 .gpu_resources 存在但都不含容器）",
			scannedTo, #poked)) end
	else
		logger("[physbone] 没找到任何物理容器（data 目录下没有这个归档的 patch 文件——游戏是否还没部署过？）")
	end

	if #carriers>0 then cp.fails=0;cp.next=0;cp.carriers=carriers
	else cp.carriers={}
	 local step=math.min(16,math.max(0,(cp.fails or 1)-1))
	 cp.next=f+math.min(1800,60*(2^step))
	end
	return carriers
end

-- ---------------------------------------------------------------------------
-- 挂载 / 卸载
-- ---------------------------------------------------------------------------

--- 就绪采样 + 增量挂载。
---
--- "增量"是这一版的核心：**只补新 unit、只释放主人已经不在的会话**。
--- 以前是"一有变化就把全部会话丢掉重挂"，多人局里那等于每次有人加入/复活都让所有人
--- 短暂失去物理（而且会把会话挂到错误的玩家身上）。
---
--- 返回 true 表示这一趟真的跑完了（不论有没有新挂上的），false 表示还在等场景稳定。
-- Single-HD2 policy ported from AssestinaR/HD2ModManager master
-- b78e63ebc77017aa6c70d52e0bf9e06e46360b92 (runtime 2.1.45).
-- Only discovery/identity/scheduling is shared with master. Compat, complete binds,
-- test16/Source2 repairs and legacy/native/direct numerical code remain unchanged.
local function isSingleRig(rig)
	if type(rig) ~= "table" or type(rig.drivers) ~= "table" or rig.drivers.version ~= 3 then return false end
	for _, bone in ipairs(rig.bones or {}) do
		if type(bone.name) == "string" and bone.name:match("^hd2n_%x+_") then return false end
	end
	return true
end

local RemotePhysics
local Single = (function()
	local function motion_sample(runtime, S_, unit)
		local track = runtime.motion
		if track == nil then
			track = setmetatable({}, { __mode = "k" })
			runtime.motion = track
		end
		if Compat.unit_alive(S_, unit) ~= true then return nil end
		local entry = track[unit]
		if entry == nil then
			entry = { moved = 0 }
			track[unit] = entry
		end
		local x, y, z = readVector(S_, try(S_.Unit.world_position, unit, 1))
		if x ~= nil then
			local last = entry.pos
			if last ~= nil then
				local dx, dy, dz = x - last[1], y - last[2], z - last[3]
				entry.moved = entry.moved + math.sqrt(dx * dx + dy * dy + dz * dz)
			end
			entry.pos = { x, y, z }
		end
		return entry
	end

	--- 这个 unit 是不是"跟着那个玩家走"的那一件。
	--- 返回 follows（true/false/nil=还没数据）、自身位移、主人位移。
	---
	--- 判据：主人的累计位移足够大（>5 cm，说明玩家真的动过）时，
	--- 候选自己的累计位移**至少要有主人的一半**才算"跟着"。人台是 0，直接出局。
	local function motion_follows(runtime, ownerUnit, unit)
		local track = runtime.motion
		if track == nil or ownerUnit == nil then return nil, 0, 0 end
		local selfEntry, ownerEntry = track[unit], track[ownerUnit]
		if selfEntry == nil or ownerEntry == nil then return nil, 0, 0 end
		local ownerMoved = ownerEntry.moved or 0
		if ownerMoved < 0.05 then return nil, selfEntry.moved or 0, ownerMoved end
		return (selfEntry.moved or 0) >= ownerMoved * 0.5, selfEntry.moved or 0, ownerMoved
	end

	--- 身份监视：定期采"谁在动"，并把"玩家动它不动"的件放掉。
	---
	--- 为什么放在每帧入口而不是 `tryAttach`（T21 抓到的）：`tryAttach` 只在"需要补挂"时才跑；
	--- 一旦挂好了就不再调用，于是那些在**有活动量数据之前**挂上去的人台会一直挂着。
	--- 身份纠正必须持续跑到分类稳定，所以在 drive 里按固定间隔跑。
	--- 成本：每 20 帧一次，每个玩家/会话各 1 次 `world_position`（纯读）。
	local function identity_watch(S_, runtime, proof)
		local options = runtime.options or {}
		if options.identityWatch == false then return end
		local every = math.max(2, math.floor(options.identityPollFrames or 20))
		local frame = runtime.frame or 0
		if (frame % every) ~= 0 then return end
		for index = 1, #(runtime.avatars or {}) do
			motion_sample(runtime, S_, runtime.avatars[index].unit)
		end
		local sessions = runtime.sessions or {}
		for index = 1, #sessions do if sessions[index].consumerMode ~= "empty" then motion_sample(runtime, S_, sessions[index].unit) end end
		if #sessions == 0 then return end

		local followCount = {}
		for _, session in ipairs(sessions) do
			if session.consumerMode ~= "empty" and ((proof and session.nativeFirst == proof) or motion_follows(runtime, session.owner, session.unit) == true) then
				local key = session.owner or false
				followCount[key] = (followCount[key] or 0) + 1
			end
		end
		local survivors, released, tags = {}, 0, nil
		for _, session in ipairs(sessions) do
			local key = session.owner or false
			-- 只在"这个主人确实有跟着动的件"时才放掉静止的那些 —— 玩家还没动过时一件都不放。
			if session.consumerMode ~= "empty" and not session.nativeFirst and motion_follows(runtime, session.owner, session.unit) == false and (followCount[key] or 0) > 0 then
				released = released + 1
				if tags == nil then tags = {} end
				if #tags < 4 then tags[#tags + 1] = tostring(session.unitTag) end
				if Compat.unit_alive(S_, session.unit) then pcall(Compat.release, session) end
			else
				survivors[#survivors + 1] = session
			end
		end
		if released > 0 then
			runtime.sessions = survivors
			runtime.logger("[physbone][识别] 放掉 %d 件「玩家动它不动」的件（人台/预览），剩 %d 件（%s）",
				released, #survivors, tags ~= nil and table.concat(tags, ",") or "")
		end
	end

	local function session_unit_live(runtime, unit)
		local units = runtime.liveUnits
		if units == nil then return true end
		for index = 1, #units do
			if units[index] == unit then return true end
		end
		return false
	end

	--- 丢掉失效会话。任何一个失效都意味着场景变了 ⇒ 必须重扫（不能"还剩几个就继续开"）。

	local function sched_settings(runtime)
		local options = runtime.options or {}
		return {
			fallback = options.schedFallback ~= false and options.schedFallback ~= 0,
			metres = options.schedFallbackMetres or 6,
			seconds = options.schedFallbackSeconds or 1,
			minInterval = options.schedMinIntervalSeconds or 1,
			fpLock = options.fpLock ~= false and options.fpLock ~= 0,
			fpLockMetres = options.fpLockMetres or 0.35,
			fpLockFrames = math.max(1, math.floor(options.fpLockFrames or 3)),
		}
	end


	local function nearest_avatar(S_, avatars, session)
		local sx, sy, sz = readVector(S_, try(S_.Unit.world_position, session.unit, 1))
		if sx == nil then return nil end
		local best, bestDistance = nil, math.huge
		for index = 1, #avatars do
			local avatar = avatars[index]
			if avatar.x ~= nil then
				local dx, dy, dz = sx - avatar.x, sy - avatar.y, sz - avatar.z
				local distance = dx * dx + dy * dy + dz * dz
				if distance < bestDistance then best, bestDistance = avatar, distance end
			end
		end
		return best
	end

	--- 按相机距离重排玩家顺序，并把每个会话重新归属。
	---@param forcePrimary any|nil 强制排第一的 avatar unit（第一人称锁定用）
	---@return number changed 归属真正发生变化的会话数
	local function redistribute(S_, runtime, why, forcePrimary)
		local avatars = runtime.avatars
		if avatars == nil or #avatars == 0 then return 0 end
		local camX, camY, camZ = cameraPosition(S_, runtime.world, runtime.cache or {})
		local haveCamera = camX ~= nil
		for index = 1, #avatars do
			local avatar = avatars[index]
			local ax, ay, az = readVector(S_, try(S_.Unit.world_position, avatar.unit, 1))
			avatar.x, avatar.y, avatar.z = ax, ay, az
			if haveCamera and ax ~= nil then
				local dx, dy, dz = ax - camX, ay - camY, az - camZ
				avatar.cameraDistance = dx * dx + dy * dy + dz * dz
			else
				avatar.cameraDistance = nil
			end
		end
		table.sort(avatars, function(a, b)
			local da, db = a.cameraDistance, b.cameraDistance
			if da ~= nil and db ~= nil then return da < db end
			if da ~= nil then return true end
			if db ~= nil then return false end
			return (a.nodes or 0) > (b.nodes or 0)
		end)
		-- 强制置顶：第一人称锁定的证据（水平距离≈0）比"总距离最近"强得多——
		-- 队友完全可以比你离相机更近，但他的水平分量不可能≈0。
		--
		-- **学到过"哪个是自己"就一直沿用。** 第三人称的相机在你身后约 4.5 m，
		-- 队友只要站得比相机离你更近，就会把你顶到 order>1，你的护甲被按 4~8 帧节流，
		-- 看起来就是"队友有物理、我没有"。而 F8 只是重跑同一个判据，所以按了没效果
		-- （2026-11-11 实机）。身份一旦被第一人称锁定学到，就让 F8 / 兜底重排都用它，
		-- 这两条路径才真正能把你恢复成最高权。
		local forced = forcePrimary
		if forced == nil and runtime.selfUnit ~= nil then forced = runtime.selfUnit end
		if forced ~= nil then
			for index = 1, #avatars do
				if avatars[index].unit == forced and index > 1 then
					local forcedAvatar = table.remove(avatars, index)
					table.insert(avatars, 1, forcedAvatar)
					break
				end
			end
		end
		for index = 1, #avatars do avatars[index].order = index end

		-- 最高权换人时说一声（只在真正的换人时打，避免刷屏）。
		-- 这段时间的排障全靠这一行：能直接看出"最高权是队友还是自己"。
		local primary = avatars[1]
		if primary ~= nil and runtime.primaryTag ~= primary.tag then
			runtime.primaryTag = primary.tag
			runtime.logger("[physbone][调度] 最高权=%s（相机距离 %.2f m%s）",
				tostring(primary.tag or "?"),
				primary.cameraDistance ~= nil and math.sqrt(primary.cameraDistance) or -1,
				(primary.unit == runtime.selfUnit) and "，已识别为自己" or "")
		end

		local changed, moved = 0, {}
		for _, session in ipairs(runtime.sessions or {}) do
			local best = nearest_avatar(S_, avatars, session)
			if best ~= nil then
				if session.owner ~= best.unit then
					changed = changed + 1
					moved[#moved + 1] = string.format("%s→%s", tostring(session.unitTag or "?"),
						tostring(best.tag or "?"))
					session.owner = best.unit
					session.ownerTag = best.tag or unit_tag(S_, best.unit)
				end
				session.ownerOrder = best.order
			end
		end
		-- 会话顺序也按新归属排：drive 里"第一位玩家不参与分帧"，靠的就是这个顺序
		table.sort(runtime.sessions or {}, function(a, b)
			return (a.ownerOrder or 99) < (b.ownerOrder or 99)
		end)

		runtime.avatars = avatars
		runtime.schedResets = (runtime.schedResets or 0) + 1
		runtime.schedLastResetFrame = runtime.frame
		-- 只在**真变了**的时候打日志：自由相机那种"附近谁都没有"的状态下，
		-- 这条规则会每秒触发一次，每次打一行就会把日志刷满，而且那些行没有任何信息量。
		if changed > 0 then
			runtime.logger("[physbone][调度] 重新分配（%s）：%d 个会话换了主人 %s%s",
				why, changed, table.concat(moved, " "),
				haveCamera and "" or "（相机不可读 ⇒ 只按节点数排，判据退化）")
		else
			runtime.schedNoop = (runtime.schedNoop or 0) + 1
		end
		return changed
	end

	--- 第一人称锁定：相机在自己根节点的**正上方** ⇒ **水平距离 ≈ 0**。
	--- <para>
	--- 实测（2026-11-11）：第一人称下"相机到自己根节点"的总距离稳定在 1.717~1.727 m
	--- （±5 mm），第三人称是 4.50~4.52 m。但**总距离不能当判据**：
	--- 队友站在你面前 1.7 m 处，总距离也是 1.7 m（相机在眼高、他的根在地面）。
	--- 真正伪造不了的是水平分量——别人的身体不可能站在你相机的那个点上（会碰撞）。
	--- 垂直分量对所有站在同层地面的人都约等于眼高，因此没有区分能力。
	--- </para>
	--- 语义：水平 < fpLockMetres 且连续 fpLockFrames 帧 ⇒ 锁定为"自己"；
	--- 若它当前不是最高权目标，立刻重排（不等 1 秒兜底）。
	local function fp_lock_watch(S_, runtime)
		local settings = sched_settings(runtime)
		if not settings.fpLock then return end
		local avatars = runtime.avatars
		if avatars == nil or #avatars == 0 then return end
		local camX, camY = cameraPosition(S_, runtime.world, runtime.cache or {})
		if camX == nil then return end
		local lockAvatar, lockH = nil, nil
		for index = 1, #avatars do
			local avatar = avatars[index]
			if avatar.x ~= nil then
				local dx, dy = avatar.x - camX, avatar.y - camY
				local h = math.sqrt(dx * dx + dy * dy)
				if h < settings.fpLockMetres and (lockH == nil or h < lockH) then
					lockAvatar, lockH = avatar, h
				end
			end
		end
		if lockAvatar == nil then
			runtime.fpLockFrames = 0
			runtime.fpLockUnit = nil
			return
		end
		if runtime.fpLockUnit ~= lockAvatar.unit then
			runtime.fpLockUnit = lockAvatar.unit
			runtime.fpLockFrames = 1
			runtime.fpLockH = lockH
			return
		end
		runtime.fpLockFrames = (runtime.fpLockFrames or 0) + 1
		runtime.fpLockH = lockH
		-- 只在"恰好达到帧数"时动作一次；动作后清零，这样万一又被判错还能再纠正。
		if runtime.fpLockFrames ~= settings.fpLockFrames then return end
		-- 学到"自己是谁"。**即使它已经是 order==1 也要记下来**：第三人称下队友可能把你顶掉，
		-- 之后 F8 / 兜底重排要靠这个身份把你抢回来（见 redistribute 里的沿用逻辑）。
		if runtime.selfUnit ~= lockAvatar.unit then
			runtime.selfUnit = lockAvatar.unit
			runtime.logger("[physbone][调度] 记住自己=%s（水平 %.3f m）⇒ 之后 F8 与兜底重排优先它",
				tostring(lockAvatar.tag or "?"), lockH)
		end
		if (lockAvatar.order or 99) == 1 then return end
		runtime.logger("[physbone][调度] 第一人称锁定（水平 %.3f m，%s）⇒ 立即重排",
			lockH, tostring(lockAvatar.tag or "?"))
		redistribute(S_, runtime, "第一人称锁定", lockAvatar.unit)
		runtime.fpLockFrames = 0
	end

	--- 兜底：**最高物理权单位**离开相机超过 `metres` 连续 `seconds` 秒 ⇒ 立刻重排。
	--- <para>
	--- 为什么用"它离相机远"而不是"别人离相机近"：前者只需要一次距离读取，
	--- 而且它把"观战即热点"这件事变成同一条规则的自然结果（相机换目标 ⇒ 1 秒后热点换人）。
	--- </para>
	--- 限流：最短间隔 `minInterval` 秒。**不做**"连续触发就停用"——持续触发恰恰说明
	--- 附近确实没有玩家（自由相机），此时每秒重排一次的代价（约 50 次引擎调用）
	--- 远小于它带来的正确性。连续没有变化时会自动退避，见下。
	local function scheduler_watch(S_, runtime, dt)
		local settings = sched_settings(runtime)
		if not settings.fallback then return end
		local avatars = runtime.avatars
		if avatars == nil or #avatars == 0 then return end
		local primary = avatars[1]
		if primary == nil or primary.unit == nil then return end
		local camX, camY, camZ = cameraPosition(S_, runtime.world, runtime.cache or {})
		if camX == nil then return end
		local ax, ay, az = readVector(S_, try(S_.Unit.world_position, primary.unit, 1))
		if ax == nil then return end
		local dx, dy, dz = ax - camX, ay - camY, az - camZ
		local distance = math.sqrt(dx * dx + dy * dy + dz * dz)

		if distance <= settings.metres then
			if (runtime.schedFar or 0) > 0 then runtime.schedFar = 0 end
			return
		end
		runtime.schedFar = (runtime.schedFar or 0) + (dt or (1 / 60))
		-- 退避期：判据仍然有效，但降到 1/10 的频率（附近确实没人时别每秒重排）。
		local need = settings.seconds
		if runtime.schedBackoffUntil ~= nil and runtime.frame < runtime.schedBackoffUntil then
			need = need * 10
		end
		if runtime.schedFar < need then return end

		-- 到点了。限流：上一次重置太近就再等等（保留累积值，下一帧会再试）。
		local last = runtime.schedLastResetFrame
		local since = last ~= nil and (runtime.frame - last) * (dt or (1 / 60)) or math.huge
		if since < settings.minInterval then return end

		runtime.schedFar = 0
		local changed = redistribute(S_, runtime, string.format("最高权单位距相机 %.1f m > %.0f m 持续 %.1f s",
			distance, settings.metres, settings.seconds))
		if changed == 0 then
			-- 连续多次重排都没有任何变化 ⇒ 附近确实没人（自由相机/空镜头）。
			-- 退避到 10 倍间隔，既保住正确性又不做无意义的每秒重排；有变化时立刻恢复。
			if (runtime.schedNoop or 0) >= 3 then
				runtime.schedBackoffUntil = runtime.frame
					+ math.floor(settings.minInterval * 10 * 120)
			end
		else
			runtime.schedNoop = 0
		end
	end

	--- 每帧只刷新"每个玩家到相机的距离"，**不重排、不重新归属**。
	--- 为什么要单独这一步：分档要看新鲜距离（一秒钟前的距离可能差出十几米），

	local function refresh_avatar_distances(S_, runtime)
		local avatars = runtime.avatars
		if avatars == nil or #avatars == 0 then return end
		local camX, camY, camZ = cameraPosition(S_, runtime.world, runtime.cache or {})
		if camX == nil then return end
		for index = 1, #avatars do
			local avatar = avatars[index]
			-- 防御：名单可能来自 `tryAttach`（同一帧），也可能被别处复用；这里再按指针确认一次。
			if avatar.unit ~= nil and session_unit_live(runtime, avatar.unit) then
				local ax, ay, az = readVector(S_, try(S_.Unit.world_position, avatar.unit, 1))
				if ax ~= nil then
					avatar.x, avatar.y, avatar.z = ax, ay, az
					local dx, dy, dz = ax - camX, ay - camY, az - camZ
					avatar.cameraDistance = dx * dx + dy * dy + dz * dz
				end
			end
		end
	end

	--- 会话所属玩家到相机的距离平方。只查上面刷新的缓存，**不**调引擎。
	local function owner_distance_sq(runtime, session)
		local owner = session.owner
		if owner == nil then return math.huge end
		local avatars = runtime.avatars
		if avatars == nil then return math.huge end
		for index = 1, #avatars do
			if avatars[index].unit == owner then return avatars[index].cameraDistance or math.huge end
		end
		return math.huge
	end

	--- 预算 → 两档步长（纯函数，可离线单测）。
	--- <para>
	--- 语义：**自己永远每帧**（不参与节流，这一条不可协商）；
	--- 6 m 内先保证 2 帧一次，链数真的很多时才退到 3 帧一次；
	--- 6 m 外从 4 帧起，吃紧时最多 8 帧一次。
	--- 估算方式按"链数/步长"分摊到每帧，和实测的"约 3.5 次引擎调用/链"线性对应。
	--- </para>
	---@return number nearStride, number farStride
	local function schedule_budget(primaryChains, nearChains, farChains, budget)
		if primaryChains + nearChains + farChains <= budget then return 1, 1 end
		local nearStride, farStride = 2, 4
		local function cost()
			return primaryChains + nearChains / nearStride + farChains / farStride
		end
		-- 阶梯加长（2026-11-12）：原来 far 最多 8、near 最多 3。四人局里自己那条动不了
		-- （primary 不参与节流），只靠 near≤3 / far≤8 压不到预算内 —— 船上全员 6 m 内时
		-- 实测会到 ~10 ms。把阶梯放长到 near≤6 / far≤16，才能把总链数拉回预算附近，
		-- 代价是远处队友的物理更稀（他们本来就看不见）。
		while cost() > budget do
			if farStride < 16 then
				farStride = math.min(16, farStride * 2)
			elseif nearStride < 6 then
				nearStride = math.min(6, nearStride + 1)
			else
				break
			end
		end
		-- 近处本来就没几条链时不必节流：让 6 m 内的队友完全每帧（那是他们最被看见的时候）
		if nearChains <= budget * 0.25 then nearStride = 1 end
		return nearStride, farStride
	end


	--- 手动重设的两条通道。**产品路径不得依赖外部脚本**（这套物理要随管理器分发给大量玩家），
	--- 所以按"零依赖优先"排列：
	---
	---   ① 调参文件里的 `schedReset`：写成**任意一个新的数字**就等于按了一次重置。
	---      零依赖、纯 Lua（读调参文件本来就有），玩家改一个数字即可，不需要任何额外程序。
	---   ② Stingray 自带的 `Keyboard` API（如果这个版本暴露了）——真正的一键热键。
	---      是否可用只能**实机探测**，探测结果打一行日志（见 probe_input）。
	--- 外部脚本写文件那条通道**已经删除**：玩家机器上不会有我们开发用的监听器。


-- Single-only fresh index adapter. Master also checks inventory membership;
-- retain that safety invariant, but avoid O(world units * single sessions).
-- Only active single Units and their <=4 avatars are indexed. Every callback
-- validates their actual slots in the CURRENT array; moved slots are rebuilt in
-- one inventory pass. A resource ID or a cached boolean cannot
-- prove that a pointer is safe; this check never dereferences a missing Unit.
local linear_unit_live = session_unit_live
local function indexed_unit_live(runtime, unit)
	local units = runtime.liveUnits
	local lookup = runtime.singleLiveIndex or runtime.liveUnitIndex
	if units == nil or lookup == nil then return linear_unit_live(runtime, unit) end
	local index = lookup[unit]
	if index ~= nil then return units[index] == unit end
	local watched = runtime.singleLiveWanted or runtime.liveUnitWanted
	if watched and watched[unit] then return false end
	-- Newly attached/discovered units were not in this callback's watched set.
	-- Check the fresh array, never treat an unindexed pointer as alive by default.
	return linear_unit_live(runtime, unit)
end
session_unit_live = indexed_unit_live

local api = { UPSTREAM_VERSION = "2.1.45", UPSTREAM_COMMIT = "b78e63ebc77017aa6c70d52e0bf9e06e46360b92",
	is_rig = isSingleRig, schedule_budget = schedule_budget, motion_follows = motion_follows, member = indexed_unit_live }

function api.active_only(runtime, registeredOnly)
	if runtime.options.singleMainline == false then return false end
	local found = false
	for _, session in ipairs(runtime.sessions or {}) do
		if not registeredOnly or not session.originalResource then
			if session.singleMainline ~= true then return false end
			found = true
		end
	end
	return found
end

function api.refresh_inventory(runtime)
	local prior = runtime.singleLiveIndex or {}
	runtime.singleLiveIndex, runtime.singleLiveWanted = nil, nil
	if runtime.singleState == nil or runtime.options.singleMainline == false or runtime.liveUnits == nil then return end
	local watched, active = {}, false
	for _, session in ipairs(runtime.sessions or {}) do
		if session.singleMainline then watched[session.unit], active = true, true end
	end
	if not active then return end
	for _, avatar in ipairs(runtime.avatars or {}) do watched[avatar.unit] = true end
	local lookup, shifted, remaining = {}, {}, 0
	for unit in pairs(watched) do
		local index = prior[unit]
		if index ~= nil and runtime.liveUnits[index] == unit then lookup[unit] = index
		else shifted[unit], remaining = true, remaining + 1 end
	end
	if remaining > 0 then
		for index = 1, #runtime.liveUnits do
			local unit = runtime.liveUnits[index]
			if shifted[unit] then
				lookup[unit], shifted[unit], remaining = index, nil, remaining - 1
				if remaining == 0 then break end
			end
		end
	end
	-- Some bindings can enumerate fresh userdata wrappers with native __eq but
	-- different table keys. Preserve master's equality-based membership check for
	-- unmatched handles rather than mistaking a hash-key miss for a dead Unit.
	if remaining > 0 then
		for unit in pairs(shifted) do
			for index = 1, #runtime.liveUnits do
				if runtime.liveUnits[index] == unit then lookup[unit] = index; break end
			end
		end
	end
	runtime.singleLiveIndex, runtime.singleLiveWanted = lookup, watched
end

-- A private scheduling projection avoids changing dual avatar order, stride or
-- mutable session fields. Only the original single session reaches Compat.update.
local function clear_projection_table(t)
	for key in pairs(t) do t[key] = nil end
end

-- Only private projection storage is reused. Never reuse engine inventory,
-- source sessions, avatar clones, or wrapper identity across different owners.
function api.clear_projection(runtime)
	local single = runtime.singleState
	if single then
		single.projectionBuffers, single.projectionScratch, single.projectionSlot = nil, nil, nil
	end
end

local function project(runtime, avatars)
	local single = runtime.singleState
	if single == nil then
		single = { matches = setmetatable({}, { __mode = "k" }),
			attemptAt = setmetatable({}, { __mode = "k" }), wrappers = {} }
		runtime.singleState = single
	end
	single.options, single.logger = runtime.options, runtime.logger
	single.frame, single.dt, single.world = runtime.frame, runtime.dt, runtime.world
	single.cache, single.liveUnits, single.liveUnitIndex = runtime.cache, runtime.liveUnits, runtime.singleLiveIndex
	single.liveUnitWanted = runtime.singleLiveWanted
	local scratch = single.projectionScratch
	if scratch == nil then
		scratch = { current = {}, seen = {}, present = {}, added = {} }
		single.projectionScratch = scratch
	end
	local buffers = single.projectionBuffers
	if buffers == nil then
		buffers = {
			{ owned = {}, wrappers = {}, sessions = {} },
			{ owned = {}, wrappers = {}, sessions = {} },
		}
		single.projectionBuffers = buffers
	end
	local slot = (single.projectionSlot or 0) % 2 + 1
	local nextBuffer, retired = buffers[slot], buffers[3 - slot]
	-- Clear the unpublished destination, never the source before reading it.
	clear_projection_table(nextBuffer.owned)
	clear_projection_table(nextBuffer.wrappers)
	clear_projection_table(nextBuffer.sessions)
	for _, map in pairs(scratch) do clear_projection_table(map) end
	local current = scratch.current
	for _, avatar in ipairs(avatars or runtime.avatars or {}) do current[avatar.unit] = avatar end
	local owned, seen = nextBuffer.owned, scratch.seen
	for _, avatar in ipairs(single.avatars or {}) do
		if current[avatar.unit] then owned[#owned + 1] = avatar; seen[avatar.unit] = true end
	end
	for _, avatar in ipairs(avatars or runtime.avatars or {}) do
		if not seen[avatar.unit] then
			local clone = {}; for key, value in pairs(avatar) do clone[key] = value end
			owned[#owned + 1] = clone
		end
	end
	for index, avatar in ipairs(owned) do
		local fresh = current[avatar.unit]
		avatar.nodes, avatar.tag, avatar.order = fresh.nodes, fresh.tag or avatar.tag, index
	end
	single.avatars = owned
	if single.selfUnit ~= nil and current[single.selfUnit] == nil then
		single.selfUnit, single.fpLockUnit, single.fpLockFrames = nil, nil, 0
	end
	local present, wrappers = scratch.present, nextBuffer.wrappers
	for _, session in ipairs(runtime.sessions or {}) do
		if session.singleMainline then
			local view = single.wrappers[session]
			if view == nil then view = setmetatable({ source = session }, { __index = session }) end
			view.owner, view.ownerTag = session.owner, session.ownerTag
			view.ownerOrder = session.singleOwnerOrder or session.ownerOrder
			present[view], wrappers[session] = true, view
		end
	end
	local sessions, added = nextBuffer.sessions, scratch.added
	for _, view in ipairs(single.sessions or {}) do
		if present[view] then sessions[#sessions + 1] = view; added[view] = true end
	end
	for _, session in ipairs(runtime.sessions or {}) do
		local view = wrappers[session]
		if view ~= nil and not added[view] then sessions[#sessions + 1] = view end
	end
	single.wrappers, single.sessions = wrappers, sessions
	single.projectionSlot = slot
	-- The retired output is no longer input. Empty it immediately so removal
	-- does not retain another generation of Unit/session references.
	clear_projection_table(retired.owned)
	clear_projection_table(retired.wrappers)
	clear_projection_table(retired.sessions)
	for _, map in pairs(scratch) do clear_projection_table(map) end
	return single
end

local function retry_at(single, at)
	if single.negativeRetryAt == nil or at < single.negativeRetryAt then single.negativeRetryAt = at end
end

function api.prepare(runtime, avatars, candidates, carriers)
	if runtime.options.singleMainline == false then return nil end
	local anySingle, onlySingle = false, #carriers > 0
	for _, carrier in ipairs(carriers) do
		if isSingleRig(carrier.rig) then anySingle = true else onlySingle = false end
	end
	if not anySingle then return nil end
	local single = project(runtime, avatars)
	local same = single.carrierEpoch ~= nil and #single.carrierEpoch == #carriers
	if same then
		for index, carrier in ipairs(carriers) do
			local prior = single.carrierEpoch[index]
			if prior.rig ~= carrier.rig or prior.path ~= carrier.path then same = false; break end
		end
	end
	if not same then
		single.matches, single.attemptAt = setmetatable({}, { __mode = "k" }), setmetatable({}, { __mode = "k" })
		single.carrierEpoch = {}
		ConsumerRuntime.reset(runtime)
		for index, carrier in ipairs(carriers) do single.carrierEpoch[index] = { rig = carrier.rig, path = carrier.path } end
	end
	single.onlyCarriers, single.negativeRetryAt = onlySingle, nil
	single.lastDiscoverFrame = runtime.frame
	-- As in master, sample on discovery as well as the persistent identity watch.
	for _, avatar in ipairs(avatars) do motion_sample(single, S, avatar.unit) end
	for _, candidate in ipairs(candidates) do motion_sample(single, S, candidate.unit) end
	return single
end

function api.retry(single, at) retry_at(single, at) end

function api.next_reconcile(runtime, proposed)
	local single = runtime.singleState
	local at = single and single.negativeRetryAt
	if at ~= nil and (proposed == nil or at < proposed) then proposed = at end
	if single then single.negativeRetryAt = nil end
	return proposed
end

-- Accept only a recent proof transmitted by the native-first avatar addon.
-- No scene scan or writes here; normal world/liveness/layout/visibility checks
-- and the authored VRD contracts still gate the actual attach and update.
function api.handoff_parts(runtime, world, avatars)
    local proof = R8Lifecycle:handoff(world, runtime.lastTime)
    if not proof or not R8Lifecycle:member(proof.owner) then return nil end
    for _, avatar in ipairs(avatars) do
        if avatar.unit == proof.owner then return proof, avatar end
    end
end

function api.handoff_part(proof, candidate)
    if not proof then return nil end
    for _, row in ipairs(proof.parts) do
        if type(row) == "table" and row.unit == candidate.unit then
            if row.count ~= candidate.nodes then return nil, true end
            local ok, id = pcall(function() return S.IdString64.to_hex(S.Unit.resource_name(candidate.unit)):lower() end)
            if not ok or id ~= row.id then return nil, true end
            if R7Layouts[id] and R7Layouts[id].profile then return proof end
            return nil
        end
    end
end

function api.filter_plan(runtime, plan, proof)
	local single = runtime.singleState
	if single == nil or runtime.options.singleMainline == false then return plan end
	local candidates, acceptedByOwner = {}, {}
    -- If this owner has a validated transaction, do not use its fallback slot
    -- for a rejected preview merely because its real parts have deferred scores.
    if proof then acceptedByOwner[proof.owner] = 1 end
	for _, entry in ipairs(plan) do if entry.singleMainline then candidates[#candidates + 1] = entry end end
	-- Cached already-attached units must count as evidence, too. They need not be
	-- reattached merely to keep an un-following preview from the nearest fallback.
	for _, view in ipairs(single.sessions or {}) do
		if motion_follows(single, view.owner, view.unit) ~= false and view.owner ~= nil then
			acceptedByOwner[view.owner] = (acceptedByOwner[view.owner] or 0) + 1
		end
	end
	table.sort(candidates, function(a, b)
		local da, db = a.distance2 or math.huge, b.distance2 or math.huge
		if da ~= db then return da < db end
		return tostring(a.tag) < tostring(b.tag)
	end)
	local rejected = {}
	for _, entry in ipairs(candidates) do
		local owner = entry.owner and entry.owner.unit
		local accept = (entry.nativeFirst ~= nil and not entry.originalResource) or motion_follows(single, owner, entry.unit) ~= false
		rejected[entry] = not accept
		if accept and owner ~= nil then acceptedByOwner[owner] = (acceptedByOwner[owner] or 0) + 1 end
	end
	-- Exact master fallback: never leave an owner with zero accepted units solely
	-- because motion data rejected every candidate. No arbitrary per-unit cap.
	for _, entry in ipairs(candidates) do
		local owner = entry.owner and entry.owner.unit
		if owner ~= nil and (acceptedByOwner[owner] or 0) == 0 and rejected[entry] then
			rejected[entry], acceptedByOwner[owner] = false, 1
		end
	end
	local kept = {}
	for _, entry in ipairs(plan) do if rejected[entry] ~= true then kept[#kept + 1] = entry end end
	return kept
end

function api.invalidate(runtime, session)
	local single = runtime.singleState
	if single ~= nil and session.singleMainline then
		single.matches[session.unit], single.attemptAt[session.unit] = nil, nil
		single.wrappers[session] = nil
	end
end

-- Read-only first-person entry proof, then an immutable per-Unit identity latch.
-- A retained FP graph, FOV, camera-nearest avatar or mouse button is NOT proof.
local FP_RESOURCE = "content/fac_helldivers/fp_cha_avatar/fp_cha_avatar"
local FP_RESOURCE_ID = "d0cf4d493ca08bed"
local function ads_pose(fn, ...)
 if type(fn) ~= "function" or not S.Matrix4x4 or type(S.Matrix4x4.to_elements) ~= "function" then return nil end
 local ok, values = pcall(function(...) return {S.Matrix4x4.to_elements(fn(...))} end, ...)
 if not ok or #values ~= 12 then return nil end
 for _, value in ipairs(values) do if type(value) ~= "number" or value ~= value or math.abs(value) >= 1e12 then return nil end end
 return values
end
local function ads_camera_match(a, b)
 local dx,dy,dz=a[10]-b[10],a[11]-b[11],a[12]-b[12]
 if dx*dx+dy*dy+dz*dz > .08*.08 then return false end
 -- Same entry proof as production native_first_person_guard 1.0.0: camera
 -- positions agree; bone/view bases may use different native camera axes.
 return true
end
local function ads_named_node(unit, name, count)
 if type(Compat.resolve_named_node)=="function" then return Compat.resolve_named_node(S, unit, name, count) end
 if try(S.Unit.has_node, unit, name)==true then
  local node=try(S.Unit.node, unit, name)
  if type(node)=="number" and node>=1 and node<=count then return node end
 end
 return nil
end
local function ads_first_person_view(runtime)
 if not S.World or type(S.World.units_by_resource)~="function" or not S.Unit or type(S.Unit.world_pose)~="function" then return nil end
 local worlds=try(S.Application.worlds)
 if type(worlds)~="table" or #worlds>64 then return nil end
 local main=ads_pose(S.World.debug_camera_pose,runtime.world)
 if main==nil then return nil end
 local seen={}
 for _,world in ipairs(worlds) do
  local graphs=try(S.World.units_by_resource,world,FP_RESOURCE)
  if type(graphs)=="table" and #graphs<=8 then
   for _,unit in ipairs(graphs) do
    if not seen[unit] and Compat.unit_alive(S,unit)==true then
     seen[unit]=true
     local resource=try(S.Unit.resource_name,unit)
     local hex=resource and S.IdString64 and try(S.IdString64.to_hex,resource)
     if type(hex)=="string" and hex:lower():gsub("^0x","")==FP_RESOURCE_ID then
      local count=try(S.Unit.num_scene_graph_items,unit)
      -- Only READ the verified native root/camera prefix. Appended Source outputs
      -- do not authorize any writes or borrow a different model's bind/profile.
      if type(count)=="number" and count>=63 and ads_named_node(unit,"root",count)==5 and ads_named_node(unit,"camera",count)==51 then
       if Compat.unit_alive(S,unit)==true then
        local camera=ads_pose(S.Unit.world_pose,unit,51)
        if camera and ads_camera_match(main,camera) then return main end
       end
      end
     end
    end
   end
  end
 end
 return nil
end
local function ads_note(runtime, status, unit, checks)
 local message=string.format("[physbone][ADS_ONCE] variant=A status=%s instance=%s checks=%d frame=%d\n",status,tostring(unit or "-"),checks or 0,runtime.frame or 0)
 runtime.logger("%s",message:gsub("\n$",""))
 if runtime.options.log==false then return end
 if runtime.adsLog==nil and not runtime.adsLogFailed then
  local path=runtime.options.logPath
  if type(path)=="string" then path=path:gsub("[^/\\]+$","hd2physbone_A_identity.log") end
  if path then local ok,handle=pcall(io.open,path,"w");if ok and handle then runtime.adsLog=handle else runtime.adsLogFailed=true end end
 end
 if runtime.adsLog and (runtime.adsLogBytes or 0)<32768 then
  runtime.adsLog:write(os.date("%Y-%m-%d %H:%M:%S")," ",message);runtime.adsLog:flush()
  runtime.adsLogBytes=(runtime.adsLogBytes or 0)+#message+21
 end
end
function api.sample_ads_once(runtime, single)
 local proof=single.adsIdentity
 if proof==nil then proof={checks=0,probes=0,consecutive=0};single.adsIdentity=proof;single.physicsEpoch=(single.physicsEpoch or 0)+1 end
 -- Single.project/prune already checks fresh avatar membership. This is only a
 -- numeric/instance latch check: no camera, FP graph, node or position queries.
 if proof.owner~=nil and single.selfUnit==proof.owner then return true end
 if proof.owner~=nil then
  ads_note(runtime,"WAIT_AIM_NEW_INSTANCE",nil,proof.checks)
  proof.owner,proof.candidate,proof.lastProbe,proof.consecutive=nil,nil,nil,0
  single.physicsEpoch=(single.physicsEpoch or 0)+1
 end
 local every=math.max(1,math.floor(runtime.options.firstPersonIdentityPollFrames or 20))
 if proof.lastProbe and runtime.frame-proof.lastProbe<every then return false end
 proof.lastProbe=runtime.frame;proof.probes=proof.probes+1
 local camera=ads_first_person_view(runtime)
 if camera==nil then proof.candidate,proof.consecutive=nil,0;return false end
 -- Owner identification happens ONLY after the real FP camera matched the main
 -- view. Require a UNIQUE current TP avatar, not nearest rank/name/resource.
 proof.checks=proof.checks+1
 local selected,matched=nil,0
 for _,avatar in ipairs(single.avatars or {}) do
  if Compat.unit_alive(S,avatar.unit)==true then
   local x,y=readVector(S,try(S.Unit.world_position,avatar.unit,1))
   if x~=nil then local dx,dy=x-camera[10],y-camera[11]
    if dx*dx+dy*dy<.35*.35 then selected,matched=avatar.unit,matched+1 end
   end
  end
 end
 if matched~=1 then proof.candidate,proof.consecutive=nil,0;return false end
 if proof.candidate==selected then proof.consecutive=proof.consecutive+1 else proof.candidate,proof.consecutive=selected,1 end
 if proof.consecutive<3 then return false end
 proof.owner,single.selfUnit=selected,selected
 single.physicsEpoch=(single.physicsEpoch or 0)+1
 redistribute(S,single,"首次第一人称瞄准确认（仅一次）",selected)
 ads_note(runtime,"LOCKED_NO_MORE_ID_CHECKS",selected,proof.checks)
 return true
end

function api.tick(runtime, proof)
	if runtime.options.singleMainline == false then return end
	local haveSingle = false
	for _, session in ipairs(runtime.sessions or {}) do if session.singleMainline then haveSingle = true; break end end
	if not haveSingle then return end
	local single = project(runtime)
	-- Camera retry uses cache.frame. It must advance even when the single
	-- roster is stable and discovery no longer runs every 60 frames.
	single.cache.frame = runtime.frame
	local formal = runtime.options.singleFormalPolicy ~= false
	if formal then
		local scene,changed=RemotePhysics.scene(runtime,single)
		if changed then ads_note(runtime,scene=="ship" and "SHIP_VRD_ENABLED" or (scene=="mission" and "MISSION_WAIT_AIM" or "UNKNOWN_SCENE_RESTRICTED"),nil,0) end
		-- R15: first-person ADS physics enable removed; toggle keys govern physics.
		if scene=="ship" or RemotePhysics.DEFAULT == "remote-no-vrd" then refresh_avatar_distances(S, single) end
	else refresh_avatar_distances(S, single) end
	-- Existing preview/follower cleanup is NOT a local-player identity check.
	-- Preserve the accepted motion-based removal of stationary ship previews.
	local ok, err = pcall(identity_watch, S, single, proof)
	if not ok and not single.identityErrorLogged then
		single.identityErrorLogged = true
		runtime.logger("[physbone][单骨架] 主线身份监视失败：%s", tostring(err))
	end
	if not formal then scheduler_watch(S, single, runtime.dt) end -- R15: FP lock removed
	local primaryChains, nearChains, farChains = 0, 0, 0
	local budget = runtime.options.maxChainsPerFrame or 600
	local nearMetres = sched_settings(single).metres
	local nearLimit2 = nearMetres * nearMetres
	local keep = {}
	for index, view in ipairs(single.sessions) do
		keep[view.source] = true
		local chains = #(view.sessions or {})
		local r17drv = (view.evaluateDrivers ~= false and view.singleRemoteVrdExcluded ~= true and view.vrdPolicyBlocked ~= true) and #(view.drivers or {}) or 0
		if view.consumerMode == "drivers" then chains = r17drv else chains = chains + r17drv end
		local r15c=rawget(_G,'__HD2_R15_CONTROL');local r15p=r15c==nil or r15c.physical~=false
  if (not r15p) or (formal and single.sceneMode~="ship" and RemotePhysics.DEFAULT == "self-only" and (view.ownerOrder or 99)>1) then
			-- Excluded remote/unknown chains are retained for lifecycle, not budget.
		elseif (view.ownerOrder or 99) <= 1 or runtime.cache.cameraUsable ~= true then primaryChains = primaryChains + chains
		elseif owner_distance_sq(single, view) <= nearLimit2 then nearChains = nearChains + chains
		else farChains = farChains + chains end
	end
	local nearStride, farStride = schedule_budget(primaryChains, nearChains, farChains, budget)
	if single.nearStride ~= nearStride or single.farStride ~= farStride then
		single.nearStride, single.farStride = nearStride, farStride
		runtime.logger("[physbone][单骨架主线预算] 自己 %d 链/帧（不分帧）；%.0f m 内 %d 链/步长 %d；远处 %d 链/步长 %d；预算 %d",
			primaryChains, nearMetres, nearChains, nearStride, farChains, farStride, budget)
	end
	for index, view in ipairs(single.sessions) do
		local source = view.source
		source.owner, source.ownerTag, source.singleOwnerOrder = view.owner, view.ownerTag, view.ownerOrder
		if formal and not source.nativeFirstHeld then source.ownerOrder = view.ownerOrder; RemotePhysics.bind(single, source) end
		local stride = 1
		if (view.ownerOrder or 99) > 1 and runtime.cache.cameraUsable == true then
			stride = owner_distance_sq(single, view) <= nearLimit2 and nearStride or farStride
		end
		source.singleStride, source.singleDispatchIndex = stride, index
		source.singleDue = stride <= 1 or ((runtime.frame + index) % stride) == 0
		if single.driveHoldUntil ~= nil and runtime.frame < single.driveHoldUntil then source.singleDue = false end
		if source.singleRemotePhysicsExcluded == true then source.singleDue, source.pendingDt = false, 0 end
	end
	local survivors = {}
	for _, session in ipairs(runtime.sessions) do
		if not session.singleMainline or keep[session] then survivors[#survivors + 1] = session
		else single.wrappers[session] = nil end
	end
	runtime.sessions = survivors
	runtime.singlePrimaryChains, runtime.singleNearChains, runtime.singleFarChains = primaryChains, nearChains, farChains
end

return api
end)()

M.SINGLE_UPSTREAM_VERSION = Single.UPSTREAM_VERSION
M.SINGLE_UPSTREAM_COMMIT = Single.UPSTREAM_COMMIT
M.LEGACY_SKELETON_VERSION = "2.3.6"
-- Policy hooks for isolated tests; never install another render callback.
M.single_policy = Single

-- Formal single-skeleton policies: ship VRD bypass, mission one-time ADS identity.
-- Formal single-skeleton policies: ship VRD bypass, mission one-time ADS identity.
RemotePhysics={REVISION="ship-vrd-mission-ads-v2",DEFAULT="self-only"}
-- Positive ship/mission classification. Do not infer ship just from "not aiming".
function RemotePhysics.scene(runtime,single)
 local context=runtime.options.sceneContext
 local main=runtime.world
 local mission,worldId
 if type(context)=="table" then
  if type(context.world)=="function" then main=try(context.world) end
  if type(context.in_mission)=="function" then mission=try(context.in_mission) end
  if type(context.world_id)=="function" then worldId=try(context.world_id) end
 end
 local cache=single.sceneCache or {};single.sceneCache=cache
 local mode=cache.mode
 local frame=runtime.frame or 0
 if cache.world~=main or cache.mission~=mission or cache.worldId~=worldId or not cache.frame or frame<cache.frame or frame-cache.frame>=30 then
  local levels
  if main~=nil then
   if S.World and type(S.World.num_levels)=="function" then levels=try(S.World.num_levels,main) end
   -- Chef API revision is a NUMBER. Its documented guarded native helper is call.
   if levels==nil and type(context)=="table" and type(context.call)=="function" then levels=try(context.call,"World.num_levels",main) end
  end
  mode="unknown"
  if main~=nil and type(levels)=="number" and levels==math.floor(levels) then
   if levels>10 then mode="mission" elseif levels==1 or levels==2 then mode="ship" end
  elseif main~=nil and mission==true then mode="mission"
  elseif main~=nil and type(context)=="table" and type(context.on_ship)=="function" and try(context.on_ship)==true then mode="ship"
  elseif main~=nil and mission==false and type(worldId)=="number" and worldId>0 and cache.missionSeenId~=worldId then
   -- Missing native level API: only a stable, newly classified non-mission from
   -- the loader may be a ship. A temporary mission "checking" false is UNKNOWN.
   mode="ship"
  end
  if mode=="mission" and worldId~=nil then cache.missionSeenId=worldId end
  cache.world,cache.worldId,cache.mission,cache.frame,cache.mode=main,worldId,mission,frame,mode
 end
 local changed=single.sceneMode~=mode
 if changed then
  single.sceneMode=mode
  single.physicsEpoch=(single.physicsEpoch or 0)+1
  -- A ship is never an ADS identity source. Scene transitions must not carry a
  -- ship-wide VRD bypass or a prior scene's learned owner into a new mission.
  single.selfUnit,single.adsIdentity,single.fpLockUnit,single.fpLockFrames=nil,nil,nil,0
 end
 return mode,changed
end

function RemotePhysics.bind(single,session)
 if session.singleMainline~=true or single.options.singleFormalPolicy==false then return end
 local ctl=rawget(_G,'__HD2_R15_CONTROL')
 local physOn=ctl==nil or ctl.physical~=false;local vrdOn=ctl==nil or ctl.vrd~=false
 local epoch=single.physicsEpoch or 0
 if session.singleFormalEpoch==epoch and session.singleFormalOwner==session.owner and session.r15PhysOn==physOn and session.r15VrdOn==vrdOn then return end
 local ship=single.sceneMode=="ship"
 local own=(session.ownerOrder or 99)<=1
 if session.singleRemoteBaseEvaluateDrivers==nil then session.singleRemoteBaseEvaluateDrivers=session.evaluateDrivers~=false end
 local springOff=(not ship and RemotePhysics.DEFAULT=="self-only" and not own) or not physOn
 local vrdOff=(not ship and not own) or not vrdOn
 session.r15PhysOn,session.r15VrdOn=physOn,vrdOn
 if Compat.single_remote_policy_transition then
  local ok,why=pcall(Compat.single_remote_policy_transition,session,springOff,vrdOff)
  if not ok and not session.singleFormalErrorLogged then session.singleFormalErrorLogged=true;single.logger("[physbone][FORMAL] transition-error=%s",tostring(why)) end
 end
 session.singleRemotePhysicsExcluded=springOff
 session.singleRemoteVrdExcluded=vrdOff
 session.singleRemoteIsSelf,session.singleRemoteIsRemote=own,not own
 session.evaluateDrivers=session.singleRemoteBaseEvaluateDrivers and not vrdOff
 session.singleFormalEpoch,session.singleFormalOwner=epoch,session.owner
 if session.singleRemotePhysicsExcluded then session.pendingDt,session.singleDue=0,false end
end
function RemotePhysics.frame(runtime)
 runtime.remoteFrameDriverWrites,runtime.selfFrameDriverWrites=0,0
end
M.FORMAL_PHYSICS_VARIANT="A"
M.REMOTE_PHYSICS_POLICY=RemotePhysics.DEFAULT
M.IDENTITY_POLICY="first-person-aim-once-v1"
M.SCENE_POLICY=RemotePhysics.REVISION
M.remote_physics_policy=RemotePhysics


local function tryAttach(runtime)
	local options, cache = runtime.options, runtime.cache
	local frame = runtime.frame
	cache.frame = frame
	local world, units, avatars, armorList, reason = discover(S, cache, options, runtime.logger, runtime)
	if world == nil or armorList == nil or avatars == nil then
		note_wait(runtime, reason or "发现目标失败（未给出原因）")
		return false
	end
	if __hd2_chef and type(__hd2_loader.world)=='function'and __hd2_loader.world()~=world then return false end
    R8Lifecycle:inventory(world,units)
    local armor = armorList[1]

	local nodeCount = try(S.Unit.num_scene_graph_items, armor.unit)
	if type(nodeCount) ~= "number" or (nodeCount < 10 and not armor.compactOriginal) then
		note_wait(runtime, "主件节点数异常", tostring(nodeCount))
		return false
	end
	local sample = readVector(S, try(S.Unit.world_position, armor.unit, 1))
	if sample == nil then
		note_wait(runtime, "主件世界坐标读不到")
		return false
	end

	-- 两次采样一致 ⇒ 加载/传送/换装已经结束。间隔太短容易在动画还没落位时就 attach。
	-- ⚠️ 采样一旦记下就**不要每帧覆盖**，否则 (frame - previous.frame) 永远是 1，永远等不到。
	-- 这一步是正常路径（10 帧内必然过去），所以不记等待原因，免得盖掉真正的卡点。
	if cache.readyWorld ~= world then
		local settleFrames = options.settleFrames or 10
		local previous = cache.settle
		if previous == nil or previous.nodes ~= nodeCount or previous.unit ~= armor.unit then
			cache.settle = { x = sample, frame = frame, nodes = nodeCount, unit = armor.unit }
			return false
		end
		if (frame - previous.frame) < settleFrames then return false end
		cache.settle, cache.readyWorld = nil, world
	end
	runtime.world = world

	-- 逐 unit 选容器：每个 unit 只认"全命中"的那一份，没有就跳过（宁可不驱动也不写错参数）。
	-- `options.carriers` 可以直接注入（测试 / 由管理器把容器内容传进来时用），省掉扫盘。
	local carriers = runtime.carriers or {}
	if #carriers == 0 and options.carriers ~= nil then
		carriers = options.carriers
		runtime.carriers = carriers
	end
	if #carriers == 0 then local eb=r15_embedded_carriers(Compat) if eb and #eb>0 then carriers=eb else carriers=loadCarriers(S,cache,options,runtime.logger,runtime)end runtime.carriers=carriers end
	local allowPartial = options.allowPartial == true
	-- 只挂**离它那个玩家**近的护甲件。为什么必须过滤：阵亡后尸体留在原地、unit 一直活着，
	-- 而复活点常在别处 ⇒ 不过滤的话会把尸体也一起挂上（既浪费，也让"给尸体关物理"落空）。
	-- 注意距离是"到**它自己那个玩家**"的：队友的护甲离队友近，不该因为离我远就被丢掉。
	local maxDist = options.maxArmorDistance == nil and 5.0 or options.maxArmorDistance
	local maxDist2 = maxDist > 0 and (maxDist * maxDist) or nil
	local nearCandidates, farCount = {}, 0
	local nativeFirst, nativeOwner = Single.handoff_parts(runtime, world, avatars)
	local eligibleHandoff
	for _, candidate in ipairs(armorList) do
		if R8Lifecycle:candidate(candidate.unit, R15.physical and runtime.originalRigs, candidate.nodes) and (maxDist2 == nil or candidate.distance == nil or candidate.distance <= maxDist2) then
            local binding, changed = Single.handoff_part(nativeFirst, candidate)
            if not changed then
                candidate.nativeFirst = binding
                if binding then candidate.owner, eligibleHandoff = nativeOwner, binding end
                nearCandidates[#nearCandidates + 1] = candidate
            end
		else
			farCount = farCount + 1
		end
	end
	if farCount > 0 then
		local last = runtime.farLog
		if last == nil or last.count ~= farCount or frame - last.frame >= 300 then
			runtime.farLog = { count = farCount, frame = frame }
			runtime.logger("[physbone] 跳过 %d 个离它所属玩家超过 %.1f m 的护甲件（尸体/人台）", farCount, maxDist)
		end
	end
	-- A quota bounds work, not who can ever receive physics. Skip existing sessions
	-- and rotate an integer cursor over every candidate (upstream 5e1dbc1/4236f42).
	-- No negative result is permanent: late-ready layouts are rescanned periodically.
	-- ① 先收掉"主人已经不在了"的会话（玩家退出 / 阵亡后尸体不再算玩家）。
	--
	-- 这一步取代了老版本那个 `playerChanged`：老版本把"出现一个新的 avatar 候选"当成
	-- "玩家换人了"，于是**队友一进房间就把我的会话全丢掉、重挂到队友身上**。
	-- 现在每个会话都记着自己的主人，主人还在就一律不动。
	local aliveOwners = {}
	for index = 1, #avatars do aliveOwners[avatars[index].unit] = true end
	local kept, released = {}, 0
	for _, session in ipairs(runtime.sessions or {}) do
		if session.owner ~= nil and aliveOwners[session.owner] == nil then
			released = released + 1
			if Compat.unit_alive(S, session.unit) then
				local ok, restored = pcall(Compat.release, session)
				runtime.logger("[physbone][玩家] 主人已不在，释放 unit=%s（%s）%s",
					tostring(session.unitTag or "?"), tostring(session.ownerTag or "?"),
					ok and ("已交还 " .. tostring(restored) .. " 节基准姿态") or "交还失败")
			end
		else
			kept[#kept + 1] = session
		end
	end
	if released > 0 then
		runtime.sessions = kept
		runtime.logger("[physbone][玩家] 释放了 %d 个会话（主人已离开/阵亡），剩 %d 个", released, #kept)
	end

	-- ② 再补上还没挂的 unit。已有会话的 unit 直接跳过 —— 这是增量的关键：
	--    队友加入时，我自己的会话一个字节都不该被碰。
	local attachedUnits = {}
	for _, session in ipairs(runtime.sessions or {}) do attachedUnits[session.unit] = true end

	local single = Single.prepare(runtime, avatars, nearCandidates, carriers)
	local pureSingle = single ~= nil and single.onlyCarriers
	local scoreBudget = options.scoreUnitsPerFrame or options.maxScoredCandidates or (pureSingle and 2 or 8)
	if not pureSingle and type(options.maxUnits) == "number" and options.maxUnits > 0 then
		scoreBudget = math.min(scoreBudget, options.maxUnits)
	end
	scoreBudget = math.max(1, math.floor(scoreBudget))
	local retryFrames = math.max(1, math.floor(options.negativeRetryFrames or 30))
	local plan, bestScored, scoredNow, deferred = {}, nil, 0, 0
	local candidateCount = #nearCandidates
	local cursor = candidateCount > 0 and ((runtime.fillCursor or 0) % candidateCount) or 0
	local nextCursor = cursor
	for step = 0, candidateCount - 1 do
		local index = ((cursor + step) % candidateCount) + 1
		local candidate = nearCandidates[index]
		local match = single and single.matches[candidate.unit]
		if match ~= nil and match.nodes ~= candidate.nodes then
			single.matches[candidate.unit], single.attemptAt[candidate.unit], match = nil, nil, nil
		end
		local needsScore = not attachedUnits[candidate.unit] and match == nil
		if needsScore and pureSingle then
			local last = single.attemptAt[candidate.unit]
			if last ~= nil and frame - last < retryFrames then
				Single.retry(single, last + retryFrames)
				needsScore = false
			end
		end
		if needsScore then
			if scoredNow >= scoreBudget then
				deferred = deferred + 1
			else
				scoredNow = scoredNow + 1
				nextCursor = index
				local best, scored = r15_select_rig(S, { candidate.unit }, carriers, Compat, R15.physical and runtime.originalRigs)
				local singleMatch = best ~= nil and options.singleMainline ~= false and isSingleRig(best.rig)
				-- A shared same-patch rig may span several parts. Compat.attach will
				-- mount only complete, resolvable chains with an anchor on this Unit.
				local usable = best ~= nil and (best.full or best.originalResource ~= nil or allowPartial or (singleMatch and (best.score or 0) >= 1))
				if usable then
					match = { rig = best.rig, path = best.path, nodes = candidate.nodes,
						singleMainline = singleMatch or nil, originalResource = best.originalResource }
					if singleMatch then single.matches[candidate.unit] = match end
				else
					if pureSingle then single.attemptAt[candidate.unit] = frame; Single.retry(single, frame + retryFrames) end
					if scored ~= nil and scored[1] ~= nil then
						if bestScored == nil or scored[1].score > bestScored.score then bestScored = scored[1] end
					end
				end
			end
		end
		if match ~= nil then
			plan[#plan + 1] = {
				unit = candidate.unit, rig = match.rig, path = match.path, mg = candidate.mg,
				tag = unit_tag(S, candidate.unit), owner = candidate.owner, distance2 = candidate.distance,
				singleMainline = match.singleMainline, originalResource = match.originalResource, nativeFirst = candidate.nativeFirst,
			}
		end
	end
	runtime.fillCursor, runtime.fillPending = nextCursor, deferred > 0
	runtime.lastScored, runtime.lastDeferred = scoredNow, deferred
	plan = Single.filter_plan(runtime, plan, eligibleHandoff)
	-- Refresh owner priority even for already attached parts; same-resource Units
	-- belonging to different players must never share a session/state object.
	local ownersByUnit = {}
	for _, candidate in ipairs(nearCandidates) do ownersByUnit[candidate.unit] = candidate end
	for _, session in ipairs(runtime.sessions or {}) do
        local candidate = ownersByUnit[session.unit]
		local owner = candidate and candidate.owner
		if owner ~= nil and (not session.nativeFirst or candidate.nativeFirst == session.nativeFirst) then
			session.owner, session.ownerOrder = owner.unit, owner.order
            if session.singleMainline and not session.originalResource and candidate.nativeFirst then
                session.nativeFirst, session.nativeFirstHeld = candidate.nativeFirst, false
            end
		end
	end
	if #plan == 0 and #(runtime.sessions or {}) == 0 then
		-- Orphan cleanup can leave an empty array while respawn models are still
		-- loading. Empty is WAITING, never an active zero-chain driver: otherwise
		-- both reconciliation and the waiting poll are bypassed forever.
		runtime.sessions = nil
		runtime.activeDispatch = nil; Single.clear_projection(runtime)
		runtime.rearmAt = frame + 1
		local detail
		if #carriers == 0 then detail = "没有物理容器可匹配"
		elseif bestScored ~= nil then
			detail = string.format("本拍打分 %d 件、延后 %d 件；最高命中 %d/%d 根骨（%s）",
				scoredNow, deferred, bestScored.score, bestScored.total, tostring(bestScored.path))
		else detail = string.format("%d 个候选 unit × %d 份容器，全部 0 命中", #nearCandidates, #carriers) end
		note_wait(runtime, "没有 unit 命中任何物理容器", detail)
		return false
	end

	table.sort(plan, function(a, b)
		local oa = a.owner ~= nil and a.owner.order or 99
		local ob = b.owner ~= nil and b.owner.order or 99
		if oa ~= ob then return oa < ob end
		if a.mg ~= b.mg then return a.mg end
		return false
	end)


	local attachOptions = {
		-- Original-format or unverified containers never own VRD; springs remain active.
		vrdSkeletonOnly = true,
		logger = runtime.logger,
		world = world,
		strictIdentity = options.strictIdentity == true,
		fastWrite = options.fastWrite ~= false,
		-- `solver` 只用于那条**已废弃的角度振子核**（`"angle"`，仅 A/B）；
		-- `bendBlend` 控制曲率扩散（nil ⇒ 构建时默认 1.0）。
		solver = options.solver,
		bendBlend = options.bendBlend,
	}
	local attached, emptyUnits, already = 0, 0, 0
	for index = 1, #plan do
		local entry = plan[index]
		if attachedUnits[entry.unit] then
			already = already + 1
		elseif Compat.unit_alive(S, entry.unit) then
			if entry.owner ~= nil and Compat.shared_physics_nodes ~= nil then
				local checked = runtime.physicsOwnerChecked or setmetatable({}, { __mode = "k" })
				runtime.physicsOwnerChecked = checked
				if checked[entry.owner.unit] ~= entry.rig then
					checked[entry.owner.unit] = entry.rig
					local shared = Compat.shared_physics_nodes(S, entry.owner.unit, entry.rig)
					if shared > 0 then
						runtime.logger("[physbone][绑定冲突] avatar 含 %d/%d 根同名物理骨，动画同步可能覆盖物理；请更新配套骨架动画包", shared, #entry.rig.bones)
					else
						runtime.logger("[physbone][绑定检查] avatar 同名物理骨 0/%d，物理节点可独立驱动", #entry.rig.bones)
					end
				end
			end
			local scopedOptions = attachOptions
			if entry.originalResource then
				scopedOptions = {originalResource=entry.originalResource}
				for k, v in pairs(attachOptions) do scopedOptions[k] = v end
			end
			local session = Compat.attach(S, entry.unit, entry.rig, scopedOptions)
			session.originalResource = entry.originalResource
            R8Lifecycle:attach(session,runtime.lastTime or 0)
			session.evaluateDrivers = not (runtime.options ~= nil and runtime.options.evaluateDrivers == true)
			session.rigSource = entry.path
			session.singleMainline = entry.singleMainline
            if entry.singleMainline and not entry.originalResource then session.nativeFirst, session.nativeFirstHeld = entry.nativeFirst, false end
			session.unitTag = entry.tag
			session.attachFrame = frame
			session.owner = entry.owner ~= nil and entry.owner.unit or nil
			session.ownerOrder = entry.owner ~= nil and entry.owner.order or 99
			if entry.owner ~= nil then
				-- 实例名只在这里读一次：unit 一旦销毁再读就是 AV，而日志里全是 `?` 等于没有信息。
				entry.owner.tag = entry.owner.tag or unit_tag(S, entry.owner.unit)
			end
			session.ownerTag = entry.owner ~= nil and entry.owner.tag or nil
			ConsumerRuntime.bind(runtime, session)
			if #session.sessions > 0 or ConsumerRuntime.legitimate(session) then
				if session.singleMainline and not runtime.singlePolicyLogged then
					runtime.singlePolicyLogged = true
					runtime.logger("[physbone][单骨架主线] policy=master-b78e63e/2.1.45；compat=%s；双骨架调度保留2.3.6；完整bind/已验收修正不变", tostring(Compat.version or "?"))
				end
				if runtime.sessions == nil then runtime.sessions = {} end
				runtime.sessions[#runtime.sessions + 1] = session
				attached = attached + 1
			else
				-- attach 走完了却一条链都没产出：容器骨名和这个 unit 的节点名对不上，
				-- 或者锚点全缺。以前这里完全静默，等于"挂上了"和"挂出 0 条"从日志上看一样。
				if entry.singleMainline and runtime.singleState then
					runtime.singleState.matches[entry.unit] = nil
					runtime.singleState.attemptAt[entry.unit] = frame
					Single.retry(runtime.singleState, frame + retryFrames)
				end
				emptyUnits = emptyUnits + 1
				runtime.logger("[physbone][失败] unit=%s 挂载完成但产出 0 条链（容器 %s）",
					entry.tag, tostring(entry.path))
			end
		else
			runtime.logger("[physbone][失败] unit=%s 在挂载前一刻已销毁（跳过）", tostring(entry.tag))
		end
	end
	if (runtime.sessions == nil or #runtime.sessions == 0) then
		note_wait(runtime, "attach 没有产出任何链", string.format("%d 个 unit 通过容器匹配、%d 个产出 0 条链", #plan, emptyUnits))
		return false
	end

	-- 记下"这次场上有哪些玩家"。下一拍比对它的**实例同一性**（userdata，不是 debug_name：
	-- 实测那个 id 是按资源算的，拿它比"是不是同一个人"永远为真）。
	runtime.avatars = avatars
	runtime.liveUnits = units
	runtime.inventoryFrame, runtime.inventoryMiss, runtime.inventoryCount = nil, nil, nil
	local first = avatars[1]
	runtime.avatar = first.unit
	runtime.avatarTag = first.tag
	runtime.attachedFrame = frame
	runtime.reArm = 0
	runtime.rearmAt = nil
	runtime.waitReason, runtime.waitRepeat = nil, nil
	if attached > 0 then runtime.zeroFrames = 0 end

	local chains, tags = 0, {}
	local perOwner = {}
	for _, session in ipairs(runtime.sessions) do
		chains = chains + #session.sessions
		tags[#tags + 1] = tostring(session.unitTag or "?")
		local key = session.ownerOrder or 99
		perOwner[key] = (perOwner[key] or 0) + 1
	end
	local ownerText = {}
	for _, order in ipairs({ 1, 2, 3, 4, 99 }) do
		if perOwner[order] ~= nil then ownerText[#ownerText + 1] = string.format("玩家%d=%d件", order, perOwner[order]) end
	end
	if attached > 0 or released > 0 then
		runtime.logger("[physbone] 已挂载 %d 个 unit / %d 条链（%d 份容器，玩家 %d 个%s）；本次新挂 %d、已挂过 %d；unit=%s",
			#runtime.sessions, chains, #carriers, #avatars,
			#ownerText > 0 and ("：" .. table.concat(ownerText, " ")) or "",
			attached, already, table.concat(tags, ","))
	end
	return true
end

-- Pointer membership must precede ALL Unit API calls (upstream ab7382f/2c5c4db).
-- 缓存"上次命中的下标"，命中前仍用 `units[i] == unit` 复核，语义与全表线性扫描完全一致。
-- 不缓存的话，每个会话每帧 2~3 次全表扫描（实机 ~2290 个 unit），纯开销。
--
-- R27-NF v15 追加一层**帧内**缓存：命中走 indices 一次哈希 + 一次指针复核；未命中时同一帧
-- 第二次问同一个 unit 不再重扫（阵亡/换甲那一帧本来会问 2~3 次）。
-- 反面结论（实测，供后续别再试）：改成"每帧建一张 unit→true 的哈希集合"反而更慢 ——
-- Lua 5.1 161 µs/帧、LuaJIT 243 µs/帧，而线性扫描是 239 µs / 12.7 µs；表扩容与 userdata
-- 作键的哈希代价吃掉了全部收益。
local function unitInInventory(runtime, unit)
	local units = runtime.liveUnits
	if units == nil then return true end
	local frame = runtime.frame
	if runtime.inventoryFrame ~= frame then
		runtime.inventoryFrame, runtime.inventoryMiss = frame, nil
		runtime.inventoryCount = #units
	end
	local miss = runtime.inventoryMiss
	if miss ~= nil and miss[unit] then return false end
	local indices = runtime.liveIndex
	if indices == nil then indices = setmetatable({}, { __mode = "k" }); runtime.liveIndex = indices end
	local cached = indices[unit]
	if cached ~= nil and units[cached] == unit then return true end
	local count = runtime.inventoryCount or #units
	for index = 1, count do
		if units[index] == unit then indices[unit] = index; return true end
	end
	indices[unit] = nil
	miss = miss or {}
	miss[unit] = true
	runtime.inventoryMiss = miss
	return false
end

-- R27-NF v15 结论（**没有**做的一处优化，别再试）：
-- `S.World.units` 每次调用都会新建一张 ~2290 项的 Lua 数组，看起来像"每帧一次的固定分配"。
-- 但"指针成员判定必须先于任何 Unit API 调用"（upstream ab7382f/2c5c4db：对已销毁 Unit 调
-- world_position/alive 会崩）意味着这份库存最多只能旧 0 帧；把重取间隔放宽到 2 帧就等于
-- 开一个 16 ms 的窗口，把那类 K1/K2 崩溃请回来。所以这里保持每帧重取，只把每帧结果缓存在
-- 别处（见 unitInInventory 的帧内缓存）。
local function refreshLiveUnits(runtime)
	if runtime.world == nil then return "unavailable" end
	local worlds = try(S.Application.worlds)
	if type(worlds) ~= "table" then runtime.liveUnits = nil; return "unavailable" end
	local found = false
	for index = 1, #worlds do if worlds[index] == runtime.world then found = true; break end end
	if not found then runtime.liveUnits = nil; return "world-gone" end
	local units = try(S.World.units, runtime.world)
	if type(units) ~= "table" then runtime.liveUnits = nil; return "unavailable" end
	runtime.liveUnits = units
	runtime.inventoryFrame, runtime.inventoryMiss, runtime.inventoryCount = nil, nil, nil
    R8Lifecycle:inventory(runtime.world,units)
	Single.refresh_inventory(runtime)
	return "ok"
end

local function dropHandleGroup(runtime, reason, delay)
	runtime.activeDispatch = nil; Single.clear_projection(runtime)
	runtime.logger("[physbone][LIFECYCLE] %s ⇒ 整组丢弃 %d 个会话 / %d 个 avatar（不碰旧句柄）",
		reason, #(runtime.sessions or {}), #(runtime.avatars or {}))
	runtime.sessions, runtime.avatars, runtime.avatar, runtime.avatarTag = nil, nil, nil, nil
	runtime.liveUnits, runtime.liveIndex, runtime.world, runtime.physicsOwnerChecked = nil, nil, nil, nil
	runtime.inventoryFrame, runtime.inventoryMiss, runtime.inventoryCount = nil, nil, nil
	runtime.cache, runtime.fillCursor, runtime.fillPending = {}, 0, nil
	runtime.reconcile, runtime.reArm, runtime.rearmAt = nil, 1, runtime.frame + (delay or 1)
	runtime.singleState, runtime.singleLiveIndex, runtime.singleLiveWanted, runtime.singlePolicyLogged = nil, nil, nil, nil
	runtime.remoteTestSingle, runtime.remoteTestConfirmedSelf, runtime.remoteTestStats = nil, nil, nil
	if type(Compat.clear_attach_cache) == "function" then Compat.clear_attach_cache() end
end

--- 丢掉失效会话。任何一个失效都意味着场景变了 ⇒ 必须重扫（不能"还剩几个就继续开"）。
--- 返回丢弃总数；dead / rebuilt 分开计数并各自落日志。
local function pruneSessions(runtime, proof)
	local kept, dead, rebuilt, registeredDropped = {}, 0, 0, 0
	for _, session in ipairs(runtime.sessions or {}) do
		local health
		local live
		if session.singleMainline and runtime.options.singleMainline ~= false then
			live = Single.member(runtime, session.unit)
		else
			live = unitInInventory(runtime, session.unit)
		end
		if not live then
			health = "gone"
        elseif session.nativeFirst then
            -- Revalidate the exact live layout before policy transitions or pose writes.
            -- R20 预算：每帧只确认 alive，完整 R8 布局/资源/可见性检查按 healthFullEvery 帧。
            -- 直接调 R8Lifecycle:health 会绕开该预算，让 num_meshes + Mesh.visibility 扫描
            -- 重新变成"每个 native-first 会话每帧一次"（R27-NF 引入的每帧全检）。
            health = Compat.session_health(session, runtime.frame)
            session.nativeFirstHeld = not R8Lifecycle:owns_handoff(session, proof)
		else
			health = Compat.session_health(session, runtime.frame)
		end
		if health == "ok" then
			kept[#kept + 1] = session
		else
			session.dead = health
			Single.invalidate(runtime, session)
			if not session.originalResource then registeredDropped = registeredDropped + 1 end
			if health == "rebuilt" then rebuilt = rebuilt + 1 else dead = dead + 1 end
			-- `unitTag` 是**挂载时**记下的实例名：unit 已经死了，现在再读 debug_name 就是 AV。
			-- 这条名字是 P0.5 判"换实例（军械库 churn）还是同实例被销毁"的唯一依据。
			runtime.logger("[physbone][LIFECYCLE] 会话失效（%s）：unit=%s 存活 %d 帧 链=%d%s",
				health, tostring(session.unitTag or "?"),
				runtime.frame - (session.attachFrame or runtime.frame),
				#(session.sessions or {}),
				session.deadReason ~= nil and (" 判死原因=" .. session.deadReason) or "")
		end
	end
	runtime.sessions = kept
	if dead > 0 or rebuilt > 0 then
		runtime.logger("[physbone] 丢弃 %d 个已销毁 / %d 个已重建，剩 %d 个会话",
			dead, rebuilt, #kept)
	end
	return dead + rebuilt, registeredDropped
end

--- 便宜的"场上有哪些玩家"扫描，供驱动中定期比对。
--- 返回 avatar unit 列表；`nil` 表示"这次扫不了"（世界/单位列表取不到）。
---
--- 现在几乎免费：`World.units_by_resource` 一次调用就列出所有玩家 avatar，
--- 之后每个候选只要 1 次 `Unit.alive`。以前这里要遍历 2000+ unit、每个两次引擎调用，
--- 所以只能 1.2 秒跑一次 —— 队友中途加入要多等一拍才接得上。
local function scanAvatars(runtime)
	local world, units = pickWorld(S, runtime.cache)
	if world == nil or units == nil then return nil end
	local supportMg = "support_mg"
	local options = runtime.options or {}
	local list = findAvatars(S, world, units, #units, supportMg,
		options.minNodes or 90, options, runtime.cache)
	local found = {}
	for index = 1, #list do
		if Compat.unit_alive(S, list[index].unit) then found[#found + 1] = list[index].unit end
	end
	return found
end

--- 玩家人数有没有变化（有人加入 / 有人退出 / 阵亡后尸体不再算玩家）。
---
--- 取代了旧版的 `playerChanged`。旧版把"出现了一个新的 avatar 候选"当成"玩家换人了"，
--- 在多人局里这是致命的：队友一进房间，我们就把**自己的**会话全丢掉、重新挂到队友身上，
--- 而自己身上从此没有物理。现在"多出一个玩家"只是一个**新玩家**，谁的会话都不该动。
---
--- ⚠️ 判据用 **userdata 同一性**（`rawequal`），不是 `debug_name`：
--- 2026-11-01 实测：丢掉 7 个 unit 之后重新挂上的还是**同一批 `#ID[...]`**，
--- 说明那个 id 是按资源/描述符算的，不是按实例 —— 拿它比"是不是同一个人"永远为真。
---@return boolean changed 需要补挂/收尾
local function avatarSetChanged(runtime)
	local live = scanAvatars(runtime)
	if live == nil then return false end
	local known = runtime.avatars or {}
	local knownSet, liveSet = {}, {}
	for index = 1, #known do knownSet[known[index].unit] = true end
	local maxAvatars = (runtime.options or {}).maxAvatars or 4
	for index = 1, #live do
		local unit = live[index]
		liveSet[unit] = true
		if knownSet[unit] == nil then
			if #known >= maxAvatars then
				-- 已经到上限了（正常对局 4 人；观战/人台可能更多）。再补会一直"发现新玩家"→
				-- 每 60 帧白跑一趟 discover，所以这里明确放弃，并留一条日志。
				if runtime.extraAvatarLogged ~= true then
					runtime.extraAvatarLogged = true
					runtime.logger("[physbone][玩家] 场上还有第 %d 个 avatar（%s），超过上限 %d，不挂它的物理",
						#known + 1, tostring(unit_tag(S, unit)), maxAvatars)
				end
			else
				runtime.logger("[physbone][玩家] 有新玩家（%s）⇒ 补挂它的护甲",
					tostring(unit_tag(S, unit)))
				return true
			end
		end
	end
	for index = 1, #known do
		if liveSet[known[index].unit] == nil then
			runtime.logger("[physbone][玩家] 有玩家离开/阵亡（%s）⇒ 收掉它的会话",
				tostring(known[index].tag or "?"))
			return true
		end
	end
	return false
end


local function drive(runtime)
	ConsumerRuntime.watch(runtime)
	local frame = runtime.frame
	local options = runtime.options
	local logger = runtime.logger
	runtime.logContext.frame = frame
    runtime.logContext.active = runtime.sessions and #runtime.sessions>0 or false
    if runtime.logContext.active then runtime.logContext.activate() end
	Compat.begin_frame(frame)
	if runtime.sessions ~= nil or runtime.avatars ~= nil then
		local live = refreshLiveUnits(runtime)
		if live == "world-gone" or live == "unavailable" then
			dropHandleGroup(runtime, live == "world-gone" and "世界已不在" or "读不到可信活体列表", 1)
			return
		elseif live == "ok" and runtime.avatars ~= nil then
			local kept = {}
			local singleOwners = Single.active_only(runtime)
			for _, avatar in ipairs(runtime.avatars) do
				local live = singleOwners and Single.member(runtime, avatar.unit)
					or (not singleOwners and unitInInventory(runtime, avatar.unit))
				if live then kept[#kept + 1] = avatar end
			end
			if #kept ~= #runtime.avatars then
				if #kept == 0 then
					-- A departed avatar may leave living armor/corpse Units in this SAME
					-- world. Restore only fresh inventory members with the old layout;
					-- never do this after a loading gap or on a removed Unit/world.
					local currentTime = try(S.Application.time_since_launch)
					local gap = type(currentTime) == "number" and runtime.lastTime ~= nil
						and currentTime - runtime.lastTime > (options.loadGapSeconds or 0.5)
					local released = 0
					if not gap then
						for _, session in ipairs(runtime.sessions or {}) do
							if unitInInventory(runtime, session.unit) then
								local count = try(S.Unit.num_scene_graph_items, session.unit)
								if session.nodeCount == nil or count == session.nodeCount then
									local ok, restored = pcall(Compat.release, session)
									if ok then
										released = released + 1
										runtime.logger("[physbone][玩家] 主人已不在，unit=%s 已交还 %s 节基准姿态",
											tostring(session.unitTag or "?"), tostring(restored))
									end
								end
							end
						end
					end
					if released > 0 then runtime.logger("[physbone][玩家] 释放了 %d 个会话（主人已离开/阵亡），剩 0 个", released) end
					dropHandleGroup(runtime, "玩家句柄已全部移除", 1)
					return
				end
				runtime.avatars, runtime.avatar, runtime.avatarTag = kept, kept[1].unit, kept[1].tag
				runtime.reconcile = frame
			end
		end
	end
	-- dt 用引擎自己的时间差，不写死 1/60。
	-- 实测回调约 120 次/秒（不是 70，也不是 375），写死 1/60 会让物理比真实时间快/慢一截，
	-- 观感是"回弹拖沓"或"甩得太开"，很容易被误判成阻尼/刚度调错了。
	--
	-- ⚠️ `Application.time_since_launch` **每帧只更新一次**，所以：
	--   ① 只能在**帧之间**做差（在一次回调内部取首尾差值恒为 0，踩过）；
	--   ② 一帧里被调用多次时，后面那几次拿到的差值是 0 —— 这时**绝不能再用上一次的 dt 积分**，
	--      否则一帧就积了 N 倍的时间，物理快 N 倍、永远停不下来（表现就是"飘逸过头"）。
	--      正确做法是：时钟没前进 ⇒ 这一拍不是新的时间步 ⇒ 什么都不做。
	local now = try(S.Application.time_since_launch)
	local advanced = true
	if type(now) == "number" and now == now then
		local previous = runtime.lastTime
		runtime.lastTime = now
		if previous == nil then
			advanced = true                      -- 首帧：没有差值可比，照常驱动
		elseif now > previous then
			local delta = now - previous
			if delta > (options.loadGapSeconds or 0.5) and (runtime.sessions ~= nil or runtime.avatars ~= nil) then
				dropHandleGroup(runtime, string.format("检测到加载空档 %.2f s", delta), options.reArmFrames or 60)
				return
			end
			-- 上限 0.25 与 compat 的稳定性闸一致：卡顿帧不该被当成"过了 0.5 秒"去积分。
			if delta > 0.25 then delta = 0.25 end
			if delta >= 0.001 then runtime.dt = delta end
			advanced = true
		else
			advanced = false                     -- 同一时间步内的重复调用
			runtime.repeatCalls = (runtime.repeatCalls or 0) + 1
			-- 兜底：引擎时钟**一直不动**（老版本没有这个量 / 被谁包了一层）时不能永远不动。
			-- 连续太多次没前进就退回"按上一次的 dt 照常积分"，并大声说一次——
			-- 宁可物理快一点，也不要静默冻住（静默失败是这一整层最贵的一类问题）。
			runtime.stuckClock = (runtime.stuckClock or 0) + 1
			if runtime.stuckClock >= (options.stuckClockLimit or 600) then
				if not runtime.stuckClockLogged then
					runtime.stuckClockLogged = true
					logger("[physbone][警告] 引擎时钟连续 %d 次没有前进（time_since_launch 不可用？）"
						.. "⇒ 退回固定 dt=%.4f 继续驱动", runtime.stuckClock, runtime.dt or (1 / 60))
				end
				runtime.stuckClock = 0
				advanced = true
			end
		end
	end
	if not advanced then return end
    
 local r15ctl=rawget(_G,'__HD2_R15_CONTROL')
 if r15ctl and r15ctl.skeletonSyncEnabled~=false then
  local serial=r15ctl.skeletonSerial or 0
  if runtime.r15SkeletonSerial==nil then runtime.r15SkeletonSerial=serial
  elseif runtime.r15SkeletonSerial~=serial then
   runtime.r15SkeletonSerial=serial
   -- R23: 军械库/选择装备世界一次会有多名玩家（最多 4 人）各自提交路由。R16 的「任何
   -- serial 变化就整组丢弃」会让先挂好的护甲件被后面那位的提交反复拆掉，补挂是
   -- 每帧限量的，链最长的左臂件最容易停在半挂状态。这里先比对「场景|玩家 → profile|path」
   -- 签名：只有纯新增行时不动已有会话，只请求增量补挂。
   local additive=false
   if type(r15ctl.alignments)=='table'then
    local sig={}
    for _,a in ipairs(r15ctl.alignments)do
     sig[tostring(a.scene or'')..'|'..tostring(a.player or'')]=tostring(a.profile or'')..'|'
      ..tostring(a.path or'')..'|'..tostring(a.native==true and 1 or 0)
    end
    local prev=runtime.r15AlignmentSig
    if type(prev)=='table'then
     local changed=false
     for k,v in pairs(prev)do if sig[k]~=v then changed=true;break end end
     if not changed then
      for k in pairs(sig)do if prev[k]==nil then additive=true;break end end
     end
    end
    runtime.r15AlignmentSig=sig
   end
   if additive then
    runtime.fillPending=true
    r15_state(__hd2_loader,'physical_skeleton_add','serial='..serial..' actors='..tostring(#r15ctl.alignments))
   else
    -- R16: reference bumps physicsEpoch at the scene/route identity switch.
    -- Re-evaluate per-session ship/mission and self-only policy before rebinding.
    if runtime.singleState then runtime.singleState.physicsEpoch=(runtime.singleState.physicsEpoch or 0)+1 end
    local restored=0;if type(r15ctl.restoreRuntime)=='function'then restored=r15ctl.restoreRuntime(runtime,Compat,S)end
    dropHandleGroup(runtime,'R16 skeleton route '..serial,2)
    runtime.fillPending=true;r15_state(__hd2_loader,'physical_skeleton_reset','serial='..serial..' epoch='..tostring(runtime.singleState and runtime.singleState.physicsEpoch or 0)..' restored='..restored)
    return
   end
  end
 end
    local nativeFirst = R8Lifecycle:handoff(runtime.world, now)
    local newHandoff = nativeFirst ~= nil and nativeFirst ~= runtime.nativeFirstSeen
    runtime.nativeFirstSeen = nativeFirst
    -- R15 R2: verbose lifecycle matrix sampling is opt-in.


	if runtime.sessions ~= nil and #runtime.sessions > 0 then
		-- Losing an original-format session must not reset registered armor on
		-- the same player. Keep the historical death policy for registered losses.
		local singleBeforePrune = Single.active_only(runtime, true)
		local dropped, registeredDropped = pruneSessions(runtime, nativeFirst)
		if registeredDropped > 0 and singleBeforePrune and runtime.singleState then
			runtime.singleState.driveHoldUntil = frame + (options.deathGraceFrames or 20)
		end
		if registeredDropped > 0 and options.dropAllOnDeath ~= false and not singleBeforePrune then
			dropHandleGroup(runtime, "会话死亡/重建（dropAllOnDeath）", 1)
			return
		end		if #runtime.sessions == 0 then
			-- 全没了（换场景 / 全员阵亡）：退回等待，带退避（避免换甲期间每秒重挂一次）。
			-- 存活时长决定退避：刚挂上就死 = 抖动（换甲中），要越等越久；
			-- 稳定跑过 5 秒再死 = 正常换场景，下一次应当**立刻**重挂。
			local survived = frame - (runtime.attachedFrame or frame)
			runtime.sessions = nil
			runtime.activeDispatch = nil; Single.clear_projection(runtime)
			runtime.reconcile = nil
			if survived >= (options.stableFrames or 600) then
				runtime.reArm = 1
			else
				runtime.reArm = (runtime.reArm or 0) + 1
			end
			local delay = math.min(options.maxReArmFrames or 600, (options.reArmFrames or 60) * runtime.reArm)
			runtime.rearmAt = frame + delay
			logger("[physbone][LIFECYCLE] 场景已变（存活 %d 帧）⇒ 退避 %d 帧后重扫", survived, delay)
		else
			-- 只掉了一部分（某个队友换甲 / 退出 / 阵亡）：**留着活着的那些**，只补缺的。
			-- 老版本在这一步是"丢掉全部会话再重扫"，多人局里那等于一个人换甲，全场人闪一下没物理。
			if dropped > 0 then
				logger("[physbone][LIFECYCLE] 掉了 %d 个会话，剩 %d 个继续跑，随后补挂缺的",
					dropped, #runtime.sessions)
				runtime.reconcile = frame
			end
			-- 会话全都还"健康"，但场上**玩家名单**可能变了（有人加入 / 有人退出 / 复活换了实体）。
			-- 这里同样**不释放任何东西**：变的是名单，谁还在谁就继续跑。
			local validateFrames = options.validateFrames == nil and 60 or options.validateFrames
			if validateFrames > 0 and (frame % validateFrames) == 0 then
				-- Also refresh camera/owner ordering and retry late-ready armor layouts.
				local changed = avatarSetChanged(runtime)
				if changed or not Single.active_only(runtime) then
					runtime.reconcile = frame
				else
					-- Master uses roster/fill/negative events rather than a full scan every
					-- 60 frames. Keep a sparse single-only safety retry for older models
					-- whose newly created unit/layout had no earlier candidate to score.
					local rescan = options.rescanFrames == nil and 300 or options.rescanFrames
					local last = runtime.singleState and runtime.singleState.lastDiscoverFrame or frame
					if rescan > 0 and frame - last >= rescan then runtime.reconcile = frame end
				end
			end
		end
	end

	-- 名单变化后的补挂/收尾。走的是同一个 `tryAttach`（**增量**：只补没挂的、只收主人不在的），
	-- 所以不需要先把自己人的会话丢掉 —— 那正是老版本多人局里"所有人闪一下没物理"的来源。
    if newHandoff then
        if runtime.sessions then runtime.reconcile = frame else runtime.rearmAt = nil end
    end
	if runtime.reconcile ~= nil and runtime.sessions ~= nil and #runtime.sessions > 0 then
		if frame >= runtime.reconcile then
			local poll = options.reconcilePollFrames or (options.pollFrames or 20)
			if tryAttach(runtime) then
				runtime.reconcile = Single.next_reconcile(runtime, runtime.fillPending and (frame + poll) or nil)
			else
				runtime.reconcile = frame + poll     -- 场景还没稳，下一拍再来
			end
		end
	end

	if runtime.sessions == nil then
		if runtime.rearmAt ~= nil and frame < runtime.rearmAt then
			note_wait(runtime, "退避等待重扫")
			return
		end
		-- 等待中的轮询会跑一趟完整的 `discover`（扫所有 unit + 给每个候选打分，几千次引擎调用），
		-- 所以**必须**随等待时长放慢：刚掉线那 2 秒要快（复活/换甲很快结束），
		-- 之后就按 3 倍间隔扫一次 —— 否则"一直等不到"会变成持续的顿卡。
		runtime.waitSince = runtime.waitSince or frame
		local waited = frame - runtime.waitSince
		local poll = options.pollFrames or 20
		if waited > (options.waitSlowAfter or 200) then poll = poll * 3 end
		if not newHandoff and (frame % poll) ~= 0 then return end
		if not tryAttach(runtime) then return end
		runtime.reconcile = Single.next_reconcile(runtime, runtime.fillPending and (frame + (options.reconcilePollFrames or options.pollFrames or 20)) or nil)
		runtime.waitSince = nil
	else
		runtime.waitSince = nil
	end

	ConsumerRuntime.tick(runtime)
	Single.tick(runtime, nativeFirst)
	RemotePhysics.frame(runtime)
	-- ---------- 驱动 ----------
	-- 计时不可靠（`Application.time_since_launch` 每帧只更新一次、`os.clock()` 被引擎其它
	-- 线程污染），所以性能只报**引擎调用次数**——唯一不会被环境噪声污染的口径。
	--
	-- 多人局的**预算**：一帧的驱动成本几乎正比于链数（实测单人 52 链 ≈ 180 次引擎调用/帧，
	-- 约 3.5 次/链）。四个玩家同屏就是 4 倍。真到那个量级还没问题，但"每人身上好几套 mod"
	-- 会让链数继续翻，所以这里给一条闸：**第一位玩家（离相机最近的那个，也就是自己）每帧都算；
	-- 其余玩家按 stride 分帧**，被动到的那一帧用**累积的 dt** 积分（compat 内部还会再拆子步），
	-- 所以物理速度不变，只是采样率降到 1/2。观感差别极小，成本直接对半。
	local chainTotal = 0
	-- Rebuild after proof/policy/preview updates EVERY callback; not an epoch cache.
	-- The complete runtime.sessions remains the lifecycle and chain-count ledger.
	local dispatchSessions = runtime.activeDispatch or {}
	runtime.activeDispatch = dispatchSessions
	local dispatchCount = 0
	for index = 1, #runtime.sessions do
		local session = runtime.sessions[index]
		local r17chains = #(session.sessions or {})
		if session.evaluateDrivers ~= false and session.singleRemoteVrdExcluded ~= true and session.vrdPolicyBlocked ~= true then r17chains = r17chains + #(session.drivers or {}) end
		chainTotal = chainTotal + r17chains
		if session.singleMainline and options.singleMainline ~= false
			and (session.nativeFirstHeld
            or session.singleRemotePhysicsExcluded == true or not ConsumerRuntime.hasWork(session)) then
			session.skippedSame, session.engineCalls, session.pendingDt = 0, 0, 0
		else
			dispatchCount = dispatchCount + 1
			dispatchSessions[dispatchCount] = session
		end
	end
	for index = #dispatchSessions, dispatchCount + 1, -1 do dispatchSessions[index] = nil end
	local stride = 1
	if not Single.active_only(runtime) then
		local budget = options.maxChainsPerFrame or 160
		-- 首位玩家（自己）身上的链数：这部分**不参与分帧**，始终每帧算。
		local primaryChains = 0
		for _, session in ipairs(runtime.sessions) do
			if (session.ownerOrder or 1) <= 1 then
				local r17n = #(session.sessions or {})
				if session.evaluateDrivers ~= false and session.singleRemoteVrdExcluded ~= true and session.vrdPolicyBlocked ~= true then r17n = r17n + #(session.drivers or {}) end
				primaryChains = primaryChains + r17n
			end
		end
		-- Until camera priority is known, do not accidentally throttle the local
		-- player merely because a teammate has a larger dual-skeleton avatar.
		if runtime.cache.cameraUsable ~= true then primaryChains = chainTotal end
		runtime.lastPrimaryChains = primaryChains
		-- ── 自适应分帧（2026-11-03 实机：四人局红色折线约是绿色两倍、掉到 40 fps）──
		-- 旧实现是**固定 stride=2**，于是四人局的实际工作量是
		--     自己 418 链/帧 + 队友 3×418/2 ≈ 1045 链/帧
		-- 完全没有被 budget 约束住 —— 每帧预算形同虚设，玩家越多越线性变慢。
		--
		-- 现在按"队友链数 / 队友预算"反推步长：队友那边每帧最多驱动 budget/2 条链。
		-- 于是总工作量被压到 (自己 + budget/2) 附近，不再随玩家人数线性增长。
		-- dt 仍然累积补偿（compat 内部会再拆子步），所以**物理速度不变，只是队友的采样率下降**。
		local otherChains = chainTotal - primaryChains
		stride = 1
		local otherBudget = math.max(math.floor(budget / 2), 24)
		-- 只有**真的超预算**才分帧：队友链数在预算内时仍按每帧驱动（别为了省而省）。
		if otherChains > otherBudget then
			stride = math.max(2, math.ceil(otherChains / otherBudget))
			local cap = options.maxOtherPlayerStride or 16
			if stride > cap then stride = cap end
		end
		if stride ~= runtime.driveStride then
			runtime.driveStride = stride
			if stride > 1 then
				logger("[physbone][预算] 自己 %d 链/帧 + 队友 %d 链 ⇒ 队友每 %d 帧驱动一次（每帧预算 %d；dt 累积补偿，速度不变）",
					primaryChains, otherChains, stride, budget)
			else
				logger("[physbone][预算] 链数 %d 在每帧预算 %d 以内 ⇒ 所有玩家恢复每帧驱动",
					chainTotal, budget)
			end
		end
	else
		runtime.driveStride = 1
		runtime.lastPrimaryChains = runtime.singlePrimaryChains
	end
	local written, skippedSame, engineCalls, staticChains = 0, 0, 0, 0
	local attempted = 0
	local dt = runtime.dt or (1 / 60)
	for index = 1, #dispatchSessions do
		local session = dispatchSessions[index]
		-- compat 只在正常返回时刷新这两个计数；先清零，免得沿用上一帧的值把看门狗骗过去。
		session.skippedSame, session.engineCalls = 0, 0

		-- 时间**永远**先累积：没被驱动的这一帧不是"时间不存在"，攒到下一次一起积。
		-- 丢了它，物理会比真实时间慢 —— 表现是"队友的头发像在水里"。
		local pending = session.singleRemotePhysicsExcluded == true and 0 or ((session.pendingDt or 0) + dt)
		local order = session.ownerOrder or 1
		local due = stride <= 1 or order <= 1 or (frame % stride) == ((order - 1) % stride)
		if session.singleMainline and options.singleMainline ~= false then
			due = session.singleDue == true and session.singleRemotePhysicsExcluded ~= true
			-- Master uses the cheap alive primitive immediately before dispatch, not
			-- another full world membership scan. Fresh membership was checked in prune.
			if due then
				local okAlive, alive = pcall(Compat.unit_alive, S, session.unit)
				if not okAlive or alive == false then due = false end
			end
		else
			if not unitInInventory(runtime, session.unit) then session.dead = "gone"; due = false end
		end
		if session.singleMainline and not ConsumerRuntime.hasWork(session) then due, pending = false, 0 end
		if not due then
			session.pendingDt = pending
		else
			session.pendingDt = 0
			attempted = attempted + 1
			local driverBefore = session.driverWrites or 0
			if session.singleMainline then session.singleRemoteHadUpdate = true end
			local ok, out = pcall(Compat.update, session, pending)
			local driverDelta = math.max(0, (session.driverWrites or 0) - driverBefore)
            if driverDelta > 0 and session.nativeFirst and not session.nativeFirstWriteLogged then
                session.nativeFirstWriteLogged = true
                logger("[physbone][NativeFirst VRD] unit=%s first_writes=%d", tostring(session.unitTag), driverDelta)
            end
			if session.singleRemoteIsRemote then runtime.remoteFrameDriverWrites = runtime.remoteFrameDriverWrites + driverDelta
			elseif session.singleRemoteIsSelf then runtime.selfFrameDriverWrites = runtime.selfFrameDriverWrites + driverDelta end
			if ok then
				if type(out) == "number" then written = written + out end
			elseif not session.updateErrorLogged then
				-- 以前这里是裸 pcall：一条 unit 每帧都抛错，日志里却什么也没有。
				session.updateErrorLogged = true
				logger("[physbone][错误] unit=%s 驱动抛错：%s", tostring(session.unitTag or "?"), tostring(out))
			end
			skippedSame = skippedSame + (session.skippedSame or 0)
			engineCalls = engineCalls + (session.engineCalls or 0)
		end

		if session.singleRemotePhysicsExcluded ~= true then
		for _, item in ipairs(session.sessions) do
			if (item.staticFrames or 0) > 0 then staticChains = staticChains + 1 end
		end
		end
	end
	runtime.driveFrames = (runtime.driveFrames or 0) + 1
	runtime.callsAccum = (runtime.callsAccum or 0) + engineCalls
	runtime.staticChains = staticChains
	runtime.lastChainTotal = chainTotal
	runtime.lastAttempted = attempted
	-- 这一帧一条都没驱动（stride 分帧的正常现象）时不能让"零帧看门狗"累加，
	-- 否则分帧本身会被误判成"驱动失效"→ 重挂 → 分帧 → 再判失效，无限循环。
	local attemptedAny = attempted > 0

	-- 峰值：**偏离绑定方向**的最大角，也就是"离模型原本的形状有多远"。
	--
	-- ⚠️ 它**不是**单节转角，所以拿它跟 `angleLimit` 比是错的（上一版就这么错了）：
	-- 求解器夹的是"相对父节"的偏转，而多节链上第 k 节的"偏离绑定"会把前面每一节的偏转累加进去
	-- ——5 节 × 25° 累到 100° 完全合法。上一版把它算成"超限骨"，报了 28~77，纯属误报。
	-- 判"限位有没有生效"要看相对父节的偏转，那是求解器内部量，不在这一层。
	-- 骨名取 item.chain[index].name，尖端核限位取 item.tip.bones[index].gains。
	-- 混用过一次，于是限位永远打印 0°，看着像"限位没生效"，白查一轮。
	-- R20（R19 审查 P3）：这段只服务于心跳/调试日志，却原来每帧遍历"所有会话 × 所有链 × 所有骨"。
	-- 现在默认只在心跳帧（或 peakEveryFrame=true）扫描一次；统计口径仍是"结案时各链最新转角"。
	local heartbeat = options.heartbeatFrames or 600
	local worstName, worstLimit = nil, 0
	local framePeakDeg = 0
	if options.peakEveryFrame == true or (heartbeat > 0 and (runtime.driveFrames % heartbeat) == 0) then
		local framePeak = 0
		for _, session in ipairs(runtime.sessions) do
			for _, item in ipairs(session.sessions) do
				local rotations = item.lastRotations
				if rotations ~= nil then
					for index = 1, #rotations do
						local angle = rotations[index][4]
						if angle > framePeak then
							framePeak = angle
							local chainBone = item.chain and item.chain[index]
							worstName = chainBone and chainBone.name or nil
							local simBones = item.tip and item.tip.bones or item.bones
							local simBone = simBones and simBones[index]
							local gains = simBone and simBone.gains
							worstLimit = (gains and gains.limit or 0) * 180 / math.pi
						end
					end
				end
			end
		end
		framePeakDeg = framePeak * 180 / math.pi
		if framePeakDeg > (runtime.peakAngle or 0) then runtime.peakAngle = framePeakDeg end
	end

	-- 阶段心跳：每 N 帧一行，证明驱动块确实被进入过，并给出当帧的关键事实。
	-- 上一轮出现过"phase 明明是 live 但 update 从不执行"，没有这条就无法区分
	-- "没进块"和"进了块但走了别的分支"。
	if heartbeat > 0 and (runtime.driveFrames % heartbeat) == 0 then
		local chains = 0
		for _, session in ipairs(runtime.sessions) do chains = chains + #session.sessions end
		logger("[physbone] hb u=%d c=%d p=%d stride=%d run=%d dt=%.4f w=%d skip=%d calls=%d avg=%.0f static=%d peak=%.1f max=%.1f bone=%s lim=%.0f repeat=%d",
			#runtime.sessions, chains, #(runtime.avatars or {}), runtime.driveStride or 1, attempted,
			runtime.dt or 0, written, skippedSame, engineCalls,
			runtime.callsAccum / runtime.driveFrames, staticChains, framePeakDeg,
			runtime.peakAngle or 0,
			worstName ~= nil and (tostring(worstName):match("_phys_(%d+)_") or tostring(worstName)) or "-", worstLimit,
			runtime.repeatCalls or 0)
	end

	-- 逐链明细（默认关）：区分"求解器在动"和"参数算出来就是 0"——后者在画面上就是钢板。
	local detailFrames = options.debugDetailFrames or 240
	if options.debug and detailFrames > 0 and (runtime.driveFrames % detailFrames) == 0 then
		local peak, parts, shown = 0, {}, 0
		for _, session in ipairs(runtime.sessions) do
			for _, item in ipairs(session.sessions) do
				local rotations = item.lastRotations
				if rotations ~= nil and shown < 6 then
					local itemPeak = 0
					for index = 1, #rotations do
						local angle = rotations[index][4] * 180 / math.pi
						if angle > itemPeak then itemPeak = angle end
					end
					if itemPeak > peak then peak = itemPeak end
					shown = shown + 1
					parts[#parts + 1] = string.format("%s=%.1f°",
						tostring(item.chain and item.chain[1] and item.chain[1].name or "?"), itemPeak)
				end
			end
		end
		logger("[physbone][debug] 逐链峰值 %s（全体峰值 %.1f°）", table.concat(parts, " "), peak)
	end

	-- ⚠️ 判"驱动失效"不能用"这一帧写了几个骨"：加了"姿态没变就跳过"之后，
	-- 站着不动时 written 天然就是 0，用它判失效会让静止的角色每 45 帧重挂一次（踩过）。
	-- 真正的判据是"求解器有没有在处理链"：写了 + 因没变而跳过 = 处理过的骨数。
	--
	-- 多人分帧之后还要再排除一种假信号：**这一帧按 stride 谁都不该被驱动**。
	-- 那种帧一条骨都不会被处理，但这不是故障——它是节流本身。判据要挂"有没有尝试过"。
	local handled = written + skippedSame
	if not attemptedAny then
		-- 分帧跳过的帧：不算数，也不清零（清零会让"卡住"永远攒不到上限）
	elseif handled == 0 then
		runtime.zeroFrames = (runtime.zeroFrames or 0) + 1
	else
		runtime.zeroFrames = 0
	end
	local tripped = false
	for _, session in ipairs(runtime.sessions) do
		if session.singleRemotePhysicsExcluded ~= true then
		for _, item in ipairs(session.sessions) do
			if item.disabled == true then tripped = true end
		end
		end
	end
	if runtime.zeroFrames >= (options.zeroLimit or 45) or tripped then
		logger("[physbone][驱动失效] 连续 %d 帧一条骨都没处理（护栏=%s）⇒ 退回等待重挂",
			runtime.zeroFrames, tostring(tripped))
		runtime.sessions = nil
		runtime.activeDispatch = nil; Single.clear_projection(runtime)
		runtime.zeroFrames = 0
		runtime.reArm = (runtime.reArm or 0) + 1
		local delay = math.min(options.maxReArmFrames or 600, (options.reArmFrames or 60) * runtime.reArm)
		runtime.rearmAt = frame + delay
	end
end

--- 安装运行时。可重复调用：第二次直接返回同一个实例。
---@param stingray table 引擎命名空间
---@param options table { compat, logPath, debug, archiveId, ... }
---@return table runtime
function M.install(stingray, options)
	local existing = rawget(_G, INSTALL_KEY)
	if existing ~= nil then return existing end

	S = stingray
	options = options or {}
	-- In the actual exported addon __hd2_loader is the lexical loader argument.
	-- Standalone source can instead inject options.sceneContext explicitly.
	local context=__hd2_loader
	if type(context)~="table" then context=rawget(_G,"__hd2_loader") end
	if options.sceneContext==nil and type(context)=="table" then options.sceneContext=context end
	local compat = options.compat
	if compat == nil then
		-- 外置模式下加载器可能把 compat 作为同名模块提供；找不到就明确报错，
		-- 而不是静默什么都不做（静默是上一轮排查最久的一类问题）。
		error("physbone runtime: 缺少 physbone_compat 模块（install 的 options.compat）", 2)
	end
	Compat = compat

	local logger, logContext = makeLogger(options)
	state = {
		options = options,
		logger = logger,
		logContext = logContext,
		cache = {},
		carriers = nil,
		sessions = nil,
		-- 场上的玩家 avatar 名单（每个玩家一项）。会话按 `session.owner` 归属到其中一项上，
		-- 名单变化只影响"补挂/收尾"，不会推翻别人的会话。
		avatars = nil,
		reconcile = nil,     -- 名单变化后待执行的补挂帧号；nil = 没有待办
		driveStride = 1,     -- 当前的分帧步长（链数超预算时 >1）
		frame = 0,
		dt = options.dt or (1 / 60),
		reArm = 0,
		rearmAt = nil,
		driveFrames = 0,
		callsAccum = 0,
		zeroFrames = 0,
		waitReason = nil,
		waitRepeat = 0,
		installed = true,
	}
	rawset(_G, INSTALL_KEY, state)

	local driver = state
	if options.attachmentModule and options.attachmentProfile then
		state.attachments = options.attachmentModule.new(S, options.attachmentProfile, logger,
			{ mode = options.attachmentsMode or "apply" })
		logger("[attachments] 实验性挂点运行时已安装；按唯一姿态对应关系匹配护甲，歧义时恢复原版")
	end
	originalRender = rawget(_G, "render")
	rawset(_G, "render", function(...)
		-- 先让原来的 render 跑完（别的 mod 可能也在包装），再写我们的姿态：
		-- 这里只确认回调顺序；盔甲节点是否收到姿态、蒙皮是否使用仍需分别验证。
		local result
		if originalRender ~= nil then result = originalRender(...) end
		if driver.installed then
			driver.frame = driver.frame + 1
			local ok, err = pcall(drive, driver)
			if not ok and not driver.driveErrorLogged then
				driver.driveErrorLogged = true
				driver.logger("[physbone][错误] 驱动失败：%s", tostring(err))
			end
			if driver.attachments then
				local good, failure = pcall(driver.attachments.tick, driver.attachments, driver.frame)
				if not good then
					pcall(driver.attachments.release, driver.attachments)
					driver.logger("[attachments] 已停止并尝试恢复原版：%s", tostring(failure))
					driver.attachments = nil
				end
			end
		end
		return result
	end)

	logger("[physbone] 运行时 %s 已安装（%s）启动于 %s",
		M.VERSION,
		options.mode == "boot" and "独占 boot" or "外置模块",
		os.date("%Y-%m-%d %H:%M:%S"))
	return state
end

--- 卸载：把 render 还回去，并尽量把姿态交还给引擎。
function M.uninstall()
	local runtime = state
	if runtime == nil then return false end
	runtime.installed = false
	runtime.activeDispatch = nil; Single.clear_projection(runtime)
	ConsumerRuntime.close(runtime)
	if runtime.adsLog then pcall(function() runtime.adsLog:flush(); runtime.adsLog:close() end); runtime.adsLog=nil end
	if runtime.attachments then pcall(runtime.attachments.release, runtime.attachments) end
	local live = refreshLiveUnits(runtime)
	if live == "ok" then
		for _, session in ipairs(runtime.sessions or {}) do
			if unitInInventory(runtime, session.unit) then pcall(Compat.release, session) end
		end
	end
	runtime.sessions, runtime.avatars, runtime.avatar, runtime.liveUnits, runtime.world = nil, nil, nil, nil, nil
	runtime.singleState, runtime.singleLiveIndex, runtime.singleLiveWanted = nil, nil, nil
    if runtime.logContext and runtime.logContext.close then runtime.logContext.close() end
	rawset(_G, "render", originalRender)
	rawset(_G, INSTALL_KEY, nil)
	state = nil
	return true
end

--- 运行中改参数（热调）。
function M.setOptions(patch)
	if state == nil or type(patch) ~= "table" then return false end
	for key, value in pairs(patch) do state.options[key] = value end
	if state.attachments and (patch.attachmentsMode == "apply" or patch.attachmentsMode == "observe" or patch.attachmentsMode == "off") then
		state.attachments.mode = patch.attachmentsMode
	end
	return true
end

M.install_ = M.install

return M

end)()
local DirectCompat = (function()
local M = {} M.version = "1.0.0" local function u8(s, at) return s:byte(at) or 0 end local function u16(s, at) return u8(s, at) + u8(s, at + 1) * 256 end local function u32(s, at) return u8(s, at) + u8(s, at + 1) * 256 + u8(s, at + 2) * 65536 + u8(s, at + 3) * 16777216 end local function i32(s, at) local v = u32(s, at) if v >= 2147483648 then return v - 4294967296 end return v end local function u64(s, at) return u32(s, at) + u32(s, at + 4) * 4294967296 end local function f32(s, at) local b0, b1, b2, b3 = s:byte(at, at + 3) if b0 == nil then return 0 end local sign = 1 if b3 >= 128 then sign = -1 b3 = b3 - 128 end local exponent = b3 * 2 + math.floor(b2 / 128) local mantissa = (b2 % 128) * 65536 + b1 * 256 + b0 if exponent == 0 then if mantissa == 0 then return 0 end return sign * mantissa * 2 ^ -149 end if exponent == 255 then if mantissa == 0 then return sign * math.huge end return 0 / 0 end return sign * (1 + mantissa / 8388608) * 2 ^ (exponent - 127) end local function u32le(value) local b = {} for i = 1, 4 do b[i] = value % 256 value = math.floor(value / 256) end return string.char(b[1], b[2], b[3], b[4]) end M._binary = { u8 = u8, u16 = u16, u32 = u32, i32 = i32, u64 = u64, f32 = f32 } local CONTAINER_MAGIC = "HD2PBX01" local FOOTER_MAGIC = "HD2PBFT1" local FOOTER_SIZE = 56 local HEADER_SIZE = 48 function M.parse_container(bytes) if type(bytes) ~= "string" or #bytes < HEADER_SIZE + FOOTER_SIZE then return nil, "文件太短，不可能是带容器的载体" end local footerAt = #bytes - FOOTER_SIZE + 1 if bytes:sub(footerAt, footerAt + 7) ~= FOOTER_MAGIC then return nil, "末尾没有 HD2PBFT1 footer" end local containerLength = u64(bytes, footerAt + 16) local start = #bytes - containerLength + 1 if start < 1 then return nil, "footer 里的容器长度比文件还大" end if bytes:sub(start, start + 7) ~= CONTAINER_MAGIC then return nil, "算出来的起点不是 HD2PBX01" end local version = u32(bytes, start + 8) local count = u32(bytes, start + 40) local indexOffset = u64(bytes, start + 24) local indexLength = u64(bytes, start + 32) local records = {} local at = start + indexOffset for _ = 1, count do local recordAt = at local nameLength = u16(bytes, recordAt) local dataOffset = u64(bytes, recordAt + 4) local dataLength = u64(bytes, recordAt + 12) local name = bytes:sub(recordAt + 56, recordAt + 55 + nameLength) records[#records + 1] = { name = name, data = bytes:sub(start + dataOffset, start + dataOffset + dataLength - 1), length = dataLength, } at = recordAt + 56 + nameLength end return { version = version, start = start, length = containerLength, indexLength = indexLength, records = records, } end function M.find_record(container, name) if container == nil then return nil end for _, record in ipairs(container.records) do if record.name == name then return record end end return nil end local RIG_MAGIC = "HD2SRG01" local RIG_HEADER_SIZE = 32 local PARAM_COUNT = 29 M.parameterNames = { "length", "tipMass", "yawStiffness", "yawDamping", "pitchStiffness", "pitchDamping", "alongStiffness", "alongDamping", "angleLimit", "minYaw", "maxYaw", "yawFriction", "yawBounce", "minPitch", "maxPitch", "pitchFriction", "pitchBounce", "baseMass", "baseStiffness", "baseDamping", "baseMinLeft", "baseMaxLeft", "baseLeftFriction", "baseMinUp", "baseMaxUp", "baseUpFriction", "baseMinForward", "baseMaxForward", "baseForwardFriction", } function M.parse_rig(bytes) if type(bytes) ~= "string" or #bytes < RIG_HEADER_SIZE then return nil, "rig 太短" end if bytes:sub(1, 8) ~= RIG_MAGIC then return nil, "rig magic 不对" end local version = u32(bytes, 9) if version ~= 2 then return nil, "不支持的 rig 版本 " .. tostring(version) .. "（本实现只认 v2）" end local count = u32(bytes, 13) local nameOffset = u32(bytes, 17) local nameSize = u32(bytes, 21) local recordSize = u32(bytes, 25) if recordSize < 148 then return nil, "recordSize 不合理" end local bones = {} for i = 0, count - 1 do local at = RIG_HEADER_SIZE + i * recordSize + 1 local nameLocal = u32(bytes, at + 8) local nameStart = nameOffset + nameLocal + 1 local nameEnd = bytes:find("\0", nameStart, true) or (nameStart + 1) local parentStart = nameOffset + u32(bytes, at + 12) + 1 local parentEnd = bytes:find("\0", parentStart, true) or parentStart local params = {} for p = 1, PARAM_COUNT do params[M.parameterNames[p]] = f32(bytes, at + 32 + (p - 1) * 4) end bones[#bones + 1] = { index = u32(bytes, at), parent = i32(bytes, at + 4), name = bytes:sub(nameStart, nameEnd - 1), parentName = bytes:sub(parentStart, parentEnd - 1), flags = u32(bytes, at + 16), pos = { f32(bytes, at + 20), f32(bytes, at + 24), f32(bytes, at + 28) }, params = params, } end return { version = version, bones = bones, nameTableSize = nameSize } end function M.default_search_paths(archiveId, maxIndex) archiveId = archiveId or "9ba626afa44a3aa3" if maxIndex == nil then local prefix = M.detect_prefix(archiveId) local last = prefix and M.find_max_patch_index(prefix, archiveId) or -1 maxIndex = last < 0 and 15 or (last + 5) end local paths = {} for index = 0, maxIndex do paths[#paths + 1] = string.format("data/%s.patch_%d.gpu_resources", archiveId, index) paths[#paths + 1] = string.format("./data/%s.patch_%d.gpu_resources", archiveId, index) paths[#paths + 1] = string.format("../data/%s.patch_%d.gpu_resources", archiveId, index) end return paths end function M.patch_exists(prefix, archiveId, index) local base = prefix .. archiveId .. ".patch_" .. index local handle = io.open(base, "rb") if handle ~= nil then handle:close() return true end handle = io.open(base .. ".gpu_resources", "rb") if handle ~= nil then handle:close() return true end return false end function M.find_max_patch_index(prefix, archiveId, cap) cap = cap or 4096 if not M.patch_exists(prefix, archiveId, 0) then return -1 end local low, high = 0, 1 while high <= cap and M.patch_exists(prefix, archiveId, high) do low, high = high, high * 2 end if high > cap then high = cap end while low + 1 < high do local mid = math.floor((low + high) / 2) if M.patch_exists(prefix, archiveId, mid) then low = mid else high = mid end end return low end function M.detect_prefix(archiveId, prefixes) prefixes = prefixes or { "data/", "data\\", "./data/", "../data/", "..\\data\\" } for _, prefix in ipairs(prefixes) do if M.patch_exists(prefix, archiveId, 0) then return prefix end end return nil end local function read_file(path) local handle = io.open(path, "rb") if handle == nil then return nil end local bytes = handle:read("*a") handle:close() return bytes end local function read_tail(path, count) local handle = io.open(path, "rb") if handle == nil then return nil end local size = handle:seek("end") if size == nil or size < count then handle:close() return nil, 0 end handle:seek("set", size - count) local bytes = handle:read(count) handle:close() return bytes, size end function M._read_container_bytes(path) local footer, size = read_tail(path, FOOTER_SIZE) if footer == nil then return nil, "文件小于 56 字节或读不到" end if footer:sub(1, 8) ~= FOOTER_MAGIC then return nil, "末尾没有 HD2PBFT1 footer" end local containerLength = u64(footer, 17) if containerLength < HEADER_SIZE + FOOTER_SIZE or containerLength > size then return nil, "footer 里的容器长度不自洽" end local containerBytes = read_tail(path, containerLength) if containerBytes == nil then return nil, "回读容器失败" end if containerBytes:sub(1, 8) ~= CONTAINER_MAGIC then return nil, "容器起点不是 HD2PBX01" end return containerBytes, size end function M.load_rig(searchPaths, logger) searchPaths = searchPaths or M.default_search_paths() for _, path in ipairs(searchPaths) do local probeHandle = io.open(path, "rb") if probeHandle ~= nil then probeHandle:close() local magicHandle = io.open(path, "rb") local magic = magicHandle and magicHandle:read(8) or "" if magicHandle then magicHandle:close() end if magic == RIG_MAGIC then local fileHandle = io.open(path, "rb") local raw = fileHandle and fileHandle:read("*a") or nil if fileHandle then fileHandle:close() end local rig, reason = raw and M.parse_rig(raw) or nil, nil if rig ~= nil then if logger then logger(string.format("[physbone] 从 %s 读到裸 rig：%d 根骨", path, #rig.bones)) end return rig, path end if logger then logger(string.format("[physbone] %s 是 HD2SRG01 但解析失败：%s", path, tostring(reason))) end end local containerBytes, sizeOrReason = M._read_container_bytes(path) local container = containerBytes and M.parse_container(containerBytes) or nil if container == nil and logger then logger(string.format("[physbone] %s 里没有可用容器（%s）", path, tostring(sizeOrReason))) end if container ~= nil then local record = M.find_record(container, "hd2_spring_rig.bin") if record ~= nil then local rig = M.parse_rig(record.data) if rig ~= nil then if logger then logger(string.format("[physbone] 从 %s 读到 %d 根骨（容器 %d 字节）", path, #rig.bones, container.length)) end return rig, path end if logger then local _, reason = M.parse_rig(record.data) logger("[physbone] 容器里 hd2_spring_rig.bin 解析失败：" .. tostring(reason)) end end end end end return nil, "所有候选路径都没找到可用的弹簧 rig" end function M.build_chains(bones) local byIndex = {} for _, bone in ipairs(bones) do byIndex[bone.index] = bone end local children = {} for _, bone in ipairs(bones) do local key = bone.parent children[key] = children[key] or {} children[key][#children[key] + 1] = bone end M.apply_world_segments(bones) local function isForkParent(bone) local kids = children[bone.index] return kids ~= nil and #kids > 1 end local chains, visited = {}, {} local function walk(start) local path = {} local current = start local guard = 0 while current ~= nil do guard = guard + 1 if guard > 10000 then break end if visited[current.index] then break end visited[current.index] = true path[#path + 1] = current local kids = children[current.index] if kids == nil or #kids == 0 then break end if #kids > 1 then break end current = kids[1] end return path end local starts = {} for _, bone in ipairs(bones) do local parent = byIndex[bone.parent] if parent == nil or isForkParent(parent) then starts[#starts + 1] = bone end end table.sort(starts, function(a, b) return a.index < b.index end) for _, start in ipairs(starts) do local path = walk(start) if #path > 0 then path.isBranch = (byIndex[start.parent] ~= nil) path.parentRecord = path.isBranch and byIndex[start.parent] or nil chains[#chains + 1] = path end end for _, bone in ipairs(bones) do if not visited[bone.index] then chains[#chains + 1] = { bone, isBranch = byIndex[bone.parent] ~= nil, parentRecord = byIndex[bone.parent] } end end return chains, byIndex end local SOURCE_UNIT_TO_METERS = 0.75 * 0.0254 local function qmul(ax, ay, az, aw, bx, by, bz, bw) return aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx, aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz end local function qconj(x, y, z, w) return -x, -y, -z, w end local function qrot(qx, qy, qz, qw, vx, vy, vz) local tx = 2 * (qy * vz - qz * vy) local ty = 2 * (qz * vx - qx * vz) local tz = 2 * (qx * vy - qy * vx) return vx + qw * tx + (qy * tz - qz * ty), vy + qw * ty + (qz * tx - qx * tz), vz + qw * tz + (qx * ty - qy * tx) end local function q_axis_angle(ax, ay, az, angle) local length = math.sqrt(ax * ax + ay * ay + az * az) if length < 1e-9 then return 0, 0, 0, 1 end local s = math.sin(angle * 0.5) / length return ax * s, ay * s, az * s, math.cos(angle * 0.5) end local function swing_axis(fx, fy, fz, tx, ty, tz) local dot = fx * tx + fy * ty + fz * tz if dot > 0.9999995 then return nil end local cx, cy, cz = fy * tz - fz * ty, fz * tx - fx * tz, fx * ty - fy * tx local length = math.sqrt(cx * cx + cy * cy + cz * cz) if length < 1e-9 then if dot > 0 then return nil end local ax, ay, az = 0, 0, 1 if math.abs(fz) > 0.9 then ax, ay, az = 1, 0, 0 end cx, cy, cz = fy * az - fz * ay, fz * ax - fx * az, fx * ay - fy * ax length = math.sqrt(cx * cx + cy * cy + cz * cz) if length < 1e-9 then return 1, 0, 0, math.pi end return cx / length, cy / length, cz / length, math.pi end local clamped = math.max(-1, math.min(1, dot)) return cx / length, cy / length, cz / length, math.acos(clamped) end M._q = { mul = qmul, conj = qconj, rot = qrot, axis_angle = q_axis_angle, swing = swing_axis } M.FLAG_FLEXIBLE = 0x01 M.FLAG_RIGID = 0x02 M.FLAG_YAW_CONSTRAINED = 0x04 M.FLAG_PITCH_CONSTRAINED = 0x08 M.FLAG_ANGLE_CONSTRAINED = 0x10 M.FLAG_LENGTH_CONSTRAINED = 0x20 M.FLAG_BASE_SPRING = 0x40 local function flag_set(flags, bit) if type(flags) ~= "number" or flags <= 0 then return false end return math.floor(flags / bit) % 2 == 1 end local function is_torso_anchor(key) if key == "chest" or key == "neck" or key == "head" or key == "hips" or key == "pelvis" then return true end return key:match("^spine%d*$") ~= nil end function M.world_anchor_of(flags, anchorName) local byFlags = flag_set(flags, 0x04) and flag_set(flags, 0x08) and flag_set(flags, 0x10) if not byFlags then return false, "flags 没有 yaw+pitch+angle 三约束" end if anchorName == nil then return true, "锚点未知，保持旧行为" end local key = tostring(anchorName):lower() key = key:gsub("^valvebiped%.bip01_", "") if is_torso_anchor(key) then return false, "锚点在躯干/头（" .. tostring(anchorName) .. "）⇒ 必须跟着躯干转" end return true, "flags 齐全且锚点不是躯干" end function M.gains_of(params, lengthScale, gravityScale, opts) lengthScale = lengthScale or SOURCE_UNIT_TO_METERS gravityScale = gravityScale or SOURCE_UNIT_TO_METERS params = params or {} local kYaw = math.max(tonumber(params.yawStiffness) or 50, 1e-3) local cYaw = math.max(tonumber(params.yawDamping) or 0, 0) local kPitch = math.max(tonumber(params.pitchStiffness) or kYaw, 1e-3) local cPitch = math.max(tonumber(params.pitchDamping) or cYaw, 0) local length = math.max(tonumber(params.length) or 30, 1e-3) * lengthScale local angleLimit = math.abs(tonumber(params.angleLimit) or 0.6) if angleLimit >= math.pi then angleLimit = 0 end local limitSource = "cone" local flags = opts and opts.flags local yawMin, yawMax, pitchMin, pitchMax = 0, 0, 0, 0 local axisLimits = false if flags ~= nil then local relax = (opts and tonumber(opts.limitRelax)) or 1 if relax <= 0 then relax = 1 end local function bound(angle) if angle == 0 then return 0 end if math.abs(angle) >= math.pi then return angle > 0 and 1 or -1 end return math.sin(angle) end local yawSet, pitchSet = false, false if flag_set(flags, M.FLAG_YAW_CONSTRAINED) then local lo = (tonumber(params.minYaw) or 0) * relax local hi = (tonumber(params.maxYaw) or 0) * relax if lo ~= 0 or hi ~= 0 then yawMin, yawMax = bound(lo), bound(hi) axisLimits, yawSet = true, true end end if flag_set(flags, M.FLAG_PITCH_CONSTRAINED) then local lo = (tonumber(params.minPitch) or 0) * relax local hi = (tonumber(params.maxPitch) or 0) * relax if lo ~= 0 or hi ~= 0 then pitchMin, pitchMax = bound(lo), bound(hi) axisLimits, pitchSet = true, true end end if axisLimits then if not yawSet then yawMin, yawMax = -1, 1 end if not pitchSet then pitchMin, pitchMax = -1, 1 end end if axisLimits then limitSource = "yawPitchAxes" elseif flag_set(flags, M.FLAG_ANGLE_CONSTRAINED) and angleLimit == 0 then limitSource = "coneZero" elseif angleLimit == 0 then limitSource = "none" end end local gains = { kYaw = kYaw, cYaw = cYaw, kPitch = kPitch, cPitch = cPitch, L = length, g = (tonumber(params.tipMass) or 0) * gravityScale, limit = angleLimit, limitSource = limitSource, axisLimits = axisLimits, limitYawMin = yawMin, limitYawMax = yawMax, limitPitchMin = pitchMin, limitPitchMax = pitchMax, limitYaw = math.max(math.abs(yawMin), math.abs(yawMax)), limitPitch = math.max(math.abs(pitchMin), math.abs(pitchMax)), sinTotal = angleLimit > 0 and math.sin(angleLimit) or 0, cosLimit = math.cos(angleLimit), omegaYaw = math.sqrt(kYaw), zetaYaw = cYaw / (2 * math.sqrt(kYaw)), omegaPitch = math.sqrt(kPitch), zetaPitch = cPitch / (2 * math.sqrt(kPitch)), } if opts and opts.normalize == true then M.normalize_gains(gains) else gains.normalized = false end return gains end M.OMEGA_BAND = { min = 4, max = 12 } M.ZETA_BAND = { min = 0.4, max = 1.2 } function M.normalize_gains(gains) local k, c, g, L = gains.kYaw, gains.cYaw, gains.g, gains.L if k == nil or L == nil or L <= 0 then return gains end local omega = math.sqrt(math.max(k, 1e-9)) local zeta = (c or 0) / (2 * omega) local newOmega = math.max(M.OMEGA_BAND.min, math.min(M.OMEGA_BAND.max, omega)) local newZeta = math.max(M.ZETA_BAND.min, math.min(M.ZETA_BAND.max, zeta)) gains.omegaRaw, gains.zetaRaw = omega, zeta if math.abs(newOmega - omega) < 1e-9 and math.abs(newZeta - zeta) < 1e-9 then gains.normalized = false return gains end local droop = math.atan((g or 0) / math.max(k * L, 1e-9)) gains.droopRaw = droop local newK = newOmega * newOmega gains.kYaw = newK gains.cYaw = 2 * newZeta * newOmega local omegaPitch = math.sqrt(math.max(gains.kPitch or k, 1e-9)) local newOmegaPitch = math.max(M.OMEGA_BAND.min, math.min(M.OMEGA_BAND.max, omegaPitch)) gains.kPitch = newOmegaPitch * newOmegaPitch gains.cPitch = 2 * newZeta * newOmegaPitch gains.omegaYaw, gains.zetaYaw = newOmega, newZeta gains.omegaPitch, gains.zetaPitch = newOmegaPitch, newZeta gains.normalized = true return gains end local function q_to_axis_angle(qx, qy, qz, qw) if qw < 0 then qx, qy, qz, qw = -qx, -qy, -qz, -qw end local s2 = qx * qx + qy * qy + qz * qz local len = math.sqrt(s2) if len < 1e-9 then return 0, 0, 1, 0 end return qx / len, qy / len, qz / len, 2 * math.atan2(len, qw) end M._q.to_axis_angle = q_to_axis_angle function M.relax_bending(item, blend, budget) local dirs = item.dirs local rest = item.restDir local count = #dirs if blend == nil or blend <= 0 or rest == nil then return false end if count < 3 then return false end local extra = item.bendExtra if extra == nil then extra = {}; item.bendExtra = extra end local smoothed = item.bendSmooth if smoothed == nil then smoothed = {}; item.bendSmooth = smoothed end local total = 0 for index = 2, count do local sr, sc = rest[index - 1], rest[index] local ba, bb, bc, bAngle = swing_axis(sr[1], sr[2], sr[3], sc[1], sc[2], sc[3]) local da, db, dc = dirs[index - 1], dirs[index] local ca, cb, cc, cAngle = swing_axis(da[1], da[2], da[3], db[1], db[2], db[3]) local ex, ey, ez = 0, 0, 0 if cAngle ~= nil then local curX, curY, curZ, curW = q_axis_angle(ca, cb, cc, cAngle) local bindX, bindY, bindZ, bindW = 0, 0, 0, 1 if bAngle ~= nil then bindX, bindY, bindZ, bindW = q_axis_angle(ba, bb, bc, bAngle) end local qx, qy, qz, qw = qmul(curX, curY, curZ, curW, -bindX, -bindY, -bindZ, bindW) local ax, ay, az, angle = q_to_axis_angle(qx, qy, qz, qw) ex, ey, ez = ax * angle, ay * angle, az * angle end local slot = extra[index] if slot == nil then slot = {}; extra[index] = slot end slot[1], slot[2], slot[3] = ex, ey, ez total = total + math.sqrt(ex * ex + ey * ey + ez * ez) end local scale = 1 if budget ~= nil and budget > 0 and total > budget then scale = budget / total end for index = 2, count do local cur = extra[index] local prev = extra[index - 1] or cur local next = extra[index + 1] or cur local avgX = (prev[1] + 2 * cur[1] + next[1]) * 0.25 local avgY = (prev[2] + 2 * cur[2] + next[2]) * 0.25 local avgZ = (prev[3] + 2 * cur[3] + next[3]) * 0.25 local slot = smoothed[index] if slot == nil then slot = {}; smoothed[index] = slot end slot[1] = (cur[1] + (avgX - cur[1]) * blend) * scale slot[2] = (cur[2] + (avgY - cur[2]) * blend) * scale slot[3] = (cur[3] + (avgZ - cur[3]) * blend) * scale end for index = 2, count do local sr, sc = rest[index - 1], rest[index] local ba, bb, bc, bAngle = swing_axis(sr[1], sr[2], sr[3], sc[1], sc[2], sc[3]) local bindX, bindY, bindZ, bindW = 0, 0, 0, 1 if bAngle ~= nil then bindX, bindY, bindZ, bindW = q_axis_angle(ba, bb, bc, bAngle) end local smooth = smoothed[index] local sx, sy, sz = smooth[1], smooth[2], smooth[3] local sa = math.sqrt(sx * sx + sy * sy + sz * sz) local exX, exY, exZ, exW = 0, 0, 0, 1 if sa > 1e-12 then exX, exY, exZ, exW = q_axis_angle(sx / sa, sy / sa, sz / sa, sa) end local qx, qy, qz, qw = qmul(bindX, bindY, bindZ, bindW, exX, exY, exZ, exW) local d = dirs[index - 1] local nx, ny, nz = qrot(qx, qy, qz, qw, d[1], d[2], d[3]) local len = math.sqrt(nx * nx + ny * ny + nz * nz) if len > 1e-9 then local slot = dirs[index] slot[1], slot[2], slot[3] = nx / len, ny / len, nz / len end end return true end local function ensure_rest_dirs(item, qx, qy, qz, qw) local gqx, gqy, gqz, gqw = qx, qy, qz, qw if item.goalQ ~= nil then gqx, gqy, gqz, gqw = item.goalQ[1], item.goalQ[2], item.goalQ[3], item.goalQ[4] end local count = #item.bones local rest = item.restDir if rest == nil then rest = {}; item.restDir = rest end local rel = item.relDev if rel == nil then rel = {}; item.relDev = rel end for index = 1, count do local s = item.segDirLocal[index] local slot = rest[index] if slot == nil then slot = {}; rest[index] = slot end slot[1], slot[2], slot[3] = qrot(gqx, gqy, gqz, gqw, s[1], s[2], s[3]) rel[index] = nil end for index = 2, count do local a, b = rest[index - 1], rest[index] local ax, ay, az, angle = swing_axis(a[1], a[2], a[3], b[1], b[2], b[3]) if ax ~= nil then rel[index] = { ax, ay, az, angle } end end item.restQx, item.restQy, item.restQz, item.restQw = qx, qy, qz, qw end M._ensure_rest_dirs = ensure_rest_dirs function M.step_tip(item, dt, apx, apy, apz, qx, qy, qz, qw) local bones, tips = item.bones, item.tips local prevX, prevY, prevZ local sqrt, acos = math.sqrt, math.acos if item.restQx ~= qx or item.restQy ~= qy or item.restQz ~= qz or item.restQw ~= qw then ensure_rest_dirs(item, qx, qy, qz, qw) end local restDirs, relDevs = item.restDir, item.relDev for k = 1, #bones do local bone, tip, gains = bones[k], tips[k], bones[k].gains local bx, by, bz do local ox, oy, oz = qrot(qx, qy, qz, qw, bone.offLocal[1], bone.offLocal[2], bone.offLocal[3]) bx, by, bz = apx + ox, apy + oy, apz + oz end local rest, rel = restDirs[k], relDevs[k] if k == 1 then prevX, prevY, prevZ = rest[1], rest[2], rest[3] elseif rel == nil then local d = item.dirs[k - 1] prevX, prevY, prevZ = d[1], d[2], d[3] else local rqx, rqy, rqz, rqw = q_axis_angle(rel[1], rel[2], rel[3], rel[4]) local d = item.dirs[k - 1] prevX, prevY, prevZ = qrot(rqx, rqy, rqz, rqw, d[1], d[2], d[3]) end local lx, ly, lz = qrot(qx, qy, qz, qw, bone.frameLocal[1], bone.frameLocal[2], bone.frameLocal[3]) local ux, uy, uz = qrot(qx, qy, qz, qw, bone.frameLocal[4], bone.frameLocal[5], bone.frameLocal[6]) local gx = bx + gains.L * prevX local gy = by + gains.L * prevY local gz = bz + gains.L * prevZ if not tip.ready then tip.px, tip.py, tip.pz = gx, gy, gz tip.vx, tip.vy, tip.vz = 0, 0, 0 tip.ready = true end local ex, ey, ez = gx - tip.px, gy - tip.py, gz - tip.pz local errYaw, errPitch = lx * ex + ly * ey + lz * ez, ux * ex + uy * ey + uz * ez local velYaw = lx * tip.vx + ly * tip.vy + lz * tip.vz local velPitch = ux * tip.vx + uy * tip.vy + uz * tip.vz local accYaw = gains.kYaw * errYaw - gains.cYaw * velYaw local accPitch = gains.kPitch * errPitch - gains.cPitch * velPitch local ax = accYaw * lx + accPitch * ux local ay = accYaw * ly + accPitch * uy local az = accYaw * lz + accPitch * uz - gains.g tip.vx, tip.vy, tip.vz = tip.vx + ax * dt, tip.vy + ay * dt, tip.vz + az * dt tip.px, tip.py, tip.pz = tip.px + tip.vx * dt, tip.py + tip.vy * dt, tip.pz + tip.vz * dt local dx, dy, dz = tip.px - bx, tip.py - by, tip.pz - bz local length = math.sqrt(dx * dx + dy * dy + dz * dz) if length < 1e-6 then dx, dy, dz, length = prevX, prevY, prevZ, 1 end local nx, ny, nz = dx / length, dy / length, dz / length if gains.axisLimits then local lf = bone.limitFrame local blx, bly, blz, bux, buy, buz, bbx, bby, bbz if lf ~= nil then blx, bly, blz = lf[1], lf[2], lf[3] bux, buy, buz = lf[4], lf[5], lf[6] bbx, bby, bbz = lf[7], lf[8], lf[9] else local b = item.segDirLocal[k] local f = bone.frameLocal blx, bly, blz = qrot(qx, qy, qz, qw, f[1], f[2], f[3]) bux, buy, buz = qrot(qx, qy, qz, qw, f[4], f[5], f[6]) bbx, bby, bbz = qrot(qx, qy, qz, qw, b[1], b[2], b[3]) end local devYaw = blx * nx + bly * ny + blz * nz local devPitch = bux * nx + buy * ny + buz * nz local overYaw, overPitch = 0, 0 if devYaw > gains.limitYawMax then devYaw, overYaw = gains.limitYawMax, 1 elseif devYaw < gains.limitYawMin then devYaw, overYaw = gains.limitYawMin, -1 end if devPitch > gains.limitPitchMax then devPitch, overPitch = gains.limitPitchMax, 1 elseif devPitch < gains.limitPitchMin then devPitch, overPitch = gains.limitPitchMin, -1 end if gains.sinTotal > 0 then local magnitude = math.sqrt((devYaw * devYaw) + (devPitch * devPitch)) if magnitude > gains.sinTotal then local scale = gains.sinTotal / magnitude devYaw, devPitch = devYaw * scale, devPitch * scale if overYaw == 0 then overYaw = 1 end if overPitch == 0 then overPitch = 1 end end end if overYaw ~= 0 or overPitch ~= 0 then local vx = bbx + devYaw * blx + devPitch * bux local vy = bby + devYaw * bly + devPitch * buy local vz = bbz + devYaw * blz + devPitch * buz local vlen = math.sqrt(vx * vx + vy * vy + vz * vz) if vlen > 1e-9 then vx, vy, vz = vx / vlen, vy / vlen, vz / vlen local soft = bone.limitSoft or 0.4 local mixX = nx + (vx - nx) * soft local mixY = ny + (vy - ny) * soft local mixZ = nz + (vz - nz) * soft local mlen = math.sqrt(mixX * mixX + mixY * mixY + mixZ * mixZ) if mlen > 1e-9 then nx, ny, nz = mixX / mlen, mixY / mlen, mixZ / mlen end local vyaw = tip.vx * blx + tip.vy * bly + tip.vz * blz if overYaw > 0 and vyaw > 0 then tip.vx, tip.vy, tip.vz = tip.vx - vyaw * blx, tip.vy - vyaw * bly, tip.vz - vyaw * blz elseif overYaw < 0 and vyaw < 0 then tip.vx, tip.vy, tip.vz = tip.vx - vyaw * blx, tip.vy - vyaw * bly, tip.vz - vyaw * blz end local vpitch = tip.vx * bux + tip.vy * buy + tip.vz * buz if overPitch > 0 and vpitch > 0 then tip.vx, tip.vy, tip.vz = tip.vx - vpitch * bux, tip.vy - vpitch * buy, tip.vz - vpitch * buz elseif overPitch < 0 and vpitch < 0 then tip.vx, tip.vy, tip.vz = tip.vx - vpitch * bux, tip.vy - vpitch * buy, tip.vz - vpitch * buz end end end end local dot = nx * prevX + ny * prevY + nz * prevZ if not gains.axisLimits and gains.limit > 0 and dot < gains.cosLimit then local sx, sy, sz, _ = swing_axis(prevX, prevY, prevZ, nx, ny, nz) if sx ~= nil then local rqx, rqy, rqz, rqw = q_axis_angle(sx, sy, sz, gains.limit) local obx, oby, obz = nx, ny, nz nx, ny, nz = qrot(rqx, rqy, rqz, rqw, prevX, prevY, prevZ) local anx = obx - prevX * dot local any = oby - prevY * dot local anz = obz - prevZ * dot local alen = math.sqrt(anx * anx + any * any + anz * anz) if alen > 1e-9 then anx, any, anz = anx / alen, any / alen, anz / alen local outward = tip.vx * anx + tip.vy * any + tip.vz * anz if outward > 0 then tip.vx, tip.vy, tip.vz = tip.vx - outward * anx, tip.vy - outward * any, tip.vz - outward * anz end end else nx, ny, nz = prevX, prevY, prevZ end end tip.px, tip.py, tip.pz = bx + gains.L * nx, by + gains.L * ny, bz + gains.L * nz local radial = tip.vx * nx + tip.vy * ny + tip.vz * nz tip.vx, tip.vy, tip.vz = tip.vx - radial * nx, tip.vy - radial * ny, tip.vz - radial * nz local speed2 = tip.vx * tip.vx + tip.vy * tip.vy + tip.vz * tip.vz if speed2 > (item.maxSpeed2 or 0) then item.maxSpeed2 = speed2 end local slot = item.dirs[k] if slot == nil then slot = {}; item.dirs[k] = slot end slot[1], slot[2], slot[3] = nx, ny, nz end if item.bendBlend ~= nil and item.bendBlend > 0 then M.relax_bending(item, item.bendBlend, item.bendBudget) end end function M.local_rotations(item, qx, qy, qz, qw) local cqx, cqy, cqz, cqw = qconj(qx, qy, qz, qw) local ax, ay, az, aw = 0, 0, 0, 1 local out = item.rotBuf if out == nil then out = {}; item.rotBuf = out end for k = 1, #item.bones do local dir = item.dirs[k] or item.segDirLocal[k] local dlx, dly, dlz = qrot(cqx, cqy, cqz, cqw, dir[1], dir[2], dir[3]) local ax2, ay2, az2, aw2 = qconj(ax, ay, az, aw) local tlx, tly, tlz = qrot(ax2, ay2, az2, aw2, dlx, dly, dlz) local seg = item.segDirLocal[k] local sx, sy, sz, angle = swing_axis(seg[1], seg[2], seg[3], tlx, tly, tlz) if sx == nil then sx, sy, sz, angle = 0, 0, 1, 0 end local slot = out[k] if slot == nil then slot = {}; out[k] = slot end slot[1], slot[2], slot[3], slot[4] = sx, sy, sz, angle local qx3, qy3, qz3, qw3 = q_axis_angle(sx, sy, sz, angle) ax, ay, az, aw = qmul(ax, ay, az, aw, qx3, qy3, qz3, qw3) end local acc = item.accQBuf if acc == nil then acc = {}; item.accQBuf = acc end acc[1], acc[2], acc[3], acc[4] = ax, ay, az, aw item.accQ = acc return out end local MASS_BASE = 300.0 function M.derive_gains(params) local stiffness = math.max(params.yawStiffness or 50, 1) local damping = params.yawDamping or 7 local mass = math.max((params.tipMass or 200) / MASS_BASE, 0.05) local omega = math.sqrt(stiffness / mass) local zeta = damping / (2 * math.sqrt(stiffness * mass)) if zeta < 0.05 then zeta = 0.05 elseif zeta > 1.5 then zeta = 1.5 end return omega, zeta end function M.apply_world_segments(bones) local byIndex = {} for _, bone in ipairs(bones) do byIndex[bone.index] = bone end local function distance(a, b) local dx, dy, dz = a.pos[1] - b.pos[1], a.pos[2] - b.pos[2], a.pos[3] - b.pos[3] return math.sqrt(dx * dx + dy * dy + dz * dz) end for _, bone in ipairs(bones) do local length = nil local parent = byIndex[bone.parent] if parent ~= nil then length = distance(bone, parent) else for _, other in ipairs(bones) do if other.parent == bone.index then length = distance(bone, other) break end end end if length == nil or length < 0.01 then length = 10.0 end bone.segmentLength = length end return bones end function M.new_spring(bone, segmentUnitScale) segmentUnitScale = segmentUnitScale or SOURCE_UNIT_TO_METERS local omega, zeta = M.derive_gains(bone.params) local dx, dy, dz = bone.pos[1], bone.pos[2], bone.pos[3] return { bone = bone, omega = omega, zeta = zeta, limit = math.abs(bone.params.angleLimit or 0.6), segmentLength = math.max( ((bone.params and bone.params.length) or (bone.segmentLength or math.sqrt(dx * dx + dy * dy + dz * dz))) * segmentUnitScale, 1e-3), yaw = 0, pitch = 0, yawVelocity = 0, pitchVelocity = 0, } end function M.step_spring(spring, dt, accelX, accelY, accelZ) local axes = { accelY, accelZ } local state = { spring.yaw, spring.pitch } local velocity = { spring.yawVelocity, spring.pitchVelocity } for axis = 1, 2 do local drive = axes[axis] / spring.segmentLength local accel = -spring.omega * spring.omega * state[axis] - 2 * spring.zeta * spring.omega * velocity[axis] + drive velocity[axis] = velocity[axis] + accel * dt state[axis] = state[axis] + velocity[axis] * dt local limit = spring.limit if limit > 0 and math.abs(state[axis]) > limit then state[axis] = (state[axis] > 0) and limit or -limit velocity[axis] = velocity[axis] * -0.25 end end local function sane(value) if type(value) ~= "number" then return 0 end if value ~= value or value == math.huge or value == -math.huge then return 0 end return value end spring.yaw, spring.pitch = sane(state[1]), sane(state[2]) spring.yawVelocity, spring.pitchVelocity = sane(velocity[1]), sane(velocity[2]) if spring.limit > 0 then if spring.yaw > spring.limit then spring.yaw = spring.limit end if spring.yaw < -spring.limit then spring.yaw = -spring.limit end if spring.pitch > spring.limit then spring.pitch = spring.limit end if spring.pitch < -spring.limit then spring.pitch = -spring.limit end end end M.MASS_BASE = MASS_BASE M.default_anchor_map = { ["ValveBiped.Bip01_Head1"] = "head", ["Bip01_Head1"] = "head", ["Head1"] = "head", ["ValveBiped.Bip01_Spine4"] = "chest", ["Spine4"] = "chest", ["ValveBiped.Bip01_Spine2"] = "spine2", ["Spine2"] = "spine2", ["ValveBiped.Bip01_Spine1"] = "spine1", ["Spine1"] = "spine1", ["ValveBiped.Bip01_Spine"] = "spine1", ["Spine"] = "spine1", ["ValveBiped.Bip01_Pelvis"] = "hips", ["Pelvis"] = "hips", ["ValveBiped.Bip01_L_Calf"] = "l_knee", ["L_Calf"] = "l_knee", ["ValveBiped.Bip01_R_Calf"] = "r_knee", ["R_Calf"] = "r_knee", ["ValveBiped.Bip01_L_UpperArm"] = "l_shoulder", ["L_UpperArm"] = "l_shoulder", ["ValveBiped.Bip01_R_UpperArm"] = "r_shoulder", ["R_UpperArm"] = "r_shoulder", ["ValveBiped.Bip01_L_Forearm"] = "l_elbow", ["L_Forearm"] = "l_elbow", ["ValveBiped.Bip01_R_Forearm"] = "r_elbow", ["R_Forearm"] = "r_elbow", ["ValveBiped.Bip01_L_Hand"] = "l_hand", ["L_Hand"] = "l_hand", ["ValveBiped.Bip01_R_Hand"] = "r_hand", ["R_Hand"] = "r_hand", ["ValveBiped.Bip01_L_Thigh"] = "l_thigh", ["L_Thigh"] = "l_thigh", ["ValveBiped.Bip01_R_Thigh"] = "r_thigh", ["R_Thigh"] = "r_thigh", ["ValveBiped.Bip01_L_Foot"] = "l_foot", ["L_Foot"] = "l_foot", ["ValveBiped.Bip01_R_Foot"] = "r_foot", ["R_Foot"] = "r_foot", ["ValveBiped.Bip01_Neck1"] = "neck", ["Neck1"] = "neck", } function M.anchor_name(sourceParentName, anchorMap) anchorMap = anchorMap or M.default_anchor_map local mapped = anchorMap[sourceParentName] if mapped ~= nil then return mapped end local stripped = M.bone_name_aliases(sourceParentName)[2] if stripped ~= nil then return anchorMap[stripped] end return nil end function M.bone_name_aliases(name) if type(name) ~= "string" or #name == 0 then return {} end local stripped = name:match("^j%x+/(.+)$") if stripped ~= nil and #stripped > 0 then return { name, stripped } end return { name } end local function snapshot_pose(S, pose) if pose == nil then return nil end local ok, e = pcall(function() return { S.Matrix4x4.to_elements(pose) } end) if not ok or type(e) ~= "table" or #e < 12 then return nil end for index = 1, 12 do local value = e[index] if type(value) ~= "number" or value ~= value then return nil end end return { px = e[10], py = e[11], pz = e[12], r = { e[1], e[2], e[3], e[4], e[5], e[6], e[7], e[8], e[9] }, } end local function stored9_to_axis_angle(r) if type(r) ~= "table" or #r < 9 then return nil end local m11, m12, m13 = r[1], r[4], r[7] local m21, m22, m23 = r[2], r[5], r[8] local m31, m32, m33 = r[3], r[6], r[9] local trace = m11 + m22 + m33 local cos = math.max(-1, math.min(1, (trace - 1) * 0.5)) local angle = math.acos(cos) if angle < 1e-6 then return nil end local ax, ay, az if angle < math.pi - 1e-3 then ax = (m32 - m23) * 0.5 / math.sin(angle) ay = (m13 - m31) * 0.5 / math.sin(angle) az = (m21 - m12) * 0.5 / math.sin(angle) else local xx = math.max(0, (m11 + 1) * 0.5) local yy = math.max(0, (m22 + 1) * 0.5) local zz = math.max(0, (m33 + 1) * 0.5) ax, ay, az = math.sqrt(xx), math.sqrt(yy), math.sqrt(zz) if m21 + m12 < 0 then ay = -ay end if m31 + m13 < 0 then az = -az end end local length = math.sqrt(ax * ax + ay * ay + az * az) if length < 1e-9 then return nil end return ax / length, ay / length, az / length, angle end local function rebuild_pose(S, snapshot) if snapshot == nil then return nil end local ax, ay, az, angle = stored9_to_axis_angle(snapshot.r) local q if ax == nil then q = S.Quaternion.axis_angle(S.Vector3(0, 0, 1), 0) else q = S.Quaternion.axis_angle(S.Vector3(ax, ay, az), angle) end if q == nil then return nil end return S.Matrix4x4.from_quaternion_position(q, S.Vector3(snapshot.px, snapshot.py, snapshot.pz)) end local function read_vec3(S, vector) if vector == nil then return nil end local ok, x, y, z = pcall(function() return S.Vector3.to_elements(vector) end) if ok and type(x) == "number" and x == x then return x, y, z end return nil end local function read_quat4(S, unit, node) if unit == nil or node == nil then return nil end if type(S.Quaternion) ~= "table" or type(rawget(S.Quaternion, "to_elements")) ~= "function" then return nil end local ok, x, y, z, w = pcall(function() local q = S.Unit.world_rotation(unit, node) if q == nil then return nil end return S.Quaternion.to_elements(q) end) if not ok or type(x) ~= "number" or type(w) ~= "number" then return nil end local length = math.sqrt(x * x + y * y + z * z + w * w) if length < 1e-9 then return nil end return x / length, y / length, z / length, w / length end local function pose_sane(S, pose) local ok, e = pcall(function() return { S.Matrix4x4.to_elements(pose) } end) if not ok or e == nil then return false end for index = 1, 12 do local value = e[index] if type(value) ~= "number" or value ~= value or value > 1e6 or value < -1e6 then return false end end local a, b, c = e[1], e[2], e[3] local d, f1, g = e[4], e[5], e[6] local h, i, j = e[7], e[8], e[9] local det = a * (f1 * j - g * i) - b * (d * j - g * h) + c * (d * i - f1 * h) if det < 0.5 or det > 1.5 then return false end return true end function M.unit_alive(S, unit) if unit == nil then return false, "unit 为 nil" end if type(S) ~= "table" or type(S.Unit) ~= "table" then return true end local alive = rawget(S.Unit, "alive") if type(alive) ~= "function" then return true end local ok, value = pcall(alive, unit) if not ok then return false, "Unit.alive 抛错：" .. tostring(value) end if value == false then return false end return true end function M.session_identity(session) local S = session.S local unit = session.unit local now = { nodes = nil, has = nil } local okCount, count = pcall(function() return S.Unit.num_scene_graph_items(unit) end) if okCount and type(count) == "number" then now.nodes = count end if session.identityNode ~= nil then local okHas, has = pcall(function() return S.Unit.has_node(unit, session.identityNode) end) if okHas then now.has = has end end return now end M.frame = nil function M.begin_frame(stamp) M.frame = stamp end function M.session_health(session, stamp) if session == nil then return "dead" end if session.dead ~= nil then return session.dead end if stamp ~= nil and session.healthStamp == stamp then return "ok" end if stamp ~= nil then session.healthStamp = stamp end local S = session.S local aliveNow, aliveError = M.unit_alive(S, session.unit) if not aliveNow then session.dead = "dead" session.deadReason = aliveError return "dead" end session.healthFrames = (session.healthFrames or 0) + 1 local every = session.identityEvery or 30 if (session.healthFrames % every) == 0 then local now = M.session_identity(session) session.identityNow = now if now.nodes ~= nil and session.nodeCount ~= nil and now.nodes ~= session.nodeCount then if not session.rebuildLogged then session.rebuildLogged = true local logger = session.logger or function() end logger("[physbone][LIFECYCLE] 场景图节点数 %s→%s ⇒ 判定为重建，停止驱动该 Unit（等重挂）", tostring(session.nodeCount), tostring(now.nodes)) end session.dead = "rebuilt" return "rebuilt" end if now.has ~= nil and now.has ~= true and not session.identityDriftLogged then session.identityDriftLogged = true local logger = session.logger or function() end logger("[physbone][IDENTITY] 抽样骨名 has_node=false（nodes %s→%s）——仅观察，不停止驱动", tostring(session.nodeCount), tostring(now.nodes)) end if session.strictIdentity and (now.has ~= nil and now.has ~= true) then session.dead = "rebuilt" return "rebuilt" end end return "ok" end local boneNamesByRig = setmetatable({}, { __mode = "k" }) local rootPositionsByRig = setmetatable({}, { __mode = "k" }) local function rig_root_positions(rig) local cached = rootPositionsByRig[rig] if cached ~= nil then return cached end local byIndex, positions = {}, {} for position = 1, #rig.bones do byIndex[rig.bones[position].index] = true end for position = 1, #rig.bones do local bone = rig.bones[position] if bone.parent == nil or byIndex[bone.parent] == nil then positions[#positions + 1] = position end end rootPositionsByRig[rig] = positions return positions end local function rig_bone_names(rig) local cached = boneNamesByRig[rig] if cached ~= nil then return cached end local names = {} for index = 1, #rig.bones do local aliases, out = M.bone_name_aliases(rig.bones[index].name), {} for _, name in ipairs(aliases or {}) do if type(name) == "string" and #name > 0 then out[#out + 1] = name end end names[index] = out end boneNamesByRig[rig] = names return names end local function unit_has_bone(S, unit, aliases) for _, name in ipairs(aliases) do local ok, has = pcall(S.Unit.has_node, unit, name) if ok and has == true then return true end end return false end function M.probe_carriers(S, unit, candidates) if type(candidates) ~= "table" or #candidates == 0 then return true end if M.unit_alive(S, unit) ~= true then return false end for index = 1, #candidates do local rig = candidates[index].rig if rig ~= nil and type(rig.bones) == "table" and #rig.bones > 0 then local aliasesByBone = rig_bone_names(rig) local roots = rig_root_positions(rig) if #roots == 0 then return true end for _, position in ipairs(roots) do local aliases = aliasesByBone[position] if aliases ~= nil and #aliases > 0 and unit_has_bone(S, unit, aliases) then return true end end end end return false end function M.select_rig(S, units, candidates) if type(candidates) ~= "table" or #candidates == 0 then return nil, {} end units = units or {} local scored = {} for order, candidate in ipairs(candidates) do local rig = candidate.rig if rig ~= nil and type(rig.bones) == "table" and #rig.bones > 0 then local aliasesByBone = rig_bone_names(rig) local total = #rig.bones local score = 0 for _, unit in ipairs(units) do if M.unit_alive(S, unit) then local hits = 0 for bone = 1, total do local aliases = aliasesByBone[bone] if aliases ~= nil and #aliases > 0 and unit_has_bone(S, unit, aliases) then hits = hits + 1 end if hits >= total then break end end if hits > score then score = hits end end end scored[#scored + 1] = { rig = rig, path = candidate.path, order = order, score = score, total = total, full = (score == total), } end end if #scored == 0 then return nil, scored end table.sort(scored, function(a, b) if a.full ~= b.full then return a.full end if a.score ~= b.score then return a.score > b.score end if a.total ~= b.total then return a.total > b.total end return a.order < b.order end) return scored[1], scored end function M.attach_cache_key(S, unit, nodeCount) local ok, value = pcall(function() return S.Unit.name_hash(unit) end) if not ok or type(value) ~= "string" or #value < 8 then return nil, nil end local cache = M._attachCache if cache == nil then cache = {}; M._attachCache = cache end return value .. "|" .. tostring(nodeCount), cache end function M.clear_attach_cache() M._attachCache = {} end function M.attach(S, unit, rig, options) options = options or {} local logger = options.logger or function() end logger("[physbone] attach 进入：rig %d 根骨", #rig.bones) if not M.unit_alive(S, unit) then logger("[physbone] attach 放弃：目标 Unit 已销毁（alive=false）") return { S = S, world = options.world, unit = unit, rig = rig, sessions = {}, dead = "dead" } end local id32 = function(text) local ok, value = pcall(function() return S.Application.string_to_id32(text) end) if ok then return value end return nil end M._quatFromElements = type(S.Quaternion) == "table" and type(rawget(S.Quaternion, "from_elements")) == "function" logger("[physbone] 四元数 from_elements=%s（仅类型检查）", tostring(M._quatFromElements)) if options.fastWrite ~= false then M.probe_fast_write(S, logger) end logger("[physbone] attach 开始：rig %d 根骨", #rig.bones) local chains = M.build_chains(rig.bones) logger("[physbone] 链数 %d", #chains) local sessions, skippedNoNode, skippedNoAnchor = {}, 0, 0 local okCount, nodeCount = pcall(function() return S.Unit.num_scene_graph_items(unit) end) if not okCount or type(nodeCount) ~= "number" then logger("[physbone] 拿不到节点总数，放弃 attach") return { S = S, world = options.world, unit = unit, rig = rig, sessions = {} } end local function resolveNode(text) if type(text) ~= "string" or #text == 0 then return nil end local aliases = M.bone_name_aliases(text) local refs = {} for _, candidate in ipairs(aliases or {}) do refs[#refs + 1] = candidate end for _, candidate in ipairs(aliases or {}) do local id = id32(candidate) if id ~= nil then refs[#refs + 1] = id end end for _, ref in ipairs(refs) do local okHas, has = pcall(function() return S.Unit.has_node(unit, ref) end) if okHas and has == true then local okNode, node = pcall(function() return S.Unit.node(unit, ref) end) if okNode and type(node) == "number" and node >= 1 and node <= nodeCount then return node end end end return nil end local cacheKey, attachCache = M.attach_cache_key(S, unit, nodeCount) local cachedChains = cacheKey and attachCache[cacheKey] if cachedChains ~= nil then logger("[physbone] 复用同款护甲的节点解析缓存（%d 条链，省掉约 %d 次引擎调用）", #chains, #chains * 2 * 3) end for chainIndex = 1, #chains do local chain = chains[chainIndex] if not M.unit_alive(S, unit) then logger("[physbone] attach 中断：第 %d/%d 条链时目标 Unit 已销毁", chainIndex, #chains) return { S = S, world = options.world, unit = unit, rig = rig, sessions = {}, dead = "dead", partialSessions = sessions } end logger("[physbone] 链 #%d/%d：首节=%s 节数=%s", chainIndex, #chains, tostring(chain and chain[1] and chain[1].name), tostring(chain and #chain)) if chain == nil then skippedNoNode = skippedNoNode + 1 elseif options.maxChains and #sessions >= options.maxChains then break else local cached = cachedChains and cachedChains[chainIndex] local nodes, allFound = nil, true if cached ~= nil and cached.nodes ~= nil then local firstBone = chain[1] local firstId = firstBone ~= nil and id32(firstBone.name) or nil if firstId ~= nil then local okHas, has = pcall(function() return S.Unit.has_node(unit, firstId) end) if okHas and has == true then nodes = cached.nodes end end end if nodes == nil then nodes = {} for _, bone in ipairs(chain) do local node = resolveNode(bone.name) if node == nil then allFound = false break end nodes[#nodes + 1] = node end end if not allFound then skippedNoNode = skippedNoNode + 1 else local anchorName = M.anchor_name(chain[1].parentName, options.anchorMap) or chain[1].parentName local anchorNode = cached and cached.anchorNode or nil if anchorNode == nil then if anchorName ~= nil then anchorNode = resolveNode(anchorName) end end if anchorNode == nil then skippedNoAnchor = skippedNoAnchor + 1 else local springs, basePoses = {}, {} local share = 1 / math.max(#chain, 1) local snapshotFailed = false for index, bone in ipairs(chain) do springs[index] = M.new_spring(bone, options.segmentUnitScale) local ok, pose = pcall(function() return S.Unit.local_pose(unit, nodes[index]) end) local snap = (ok and pose ~= nil) and snapshot_pose(S, pose) or nil basePoses[index] = snap if basePoses[index] == nil then snapshotFailed = true end end local lengthScale = options.lengthScale or options.segmentUnitScale or ((options.rigLengthUnit == "meter") and 1.0 or SOURCE_UNIT_TO_METERS) local gravityScale = options.gravityScale or SOURCE_UNIT_TO_METERS local tipData = nil if not snapshotFailed then local bindWorld, okWorld = {}, true for index = 1, #nodes do local wx, wy, wz = read_vec3(S, S.Unit.world_position(unit, nodes[index])) if wx == nil then okWorld = false break end bindWorld[index] = { wx, wy, wz } end local qbx, qby, qbz, qbw = read_quat4(S, unit, anchorNode) if okWorld and qbx ~= nil then local awx, awy, awz = read_vec3(S, S.Unit.world_position(unit, anchorNode)) local cqx, cqy, cqz, cqw = qconj(qbx, qby, qbz, qbw) local bonesNew, tipsNew, segDirLocal = {}, {}, {} for index = 1, #chain do local world = bindWorld[index] local ox, oy, oz = world[1] - awx, world[2] - awy, world[3] - awz local lx, ly, lz = qrot(cqx, cqy, cqz, cqw, ox, oy, oz) local gains = M.gains_of(chain[index].params, lengthScale, gravityScale, { flags = chain[index].flags, limitRelax = options.limitRelax }) bonesNew[index] = { gains = gains, offLocal = { lx, ly, lz }, frameLocal = { 0, 0, 1, 0, 1, 0 }, } tipsNew[index] = { ready = false, px = 0, py = 0, pz = 0, vx = 0, vy = 0, vz = 0 } end local spacingSum, spacingCount, spacingMin = 0, 0, math.huge for index = 1, #chain - 1 do local a, b = bindWorld[index], bindWorld[index + 1] local dx, dy, dz = b[1] - a[1], b[2] - a[2], b[3] - a[3] local distance = math.sqrt(dx * dx + dy * dy + dz * dz) if distance > 1e-9 then spacingSum = spacingSum + distance spacingCount = spacingCount + 1 if distance < spacingMin then spacingMin = distance end end end local spacingAvg = spacingCount > 0 and (spacingSum / spacingCount) or nil local straightX, straightY, straightZ for index = 1, #chain do local a = bindWorld[index] local sx, sy, sz if index < #chain then local b = bindWorld[index + 1] sx, sy, sz = b[1] - a[1], b[2] - a[2], b[3] - a[3] elseif index > 1 then local previous = bindWorld[index - 1] sx, sy, sz = a[1] - previous[1], a[2] - previous[2], a[3] - previous[3] else sx, sy, sz = a[1] - awx, a[2] - awy, a[3] - awz end local length = math.sqrt(sx * sx + sy * sy + sz * sz) if length < 1e-6 then logger("[physbone] 链 %s 第 %d 节方向退化（长度 %.2e），退回 +Y 占位", tostring(chain[1] and chain[1].name), index, length) sx, sy, sz, length = 0, 1, 0, 1 end local wx, wy, wz = sx / length, sy / length, sz / length local lx, ly, lz = qrot(cqx, cqy, cqz, cqw, wx, wy, wz) segDirLocal[index] = { lx, ly, lz } if #chain == 1 or index == #chain then logger("[physbone] 链 %s 第 %d/%d 节 bind 方向=(%.2f %.2f %.2f) 段长=%.3f m", tostring(chain[1] and chain[1].name), index, #chain, wx, wy, wz, length) end end for index = 1, #chain do local f = segDirLocal[index] local hintX, hintY, hintZ = 0, 0, 1 if math.abs(f[3]) > 0.9 then hintX, hintY, hintZ = 0, 1, 0 end local cx, cy, cz = hintY * f[3] - hintZ * f[2], hintZ * f[1] - hintX * f[3], hintX * f[2] - hintY * f[1] local length = math.sqrt(cx * cx + cy * cy + cz * cz) if length < 1e-6 then cx, cy, cz, length = 1, 0, 0, 1 end cx, cy, cz = cx / length, cy / length, cz / length local ux = f[2] * cz - f[3] * cy local uy = f[3] * cx - f[1] * cz local uz = f[1] * cy - f[2] * cx bonesNew[index].frameLocal = { cx, cy, cz, ux, uy, uz } end local worldAnchored, anchorReason = M.world_anchor_of(chain[1].flags or 0, anchorName) if worldAnchored then logger("[physbone] 链 %s：flags=0x%02x，锚点 %s ⇒ 世界朝向锚定（父级只带动平移）", tostring(chain[1] and chain[1].name), chain[1].flags or 0, tostring(anchorName)) elseif flag_set(chain[1].flags or 0, 0x04) then logger("[physbone] 链 %s：flags=0x%02x 但%s ⇒ 跟父级转（这是修胸口上飘的那一处）", tostring(chain[1] and chain[1].name), chain[1].flags or 0, anchorReason) end tipData = { bones = bonesNew, tips = tipsNew, segDirLocal = segDirLocal, dirs = {}, anchorBindQ = { qbx, qby, qbz, qbw }, goalQ = worldAnchored and { qbx, qby, qbz, qbw } or nil, } tipData.bendBlend = options.bendBlend == nil and 1.0 or options.bendBlend if tipData.goalQ ~= nil then local gq = tipData.goalQ for index = 1, #bonesNew do if bonesNew[index].gains ~= nil and bonesNew[index].gains.axisLimits then local f = bonesNew[index].frameLocal local b = segDirLocal[index] local l1, l2, l3 = qrot(gq[1], gq[2], gq[3], gq[4], f[1], f[2], f[3]) local u1, u2, u3 = qrot(gq[1], gq[2], gq[3], gq[4], f[4], f[5], f[6]) local b1, b2, b3 = qrot(gq[1], gq[2], gq[3], gq[4], b[1], b[2], b[3]) bonesNew[index].limitFrame = { l1, l2, l3, u1, u2, u3, b1, b2, b3 } end end end else logger("[physbone] 链 %s：拿不到 bind 世界位置/锚点旋转，退回旧核", tostring(chain[1] and chain[1].name)) end end logger("[physbone] 链 %s：%d 节，节点 %d 个，基准姿态=%s", tostring(chain[1] and chain[1].name), #chain, #nodes, snapshotFailed and "失败" or "成功") if snapshotFailed then logger("[physbone] 0x%x 有一条链读不出基准姿态，整条链跳过（宁可不驱动，也不写坏矩阵）", chain[1] and chain[1].index or 0) else local bindAnchor = nil local okA, aPos = pcall(function() return S.Unit.world_position(unit, anchorNode) end) if okA and aPos ~= nil then local okAX, ax, ay, az = pcall(function() return S.Vector3.to_elements(aPos) end) if okAX and type(ax) == "number" then bindAnchor = { ax, ay, az } end end local bindTip = nil local okTip, tipPos = pcall(function() return S.Unit.world_position(unit, nodes[#nodes]) end) if okTip and tipPos ~= nil then local okX, tx, ty, tz = pcall(function() return S.Vector3.to_elements(tipPos) end) if okX and type(tx) == "number" then bindTip = { tx, ty, tz } end end sessions[#sessions + 1] = { chain = chain, nodes = nodes, springs = springs, basePoses = basePoses, bindTip = bindTip, bindAnchor = bindAnchor, anchorNode = anchorNode, tip = tipData, previousPosition = nil, previousVelocity = { 0, 0, 0 }, lastAccel = { 0, 0, 0 }, } if cacheKey ~= nil then if cachedChains == nil then cachedChains = {} attachCache[cacheKey] = cachedChains end cachedChains[chainIndex] = { nodes = nodes, anchorNode = anchorNode } end end end end end end logger(string.format("[physbone] attach：可用链 %d 条（缺节点 %d、缺锚点 %d）", #sessions, skippedNoNode, skippedNoAnchor)) do local tally, bySource = 0, {} for _, item in ipairs(sessions) do local tip = item.tip if tip ~= nil and tip.bones ~= nil then for index = 1, #tip.bones do local gains = tip.bones[index].gains if gains ~= nil then tally = tally + 1 local key = gains.limitSource or "cone" if gains.limit <= 0 then key = "不限位" end bySource[key] = (bySource[key] or 0) + 1 end end end end if tally > 0 then local keys = {} for key in pairs(bySource) do keys[#keys + 1] = key end table.sort(keys) local parts = {} for _, key in ipairs(keys) do parts[#parts + 1] = string.format("%s×%d", key, bySource[key]) end logger("[physbone] 限位来源：%s（共 %d 根骨）", table.concat(parts, " "), tally) end end local identityNode = nil if #sessions > 0 and sessions[1].chain ~= nil and sessions[1].chain[1] ~= nil then identityNode = sessions[1].chain[1].name end if #sessions > 0 and sessions[1].nodes ~= nil and sessions[1].nodes[1] ~= nil then M.verify_fast_write(S, unit, sessions[1].nodes[1], logger) end return { S = S, world = options.world, unit = unit, rig = rig, sessions = sessions, chainTotal = #chains, logger = logger, nodeCount = nodeCount, identityNode = identityNode, identityEvery = options.identityEvery or 30, strictIdentity = options.strictIdentity == true, maxAccel = options.maxAccel or 10, positionSmoothing = options.positionSmoothing or 0.2, jumpThreshold = options.jumpThreshold or 0.25, jumpCooldown = options.jumpCooldown or 30, chainBudget = options.chainBudget or 0.55, solver = options.solver or "tip", } end function M.update(session, dt, maxWrite) if session == nil or #session.sessions == 0 then return 0 end if session.solver ~= "angle" then return M.update_tip(session, dt, maxWrite) end local health = M.session_health(session) if health ~= "ok" then if not session.deadLogged then session.deadLogged = true local logger = session.logger or function() end logger("[physbone][LIFECYCLE] 会话失效（%s）：停止驱动该 Unit（旧核）", health) end return 0 end local logger = session.logger or function() end if session ~= nil and session.logger ~= nil and not session.entryDiag then session.entryDiag = true local first = session.sessions and session.sessions[1] session.logger("[physbone] update 入口：sessions=%s 首链节数=%s 首节base=%s", tostring(session.sessions and #session.sessions or -1), tostring(first and first.chain and #first.chain or -1), tostring(first and first.basePoses and type(first.basePoses[1]))) end local S = session.S local unit = session.unit if dt == nil or dt <= 0 or dt > 0.1 then dt = 1 / 60 end local written = 0 for _, item in ipairs(session.sessions) do local okPos, worldPosition = pcall(function() return S.Unit.world_position(session.unit, item.anchorNode) end) local px, py, pz = nil, nil, nil if okPos and worldPosition ~= nil then pcall(function() px, py, pz = S.Vector3.to_elements(worldPosition) end) end local accel = { 0, 0, 0 } if item.skipFrames ~= nil and item.skipFrames > 0 then item.skipFrames = item.skipFrames - 1 px = nil end if px ~= nil then if item.smoothedPosition == nil then item.smoothedPosition = { px, py, pz } else local alpha = session.positionSmoothing item.smoothedPosition = { item.smoothedPosition[1] + alpha * (px - item.smoothedPosition[1]), item.smoothedPosition[2] + alpha * (py - item.smoothedPosition[2]), item.smoothedPosition[3] + alpha * (pz - item.smoothedPosition[3]), } end px, py, pz = item.smoothedPosition[1], item.smoothedPosition[2], item.smoothedPosition[3] local jumped = false if item.previousPosition ~= nil then local dx = px - item.previousPosition[1] local dy = py - item.previousPosition[2] local dz = pz - item.previousPosition[3] if math.sqrt(dx * dx + dy * dy + dz * dz) > session.jumpThreshold then jumped = true end end if jumped then item.previousPosition = { px, py, pz } item.previousVelocity = { 0, 0, 0 } item.skipFrames = session.jumpCooldown elseif item.previousPosition ~= nil then local velocity = { (px - item.previousPosition[1]) / dt, (py - item.previousPosition[2]) / dt, (pz - item.previousPosition[3]) / dt, } accel = { (velocity[1] - item.previousVelocity[1]) / dt, (velocity[2] - item.previousVelocity[2]) / dt, (velocity[3] - item.previousVelocity[3]) / dt, } item.previousVelocity = velocity local function finite(value) return type(value) == "number" and value == value and value < math.huge and value > -math.huge end if not (finite(accel[1]) and finite(accel[2]) and finite(accel[3])) then accel = { 0, 0, 0 } else local magnitude = math.sqrt(accel[1] ^ 2 + accel[2] ^ 2 + accel[3] ^ 2) local limit = session.maxAccel if magnitude > limit and magnitude > 0 then local scale = limit / magnitude accel = { accel[1] * scale, accel[2] * scale, accel[3] * scale } end if magnitude > (item.peakAccel or 0) then item.peakAccel = magnitude end end end item.previousPosition = { px, py, pz } end item.lastAccel = accel for index = 1, #item.chain do if maxWrite and written >= maxWrite then break end local spring = item.springs[index] M.step_spring(spring, dt, accel[1], accel[2], accel[3]) if session.chainBudget ~= nil and session.chainBudget > 0 then local accumulated = 0 for k = 1, index do accumulated = accumulated + math.abs(item.springs[k].yaw) + math.abs(item.springs[k].pitch) end if accumulated > session.chainBudget and accumulated > 0 then local scale = session.chainBudget / accumulated for k = 1, index do item.springs[k].yaw = item.springs[k].yaw * scale item.springs[k].pitch = item.springs[k].pitch * scale end end end local base = item.basePoses[index] if base ~= nil and not item.disabled then local okWrite, didWrite, reason = pcall(function() local qYaw = S.Quaternion.axis_angle(S.Vector3(0, 0, 1), spring.yaw) if qYaw == nil then return false, "qYaw=nil" end local combined = qYaw if math.abs(spring.pitch) > 1e-6 then local qPitch = S.Quaternion.axis_angle(S.Vector3(0, 1, 0), spring.pitch) if qPitch ~= nil then local okM, m = pcall(function() return S.Quaternion.multiply(qYaw, qPitch) end) if okM and m ~= nil then combined = m end end end local scratch = S.Matrix4x4.from_quaternion_position(combined, S.Vector3(base.px, base.py, base.pz)) if scratch == nil then return false, "scratch=nil" end if not S.Matrix4x4.is_valid(scratch) then return false, "scratch_invalid" end if not pose_sane(S, scratch) then return false, "scratch_insane" end if not session.scratchDiag then session.scratchDiag = true logger("[physbone][构造] 从零构造成功：yaw=%.2f 度 pitch=%.2f 度", spring.yaw * 180 / math.pi, spring.pitch * 180 / math.pi) end S.Unit.set_local_pose(unit, item.nodes[index], scratch) return true end) if okWrite and didWrite == true then written = written + 1 else session.skippedWrites = (session.skippedWrites or 0) + 1 if session.firstFailReason == nil then session.firstFailReason = string.format("node#%d %s", index, tostring(didWrite) .. (reason ~= nil and ("/" .. tostring(reason)) or "")) logger("[physbone][失败] 第一次写入失败：%s", session.firstFailReason) end end else session.skippedWrites = (session.skippedWrites or 0) + 1 if item.disabled ~= true and session.firstFailReason == nil then session.firstFailReason = string.format("node#%d base=nil", index) logger("[physbone][失败] basePose 为空：%s", session.firstFailReason) end end end if item.bindTip ~= nil and item.bindAnchor ~= nil and not item.disabled and written > 0 then local okTip, tipPos = pcall(function() return S.Unit.world_position(unit, item.nodes[#item.nodes]) end) local okDep, depPos = pcall(function() return S.Unit.world_position(unit, item.anchorNode) end) if okTip and tipPos ~= nil and okDep and depPos ~= nil then local okTip2, tx, ty, tz = pcall(function() return S.Vector3.to_elements(tipPos) end) local okDep2, ax, ay, az = pcall(function() return S.Vector3.to_elements(depPos) end) if okTip2 and okDep2 and type(tx) == "number" and type(ax) == "number" then local nx, ny, nz = tx - ax, ty - ay, tz - az local bx = item.bindTip[1] - item.bindAnchor[1] local by = item.bindTip[2] - item.bindAnchor[2] local bz = item.bindTip[3] - item.bindAnchor[3] local dx, dy, dz = nx - bx, ny - by, nz - bz local drift = math.sqrt(dx * dx + dy * dy + dz * dz) if drift ~= drift or drift > 1.5 then for index = 1, #item.springs do item.springs[index].yaw, item.springs[index].pitch = 0, 0 item.springs[index].yawVelocity, item.springs[index].pitchVelocity = 0, 0 end item.disabled = true logger("[physbone][护栏] 相对锚点偏离 %.2f m，这条链已被停用（姿态不可信）", drift) end end end end end if written > 0 and session.world ~= nil then pcall(function() S.World.update_unit(session.world, unit) end) end return written end function M.release(session) if session == nil or session.sessions == nil then return 0 end local S = session.S local unit = session.unit if not M.unit_alive(S, unit) then for _, item in ipairs(session.sessions) do for index = 1, #item.springs do local spring = item.springs[index] spring.yaw, spring.pitch = 0, 0 spring.yawVelocity, spring.pitchVelocity = 0, 0 end end session.dead = "dead" return 0 end local restored = 0 for _, item in ipairs(session.sessions) do item.lastWritten = nil for index = 1, #item.chain do local base = item.basePoses[index] if base ~= nil then pcall(function() local pose = rebuild_pose(S, base) if pose ~= nil and pose_sane(S, pose) then S.Unit.set_local_pose(unit, item.nodes[index], pose) restored = restored + 1 end end) end end for index = 1, #item.springs do local spring = item.springs[index] spring.yaw, spring.pitch = 0, 0 spring.yawVelocity, spring.pitchVelocity = 0, 0 end end if restored > 0 and session.world ~= nil then pcall(function() S.World.update_unit(session.world, unit) end) end return restored end function M.push_out_rotation(rotation, axisX, axisY, axisZ, angle, postMultiply) if angle == nil or angle == 0 then return rotation end local rx, ry, rz, rw = q_axis_angle(rotation[1], rotation[2], rotation[3], rotation[4]) local ex, ey, ez, ew = q_axis_angle(axisX, axisY, axisZ, angle) local nx, ny, nz, nw if postMultiply == true then nx, ny, nz, nw = qmul(rx, ry, rz, rw, ex, ey, ez, ew) else nx, ny, nz, nw = qmul(ex, ey, ez, ew, rx, ry, rz, rw) end local len = math.sqrt(nx * nx + ny * ny + nz * nz + nw * nw) if len < 1e-9 then return rotation end nx, ny, nz, nw = nx / len, ny / len, nz / len, nw / len if nw < 0 then nx, ny, nz, nw = -nx, -ny, -nz, -nw end local w = nw > 1 and 1 or nw local s = math.sqrt(1 - w * w) if s < 1e-6 then return { rotation[1], rotation[2], rotation[3], 0 } end return { nx / s, ny / s, nz / s, 2 * math.acos(w) } end local function write_pose(S, unit, node, rotation, base) if M._fastWrite == true then local qx, qy, qz, qw = q_axis_angle(rotation[1], rotation[2], rotation[3], rotation[4]) local q = S.Quaternion.from_elements(qx, qy, qz, qw) if q == nil then return false end S.Unit.set_local_rotation(unit, node, q) return true end local q = S.Quaternion.axis_angle(S.Vector3(rotation[1], rotation[2], rotation[3]), rotation[4]) if q == nil then return false end local pose = S.Matrix4x4.from_quaternion_position(q, S.Vector3(base.px, base.py, base.pz)) if pose == nil then return false end S.Unit.set_local_pose(unit, node, pose) return true end function M.verify_fast_write(S, unit, node, logger) if M._fastWrite ~= true or M._fastWriteVerified then return M._fastWrite end M._fastWriteVerified = true logger = logger or function() end local ok, good = pcall(function() if node == nil then return false end local beforePose = S.Unit.local_pose(unit, node) if beforePose == nil then return false end local before = { S.Matrix4x4.to_elements(beforePose) } if #before < 12 then return false end local q = S.Unit.local_rotation(unit, node) if q == nil then return false end local qx, qy, qz, qw = S.Quaternion.to_elements(q) if type(qx) ~= "number" or type(qw) ~= "number" then return false end local same = S.Quaternion.from_elements(qx, qy, qz, qw) if same == nil then return false end S.Unit.set_local_rotation(unit, node, same) local afterPose = S.Unit.local_pose(unit, node) if afterPose == nil then return false end local after = { S.Matrix4x4.to_elements(afterPose) } if #after < 12 then return false end for index = 1, 12 do local a, b = before[index], after[index] if type(a) ~= "number" or type(b) ~= "number" then return false end if a ~= a or b ~= b then return false end if math.abs(a - b) > 1e-4 then return false end end return true end) if ok and good == true then logger("[physbone] 快路径写入校验通过：set_local_rotation 保留平移、旋转原样写回") return true end M._fastWrite = false logger("[physbone] ⚠️ 快路径写入校验未通过（%s）⇒ 永久回退到矩阵路径（每骨 5 次调用）", tostring(ok and good or good)) return false end function M.probe_fast_write(S, logger) if M._fastWrite ~= nil then return M._fastWrite end M._fastWrite = false logger = logger or function() end if type(rawget(S.Unit, "set_local_rotation")) ~= "function" then logger("[physbone] 快路径不可用：没有 Unit.set_local_rotation ⇒ 用矩阵路径") return false end if type(rawget(S.Quaternion, "from_elements")) ~= "function" or type(rawget(S.Quaternion, "axis_angle")) ~= "function" or type(rawget(S.Quaternion, "to_elements")) ~= "function" then logger("[physbone] 快路径不可用：四元数构造/读取缺函数 ⇒ 用矩阵路径") return false end local ok, same = pcall(function() local axis = S.Vector3(0.2672612, 0.5345225, 0.8017837) local reference = S.Quaternion.axis_angle(axis, 0.7) if reference == nil then return false end local x, y, z, w = S.Quaternion.to_elements(reference) if type(x) ~= "number" or type(w) ~= "number" then return false end local copy = S.Quaternion.from_elements(x, y, z, w) if copy == nil then return false end local cx, cy, cz, cw = S.Quaternion.to_elements(copy) local function close(a, b) return type(a) == "number" and math.abs(a - b) < 1e-4 end return close(x, cx) and close(y, cy) and close(z, cz) and close(w, cw) end) if ok and same == true then M._fastWrite = true logger("[physbone] 快路径已启用：每骨 2 次引擎调用（from_elements + set_local_rotation）") else logger("[physbone] 快路径自检未通过（%s）⇒ 继续用矩阵路径（每骨 5 次调用）", tostring(ok and same or same)) end return M._fastWrite end local function write_pose_checked(S, unit, node, rotation, base) local q = S.Quaternion.axis_angle(S.Vector3(rotation[1], rotation[2], rotation[3]), rotation[4]) if q == nil then return false end local pose = S.Matrix4x4.from_quaternion_position(q, S.Vector3(base.px, base.py, base.pz)) if pose == nil then return false end if not S.Matrix4x4.is_valid(pose) then return false end if not pose_sane(S, pose) then return false end S.Unit.set_local_pose(unit, node, pose) return true end local function rotation_sane(rotation, base) local angle = rotation[4] if angle ~= angle or angle < 0 or angle > 6.2832 then return false end local ax, ay, az = rotation[1], rotation[2], rotation[3] if ax ~= ax or ay ~= ay or az ~= az then return false end local norm = ax * ax + ay * ay + az * az if norm < 0.5 or norm > 1.5 then return false end local px, py, pz = base.px, base.py, base.pz if px ~= px or py ~= py or pz ~= pz then return false end if math.abs(px) > 1e4 or math.abs(py) > 1e4 or math.abs(pz) > 1e4 then return false end return true end function M.update_tip(session, dt, maxWrite) if session == nil or #session.sessions == 0 then return 0 end local health = M.session_health(session, M.frame) if health ~= "ok" then if not session.deadLogged then session.deadLogged = true local logger = session.logger or function() end logger("[physbone][LIFECYCLE] 会话失效（%s）：停止驱动该 Unit（%d 条链）", health, #session.sessions) end return 0 end local logger = session.logger or function() end local S = session.S local unit = session.unit if dt == nil or dt <= 0 or dt > 0.25 then dt = 1 / 60 end if dt < 0.001 then dt = 0.001 end local steps = 1 if dt > 1 / 60 then steps = math.min(4, math.ceil(dt / (1 / 60))) end local h = dt / steps local writePose = session.debugPoseCheck and write_pose_checked or write_pose local epsilon = session.writeEpsilon or 0.0015 local order = session.ownerOrder or 1 local weight = 1.0 if order == 2 then weight = 0.55 elseif order == 3 then weight = 0.40 elseif order >= 4 then weight = 0.30 end if session.remoteWriteWeight ~= nil and order > 1 then weight = session.remoteWriteWeight end epsilon = epsilon / weight session.refreshCounter = (session.refreshCounter or 0) + 1 if session.refreshCounter >= (session.refreshEvery or 240) then session.refreshCounter = 0 for _, item in ipairs(session.sessions) do item.lastWritten = nil end end session.anchorEpoch = (session.anchorEpoch or 0) + 1 local epoch = session.anchorEpoch local anchors = session.anchorCache if anchors == nil then anchors = {}; session.anchorCache = anchors end local items = session.sessions local itemCount = #items local motionEps2 = session.motionEpsilon or 0.001 motionEps2 = motionEps2 * motionEps2 local motionDot = session.motionCosAngle or 0.99999887 local staticLimit = session.staticSkipLimit or 120 local jumpThreshold = session.jumpThreshold or 0.25 local jumpEps2 = jumpThreshold * jumpThreshold local writeEpsilonNeg = -epsilon local stepTip, localRotations = M.step_tip, M.local_rotations local written, skippedSame = 0, 0 local calls = 1 local perWrite = (M._fastWrite == true) and 2 or 5 for si = 1, itemCount do local item = items[si] local tip = item.tip if not item.disabled and tip ~= nil then local anchorNode = item.anchorNode local cached = anchors[anchorNode] if cached == nil then cached = { 0, 0, 0, 0, 0, 0, 1, 0 } anchors[anchorNode] = cached end if cached[8] ~= epoch then local apx, apy, apz = read_vec3(S, S.Unit.world_position(unit, anchorNode)) local qx, qy, qz, qw = read_quat4(S, unit, anchorNode) if apx ~= nil and qx ~= nil then cached[1], cached[2], cached[3] = apx, apy, apz cached[4], cached[5], cached[6], cached[7] = qx, qy, qz, qw cached[8] = epoch calls = calls + 4 else cached = nil calls = calls + 4 end end if cached ~= nil then local apx, apy, apz = cached[1], cached[2], cached[3] local qx, qy, qz, qw = cached[4], cached[5], cached[6], cached[7] local lastQ = item.lastAnchorQ local static = false if lastQ ~= nil and (tip.maxSpeed2 or 0) < 1e-8 and (item.staticFrames or 0) < staticLimit then local dx, dy, dz = apx - lastQ[1], apy - lastQ[2], apz - lastQ[3] if (dx * dx + dy * dy + dz * dz) < motionEps2 then local d = lastQ[4] * qx + lastQ[5] * qy + lastQ[6] * qz + lastQ[7] * qw if d < 0 then d = -d end if d > motionDot then static = true end end end if static then item.staticFrames = (item.staticFrames or 0) + 1 skippedSame = skippedSame + #tip.bones else item.staticFrames = 0 tip.maxSpeed2 = 0 if lastQ == nil then lastQ = {}; item.lastAnchorQ = lastQ end lastQ[1], lastQ[2], lastQ[3] = apx, apy, apz lastQ[4], lastQ[5], lastQ[6], lastQ[7] = qx, qy, qz, qw local jumped = false if item.lastAnchor ~= nil then local dx = apx - item.lastAnchor[1] local dy = apy - item.lastAnchor[2] local dz = apz - item.lastAnchor[3] jumped = (dx * dx + dy * dy + dz * dz) > jumpEps2 end local tips = tip.tips if jumped then for index = 1, #tips do tips[index].ready = false end item.lastWritten = nil item.jumps = (item.jumps or 0) + 1 if item.jumps <= 3 then logger("[physbone][RESYNC] 锚点跳变，%d 个尖端已对齐目标（第 %d 次）", #tips, item.jumps) end end local lastAnchor = item.lastAnchor if lastAnchor == nil then lastAnchor = {}; item.lastAnchor = lastAnchor end lastAnchor[1], lastAnchor[2], lastAnchor[3] = apx, apy, apz for _ = 1, steps do stepTip(tip, h, apx, apy, apz, qx, qy, qz, qw) end local rotations = localRotations(tip, qx, qy, qz, qw) item.lastRotations = rotations local maxAngle = 0 local lastWritten = item.lastWritten if lastWritten == nil then lastWritten = {}; item.lastWritten = lastWritten end local basePoses, nodeIds = item.basePoses, item.nodes local boneCount = #tip.bones for index = 1, boneCount do if maxWrite and written >= maxWrite then break end local base = basePoses[index] local rotation = rotations[index] if rotation ~= nil and item.pushOut ~= nil and (index == 1 or item.pushOutAll == true) then local po = item.pushOut local pax, pay, paz = po[1], po[2], po[3] local mode = po[5] or 1 if mode == 1 or mode == 3 then local cxq, cyq, czq, cwq = qconj(qx, qy, qz, qw) pax, pay, paz = qrot(cxq, cyq, czq, cwq, pax, pay, paz) end rotation = M.push_out_rotation(rotation, pax, pay, paz, po[4], mode == 3 or mode == 4) end if base ~= nil and rotation ~= nil then if rotation[4] > maxAngle then maxAngle = rotation[4] end if rotation_sane(rotation, base) then local prev = lastWritten[index] local same = false if prev ~= nil then local d = prev[4] - rotation[4] if d >= writeEpsilonNeg and d <= epsilon then same = (prev[1] * rotation[1] + prev[2] * rotation[2] + prev[3] * rotation[3]) > 0.99999 end end if same then skippedSame = skippedSame + 1 else local okWrite, didWrite = pcall(writePose, S, unit, nodeIds[index], rotation, base) if okWrite and didWrite == true then written = written + 1 calls = calls + perWrite if prev == nil then prev = {}; lastWritten[index] = prev end prev[1], prev[2], prev[3], prev[4] = rotation[1], rotation[2], rotation[3], rotation[4] else session.skippedWrites = (session.skippedWrites or 0) + 1 if session.firstFailReason == nil then session.firstFailReason = string.format("tip node#%d %s", index, tostring(didWrite)) logger("[physbone][失败] 尖端核写入失败：%s", session.firstFailReason) end end end else session.skippedWrites = (session.skippedWrites or 0) + 1 if session.firstFailReason == nil then session.firstFailReason = string.format("tip node#%d 输入自检未通过", index) logger("[physbone][失败] 尖端核输入异常：%s（angle=%.3f）", session.firstFailReason, rotation[4]) end end end end local angleDeg = maxAngle * 180 / math.pi if angleDeg > (item.maxAngleDeg or 0) then item.maxAngleDeg = angleDeg end item.frames = (item.frames or 0) + 1 if angleDeg > 0.5 then item.lastMoveFrame = item.frames end if (item.frames - (item.lastMoveFrame or 0)) > 600 and not item.frozenLogged then item.frozenLogged = true logger("[physbone][G4] 连续 600 帧最大偏角只有 %.2f° ⇒ 求解器活着但冻结（查输入为 0 / 增益映射）", angleDeg) end end end end end if written > 0 and session.world ~= nil then pcall(function() S.World.update_unit(session.world, unit) end) calls = calls + 1 end session.engineCalls = calls session.skippedSame = skippedSame session.tipApplied = (session.tipApplied or 0) + 1 return written end return M
end)()
local DirectRuntime = (function()
local M = {} M.VERSION = "2.1.45" local INSTALL_KEY = "__hd2physbone_direct_runtime" local tune_values local Compat local S local state = nil local originalRender local function defaultLogPath(options) local path = options and options.logPath if path ~= nil then return path end if options and options.log == false then return nil end local base = os.getenv("LOCALAPPDATA") if type(base) == "string" and #base > 0 then return base .. "\\hd2physbone.log" end return nil end local DEFAULT_LOG_MAX_BYTES = 128 * 1024 local DEFAULT_LOG_ROTATE_BYTES = 512 * 1024 local ALWAYS_LOG_TAGS = { "[错误]", "[失败]", "[警告]", "[驱动失效]", "[快照]", "[裙摆]" } local function makeLogger(options) local handle = nil local path = defaultLogPath(options) local maxBytes = (options and options.logMaxBytes) or DEFAULT_LOG_MAX_BYTES if (options and options.devLog == true) or os.getenv("HD2_PHYSBONE_DEV") == "1" then maxBytes = math.huge else local tunePath = (options and options.tunePath) or ((os.getenv("LOCALAPPDATA") or "") .. "\\hd2pbx_tune.txt") local ok, handle = pcall(io.open, tunePath, "r") if ok and handle ~= nil then local okRead, text = pcall(handle.read, handle, "*a") pcall(handle.close, handle) if okRead and type(text) == "string" and text:find("devLog%s*=%s*1") ~= nil then maxBytes = math.huge end end end local rotateBytes = (options and options.logRotateBytes) or DEFAULT_LOG_ROTATE_BYTES if path then pcall(function() local probe = io.open(path, "r") if probe == nil then return end local size = probe:seek("end") or 0 probe:close() if size <= rotateBytes then return end os.remove(path .. ".1") os.rename(path, path .. ".1") end) local ok, h = pcall(io.open, path, "a") if ok then handle = h end end local debugEnabled = options ~= nil and options.debug == true local context = { frame = 0 } local used, lines, exhausted = 0, 0, false local function writeLine(text) local ok = pcall(function() handle:write(text, "\n") handle:flush() end) if ok then lines = lines + 1 end return ok end local function alwaysKept(text) for index = 1, #ALWAYS_LOG_TAGS do if string.find(text, ALWAYS_LOG_TAGS[index], 1, true) ~= nil then return true end end return false end local function emit(text) if handle ~= nil then local size = #text + 1 if exhausted then if alwaysKept(text) then used = used + size; writeLine(text) end elseif used + size > maxBytes then exhausted = true used = used + size writeLine(string.format( "[physbone] 日志已达上限 %d KiB（此前 %d 行）⇒ 本次启动后续只保留错误/失败/警告类", math.floor(maxBytes / 1024), lines)) else used = used + size writeLine(text) end end if debugEnabled then local real = rawget(_G, "print") if type(real) == "function" then pcall(real, text) end end end local function log(fmt, ...) if handle == nil and not debugEnabled then return end local body = select("#", ...) > 0 and string.format(fmt, ...) or fmt emit(string.format("%s f%-7d %s", os.date("%H:%M:%S"), context.frame, body)) end return log, context end local function try(...) local ok, a, b, c = pcall(...) if ok then return a, b, c end return nil, tostring(a) end local function readVector(S_, vector) if vector == nil then return nil end local ok, x, y, z = pcall(function() return S_.Vector3.to_elements(vector) end) if ok and type(x) == "number" and x == x then return x, y, z end return nil end local SUPPORT_MG_NAME = "support_mg" local function id32(S_, text) local ok, value = pcall(function() return S_.Application.string_to_id32(text) end) if ok then return value end return nil end local function unit_tag(S_, unit) local text = try(S_.Unit.debug_name, unit) if type(text) ~= "string" then return "?" end return text end local function note_wait(runtime, reason, detail) if runtime.waitReason == reason then runtime.waitRepeat = (runtime.waitRepeat or 0) + 1 return end runtime.logger("[physbone][等待] %s%s", reason, detail ~= nil and ("：" .. detail) or "") runtime.waitReason = reason runtime.waitRepeat = 0 end local function pickWorld(S_, cache) local worlds = try(S_.Application.worlds) if type(worlds) ~= "table" or #worlds == 0 then return nil, nil end local cached = cache.worldIndex if cached ~= nil and worlds[cached] ~= nil then local units = try(S_.World.units, worlds[cached]) if type(units) == "table" and #units >= 64 then return worlds[cached], units end end local bestWorld, bestUnits, bestCount, bestIndex = nil, nil, -1, nil for index = 1, #worlds do local units = try(S_.World.units, worlds[index]) local count = type(units) == "table" and #units or -1 if count > bestCount then bestWorld, bestUnits, bestCount, bestIndex = worlds[index], units, count, index end end cache.worldIndex = bestIndex return bestWorld, bestUnits end local DEFAULT_AVATAR_RESOURCE = "content/fac_helldivers/cha_avatar/avatar_helldiver" local function cameraPosition(S_, world, cache) if cache.cameraUsable == false then return nil end local matrix = S_.Matrix4x4 if type(matrix) ~= "table" or type(matrix.translation) ~= "function" then cache.cameraUsable = false return nil end local pose = try(S_.World.debug_camera_pose, world) if pose == nil then cache.cameraUsable = false return nil end local ok, value = pcall(matrix.translation, pose) if not ok then cache.cameraUsable = false return nil end local x, y, z = readVector(S_, value) if x == nil then cache.cameraUsable = false return nil end cache.cameraUsable = true return x, y, z end local function findAvatars(S_, world, units, count, supportMg, minNodes, options, cache) local resource = options.avatarResource or DEFAULT_AVATAR_RESOURCE local byResource = nil if type(S_.World) == "table" and type(S_.World.units_by_resource) == "function" then byResource = try(S_.World.units_by_resource, world, resource) end local function collect(candidates, requireAnim) local list, seen, noAnim = {}, {}, 0 for index = 1, #candidates do local unit = candidates[index] if unit ~= nil and seen[unit] == nil then seen[unit] = true if Compat.unit_alive(S_, unit) then local nodes = try(S_.Unit.num_scene_graph_items, unit) local animated = try(S_.Unit.has_animation_state_machine, unit) == true if type(nodes) == "number" and nodes >= minNodes and (supportMg == nil or try(S_.Unit.has_node, unit, supportMg) == true) then if requireAnim and not animated then noAnim = noAnim + 1 else list[#list + 1] = { unit = unit, nodes = nodes } end end end end end return list, noAnim end local list, dropped = nil, 0 if type(byResource) == "table" and #byResource > 0 then cache.avatarSource = "units_by_resource" list, dropped = collect(byResource, true) if #list == 0 then list, dropped = collect(byResource, false) end else cache.avatarSource = "scan" local scanned = {} for index = 1, count do local unit = units[index] if try(S_.Unit.has_animation_state_machine, unit) == true then scanned[#scanned + 1] = unit end end list = collect(scanned, true) end cache.avatarDroppedNoAnim = dropped return list end local function discover(S_, cache, options, logger) local world, units = pickWorld(S_, cache) if world == nil or units == nil then return nil, "读不到世界或 unit 列表" end local count = #units local previous = cache.lastUnitCount cache.lastUnitCount = count if previous ~= count then return nil, "unit 总数在变（加载/切场景中）" end local supportMg = SUPPORT_MG_NAME local minNodes = options.minNodes or 90 local maxUnits = options.maxUnits or 128 local maxAvatars = options.maxAvatars or 4 local avatars = findAvatars(S_, world, units, count, supportMg, minNodes, options, cache) if #avatars == 0 then cache.worldIndex = nil return nil, string.format("没找到玩家 avatar（%d 个 unit，判据=%s%s）", count, tostring(cache.avatarSource), (cache.avatarDroppedNoAnim or 0) > 0 and string.format("，另有 %d 个同资源 unit 因没有动画状态机被跳过", cache.avatarDroppedNoAnim) or "") end if (cache.avatarDroppedNoAnim or 0) > 0 and cache.avatarDroppedLogged ~= true then cache.avatarDroppedLogged = true logger(string.format( "[physbone][玩家] 找到 %d 个玩家；另有 %d 个同资源 unit 没有动画状态机，按载具/人台处理（跳过）", #avatars, cache.avatarDroppedNoAnim)) end local camX, camY, camZ = cameraPosition(S_, world, cache) if cache.cameraLogged ~= true then cache.cameraLogged = true logger(string.format("[physbone] 玩家排序依据：%s", camX ~= nil and "相机位置（最近的那个＝自己）" or "读不到相机 ⇒ 只按节点数排（功能不受影响）")) end for index = 1, #avatars do local avatar = avatars[index] local ax, ay, az = readVector(S_, try(S_.Unit.world_position, avatar.unit, 1)) avatar.x, avatar.y, avatar.z = ax, ay, az if camX ~= nil and ax ~= nil then local dx, dy, dz = ax - camX, ay - camY, az - camZ avatar.cameraDistance = dx * dx + dy * dy + dz * dz end end table.sort(avatars, function(a, b) local da, db = a.cameraDistance, b.cameraDistance if da ~= nil and db ~= nil then return da < db end if da ~= nil then return true end if db ~= nil then return false end return (a.nodes or 0) > (b.nodes or 0) end) if #avatars > maxAvatars then for index = #avatars, maxAvatars + 1, -1 do table.remove(avatars, index) end end for index = 1, #avatars do avatars[index].order = index avatars[index].tag = nil end local avatarUnits = {} for index = 1, #avatars do avatarUnits[avatars[index].unit] = avatars[index] end local withMg, withoutMg = {}, {} for index = 1, count do local unit = units[index] if avatarUnits[unit] == nil and Compat.unit_alive(S_, unit) then local nodes = try(S_.Unit.num_scene_graph_items, unit) if type(nodes) == "number" and nodes >= minNodes then if try(S_.Unit.has_node, unit, supportMg) == true then if #withMg < maxUnits then withMg[#withMg + 1] = { unit = unit, nodes = nodes, mg = true } end elseif #withoutMg < maxUnits then withoutMg[#withoutMg + 1] = { unit = unit, nodes = nodes, mg = false } end end end end local armorList = withMg for _, candidate in ipairs(withoutMg) do if #armorList >= maxUnits then break end armorList[#armorList + 1] = candidate end if #armorList == 0 then return nil, string.format("没有候选护甲件（%d 个 unit，节点数门槛 %d）", count, minNodes) end for _, candidate in ipairs(armorList) do local ux, uy, uz = readVector(S_, try(S_.Unit.world_position, candidate.unit, 1)) if ux ~= nil then local best, bestDistance = avatars[1], math.huge for index = 1, #avatars do local avatar = avatars[index] if avatar.x ~= nil then local dx, dy, dz = ux - avatar.x, uy - avatar.y, uz - avatar.z local distance = dx * dx + dy * dy + dz * dz if distance < bestDistance then best, bestDistance = avatar, distance end end end candidate.owner = best candidate.distance = bestDistance else candidate.owner = avatars[1] candidate.distance = math.huge end end table.sort(armorList, function(a, b) local oa = a.owner ~= nil and a.owner.order or 99 local ob = b.owner ~= nil and b.owner.order or 99 if oa ~= ob then return oa < ob end if a.mg ~= b.mg then return a.mg end return (a.distance or math.huge) < (b.distance or math.huge) end) return world, units, avatars, armorList end local function loadCarriers(S_, cache, options, logger, runtime_) local archive = options.archiveId or "9ba626afa44a3aa3"
	-- R15: exponential backoff after a failed carrier discovery.
	local rt=runtime_ or{};local cp=rt.carrierProbe
	if cp==nil then cp={fails=0,next=0,carriers={}};rt.carrierProbe=cp end
	local f=rt.frame or 0
	if f<(cp.next or 0)then return cp.carriers or{}end
	cp.fails=(cp.fails or 0)+1;local probeFail=cp.fails
 local carriers = {} local seen = {} local canProbe = type(Compat.detect_prefix) == "function" and type(Compat.find_max_patch_index) == "function" local prefixes = __hd2_chef and { "data/" } or { "data/", "data\\", "./data/", "../data/", "..\\data\\" } local poked = {} local scannedTo = -1 for _, prefix in ipairs(prefixes) do if not canProbe or Compat.detect_prefix(archive, { prefix }) ~= nil then local maxIndex = options.maxPatchIndex if maxIndex == nil then local last = canProbe and Compat.find_max_patch_index(prefix, archive) or -1 if last < 0 then maxIndex = canProbe and 5 or 63 else maxIndex = last + 5 end end if maxIndex > scannedTo then scannedTo = maxIndex end for index = 0, maxIndex do local relative = archive .. ".patch_" .. index .. ".gpu_resources" if seen[relative] == nil then local handle = io.open(prefix .. relative, "rb") if handle ~= nil then handle:close() seen[relative] = true poked[#poked + 1] = prefix .. relative local rig = Compat.load_rig({ prefix .. relative }) if rig ~= nil and type(rig.bones) == "table" and #rig.bones > 0 then carriers[#carriers + 1] = { rig = rig, path = prefix .. relative } end end end end end end if #carriers > 0 then logger(string.format("[physbone] 读到 %d 份物理容器（扫了 patch 0..%d）", #carriers, scannedTo)) elseif scannedTo >= 0 then if probeFail==1 or probeFail%8==0 then logger(string.format( "[physbone] 没找到任何物理容器（扫了 patch 0..%d，%d 个 .gpu_resources 存在但都不含容器）", scannedTo, #poked)) end else logger("[physbone] 没找到任何物理容器（data 目录下没有这个归档的 patch 文件——游戏是否还没部署过？）") end 
	if #carriers>0 then cp.fails=0;cp.next=0;cp.carriers=carriers
	else cp.carriers={}
	 local step=math.min(16,math.max(0,(cp.fails or 1)-1))
	 cp.next=f+math.min(1800,60*(2^step))
	end
return carriers end local function motion_sample(runtime, S_, unit) local track = runtime.motion if track == nil then track = setmetatable({}, { __mode = "k" }) runtime.motion = track end if Compat.unit_alive(S_, unit) ~= true then return nil end local entry = track[unit] if entry == nil then entry = { moved = 0 } track[unit] = entry end local x, y, z = readVector(S_, try(S_.Unit.world_position, unit, 1)) if x ~= nil then local last = entry.pos if last ~= nil then local dx, dy, dz = x - last[1], y - last[2], z - last[3] entry.moved = entry.moved + math.sqrt(dx * dx + dy * dy + dz * dz) end entry.pos = { x, y, z } end return entry end local function motion_follows(runtime, ownerUnit, unit) local track = runtime.motion if track == nil or ownerUnit == nil then return nil, 0, 0 end local selfEntry, ownerEntry = track[unit], track[ownerUnit] if selfEntry == nil or ownerEntry == nil then return nil, 0, 0 end local ownerMoved = ownerEntry.moved or 0 if ownerMoved < 0.05 then return nil, selfEntry.moved or 0, ownerMoved end return (selfEntry.moved or 0) >= ownerMoved * 0.5, selfEntry.moved or 0, ownerMoved end local function identity_watch(S_, runtime) local options = runtime.options or {} if options.identityWatch == false then return end local every = math.max(2, math.floor(options.identityPollFrames or 20)) local frame = runtime.frame or 0 if (frame % every) ~= 0 then return end for index = 1, #(runtime.avatars or {}) do motion_sample(runtime, S_, runtime.avatars[index].unit) end local sessions = runtime.sessions or {} for index = 1, #sessions do motion_sample(runtime, S_, sessions[index].unit) end if #sessions == 0 then return end local followCount = {} for _, session in ipairs(sessions) do if motion_follows(runtime, session.owner, session.unit) == true then local key = session.owner or false followCount[key] = (followCount[key] or 0) + 1 end end local survivors, released, tags = {}, 0, nil for _, session in ipairs(sessions) do local key = session.owner or false if motion_follows(runtime, session.owner, session.unit) == false and (followCount[key] or 0) > 0 then released = released + 1 if tags == nil then tags = {} end if #tags < 4 then tags[#tags + 1] = tostring(session.unitTag) end if Compat.unit_alive(S_, session.unit) then pcall(Compat.release, session) end else survivors[#survivors + 1] = session end end if released > 0 then runtime.sessions = survivors runtime.logger("[physbone][识别] 放掉 %d 件「玩家动它不动」的件（人台/预览），剩 %d 件（%s）", released, #survivors, tags ~= nil and table.concat(tags, ",") or "") end end local function probe_identity_api(runtime, S_, candidate, owner) if runtime.apiProbed == true or candidate == nil or candidate.unit == nil then return end runtime.apiProbed = true local logger = runtime.logger local unit = candidate.unit local ownerUnit = owner ~= nil and owner.unit or nil local base = os.getenv("LOCALAPPDATA") or "." local markerPath = base .. "\\hd2pbx_probe.txt" local function readNext() local handle = io.open(markerPath, "r") if handle == nil then return 1 end local text = handle:read("*a") or "" handle:close() local value = tonumber(text:match("next%s*=%s*(%-?%d+)")) return value or 1 end local function writeNext(value) local handle = io.open(markerPath, "w") if handle == nil then return end handle:write(string.format("next = %d\n", value)) handle:close() end local function repr(value) if type(value) == "table" or type(value) == "userdata" then local okName, name = pcall(function() return S_.Unit.debug_name(value) end) if okName and name ~= nil then return tostring(name) end return type(value) end return tostring(value) end local tag = unit_tag(S_, unit) local ownerTag = ownerUnit ~= nil and unit_tag(S_, ownerUnit) or "?" local steps = { { "debug_name（对照，已知可用）", function() return S_.Unit.debug_name(unit) end }, { "is_a(unit,'Unit')", function() return S_.Unit.is_a(unit, "Unit") end }, { "has_mesh(unit)", function() return S_.Unit.has_mesh(unit) end }, { "num_meshes(unit)", function() return S_.Unit.num_meshes(unit) end }, { "bones(unit)", function() return S_.Unit.bones(unit) end }, { "scene_graph_parent(unit,1)", function() return S_.Unit.scene_graph_parent(unit, 1) end }, { "scene_graph_link(unit,1)", function() return S_.Unit.scene_graph_link(unit, 1) end }, { "is_child(unit,owner)", function() return S_.Unit.is_child(unit, ownerUnit) end }, { "is_child(owner,unit)", function() return S_.Unit.is_child(ownerUnit, unit) end }, { "Application.main_world()", function() return S_.Application.main_world() end }, { "World.entities(world)", function() return S_.World.entities(runtime.world) end }, } local startAt = readNext() if startAt < 1 or startAt > #steps then if startAt > #steps then logger("[physbone][识别API] 全部跑完（%d 项），不再探", #steps) end return end logger("[physbone][识别API] 共 %d 项，从 #%d 开始（目标 %s，归属 %s）", #steps, startAt, tag, ownerTag) for index = startAt, #steps do local step = steps[index] writeNext(index + 1) logger("[physbone][识别API] #%d 开始 %s", index, step[1]) local ok, value = pcall(step[2]) if not ok then local text = tostring(value):gsub("^.*:%d+: ", "") logger("[physbone][识别API] #%d ⇒ 抛错(%s)", index, text:sub(1, 70)) else logger("[physbone][识别API] #%d ⇒ %s %s", index, type(value), repr(value):sub(1, 40)) end end writeNext(#steps + 1) logger("[physbone][识别API] 全部 %d 项跑完", #steps) end local IDENT_PROBE_FILE = "hd2pbx_ident_probe.txt" local function ident_probe_state_path(runtime) local override = runtime ~= nil and runtime.options ~= nil and runtime.options.identProbePath or nil if type(override) == "string" and #override > 0 then return override end local base = os.getenv("LOCALAPPDATA") if type(base) ~= "string" or #base == 0 then return nil end return base .. "\\" .. IDENT_PROBE_FILE end local function ident_probe_read_next(runtime) local path = ident_probe_state_path(runtime) if path == nil then return 1 end local ok, handle = pcall(io.open, path, "r") if not ok or handle == nil then return 1 end local text = handle:read("*a") handle:close() local value = tonumber(type(text) == "string" and text:match("next%s*=%s*(%d+)") or nil) return value or 1 end local function ident_probe_write_next(runtime, value) local path = ident_probe_state_path(runtime) if path == nil then return end local ok, handle = pcall(io.open, path, "w") if not ok or handle == nil then return end pcall(handle.write, handle, string.format("next = %d\n", value)) pcall(handle.close, handle) end local function probe_identity_link(runtime, S_) if runtime.identProbeDone then return end local session = runtime.sessions ~= nil and runtime.sessions[1] or nil if session == nil or session.unit == nil or session.owner == nil then return end runtime.identProbeDone = true local logger = runtime.logger local unit, owner = session.unit, session.owner local steps = { { "debug_name(护甲)（对照，已知可用）", function() return S_.Unit.debug_name(unit) end }, { "is_child(护甲, avatar)", function() return S_.Unit.is_child(unit, owner) end }, { "is_child(avatar, 护甲)", function() return S_.Unit.is_child(owner, unit) end }, { "scene_graph_parent(护甲, 1)", function() return S_.Unit.scene_graph_parent(unit, 1) end }, { "scene_graph_parent(avatar, 1)", function() return S_.Unit.scene_graph_parent(owner, 1) end }, { "id(护甲)", function() return S_.Unit.id(unit) end }, { "id(avatar)", function() return S_.Unit.id(owner) end }, } local function repr(value) local kind = type(value) if value == nil then return "nil" end if kind == "boolean" or kind == "number" or kind == "string" then return tostring(value):sub(1, 60) end if kind == "userdata" or kind == "table" then local okName, name = pcall(function() return S_.Unit.debug_name(value) end) if okName and name ~= nil then return tostring(name):sub(1, 60) end end return kind end local forced = tune_values(runtime).probeIdentityLink local startAt = ident_probe_read_next(runtime) if type(forced) == "number" and forced >= 2 then startAt = math.floor(forced) end if startAt > #steps then logger("[physbone][身份链] 全部跑完（%d 项），不再探", #steps) return end logger("[physbone][身份链] 共 %d 项，从 #%d 开始（护甲 %s / avatar %s）", #steps, startAt, tostring(session.unitTag or "?"), tostring(session.ownerTag or "?")) for index = startAt, #steps do local step = steps[index] ident_probe_write_next(runtime, index + 1) logger("[physbone][身份链] #%d 开始 %s", index, step[1]) local ok, value = pcall(step[2]) if not ok then local text = tostring(value):gsub("^.*:%d+: ", "") logger("[physbone][身份链] #%d ⇒ 抛错(%s)", index, text:sub(1, 70)) else logger("[physbone][身份链] #%d ⇒ %s %s", index, type(value), repr(value)) end end ident_probe_write_next(runtime, #steps + 1) logger("[physbone][身份链] 全部 %d 项跑完", #steps) end local function dump_census(runtime, S_, nearCandidates, farCount, carriers) local firstTag = nearCandidates[1] ~= nil and unit_tag(S_, nearCandidates[1].unit) or "?" local key = tostring(#nearCandidates) .. "|" .. firstTag .. "|" .. tostring(farCount) local seen = runtime.censusSeen if seen == nil then seen = {} runtime.censusSeen = seen end if seen[key] == true or (runtime.censusCount or 0) >= 6 then return end seen[key] = true runtime.censusCount = (runtime.censusCount or 0) + 1 local byResource, order, nodes = {}, {}, {} for index = 1, #nearCandidates do local candidate = nearCandidates[index] local resource = tostring(try(S_.Unit.resource_name, candidate.unit) or "?") if byResource[resource] == nil then byResource[resource] = 0 order[#order + 1] = resource end byResource[resource] = byResource[resource] + 1 local count = candidate.nodes or 0 nodes[count] = (nodes[count] or 0) + 1 end local resourceParts = {} for index = 1, #order do resourceParts[#resourceParts + 1] = string.format("%s×%d", (tostring(order[index]):gsub(".*[\\/]", "")), byResource[order[index]]) end local nodeParts = {} for _, count in ipairs({ 171, 148, 132, 121, 108, 96 }) do if nodes[count] ~= nil then nodeParts[#nodeParts + 1] = string.format("%d节×%d", count, nodes[count]) end end runtime.logger("[physbone][普查] 近距 %d 件 / 远端 %d 件 · 资源：%s · 节点：%s", #nearCandidates, farCount, #resourceParts > 0 and table.concat(resourceParts, "、") or "?", #nodeParts > 0 and table.concat(nodeParts, " ") or "?") local probeUnit = nearCandidates[1] ~= nil and nearCandidates[1].unit or nil local carrier = carriers[1] local firstBone = carrier ~= nil and carrier.rig ~= nil and type(carrier.rig.bones) == "table" and carrier.rig.bones[1] or nil if probeUnit == nil or firstBone == nil then return end local function errText(ok, value) if ok then return tostring(value) end return "抛错(" .. tostring(value):gsub("^.*:%d+: ", "") .. ")" end local function describe(label, name) local aliases = Compat.bone_name_aliases(name) or { name } local okHas, has = pcall(S_.Unit.has_node, probeUnit, aliases[1]) local okNode, node = pcall(S_.Unit.node, probeUnit, aliases[1]) local okId, id = pcall(function() return S_.Application.string_to_id32(aliases[1]) end) local idText = "id=?" if okId and id ~= nil then local okHasId, hasId = pcall(S_.Unit.has_node, probeUnit, id) idText = "has_node(id)=" .. errText(okHasId, hasId) .. " type(id)=" .. type(id) end return string.format("%s has_node(名)=%s node=%s %s", label, errText(okHas, has), errText(okNode, node), idText) end runtime.logger("[physbone][普查] %s（%d 节）对 %s（%d 骨）：%s ；%s ；%s", unit_tag(S_, probeUnit), nearCandidates[1].nodes or 0, (tostring(carrier.path):gsub(".*[\\/]", "")), #carrier.rig.bones, describe("首骨", firstBone.name), describe("末骨", carrier.rig.bones[#carrier.rig.bones].name), describe("对照组", "__hd2pbx_absent__")) local best, scored = Compat.select_rig(S_, { probeUnit }, carriers) local top = {} for index = 1, math.min(#(scored or {}), 3) do top[#top + 1] = string.format("%d/%d", scored[index].score, scored[index].total) end runtime.logger("[physbone][普查] 该件完整打分：%s ⇒ %s", #top > 0 and table.concat(top, " ") or "无容器", best ~= nil and (best.full and "全命中" or "未全命中") or "无 best") end local function phase(runtime, name) if (tune_values(runtime).phaseLog or 0) == 0 then return end runtime.logger("[physbone][相位] %s", name) end local function ident_node_pos(S_, unit, name) if S_.Unit == nil or unit == nil then return nil end local okHas, has = pcall(S_.Unit.has_node, unit, name) if not okHas or has ~= true then return nil end local okNode, node = pcall(function() return S_.Unit.node(unit, name) end) if not okNode or type(node) ~= "number" or node < 1 then return nil end local ok, x, y, z = pcall(function() return S_.Vector3.to_elements(S_.Unit.world_position(unit, node)) end) if ok and type(x) == "number" then return x, y, z end return nil end local function ident_log_positions(runtime, S_, entry, session) local ux, uy, uz = ident_node_pos(S_, entry.unit, "hips") local ox, oy, oz = ident_node_pos(S_, entry.owner.unit, "hips") if ux == nil or ox == nil then runtime.logger("[physbone][识别·位置] unit=%s 读不到 hips（护甲=%s 主人=%s）", tostring(entry.tag), tostring(ux ~= nil), tostring(ox ~= nil)) return end local dx, dy, dz = ux - ox, uy - oy, uz - oz local metres = math.sqrt(dx * dx + dy * dy + dz * dz) runtime.logger("[physbone][识别·位置] unit=%s 链=%d hipsΔ=%.3f m（护甲 %.2f,%.2f,%.2f / 主人 %.2f,%.2f,%.2f）", tostring(entry.tag), #(session.sessions or {}), metres, ux, uy, uz, ox, oy, oz) end local function tryAttach(runtime) local options, cache = runtime.options, runtime.cache local frame = runtime.frame local world, units, avatars, armorList, reason = discover(S, cache, options, runtime.logger) if world == nil or armorList == nil or avatars == nil then note_wait(runtime, reason or "发现目标失败（未给出原因）") return false end local armor = armorList[1] if (tune_values(runtime).discoverOnly or 0) ~= 0 then if not runtime.discoverOnlyLogged then runtime.discoverOnlyLogged = true runtime.logger("[physbone][诊断] discoverOnly=1 ⇒ 只扫描不挂载（找到 %d 个 avatar、%d 个护甲候选）", #avatars, #armorList) end return false end local nodeCount = try(S.Unit.num_scene_graph_items, armor.unit) if type(nodeCount) ~= "number" or nodeCount < 10 then note_wait(runtime, "主件节点数异常", tostring(nodeCount)) return false end local sample = readVector(S, try(S.Unit.world_position, armor.unit, 1)) if sample == nil then note_wait(runtime, "主件世界坐标读不到") return false end local settleFrames = options.settleFrames or 10 local previous = cache.settle if previous == nil or previous.nodes ~= nodeCount then cache.settle = { x = sample, frame = frame, nodes = nodeCount } return false end if (frame - previous.frame) < settleFrames then return false end cache.settle = nil local carriers = runtime.carriers or {} if #carriers == 0 and options.carriers ~= nil then carriers = options.carriers runtime.carriers = carriers end if #carriers == 0 then local eb=r15_embedded_carriers(Compat) if eb and #eb>0 then carriers=eb else carriers=loadCarriers(S,cache,options,runtime.logger,runtime)end runtime.carriers=carriers end local allowPartial = options.allowPartial == true local maxDist = options.maxArmorDistance == nil and 5.0 or options.maxArmorDistance local maxDist2 = maxDist > 0 and (maxDist * maxDist) or nil local nearCandidates, farCount = {}, 0 for _, candidate in ipairs(armorList) do if maxDist2 == nil or candidate.distance == nil or candidate.distance <= maxDist2 then nearCandidates[#nearCandidates + 1] = candidate else farCount = farCount + 1 end end if farCount > 0 then local last = runtime.farLog if last == nil or last.count ~= farCount or (frame - last.frame) >= 300 then runtime.farLog = { count = farCount, frame = frame } runtime.logger("[physbone] 跳过 %d 个离它所属玩家超过 %.1f m 的护甲件（尸体/人台）", farCount, maxDist) end end for index = 1, #avatars do motion_sample(runtime, S, avatars[index].unit) end for index = 1, #nearCandidates do motion_sample(runtime, S, nearCandidates[index].unit) end local rigMatches = runtime.rigMatches local carrierKey = #carriers .. "|" .. tostring(carriers[1] ~= nil and carriers[1].path or "") if runtime.rigMatchKey ~= carrierKey then runtime.rigMatchKey = carrierKey rigMatches = nil runtime.bestScoredEver = nil runtime.scoreAttemptAt = nil runtime.rigProbe = nil runtime.probeRejected = nil end if rigMatches == nil then rigMatches = setmetatable({}, { __mode = "k" }) runtime.rigMatches = rigMatches end local scoreUnitsPerFrame = options.scoreUnitsPerFrame or 2 local probeUnitsPerFrame = options.probeUnitsPerFrame or 0 local canProbe = not allowPartial and type(Compat.probe_carriers) == "function" and probeUnitsPerFrame > 0 local retryFrames = options.negativeRetryFrames or 30 local scoreAttemptAt = runtime.scoreAttemptAt if scoreAttemptAt == nil then scoreAttemptAt = setmetatable({}, { __mode = "k" }) runtime.scoreAttemptAt = scoreAttemptAt end local rigProbe = runtime.rigProbe if rigProbe == nil then rigProbe = setmetatable({}, { __mode = "k" }) runtime.rigProbe = rigProbe end local candidateCount = #nearCandidates local cursor = candidateCount > 0 and ((runtime.fillCursor or 0) % candidateCount) or 0 local plan, bestScored = {}, nil local scoredNow, probedNow, probedOpen, deferred = 0, 0, 0, 0 local lastWork = nil local scoreClock = os.clock() for step = 0, candidateCount - 1 do local index = ((cursor + step) % candidateCount) + 1 local candidate = nearCandidates[index] local match = rigMatches[candidate.unit] local needsScore = false if match == nil then local last = scoreAttemptAt[candidate.unit] needsScore = last == nil or (frame - last) >= retryFrames end if needsScore and canProbe and rigProbe[candidate.unit] ~= true then if probedNow >= probeUnitsPerFrame then deferred = deferred + 1 needsScore = false else probedNow = probedNow + 1 local okProbe = Compat.probe_carriers(S, candidate.unit, carriers) lastWork = string.format("%s·%d节·预筛%s", unit_tag(S, candidate.unit), candidate.nodes or 0, okProbe and "过" or "挂") if okProbe then probedOpen = probedOpen + 1 rigProbe[candidate.unit] = true else scoreAttemptAt[candidate.unit] = frame runtime.probeRejected = (runtime.probeRejected or 0) + 1 if runtime.negativeRetryAt == nil or (frame + retryFrames) < runtime.negativeRetryAt then runtime.negativeRetryAt = frame + retryFrames end needsScore = false end end end if needsScore then if scoredNow >= scoreUnitsPerFrame then deferred = deferred + 1 else local best, scored = r15_select_rig(S, { candidate.unit }, carriers,Compat) scoredNow = scoredNow + 1 runtime.fillScoredTotal = (runtime.fillScoredTotal or 0) + 1 scoreAttemptAt[candidate.unit] = frame lastWork = string.format("%s·%d节·打分%d/%d", unit_tag(S, candidate.unit), candidate.nodes or 0, scored ~= nil and scored[1] ~= nil and scored[1].score or 0, scored ~= nil and scored[1] ~= nil and scored[1].total or 0) local usable = best ~= nil and (best.full or allowPartial or (best.score or 0) >= 1) if usable then match = { rig = best.rig, path = best.path, full = best.full == true } rigMatches[candidate.unit] = match else match = nil rigProbe[candidate.unit] = nil end if not usable and scored ~= nil and scored[1] ~= nil then if bestScored == nil or scored[1].score > bestScored.score then bestScored = scored[1] end if runtime.bestScoredEver == nil or scored[1].score > runtime.bestScoredEver.score then runtime.bestScoredEver = scored[1] end end if not usable then local retryAt = frame + retryFrames if runtime.negativeRetryAt == nil or retryAt < runtime.negativeRetryAt then runtime.negativeRetryAt = retryAt end end end end if match ~= nil and match.rig ~= nil then plan[#plan + 1] = { unit = candidate.unit, rig = match.rig, path = match.path, mg = candidate.mg, tag = unit_tag(S, candidate.unit), owner = candidate.owner, distance2 = candidate.distance, } end end runtime.lastScoreMs = (os.clock() - scoreClock) * 1000 local matchedCount = #plan if matchedCount > 0 then table.sort(plan, function(a, b) local da = a.distance2 or math.huge local db = b.distance2 or math.huge if da ~= db then return da < db end return tostring(a.tag) < tostring(b.tag) end) local kept, followed, static, unknown, followedTags = {}, 0, 0, 0, {} local acceptedByOwner = {} for _, entry in ipairs(plan) do local key = entry.owner ~= nil and entry.owner.unit or nil local follows = motion_follows(runtime, key, entry.unit) local accept = follows ~= false if follows == true then followed = followed + 1 if #followedTags < 6 then followedTags[#followedTags + 1] = string.format("%s@%.2fm", tostring(entry.tag), entry.distance2 ~= nil and math.sqrt(entry.distance2) or 0) end elseif follows == false then static = static + 1 else unknown = unknown + 1 end entry.__accept = accept if accept and key ~= nil then acceptedByOwner[key] = (acceptedByOwner[key] or 0) + 1 end end for _, entry in ipairs(plan) do local key = entry.owner ~= nil and entry.owner.unit or nil if key ~= nil and (acceptedByOwner[key] or 0) == 0 and entry.__accept == false then entry.__accept = true acceptedByOwner[key] = 1 runtime.logger("[physbone][识别] 玩家 %s 没有「跟着动」的件 ⇒ 兜底留最近的一件 %s", tostring(entry.owner ~= nil and entry.owner.tag or "?"), tostring(entry.tag)) end end for _, entry in ipairs(plan) do if entry.__accept ~= false then kept[#kept + 1] = entry end entry.__accept = nil end local dropped = matchedCount - #kept if dropped > 0 then plan = kept if runtime.perOwnerLogged ~= true then runtime.perOwnerLogged = true runtime.logger("[physbone][识别] 命中 %d 件 ⇒ 挂 %d 件（跟随=%d 静止=%d 未知=%d）%s", matchedCount, #plan, followed, static, unknown, #followedTags > 0 and ("｜" .. table.concat(followedTags, " ")) or "") end end if matchedCount > 1 and plan[1] ~= nil then local probeSwitch = tune_values(runtime).probeIdentity if probeSwitch ~= nil and probeSwitch ~= 0 then pcall(probe_identity_api, runtime, S, plan[1], plan[1].owner) end end end if candidateCount > 0 then local advanced = math.max(1, scoredNow + probedNow) runtime.fillCursor = (cursor + advanced) % candidateCount end if #plan == 0 and scoredNow > 0 and (#(runtime.sessions or {}) == 0) then pcall(dump_census, runtime, S, nearCandidates, farCount, carriers) end if #plan == 0 then if deferred > 0 then runtime.fillPending = true note_wait(runtime, "装填中（本拍额度用完）", string.format("真打分 %d 件 / 预筛 %d 件、还剩 %d 件%s", scoredNow, probedNow, deferred, lastWork ~= nil and ("；最近 " .. lastWork) or "")) return false end runtime.fillPending = false local detail if #carriers == 0 then detail = "没有物理容器可匹配" else local closest = bestScored or runtime.bestScoredEver if closest ~= nil then detail = string.format("%d 个候选 unit × %d 份容器，最高命中 %d/%d 根骨（%s）", #nearCandidates, #carriers, closest.score, closest.total, tostring(closest.path)) elseif (runtime.probeRejected or 0) > 0 then detail = string.format("%d 个候选 unit × %d 份容器，预筛全挂（连容器的第 1 根骨都没有）", #nearCandidates, #carriers) else detail = string.format("%d 个候选 unit × %d 份容器，全部 0 命中", #nearCandidates, #carriers) end end note_wait(runtime, "没有 unit 命中任何物理容器", detail) return false end table.sort(plan, function(a, b) local oa = a.owner ~= nil and a.owner.order or 99 local ob = b.owner ~= nil and b.owner.order or 99 if oa ~= ob then return oa < ob end if a.mg ~= b.mg then return a.mg end return false end) local aliveOwners = {} for index = 1, #avatars do aliveOwners[avatars[index].unit] = true end local kept, released = {}, 0 for _, session in ipairs(runtime.sessions or {}) do if session.owner ~= nil and aliveOwners[session.owner] == nil then released = released + 1 if Compat.unit_alive(S, session.unit) then local ok, restored = pcall(Compat.release, session) runtime.logger("[physbone][玩家] 主人已不在，释放 unit=%s（%s）%s", tostring(session.unitTag or "?"), tostring(session.ownerTag or "?"), ok and ("已交还 " .. tostring(restored) .. " 节基准姿态") or "交还失败") end else kept[#kept + 1] = session end end if released > 0 then runtime.sessions = kept runtime.logger("[physbone][玩家] 释放了 %d 个会话（主人已离开/阵亡），剩 %d 个", released, #kept) end local attachedUnits = {} for _, session in ipairs(runtime.sessions or {}) do attachedUnits[session.unit] = true end local attachOptions = { logger = runtime.logger, world = world, strictIdentity = options.strictIdentity == true, fastWrite = options.fastWrite ~= false, solver = options.solver, bendBlend = options.bendBlend, } local attached, emptyUnits, already = 0, 0, 0 for index = 1, #plan do local entry = plan[index] if attachedUnits[entry.unit] then already = already + 1 elseif Compat.unit_alive(S, entry.unit) then phase(runtime, "attach 前 " .. tostring(entry.tag)) local session = Compat.attach(S, entry.unit, entry.rig, attachOptions) phase(runtime, "attach 后 " .. tostring(entry.tag)) session.rigSource = entry.path session.unitTag = entry.tag session.attachFrame = frame session.owner = entry.owner ~= nil and entry.owner.unit or nil session.ownerOrder = entry.owner ~= nil and entry.owner.order or 99 if entry.owner ~= nil then entry.owner.tag = entry.owner.tag or unit_tag(S, entry.owner.unit) end session.ownerTag = entry.owner ~= nil and entry.owner.tag or nil if (tune_values(runtime).identLog or 0) ~= 0 and entry.owner ~= nil and entry.owner.unit ~= nil then ident_log_positions(runtime, S, entry, session) end if #session.sessions > 0 then if runtime.sessions == nil then runtime.sessions = {} end runtime.sessions[#runtime.sessions + 1] = session attached = attached + 1 else emptyUnits = emptyUnits + 1 runtime.emptyLogged = runtime.emptyLogged or setmetatable({}, { __mode = "k" }) if runtime.emptyLogged[entry.unit] == nil then runtime.emptyLogged[entry.unit] = true runtime.logger("[physbone][失败] unit=%s 挂载完成但产出 0 条链（容器 %s）", entry.tag, tostring(entry.path)) end end else runtime.logger("[physbone][失败] unit=%s 在挂载前一刻已销毁（跳过）", tostring(entry.tag)) end end if (runtime.sessions == nil or #runtime.sessions == 0) then note_wait(runtime, "attach 没有产出任何链", string.format("%d 个 unit 通过容器匹配、%d 个产出 0 条链", #plan, emptyUnits)) return false end runtime.avatars = avatars runtime.world = world local first = avatars[1] runtime.avatar = first.unit runtime.avatarTag = first.tag runtime.attachedFrame = frame runtime.reArm = 0 runtime.rearmAt = nil runtime.waitReason, runtime.waitRepeat = nil, nil runtime.zeroFrames = 0 runtime.driveFrames = 0 runtime.callsAccum = 0 runtime.peakAngle = 0 runtime.repeatCalls = 0 local chains, tags = 0, {} local chainCounts = {} local perOwner = {} for _, session in ipairs(runtime.sessions) do chains = chains + #session.sessions tags[#tags + 1] = tostring(session.unitTag or "?") chainCounts[#chainCounts + 1] = #session.sessions local key = session.ownerOrder or 99 perOwner[key] = (perOwner[key] or 0) + 1 end local ownerText = {} for _, order in ipairs({ 1, 2, 3, 4, 99 }) do if perOwner[order] ~= nil then ownerText[#ownerText + 1] = string.format("玩家%d=%d件", order, perOwner[order]) end end table.sort(chainCounts, function(a, b) return a > b end) runtime.fillPending = deferred > 0 if runtime.fillPending then runtime.reconcile = frame + (options.reconcilePollFrames or options.pollFrames or 2) end if not runtime.fillPending then local perUnit = "" if #runtime.sessions > 1 then local chainTotal = runtime.sessions[1].chainTotal or 0 perUnit = string.format("；每件链数 %s（全量会是 %d）", table.concat(chainCounts, ","), #runtime.sessions * chainTotal) end runtime.logger("[physbone] 已挂载 %d 个 unit / %d 条链（%d 份容器，玩家 %d 个%s）；本次新挂 %d、已挂过 %d；打分 %.2f ms（本轮新打分 %d 件）%s；unit=%s", #runtime.sessions, chains, #carriers, #avatars, #ownerText > 0 and ("：" .. table.concat(ownerText, " ")) or "", attached, already, runtime.lastScoreMs or 0, runtime.fillScoredTotal or 0, perUnit, table.concat(tags, ",")) runtime.fillScoredTotal = nil end return true end local function refresh_live_units(runtime, S_) local worlds = try(S_.Application.worlds) if type(worlds) ~= "table" or #worlds == 0 then return "unavailable" end local found = false for index = 1, #worlds do if worlds[index] == runtime.world then found = true break end end if not found then return "world-gone" end local units = try(S_.World.units, runtime.world) if type(units) ~= "table" then runtime.liveUnits = nil return "unavailable" end runtime.liveUnits = units runtime.liveUnitCount = #units return "ok" end local function session_unit_live(runtime, unit) local units = runtime.liveUnits if units == nil then return true end for index = 1, #units do if units[index] == unit then return true end end return false end local function pruneSessions(runtime) local kept, dead, rebuilt, gone = {}, 0, 0, 0 for _, session in ipairs(runtime.sessions or {}) do if session.unit ~= nil and not session_unit_live(runtime, session.unit) then session.dead = "gone" gone = gone + 1 else local health = Compat.session_health(session, runtime.frame) if health == "ok" then kept[#kept + 1] = session else session.dead = health if health == "rebuilt" then rebuilt = rebuilt + 1 else dead = dead + 1 end runtime.logger("[physbone][LIFECYCLE] 会话失效（%s）：unit=%s 存活 %d 帧 链=%d%s", health, tostring(session.unitTag or "?"), runtime.frame - (session.attachFrame or runtime.frame), #(session.sessions or {}), session.deadReason ~= nil and (" 判死原因=" .. session.deadReason) or "") end end end runtime.sessions = kept if gone > 0 then runtime.logger("[physbone][LIFECYCLE] %d 个会话的 unit 已不在活体列表里（指针判死，未调用任何 Unit API）", gone) end local dropped = dead + rebuilt + gone if dropped > 0 then runtime.logger("[physbone] 丢弃 %d 个已销毁 / %d 个已重建 / %d 个指针判死，剩 %d 个会话", dead, rebuilt, gone, #kept) local grace = runtime.options and runtime.options.deathGraceFrames or 20 local holdUntil = runtime.frame + grace if (runtime.driveHoldUntil or 0) < holdUntil then runtime.driveHoldUntil = holdUntil end end return dropped end local function scanAvatars(runtime) local world, units = pickWorld(S, runtime.cache) if world == nil or units == nil then return nil end local supportMg = SUPPORT_MG_NAME local options = runtime.options or {} local list = findAvatars(S, world, units, #units, supportMg, options.minNodes or 90, options, runtime.cache) local found = {} for index = 1, #list do if Compat.unit_alive(S, list[index].unit) then found[#found + 1] = list[index].unit end end return found end local function avatarSetChanged(runtime) local live = scanAvatars(runtime) if live == nil then return false end local known = runtime.avatars or {} local knownSet, liveSet = {}, {} for index = 1, #known do knownSet[known[index].unit] = true end local maxAvatars = (runtime.options or {}).maxAvatars or 4 for index = 1, #live do local unit = live[index] liveSet[unit] = true if knownSet[unit] == nil then if #known >= maxAvatars then if runtime.extraAvatarLogged ~= true then runtime.extraAvatarLogged = true runtime.logger("[physbone][玩家] 场上还有第 %d 个 avatar（%s），超过上限 %d，不挂它的物理", #known + 1, tostring(unit_tag(S, unit)), maxAvatars) end else runtime.logger("[physbone][玩家] 有新玩家（%s）⇒ 补挂它的护甲", tostring(unit_tag(S, unit))) return true end end end for index = 1, #known do if liveSet[known[index].unit] == nil then runtime.logger("[physbone][玩家] 有玩家离开/阵亡（%s）⇒ 收掉它的会话", tostring(known[index].tag or "?")) return true end end return false end tune_values = function(runtime) local frame = runtime.frame or 0 local cached = runtime.tune local refresh = (runtime.options and runtime.options.tuneRefreshFrames) or 30 if cached ~= nil and (frame - cached.frame) < refresh then return cached.values end local values = { text = {} } local path = runtime.options and runtime.options.tunePath if path == nil then local base = os.getenv("LOCALAPPDATA") if type(base) == "string" and #base > 0 then path = base .. "\\hd2pbx_tune.txt" end end if path ~= nil then local ok, handle = pcall(io.open, path, "r") if ok and handle ~= nil then local okRead, text = pcall(handle.read, handle, "*a") pcall(handle.close, handle) if okRead and type(text) == "string" then for line in text:gmatch("[^\r\n]+") do local key, raw = line:match("^%s*([%w_]+)%s*=%s*([^%s#]+)") if key ~= nil then local number = tonumber(raw) if number ~= nil then values[key] = number end values.text[key] = raw end end end end end runtime.tune = { frame = frame, values = values } return values end local function lift_unit(S_, world, unit, state, metres) local current = try(S_.Unit.local_position, unit, 1) if current == nil then return false, false end local cx, cy, cz = readVector(S_, current) if cx == nil then return false, false end local written = state.written if written ~= nil and math.abs(cx - written[1]) < 1e-4 and math.abs(cy - written[2]) < 1e-4 and math.abs(cz - written[3]) < 1e-4 then return false, true end local ok = pcall(function() S_.Unit.set_local_position(unit, 1, S_.Vector3(cx, cy, cz + metres)) end) if not ok then return false, false end if world ~= nil then pcall(function() S_.World.update_unit(world, unit) end) end state.written = { cx, cy, cz + metres } state.base = { cx, cy, cz } return true, false end local function lift_unit_ok(api, unit) if unit == nil then return false end if Compat ~= nil and type(Compat.unit_alive) == "function" then return Compat.unit_alive(api, unit) and true or false end return try(api.Unit.alive, unit) == true end local function bone_world_z(S_, unit, id) if unit == nil or id == nil or not lift_unit_ok(S_, unit) then return nil end if try(S_.Unit.has_node, unit, id) ~= true then return nil end local node = try(S_.Unit.node, unit, id) if type(node) ~= "number" then return nil end local _, _, z = readVector(S_, try(S_.Unit.world_position, unit, node)) return z end local function lift_bone(S_, runtime, name, metres) local avatar = runtime.avatar if avatar == nil or not lift_unit_ok(S_, avatar) then return nil end local id = name local node = try(S_.Unit.node, avatar, id) if type(node) ~= "number" or try(S_.Unit.has_node, avatar, id) ~= true then return nil end local state = runtime.boneLift or {} runtime.boneLift = state local entry = state[name] or {} local before = bone_world_z(S_, avatar, id) local cx, cy, cz = readVector(S_, try(S_.Unit.local_position, avatar, node)) local wrote, kept = false, false if cx ~= nil then local written = entry.written if written ~= nil and math.abs(cx - written[1]) < 1e-4 and math.abs(cy - written[2]) < 1e-4 and math.abs(cz - written[3]) < 1e-4 then kept = true else local ok = pcall(function() S_.Unit.set_local_position(avatar, node, S_.Vector3(cx, cy, cz + metres)) end) if ok then if runtime.world ~= nil then pcall(function() S_.World.update_unit(runtime.world, avatar) end) end entry.written = { cx, cy, cz + metres } entry.base = entry.base or { cx, cy, cz } wrote = true end end end state[name] = entry local after = bone_world_z(S_, avatar, id) local headZ = bone_world_z(S_, avatar, "head") local cameraZ = nil if runtime.world ~= nil and runtime.cache ~= nil then local cx, _, cz = cameraPosition(S_, runtime.world, runtime.cache) if cx ~= nil then cameraZ = cz end end local armorZ = nil for index = 1, #(runtime.sessions or {}) do local armor = runtime.sessions[index].unit if armor ~= nil then armorZ = bone_world_z(S_, armor, id) if armorZ ~= nil then break end end end return { before = before, after = after, head = headZ, camera = cameraZ, armor = armorZ, wrote = wrote, kept = kept } end local function apply_lift(runtime, S_) local api = S_ or S if api == nil or runtime == nil then return end local values = tune_values(runtime) local metres = values.lift local every = values.lift_log_frames or (runtime.options and runtime.options.liftLogFrames) or 60 local boneName = values.text and values.text.lift_bone local boneMode = boneName ~= nil and boneName ~= "" and boneName ~= "0" and boneName ~= "none" and metres ~= nil and metres ~= 0 if metres == nil or metres == 0 then local boneStates = runtime.boneLift if boneStates ~= nil then local avatar = runtime.avatar if avatar ~= nil and lift_unit_ok(api, avatar) then for name, entry in pairs(boneStates) do if entry.written ~= nil and entry.base ~= nil then local id = name local node = id ~= nil and try(api.Unit.node, avatar, id) or nil if type(node) == "number" then pcall(function() api.Unit.set_local_position(avatar, node, api.Vector3(entry.base[1], entry.base[2], entry.base[3])) end) end end end if runtime.world ~= nil then pcall(function() api.World.update_unit(runtime.world, avatar) end) end end runtime.boneLift = nil runtime.logger("[physbone][抬升] 已关闭，写过的骨位置还回去了") end local states = runtime.liftState if states ~= nil then for index = 1, #states do local state = states[index] if state ~= nil and state.written ~= nil and state.base ~= nil then local unit = state.unit if unit ~= nil and lift_unit_ok(api, unit) then pcall(function() api.Unit.set_local_position(unit, 1, api.Vector3(state.base[1], state.base[2], state.base[3])) end) if runtime.world ~= nil then pcall(function() api.World.update_unit(runtime.world, unit) end) end end end end runtime.liftState = nil runtime.logger("[physbone][抬升] 已关闭，写过位置的目标都还原了一次") end return end if boneMode then if runtime.liftMode ~= ("bone:" .. boneName) then runtime.liftMode = "bone:" .. boneName runtime.logger("[physbone][抬升] 模式=写骨 %s（+%.3f m；unit 根节点不再动）", boneName, metres) end local result = lift_bone(api, runtime, boneName, metres) if ((runtime.driveFrames or 0) % every) == 0 then if result == nil then runtime.logger("[physbone][抬升-骨] %s：avatar 上找不到这根骨（或读写失败）", boneName) else runtime.logger( "[physbone][抬升-骨] %s +%.3f 写入=%s 保持=%s | 该骨世界 z %s→%s | 头骨 z %s | 相机 z %s | 护甲同名骨 z %s", boneName, metres, result.wrote and "是" or "否", result.kept and "是" or "否", result.before ~= nil and string.format("%.3f", result.before) or "?", result.after ~= nil and string.format("%.3f", result.after) or "?", result.head ~= nil and string.format("%.3f", result.head) or "?", result.camera ~= nil and string.format("%.3f", result.camera) or "?", result.armor ~= nil and string.format("%.3f", result.armor) or "?") end end return end local world = runtime.world local states = runtime.liftState or {} runtime.liftState = states local wrote, kept, failed = 0, 0, 0 local function apply(unit, index, tag) local state = states[index] if state == nil then state = { unit = unit } states[index] = state end state.unit = unit state.tag = tag local didWrite, didKeep = lift_unit(api, world, unit, state, metres) if didWrite then wrote = wrote + 1 elseif didKeep then kept = kept + 1 else failed = failed + 1 end end for index = 1, #(runtime.avatars or {}) do local avatar = runtime.avatars[index] if avatar ~= nil and avatar.unit ~= nil and lift_unit_ok(api, avatar.unit) then apply(avatar.unit, index, "avatar") end end if values.lift_armor ~= nil and values.lift_armor ~= 0 then for index = 1, #(runtime.sessions or {}) do local session = runtime.sessions[index] if session ~= nil and session.unit ~= nil and lift_unit_ok(api, session.unit) then apply(session.unit, #(runtime.avatars or {}) + index, "armor") end end end if runtime.liftActive ~= metres then runtime.liftActive = metres runtime.logger("[physbone][抬升] 已打开：每个目标根节点 +%.3f m（护甲件%s）；" .. "看三件事——视线有没有跟着抬、枪和手有没有错位、脚下还陷不陷", metres, values.lift_armor ~= nil and values.lift_armor ~= 0 and "也抬" or "不动") end local every = values.lift_log_frames or (runtime.options and runtime.options.liftLogFrames) or 60 if ((runtime.driveFrames or 0) % every) ~= 0 then return end local cameraZ = nil if runtime.world ~= nil and runtime.cache ~= nil then local cx, _, cz = cameraPosition(api, runtime.world, runtime.cache) if cx ~= nil then cameraZ = cz end end local rootZ, headZ = nil, nil local avatarUnit = runtime.avatar if avatarUnit ~= nil and lift_unit_ok(api, avatarUnit) then local _, _, rz = readVector(api, try(api.Unit.world_position, avatarUnit, 1)) rootZ = rz local headId = "head" if try(api.Unit.has_node, avatarUnit, headId) == true then local node = try(api.Unit.node, avatarUnit, headId) if type(node) == "number" then local _, _, hz = readVector(api, try(api.Unit.world_position, avatarUnit, node)) headZ = hz end end end runtime.logger( "[physbone][抬升] +%.3f m 写入=%d 保持=%d 失败=%d | avatar 根 z=%s 头骨 z=%s 相机 z=%s 相机−头骨=%s", metres, wrote, kept, failed, rootZ ~= nil and string.format("%.3f", rootZ) or "?", headZ ~= nil and string.format("%.3f", headZ) or "?", cameraZ ~= nil and string.format("%.3f", cameraZ) or "?", (cameraZ ~= nil and headZ ~= nil) and string.format("%+.3f", cameraZ - headZ) or "?") end local function sched_settings(runtime) local values = tune_values(runtime) or {} return { fallback = (values.schedFallback or 1) ~= 0, metres = values.schedFallbackMetres or 6, seconds = values.schedFallbackSeconds or 1, minInterval = values.schedMinIntervalSeconds or 1, pollFrames = math.max(1, math.floor(values.schedPollFrames or 30)), resetToken = values.schedReset, hotkey = (values.schedHotkey or 1) ~= 0, hotkeyName = (values.text and values.text.schedHotkeyName) or "f8", fpProbeKey = (values.text and values.text.fpProbeKey) or "f11", fpLock = (values.fpLock or 1) ~= 0, fpLockMetres = values.fpLockMetres or 0.35, fpLockFrames = math.max(1, math.floor(values.fpLockFrames or 3)), } end local function nearest_avatar(S_, avatars, session) local sx, sy, sz = readVector(S_, try(S_.Unit.world_position, session.unit, 1)) if sx == nil then return nil end local best, bestDistance = nil, math.huge for index = 1, #avatars do local avatar = avatars[index] if avatar.x ~= nil then local dx, dy, dz = sx - avatar.x, sy - avatar.y, sz - avatar.z local distance = dx * dx + dy * dy + dz * dz if distance < bestDistance then best, bestDistance = avatar, distance end end end return best end local function redistribute(S_, runtime, why, forcePrimary) local avatars = runtime.avatars if avatars == nil or #avatars == 0 then return 0 end local camX, camY, camZ = cameraPosition(S_, runtime.world, runtime.cache or {}) local haveCamera = camX ~= nil for index = 1, #avatars do local avatar = avatars[index] local ax, ay, az = readVector(S_, try(S_.Unit.world_position, avatar.unit, 1)) avatar.x, avatar.y, avatar.z = ax, ay, az if haveCamera and ax ~= nil then local dx, dy, dz = ax - camX, ay - camY, az - camZ avatar.cameraDistance = dx * dx + dy * dy + dz * dz else avatar.cameraDistance = nil end end table.sort(avatars, function(a, b) local da, db = a.cameraDistance, b.cameraDistance if da ~= nil and db ~= nil then return da < db end if da ~= nil then return true end if db ~= nil then return false end return (a.nodes or 0) > (b.nodes or 0) end) local forced = forcePrimary if forced == nil and runtime.selfUnit ~= nil then forced = runtime.selfUnit end if forced ~= nil then for index = 1, #avatars do if avatars[index].unit == forced and index > 1 then local forcedAvatar = table.remove(avatars, index) table.insert(avatars, 1, forcedAvatar) break end end end for index = 1, #avatars do avatars[index].order = index end local primary = avatars[1] if primary ~= nil and runtime.primaryTag ~= primary.tag then runtime.primaryTag = primary.tag runtime.logger("[physbone][调度] 最高权=%s（相机距离 %.2f m%s）", tostring(primary.tag or "?"), primary.cameraDistance ~= nil and math.sqrt(primary.cameraDistance) or -1, (primary.unit == runtime.selfUnit) and "，已识别为自己" or "") end local changed, moved = 0, {} for _, session in ipairs(runtime.sessions or {}) do local best = nearest_avatar(S_, avatars, session) if best ~= nil then if session.owner ~= best.unit then changed = changed + 1 moved[#moved + 1] = string.format("%s→%s", tostring(session.unitTag or "?"), tostring(best.tag or "?")) session.owner = best.unit session.ownerTag = best.tag or unit_tag(S_, best.unit) end session.ownerOrder = best.order end end table.sort(runtime.sessions or {}, function(a, b) return (a.ownerOrder or 99) < (b.ownerOrder or 99) end) runtime.avatars = avatars runtime.schedResets = (runtime.schedResets or 0) + 1 runtime.schedLastResetFrame = runtime.frame if changed > 0 then runtime.logger("[physbone][调度] 重新分配（%s）：%d 个会话换了主人 %s%s", why, changed, table.concat(moved, " "), haveCamera and "" or "（相机不可读 ⇒ 只按节点数排，判据退化）") else runtime.schedNoop = (runtime.schedNoop or 0) + 1 end return changed end local function fp_lock_watch(S_, runtime) local settings = sched_settings(runtime) if not settings.fpLock then return end local avatars = runtime.avatars if avatars == nil or #avatars == 0 then return end local camX, camY = cameraPosition(S_, runtime.world, runtime.cache or {}) if camX == nil then return end local lockAvatar, lockH = nil, nil for index = 1, #avatars do local avatar = avatars[index] if avatar.x ~= nil then local dx, dy = avatar.x - camX, avatar.y - camY local h = math.sqrt(dx * dx + dy * dy) if h < settings.fpLockMetres and (lockH == nil or h < lockH) then lockAvatar, lockH = avatar, h end end end if lockAvatar == nil then runtime.fpLockFrames = 0 runtime.fpLockUnit = nil return end if runtime.fpLockUnit ~= lockAvatar.unit then runtime.fpLockUnit = lockAvatar.unit runtime.fpLockFrames = 1 runtime.fpLockH = lockH return end runtime.fpLockFrames = (runtime.fpLockFrames or 0) + 1 runtime.fpLockH = lockH if runtime.fpLockFrames ~= settings.fpLockFrames then return end if runtime.selfUnit ~= lockAvatar.unit then runtime.selfUnit = lockAvatar.unit runtime.logger("[physbone][调度] 记住自己=%s（水平 %.3f m）⇒ 之后 F8 与兜底重排优先它", tostring(lockAvatar.tag or "?"), lockH) end if (lockAvatar.order or 99) == 1 then return end runtime.logger("[physbone][调度] 第一人称锁定（水平 %.3f m，%s）⇒ 立即重排", lockH, tostring(lockAvatar.tag or "?")) redistribute(S_, runtime, "第一人称锁定", lockAvatar.unit) runtime.fpLockFrames = 0 end local function scheduler_watch(S_, runtime, dt) local settings = sched_settings(runtime) if not settings.fallback then return end local avatars = runtime.avatars if avatars == nil or #avatars == 0 then return end local primary = avatars[1] if primary == nil or primary.unit == nil then return end local camX, camY, camZ = cameraPosition(S_, runtime.world, runtime.cache or {}) if camX == nil then return end local ax, ay, az = readVector(S_, try(S_.Unit.world_position, primary.unit, 1)) if ax == nil then return end local dx, dy, dz = ax - camX, ay - camY, az - camZ local distance = math.sqrt(dx * dx + dy * dy + dz * dz) if distance <= settings.metres then if (runtime.schedFar or 0) > 0 then runtime.schedFar = 0 end return end runtime.schedFar = (runtime.schedFar or 0) + (dt or (1 / 60)) local need = settings.seconds if runtime.schedBackoffUntil ~= nil and runtime.frame < runtime.schedBackoffUntil then need = need * 10 end if runtime.schedFar < need then return end local last = runtime.schedLastResetFrame local since = last ~= nil and (runtime.frame - last) * (dt or (1 / 60)) or math.huge if since < settings.minInterval then return end runtime.schedFar = 0 local changed = redistribute(S_, runtime, string.format("最高权单位距相机 %.1f m > %.0f m 持续 %.1f s", distance, settings.metres, settings.seconds)) if changed == 0 then if (runtime.schedNoop or 0) >= 3 then runtime.schedBackoffUntil = runtime.frame + math.floor(settings.minInterval * 10 * 120) end else runtime.schedNoop = 0 end end local function refresh_avatar_distances(S_, runtime) local avatars = runtime.avatars if avatars == nil or #avatars == 0 then return end local camX, camY, camZ = cameraPosition(S_, runtime.world, runtime.cache or {}) if camX == nil then return end for index = 1, #avatars do local avatar = avatars[index] if avatar.unit ~= nil and session_unit_live(runtime, avatar.unit) then local ax, ay, az = readVector(S_, try(S_.Unit.world_position, avatar.unit, 1)) if ax ~= nil then avatar.x, avatar.y, avatar.z = ax, ay, az local dx, dy, dz = ax - camX, ay - camY, az - camZ avatar.cameraDistance = dx * dx + dy * dy + dz * dz end end end end local function owner_distance_sq(runtime, session) local owner = session.owner if owner == nil then return math.huge end local avatars = runtime.avatars if avatars == nil then return math.huge end for index = 1, #avatars do if avatars[index].unit == owner then return avatars[index].cameraDistance or math.huge end end return math.huge end local function schedule_budget(primaryChains, nearChains, farChains, budget) if primaryChains + nearChains + farChains <= budget then return 1, 1 end local nearStride, farStride = 2, 4 local function cost() return primaryChains + nearChains / nearStride + farChains / farStride end while cost() > budget do if farStride < 16 then farStride = math.min(16, farStride * 2) elseif nearStride < 6 then nearStride = math.min(6, nearStride + 1) else break end end if nearChains <= budget * 0.25 then nearStride = 1 end return nearStride, farStride end local function sched_tune_poll(S_, runtime) local settings = sched_settings(runtime) if settings.resetToken == nil then return end local seen = runtime.schedResetSeen runtime.schedResetSeen = settings.resetToken if seen == nil or seen == settings.resetToken then return end redistribute(S_, runtime, string.format("手动重设（调参 schedReset=%s）", tostring(settings.resetToken))) runtime.schedNoop = 0 runtime.schedBackoffUntil = nil end local function key_edge(S_, runtime, name) if type(name) ~= "string" or #name == 0 then return false end local kb = S_.Keyboard if type(kb) ~= "table" or type(kb.button) ~= "function" then return false end local slots = runtime.keySlots if slots == nil then slots = {}; runtime.keySlots = slots end local slot = slots[name] if slot == nil then slot = { mode = nil } slots[name] = slot local candidates = { name, string.lower(name), string.upper(name) } for _, spelling in ipairs(candidates) do if slot.mode == nil and type(kb.button_index) == "function" then local okIndex, code = pcall(kb.button_index, spelling) if okIndex and code ~= nil and pcall(kb.button, code) then slot.mode, slot.code, slot.spelling = "code", code, spelling end end if slot.mode == nil and pcall(kb.button, spelling) then slot.mode, slot.spelling = "name", spelling end end if slot.mode == nil then slot.broken = true runtime.logger("[physbone][热键] 试过 %s 仍读不到（Keyboard 存在但调用不通）⇒ 停用", table.concat(candidates, "/")) return false end runtime.logger("[physbone][热键] 已绑定 %s（拼写=%s，调用约定=%s，code=%s）", name, tostring(slot.spelling), slot.mode, tostring(slot.code)) end if slot.broken then return false end local ok, value if slot.mode == "code" then ok, value = pcall(kb.button, slot.code) else ok, value = pcall(kb.button, slot.spelling) end if not ok then slot.broken = true runtime.logger("[physbone][热键] 读取 %s 时抛错 ⇒ 停用", name) return false end local isDown = (value == true) or (type(value) == "number" and value ~= 0) local wasDown = slot.down == true slot.down = isDown if isDown == wasDown then return false end if not isDown then runtime.logger("[physbone][热键] %s 松开", name) return false end runtime.keyEvents = (runtime.keyEvents or 0) + 1 return true end local function sched_key_poll(S_, runtime) local settings = sched_settings(runtime) if not settings.hotkey then return end if not key_edge(S_, runtime, settings.hotkeyName) then return end runtime.logger("[physbone][热键] %s 按下 ⇒ 重排（玩家 %d 个，会话 %d 个）", settings.hotkeyName, #(runtime.avatars or {}), #(runtime.sessions or {})) redistribute(S_, runtime, "手动重设（热键 " .. settings.hotkeyName .. "）") runtime.reconcile = runtime.frame if runtime.sessions == nil then runtime.rearmAt = nil end runtime.scoreAttemptAt = setmetatable({}, { __mode = "k" }) runtime.negativeRetryAt = nil runtime.schedNoop = 0 runtime.schedBackoffUntil = nil end local function fp_probe_poll(S_, runtime) local settings = sched_settings(runtime) if not settings.fpProbeKey then return end if not key_edge(S_, runtime, settings.fpProbeKey) then return end local avatars = runtime.avatars or {} local camX, camY, camZ = cameraPosition(S_, runtime.world, runtime.cache or {}) local parts = {} for index = 1, #avatars do local avatar = avatars[index] local ax, ay, az = readVector(S_, try(S_.Unit.world_position, avatar.unit, 1)) local text = "?" if camX ~= nil and ax ~= nil then local dx, dy, dz = ax - camX, ay - camY, az - camZ local horizontal = math.sqrt(dx * dx + dy * dy) text = string.format("%.4fm(h=%.4f,v=%+.4f)", math.sqrt(dx * dx + dy * dy + dz * dz), horizontal, dz) end parts[#parts + 1] = string.format("%s=%s%s", tostring(avatar.tag or "?"), text, (avatar.order or 99) == 1 and "(主)" or "") end local chains = 0 for _, session in ipairs(runtime.sessions or {}) do chains = chains + #(session.sessions or {}) end runtime.logger( "[physbone][FP探针] 相机=(%.3f,%.3f,%.3f) 玩家=%d 会话=%d 链=%d 距离: %s", camX or 0, camY or 0, camZ or 0, #avatars, #(runtime.sessions or {}), chains, #parts > 0 and table.concat(parts, " ") or "（没有玩家）") end local function probe_input(S_, runtime) if runtime.inputProbed == true then return end runtime.inputProbed = true local kb = S_.Keyboard local parts = { "Keyboard=" .. type(kb) } if type(kb) == "table" then for _, name in ipairs({ "button", "button_index", "keystroke", "any_button" }) do parts[#parts + 1] = name .. "=" .. type(kb[name]) end end parts[#parts + 1] = "InputManager=" .. type(S_.InputManager) parts[#parts + 1] = "Window=" .. type(S_.Window) runtime.logger("[physbone][探测] 输入 API：%s", table.concat(parts, " ")) if type(kb) == "table" and type(kb.button_index) == "function" and type(kb.button) == "function" then local okCode, code = pcall(kb.button_index, "f8") local down = nil if okCode and code ~= nil then local okDown, value = pcall(kb.button, code) if okDown then down = value end end runtime.logger("[physbone][探测] F8 试读：code=%s down=%s", tostring(code), tostring(down)) end end local function sched_poll(S_, runtime) probe_input(S_,runtime) sched_tune_poll(S_,runtime) sched_key_poll(S_,runtime) end -- R15: F11 FP probe removed
 local SNAPSHOT_MAX_NODES = 1024 local SNAPSHOT_MAX_FRAMES = 32 local SNAPSHOT_POLL_FRAMES = 30 local function snapshot_dir(options) local dir = options and options.snapshotDir if type(dir) == "string" and #dir > 0 then return dir end if options and options.snapshot == false then return nil end local base = os.getenv("LOCALAPPDATA") if type(base) == "string" and #base > 0 then return base .. "\\hd2physbone-snap" end return nil end local function parse_snapshot_request(text) if type(text) ~= "string" or #text == 0 then return nil end local request = { frames = 8, stride = 2, limit = 0, nodes = {}, names = {}, seq = nil } for line in text:gmatch("[^\r\n]+") do line = line:gsub("^%s+", ""):gsub("%s+$", "") if #line > 0 and line:sub(1, 1) ~= "#" then local key, value = line:match("^([%w_]+)%s*=%s*(.-)$") if key ~= nil then key = key:lower() if key == "frames" then local count = tonumber(value) if count ~= nil then request.frames = math.max(1, math.min(SNAPSHOT_MAX_FRAMES, math.floor(count))) end elseif key == "stride" then local stride = tonumber(value) if stride ~= nil then request.stride = math.max(1, math.min(30, math.floor(stride))) end elseif key == "auto" then request.auto = (value == "1" or value == "true") elseif key == "probe" then request.probe = (value == "1" or value == "true") elseif key == "limit" then local count = tonumber(value) if count ~= nil then request.limit = math.max(0, math.min(SNAPSHOT_MAX_NODES, math.floor(count))) end elseif key == "seq" then request.seq = value elseif key == "node" then local hash = tonumber((value:gsub("^0[xX]", "")), 16) if hash ~= nil and #request.nodes < SNAPSHOT_MAX_NODES then request.nodes[#request.nodes + 1] = hash end elseif key == "name" then if #value > 0 and #request.names < 128 then request.names[#request.names + 1] = value end end end end end if #request.nodes == 0 and #request.names == 0 and request.auto ~= true then return nil end return request end local function snapshot_ids(S_, request) local ids, seen = {}, {} local limit = request.limit or 0 local function push(id, label, name) if id == nil and name == nil then return end local key = id or ("name:" .. name) if seen[key] then return end if limit > 0 and #ids >= limit then return end seen[key] = true ids[#ids + 1] = { id = id, label = label, name = name } end for _, hash in ipairs(request.nodes or {}) do push(hash, string.format("0x%08x", hash)) end for _, name in ipairs(request.names or {}) do push(id32(S_, name), name, name) end return ids end local SNAPSHOT_JOINTS = { "hips", "spine", "spine1", "spine2", "chest", "neck", "head", "l_thigh", "r_thigh", "l_knee", "r_knee", "l_foot", "r_foot", "l_toe", "r_toe", "l_shoulder", "r_shoulder", "l_elbow", "r_elbow", "l_hand", "r_hand", } local function snapshot_auto_ids(runtime) local ids, seen = {}, {} local function pushName(name) if type(name) ~= "string" or #name == 0 or seen[name] then return end if #ids >= SNAPSHOT_MAX_NODES then return end seen[name] = true ids[#ids + 1] = { name = name, label = name } end for _, name in ipairs(SNAPSHOT_JOINTS) do pushName(name) end for _, session in ipairs(runtime.sessions or {}) do for _, item in ipairs(session.sessions or {}) do for _, bone in ipairs(item.chain or {}) do pushName(bone.name) end end end return ids end local function snapshot_frame(S_, runtime, units, ids, frame) local nodeRows, missing = {}, 0 local probe = runtime.snapshotState ~= nil and runtime.snapshotState.request ~= nil and runtime.snapshotState.request.probe == true for index = 1, #ids do local entry = ids[index] local detail, row, hitUnit = nil, nil, nil if probe then detail = "id=" .. tostring(entry.id) .. "(" .. type(entry.id) .. ") " end for unitIndex = 1, #units do local unit = units[unitIndex].unit local key = entry.name local okHas, has = false, false if key ~= nil then okHas, has = pcall(S_.Unit.has_node, unit, key) end if not (okHas and has == true) and entry.id ~= nil then okHas, has = pcall(S_.Unit.has_node, unit, entry.id) if okHas and has == true then key = entry.id end end if probe then detail = detail .. string.format("u%d=%s ", unitIndex, tostring(has)) end if okHas and has == true then local okNode, node = pcall(function() return S_.Unit.node(unit, key) end) if probe then detail = detail .. "node=" .. tostring(node) .. "(" .. type(node) .. ") " end if okNode and node ~= nil then local okPos, px, py, pz = pcall(function() return S_.Vector3.to_elements(S_.Unit.world_position(unit, node)) end) local okRot, qx, qy, qz, qw = pcall(function() return S_.Quaternion.to_elements(S_.Unit.world_rotation(unit, node)) end) if probe then detail = detail .. string.format("pos=%s/%s rot=%s/%s ", tostring(okPos), type(px) == "number" and string.format("%.3f", px) or tostring(px), tostring(okRot), type(qx) == "number" and string.format("%.3f", qx) or tostring(qx)) end if okPos and type(px) == "number" and okRot and type(qx) == "number" then row = { id = entry.label, unit = unitIndex, x = px, y = py, z = pz, qx = qx, qy = qy, qz = qz, qw = qw, } hitUnit = unitIndex break end end end end if row ~= nil then nodeRows[#nodeRows + 1] = row else missing = missing + 1 end if probe and index <= 6 then runtime.logger("[physbone][快照][探针] #%d %s⇒ %s", index, tostring(entry.name or entry.label), tostring(detail) .. (hitUnit ~= nil and ("命中 u" .. hitUnit) or "全未命中")) end end local chains = {} for _, session in ipairs(runtime.sessions or {}) do for _, item in ipairs(session.sessions or {}) do local bones = {} local springs = item.springs or {} local chain = item.chain or {} for i = 1, #chain do local spring = springs[i] bones[#bones + 1] = { name = tostring(chain[i] and chain[i].name or "?"), yawDeg = spring ~= nil and (spring.yaw or 0) * 180 / math.pi or 0, pitchDeg = spring ~= nil and (spring.pitch or 0) * 180 / math.pi or 0, } end chains[#chains + 1] = { root = tostring(chain[1] and chain[1].name or "?"), anchor = tostring(item.anchorNode ~= nil and "resolved" or "?"), bones = bones, } end end return { frame = frame, nodes = nodeRows, missing = missing, chains = chains } end local function json_number(value) if type(value) ~= "number" or value ~= value or value == math.huge or value == -math.huge then return "null" end return string.format("%.6f", value) end local function json_string(value) local text = tostring(value):gsub('[%z\1-\31\\"]', function(character) return string.format("\\u%04x", character:byte()) end) return '"' .. text .. '"' end local function snapshot_json(runtime, request, unitTag, frames, capturedUtc) local parts = {} parts[#parts + 1] = string.format( '{"schema":"hd2physbone.snap/1","runtime":"%s","seq":%s,"captured":"%s","unit":%s,' .. '"framesRequested":%d,"stride":%d,"frames":[', tostring(M.VERSION), request.seq ~= nil and json_string(request.seq) or "null", capturedUtc, json_string(unitTag), request.frames, request.stride) for frameIndex, frame in ipairs(frames) do if frameIndex > 1 then parts[#parts + 1] = "," end parts[#parts + 1] = string.format('{"frame":%d,"missingNodes":%d,"nodes":[', frame.frame, frame.missing) for nodeIndex, node in ipairs(frame.nodes) do if nodeIndex > 1 then parts[#parts + 1] = "," end parts[#parts + 1] = string.format('{"id":"%s","x":%s,"y":%s,"z":%s,"qx":%s,"qy":%s,"qz":%s,"qw":%s}', node.id:gsub('"', ""), json_number(node.x), json_number(node.y), json_number(node.z), json_number(node.qx), json_number(node.qy), json_number(node.qz), json_number(node.qw)) end parts[#parts + 1] = '],"chains":[' for chainIndex, chain in ipairs(frame.chains) do if chainIndex > 1 then parts[#parts + 1] = "," end parts[#parts + 1] = string.format('{"root":%s,"bones":[', json_string(chain.root)) for boneIndex, bone in ipairs(chain.bones) do if boneIndex > 1 then parts[#parts + 1] = "," end parts[#parts + 1] = string.format('{"name":%s,"yawDeg":%s,"pitchDeg":%s}', json_string(bone.name), json_number(bone.yawDeg), json_number(bone.pitchDeg)) end parts[#parts + 1] = "]}" end parts[#parts + 1] = "]}" end parts[#parts + 1] = string.format('],"driveFrames":%d,"dt":%s}', runtime.driveFrames or 0, json_number(runtime.dt)) return table.concat(parts) end local function snapshot_poll(S_, runtime, options) local dir = snapshot_dir(options) if dir == nil then return end local state = runtime.snapshotState if state == nil then state = { seq = 0, signature = nil, framesLeft = 0, skip = 0, frames = {}, ids = nil, reported = false } runtime.snapshotState = state end if state.framesLeft > 0 then if state.skip > 0 then state.skip = state.skip - 1 return end local units, tags = {}, {} for _, session in ipairs(runtime.sessions or {}) do if session.unit ~= nil then units[#units + 1] = { unit = session.unit, tag = tostring(session.unitTag or "?") } tags[#tags + 1] = tostring(session.unitTag or "?") end end if #units == 0 then state.waitFrames = (state.waitFrames or 0) + 1 if state.waitFrames > (options.snapshotWaitFrames or 600) then runtime.logger("[physbone][快照] 等了 %d 帧仍然没有可采的会话，放弃这次请求", state.waitFrames) state.framesLeft = 0 state.frames = {} state.waitFrames = 0 end return end state.waitFrames = 0 state.skip = (state.request and state.request.stride or 2) - 1 local sampleIndex = (state.request.frames - state.framesLeft) + 1 local unitTag = #tags > 0 and string.format("%s 等 %d 个", tags[1], #tags) or "?" local ids = state.ids if state.request ~= nil and state.request.auto == true then ids = snapshot_auto_ids(runtime) end runtime.logger("[physbone][快照] 开始第 %d/%d 帧：%d 个节点、%d 个候选 unit", sampleIndex, state.request.frames, #(ids or {}), #units) local sample = snapshot_frame(S_, runtime, units, ids or {}, runtime.frame or 0) state.lastTag = unitTag state.framesLeft = state.framesLeft - 1 local name = string.format("snapshot-%04d-s%02d.json", state.seq, sampleIndex) local path = dir .. "\\" .. name local text = snapshot_json(runtime, state.request, unitTag, { sample }, os.date("%Y-%m-%dT%H:%M:%S")) local ok, handle = pcall(io.open, path, "wb") if ok and handle ~= nil then handle:write(text) handle:close() runtime.logger("[physbone][快照] 已写出 %s（%d 个节点，缺 %d）", name, #sample.nodes, sample.missing) else runtime.logger("[physbone][快照] 写不出 %s（目录是否存在？）", path) end if state.framesLeft > 0 then return end state.frames = {} local okDone, done = pcall(io.open, dir .. "\\done.txt", "wb") if okDone and done ~= nil then done:write(string.format("seq=%d frames=%d\n", state.seq, state.request.frames)) done:close() end return end if ((runtime.driveFrames or 0) % (options.snapshotPollFrames or SNAPSHOT_POLL_FRAMES)) ~= 0 then return end local okOpen, handle = pcall(io.open, dir .. "\\request.txt", "rb") if not okOpen or handle == nil then return end local text = handle:read("*a") or "" handle:close() if #text == 0 or text == state.signature then return end local request = parse_snapshot_request(text) if request == nil then state.signature = text if not state.reported then state.reported = true runtime.logger("[physbone][快照] 请求里没有 node/name 行，忽略") end return end state.signature = text state.request = request state.ids = snapshot_ids(S_, request) state.seq = state.seq + 1 state.frames = {} state.framesLeft = request.frames state.skip = 0 runtime.logger("[physbone][快照] 收到请求 seq=%s：%d 帧 × 每 %d 帧一张、%d 个节点", tostring(request.seq or "?"), request.frames, request.stride, #state.ids) end local SKIRT_DEFAULTS = { gain = 0.35, maxDeg = 12, margin = 0.005, arm = 0.30, weightSeconds = 1.2, backSeconds = 0.5, capDropDeg = 45, capRiseDeg = 65, capDropDelta = 5, capRiseDelta = 3, capDropStep = 1, capRiseStep = 1, capRiseFrames = 3, capFloor = 0, capSmoothSeconds = 0.15, capFloorRatio = 0.35, } local PRESET_DEGREES = 60 local PRESETS = { { 1, 1 }, { 1, -1 }, { 2, 1 }, { 2, -1 }, { 3, 1 }, { 3, -1 }, { 4, 1 }, { 4, -1 }, } local function preset_label(index) local preset = PRESETS[index] if preset == nil then return "无" end local frame = (preset[1] == 1 or preset[1] == 3) and "父空间轴" or "世界轴" local order = (preset[1] <= 2) and "前乘" or "后乘" return string.format("%d/%d：%s %s %s%.0f°", index, #PRESETS, frame, order, preset[2] > 0 and "+" or "−", PRESET_DEGREES) end local function skirt_settings(runtime) local values = tune_values(runtime) or {} return { enabled = (values.skirt or 0) ~= 0, calibrate = (values.skirtcal or 0) ~= 0, gain = values.skirtGain or SKIRT_DEFAULTS.gain, maxDeg = values.skirtMaxDeg or SKIRT_DEFAULTS.maxDeg, margin = values.skirtMargin or SKIRT_DEFAULTS.margin, arm = values.skirtArm or SKIRT_DEFAULTS.arm, manualDeg = values.skirtDeg or 0, degPerCm = values.skirtDegPerCm or 6, idleSpeed = values.skirtIdleSpeed or 0.5, runSpeed = values.skirtRunSpeed or 2.0, rampSeconds = values.skirtRampSeconds or 0.25, weightSeconds = values.skirtWeightSeconds or SKIRT_DEFAULTS.weightSeconds, backSeconds = values.skirtBackSeconds or SKIRT_DEFAULTS.backSeconds, capDropDeg = values.skirtCapDropDeg or SKIRT_DEFAULTS.capDropDeg, capRiseDeg = values.skirtCapRiseDeg or SKIRT_DEFAULTS.capRiseDeg, capDropDelta = values.skirtCapDropDelta or SKIRT_DEFAULTS.capDropDelta, capRiseDelta = values.skirtCapRiseDelta or SKIRT_DEFAULTS.capRiseDelta, capDropStep = values.skirtCapDropStep or SKIRT_DEFAULTS.capDropStep, capRiseStep = values.skirtCapRiseStep or SKIRT_DEFAULTS.capRiseStep, capRiseFrames = math.max(1, math.floor(values.skirtCapRiseFrames or SKIRT_DEFAULTS.capRiseFrames)), capFloor = values.skirtCapFloor or SKIRT_DEFAULTS.capFloor, capFloorRatio = values.skirtCapFloorRatio or SKIRT_DEFAULTS.capFloorRatio, capSmoothSeconds = values.skirtCapSmoothSeconds or SKIRT_DEFAULTS.capSmoothSeconds, backSign = (values.skirtBackSign or 1) < 0 and -1 or 1, sign = (values.skirtSign or 1) < 0 and -1 or 1, preset = math.floor(values.preset or 0), all = (values.skirtAll or 0) ~= 0, } end local function skirt_refs(S_, session) if S_.Unit == nil or session.unit == nil then return nil end local okCount, count = pcall(function() return S_.Unit.num_scene_graph_items(session.unit) end) if not okCount or type(count) ~= "number" then return nil end local refs = session.skirtRefs if refs ~= nil and session.skirtRefsCount == count then return refs end local function nodeOf(name) local okHas, has = pcall(S_.Unit.has_node, session.unit, name) if not okHas or has ~= true then return nil end local okNode, node = pcall(function() return S_.Unit.node(session.unit, name) end) if okNode and type(node) == "number" and node >= 1 and node <= count then return node end return nil end local hipsNode, chestNode = nodeOf("hips"), nodeOf("chest") if hipsNode == nil then return nil end refs = { hips = hipsNode, chest = chestNode, lThigh = nodeOf("l_thigh"), rThigh = nodeOf("r_thigh") } session.skirtRefs = refs session.skirtRefsCount = count return refs end local function worldPos(S_, unit, node) local ok, x, y, z = pcall(function() return S_.Vector3.to_elements(S_.Unit.world_position(unit, node)) end) if ok and type(x) == "number" then return x, y, z end return nil end local SKIRT_PARENT_HINTS = { "hips", "pelvis", "spine", "chest", "torso", "waist" } local function skirt_eligible(S_, session, item, body) if item.skirtEligible ~= nil then return item.skirtEligible end local parent = item.chain and item.chain[1] and item.chain[1].parentName local lower = type(parent) == "string" and parent:lower() or "" for _, hint in ipairs(SKIRT_PARENT_HINTS) do if lower:find(hint, 1, true) ~= nil then item.skirtEligible = true item.skirtEligibleWhy = "name:" .. hint return true end end if body ~= nil and body.hz ~= nil and body.cz ~= nil and item.nodes ~= nil and item.nodes[1] ~= nil then local _, _, rz = worldPos(S_, session.unit, item.nodes[1]) if rz ~= nil then local inside = rz >= (body.hz - 0.10) and rz <= (body.cz + 0.15) item.skirtEligible = inside item.skirtEligibleWhy = inside and "height" or "outside" return inside end end return nil end local function skirt_chain(S_, runtime, session, item, settings, calibrating, logger) local refs = skirt_refs(S_, session) if refs == nil then return false end local nodes = item.nodes if nodes == nil or #nodes == 0 then return false end local deep = nodes[#nodes] local dx, dy, dz = worldPos(S_, session.unit, deep) if dx == nil then return false end local hx, hy, hz = worldPos(S_, session.unit, refs.hips) if hx == nil then return false end local ux, uy, uz = 0, 0, 1 if refs.chest ~= nil then local cx, cy, cz = worldPos(S_, session.unit, refs.chest) if cx ~= nil then local vx, vy, vz = cx - hx, cy - hy, cz - hz local len = math.sqrt(vx * vx + vy * vy + vz * vz) if len > 0.05 then ux, uy, uz = vx / len, vy / len, vz / len end end end local px, py, pz = dx - hx, dy - hy, dz - hz local along = px * ux + py * uy + pz * uz local rx, ry, rz = px - along * ux, py - along * uy, pz - along * uz local radius = math.sqrt(rx * rx + ry * ry + rz * rz) if radius < 1e-4 then return false end local rnx, rny, rnz = rx / radius, ry / radius, rz / radius local tilt = 0 do local r0x, r0y, r0z = worldPos(S_, session.unit, nodes[1]) if r0x ~= nil then local vx, vy, vz = dx - r0x, dy - r0y, dz - r0z local horiz = math.sqrt(vx * vx + vy * vy) tilt = math.abs(math.atan2(vz, horiz)) * 180 / math.pi end end do local sk = (runtime.dt or (1 / 60)) / math.max(settings.capSmoothSeconds, 0.02) if sk > 1 then sk = 1 end if item.skirtSag == nil then item.skirtSag = tilt else item.skirtSag = item.skirtSag + (tilt - item.skirtSag) * sk end end item.skirtSagRaw = tilt if calibrating then if item.keepOut == nil then item.keepOut = radius logger("[physbone][裙摆][标定] %s r=%.3f m", tostring(item.chain[1] and item.chain[1].name), radius) end return false end local keepOut = item.keepOut or radius local deficit = keepOut + settings.margin - radius if settings.preset > 0 then local preset = PRESETS[settings.preset] if preset == nil then return false end local ax, ay, az = rny * uz - rnz * uy, rnz * ux - rnx * uz, rnx * uy - rny * ux local alen = math.sqrt(ax * ax + ay * ay + az * az) if alen < 1e-6 then return false end item.pushOut = { ax / alen, ay / alen, az / alen, PRESET_DEGREES * math.pi / 180 * preset[2], preset[1] } item.pushOutAll = settings.all return true end local back = session.skirtBack local liveWeight = 1.0 if back ~= nil then local dot = rnx * back[1] + rny * back[2] + rnz * back[3] if dot < -1 then dot = -1 elseif dot > 1 then dot = 1 end local deviation = math.acos(dot) * 180 / math.pi liveWeight = dot > 0 and dot or 0 item.skirtDeviation = deviation end local weight = item.skirtWeight if weight == nil then weight = liveWeight else local wdt = runtime.dt or (1 / 60) local k = wdt / math.max(settings.weightSeconds, 0.02) if k > 1 then k = 1 end weight = weight + (liveWeight - weight) * k end item.skirtWeight = weight local margin = settings.margin if deficit > margin then item.skirtNeed = 1 elseif deficit < -margin then item.skirtNeed = nil end local target = weight * (session.skirtMotion or 0) local level = item.skirtLevel or 0 local dt = runtime.dt or (1 / 60) local step = dt / math.max(settings.rampSeconds, 0.02) if level < target then level = math.min(target, level + step) elseif level > target then level = math.max(target, level - step) end item.skirtLevel = level item.skirtDebug = { weight = weight, level = level, deviation = back ~= nil and weight or nil } local cm = deficit > 0 and deficit * 100 or 0 local degrees = settings.manualDeg > 0 and settings.manualDeg or settings.degPerCm * cm local magnitude = degrees * level local ceiling = settings.manualDeg > 0 and settings.manualDeg or settings.maxDeg local cap = item.skirtCap if cap == nil then cap = ceiling end local tiltSmooth = item.skirtSag or tilt if level < 0.05 then local bk = dt / 0.3 if bk > 1 then bk = 1 end if item.skirtTiltBase == nil then item.skirtTiltBase = tiltSmooth else item.skirtTiltBase = item.skirtTiltBase + (tiltSmooth - item.skirtTiltBase) * bk end end local base = item.skirtTiltBase local tooHigh = tiltSmooth < settings.capDropDeg and (base == nil or tiltSmooth < base - settings.capDropDelta) local recovered = tiltSmooth > settings.capRiseDeg or (base ~= nil and tiltSmooth > base - settings.capRiseDelta) if tooHigh then item.skirtCapRise = 0 if magnitude > 0.5 then cap = cap - settings.capDropStep end elseif recovered then item.skirtCapRise = (item.skirtCapRise or 0) + 1 if item.skirtCapRise >= settings.capRiseFrames then item.skirtCapRise = 0 cap = cap + settings.capRiseStep end else item.skirtCapRise = 0 end if cap > ceiling then cap = ceiling elseif cap < settings.capFloor then cap = settings.capFloor end local ratioFloor = ceiling * settings.capFloorRatio if cap < ratioFloor then cap = ratioFloor end item.skirtCap = cap item.skirtCapActive = magnitude > 0.5 if magnitude > cap then magnitude = cap end local angle = settings.sign * magnitude * math.pi / 180 local maxAngle = settings.maxDeg * math.pi / 180 if angle > maxAngle then angle = maxAngle elseif angle < -maxAngle then angle = -maxAngle end if math.abs(angle) < 1e-5 then item.pushOut = nil return false end local ax, ay, az = rny * uz - rnz * uy, rnz * ux - rnx * uz, rnx * uy - rny * ux local alen = math.sqrt(ax * ax + ay * ay + az * az) if alen < 1e-6 then return false end item.pushOut = { ax / alen, ay / alen, az / alen, angle } item.pushOutAll = settings.all return true end local function skirt_apply(S_, runtime) local settings = skirt_settings(runtime) if not settings.enabled and not settings.calibrate and settings.preset == 0 then return end local allNodes = (tune_values(runtime).skirtAll or 0) ~= 0 local pushed, total, weighted = 0, 0, 0 local motionNow = 0 for _, session in ipairs(runtime.sessions or {}) do local alive = session.unit ~= nil and session.dead == nil and type(Compat.unit_alive) == "function" and Compat.unit_alive(S_, session.unit) == true if alive then local refs = skirt_refs(S_, session) if refs ~= nil then local hx, hy, hz = worldPos(S_, session.unit, refs.hips) if hx ~= nil then local dt = runtime.dt or (1 / 60) local last = session.skirtPelvis local speed = 0 if last ~= nil and dt > 1e-4 then local dx, dy, dz = hx - last[1], hy - last[2], hz - last[3] speed = math.sqrt(dx * dx + dy * dy + dz * dz) / dt end session.skirtPelvis = { hx, hy, hz } local raw = (speed - settings.idleSpeed) / math.max(settings.runSpeed - settings.idleSpeed, 0.1) if raw < 0 then raw = 0 elseif raw > 1 then raw = 1 end local motion = session.skirtMotion or 0 local step = dt / math.max(settings.rampSeconds, 0.02) if motion < raw then motion = math.min(raw, motion + step) elseif motion > raw then motion = math.max(raw, motion - step) end session.skirtMotion = motion if refs.lThigh ~= nil and refs.rThigh ~= nil and refs.chest ~= nil then local lx, ly, lz = worldPos(S_, session.unit, refs.lThigh) local rx2, ry2, rz2 = worldPos(S_, session.unit, refs.rThigh) local cx, cy, cz = worldPos(S_, session.unit, refs.chest) if lx ~= nil and rx2 ~= nil and cx ~= nil then session.skirtBody = { hz = hz, cz = cz } local ax, ay, az = lx - rx2, ly - ry2, lz - rz2 local ux, uy, uz = cx - hx, cy - hy, cz - hz local bx, by, bz = uy * az - uz * ay, uz * ax - ux * az, ux * ay - uy * ax local blen = math.sqrt(bx * bx + by * by + bz * bz) if blen > 1e-6 then local nx, ny, nz = bx / blen * settings.backSign, by / blen * settings.backSign, bz / blen * settings.backSign local prev = session.skirtBack if prev == nil then session.skirtBack = { nx, ny, nz } else local k = dt / math.max(settings.backSeconds, 0.02) if k > 1 then k = 1 end local mx = prev[1] + (nx - prev[1]) * k local my = prev[2] + (ny - prev[2]) * k local mz = prev[3] + (nz - prev[3]) * k local mlen = math.sqrt(mx * mx + my * my + mz * mz) if mlen > 1e-6 then session.skirtBack = { mx / mlen, my / mlen, mz / mlen } end end end end end end end if session.skirtCensusDone ~= true then session.skirtCensusDone = true local counts, order = {}, {} for _, item in ipairs(session.sessions or {}) do local parent = item.chain and item.chain[1] and item.chain[1].parentName local key = type(parent) == "string" and parent or "?" if counts[key] == nil then counts[key] = 0 order[#order + 1] = key end counts[key] = counts[key] + 1 end local parts = {} for _, key in ipairs(order) do parts[#parts + 1] = string.format("%s×%d", key, counts[key]) end runtime.logger("[physbone][裙摆][父骨] unit=%s 共 %d 条链：%s", tostring(session.unitTag or "?"), #order, table.concat(parts, " ")) end for _, item in ipairs(session.sessions or {}) do local eligible = skirt_eligible(S_, session, item, session.skirtBody) if eligible == true then total = total + 1 local calibrating = settings.calibrate and not session.skirtCalibrated if skirt_chain(S_, runtime, session, item, settings, calibrating, runtime.logger) then pushed = pushed + 1 end if (item.skirtWeight or 0) > 0.01 then weighted = weighted + 1 end end end motionNow = session.skirtMotion or motionNow if settings.calibrate then session.skirtCalibrated = true end end end local state = runtime.skirtState if state == nil then state = { reported = nil, preset = nil }; runtime.skirtState = state end if settings.preset > 0 and state.preset ~= settings.preset then state.preset = settings.preset runtime.logger("[physbone][裙摆][预设] %s（推了 %d 条 hips 链）", preset_label(settings.preset), pushed) end local message = string.format("%d/%d", pushed, total) local frameNow = runtime.driveFrames or 0 if state.reported ~= message or frameNow % 120 == 0 then if state.reported ~= message or (state.lastLogFrame == nil or frameNow - state.lastLogFrame >= 120) then state.reported = message state.lastLogFrame = frameNow local maxDeg = 0 local degSum, degN = 0, 0 local bestWeight = 0 local capMin, capLimited, capN = nil, 0, 0 local sagSum, sagN = 0, 0 local peakSum = 0 local buckets = { 0, 0, 0, 0, 0, 0 } local ceilingNow = settings.manualDeg > 0 and settings.manualDeg or settings.maxDeg for _, session in ipairs(runtime.sessions or {}) do for _, item in ipairs(session.sessions or {}) do local push = item.pushOut if push ~= nil then local deg = math.abs(push[4]) * 180 / math.pi if deg > maxDeg then maxDeg = deg end degSum = degSum + deg degN = degN + 1 local cap = item.skirtCap if cap ~= nil then capN = capN + 1 if capMin == nil or cap < capMin then capMin = cap end if cap < ceilingNow - 0.5 then capLimited = capLimited + 1 end end end local tiltNow = item.skirtSag if tiltNow ~= nil then sagSum = sagSum + tiltNow peakSum = peakSum + (item.skirtTiltBase or tiltNow) sagN = sagN + 1 end local dev = item.skirtDeviation if dev ~= nil and (item.skirtWeight or 0) > 0 then local index = math.floor(dev / 30) + 1 if index < 1 then index = 1 elseif index > 6 then index = 6 end buckets[index] = buckets[index] + 1 if (item.skirtWeight or 0) > bestWeight then bestWeight = item.skirtWeight end end end end runtime.logger( "[physbone][裙摆] 推 %d/%d 条（权重>0 %d）· 角度 均值 %.1f° / 最大 %.1f° · 斜坡 %.2f（手调 %.0f°）· 权重最大 %.2f · 上限 最小 %.0f°（被压 %d/%d）· tilt 均值 %.0f° / 基线 %.0f° · 分布 %d/%d/%d/%d/%d/%d", pushed, total, weighted, degN > 0 and degSum / degN or 0, maxDeg, motionNow, settings.manualDeg, bestWeight, capMin or ceilingNow, capLimited, capN, sagN > 0 and sagSum / sagN or 0, sagN > 0 and peakSum / sagN or 0, buckets[1], buckets[2], buckets[3], buckets[4], buckets[5], buckets[6]) end end end local function dump_api_surface(runtime) local logger = runtime.logger local base = os.getenv("LOCALAPPDATA") if type(base) ~= "string" or #base == 0 then base = "." end local path = (runtime.options and runtime.options.apiDumpPath) or (base .. "\\hd2pbx_api.txt") local handle = io.open(path, "w") if handle == nil then logger("[physbone][诊断] 写不出 API 清单：%s", path) return end handle:write(("physbone runtime %s · 引擎 Lua 命名空间清单\n"):format(tostring(M.VERSION))) local namespaces = { "Unit", "Quaternion", "Matrix4x4", "Vector3", "World", "Application" } for _, name in ipairs(namespaces) do local namespace = rawget(S, name) local lines = {} if type(namespace) == "table" then for key, value in pairs(namespace) do if type(key) == "string" then lines[#lines + 1] = ("%s = %s"):format(key, type(value)) end end end table.sort(lines) handle:write(("[%s] %d 项\n"):format(name, #lines)) for _, line in ipairs(lines) do handle:write("  " .. line .. "\n") end end handle:close() logger("[physbone][诊断] 引擎 API 清单已写到 %s（共 %d 个命名空间）", path, #namespaces) end local function drive(runtime) local frame = runtime.frame local options = runtime.options local logger = runtime.logger runtime.logContext.frame = frame if (tune_values(runtime).hardOff or 0) ~= 0 then if not runtime.hardOffLogged then runtime.hardOffLogged = true logger("[physbone][诊断] hardOff=1 ⇒ 运行时不动手（不发任何引擎调用）") end return end if (tune_values(runtime).dumpApi or 0) ~= 0 and runtime.apiDumped ~= true then runtime.apiDumped = true local okDump, dumpError = pcall(dump_api_surface, runtime) if not okDump then logger("[physbone][诊断] API 清单导出失败：%s", tostring(dumpError)) end end Compat.begin_frame(frame) local driveClock = os.clock() local haveSessions = runtime.sessions ~= nil and #runtime.sessions > 0 local haveAvatars = runtime.avatars ~= nil and #runtime.avatars > 0 if haveSessions or haveAvatars then local live = refresh_live_units(runtime, S) if live == "world-gone" then logger("[physbone][LIFECYCLE] 世界已不在 ⇒ 整组丢弃 %d 个会话 / %d 个 avatar（不碰句柄）", #(runtime.sessions or {}), #(runtime.avatars or {})) runtime.sessions = nil runtime.avatars = nil runtime.avatar = nil runtime.liveUnits = nil runtime.reArm = 1 runtime.rearmAt = frame + 1 elseif live == "ok" and haveAvatars then local keptAvatars, droppedAvatars = {}, 0 for index = 1, #runtime.avatars do local avatar = runtime.avatars[index] if avatar.unit ~= nil and session_unit_live(runtime, avatar.unit) then keptAvatars[#keptAvatars + 1] = avatar else droppedAvatars = droppedAvatars + 1 end end if droppedAvatars > 0 then logger("[physbone][LIFECYCLE] %d 个 avatar 已不在活体列表里 ⇒ 从名单移除（指针判死，不碰句柄）%s", droppedAvatars, #keptAvatars == 0 and "；名单空了" or "") runtime.avatars = keptAvatars if #keptAvatars == 0 then runtime.avatar = nil runtime.avatarTag = nil runtime.reconcile = frame else runtime.avatar = keptAvatars[1].unit runtime.avatarTag = keptAvatars[1].tag end end end end phase(runtime, "drive 开始") local identSwitch = tune_values(runtime).probeIdentityLink if identSwitch ~= nil and identSwitch ~= 0 and runtime.sessions ~= nil and #runtime.sessions > 0 then pcall(probe_identity_link, runtime, S) end pcall(sched_poll, S, runtime) local now = try(S.Application.time_since_launch) local advanced = true if type(now) == "number" and now == now then local previous = runtime.lastTime runtime.lastTime = now if previous == nil then advanced = true elseif now > previous then local delta = now - previous runtime.rawDelta = delta if delta > 0.25 then delta = 0.25 end if delta >= 0.001 then runtime.dt = delta end advanced = true else advanced = false runtime.repeatCalls = (runtime.repeatCalls or 0) + 1 runtime.stuckClock = (runtime.stuckClock or 0) + 1 if runtime.stuckClock >= (options.stuckClockLimit or 600) then if not runtime.stuckClockLogged then runtime.stuckClockLogged = true logger("[physbone][警告] 引擎时钟连续 %d 次没有前进（time_since_launch 不可用？）" .. "⇒ 退回固定 dt=%.4f 继续驱动", runtime.stuckClock, runtime.dt or (1 / 60)) end runtime.stuckClock = 0 advanced = true end end end if not advanced then return end local gap = runtime.rawDelta if gap ~= nil and gap > (options.loadGapSeconds or 0.5) and runtime.sessions ~= nil and #runtime.sessions > 0 then logger("[physbone][LIFECYCLE] 检测到加载空档 %.2f s ⇒ 不查存活，直接整组重挂（%d 个会话）", gap, #runtime.sessions) runtime.sessions = nil runtime.reconcile = nil runtime.reArm = 1 runtime.rearmAt = frame + (options.reArmFrames or 60) end runtime.rawDelta = nil if runtime.sessions ~= nil and #runtime.sessions > 0 then local dropped = pruneSessions(runtime) if dropped > 0 and (tune_values(runtime).dropAllOnDeath or 1) ~= 0 then logger("[physbone][LIFECYCLE] dropAllOnDeath=1：掉了 %d 个会话 ⇒ 整组释放（不留任何句柄），随后重挂", dropped) runtime.sessions = nil runtime.reconcile = nil runtime.reArm = 1 runtime.rearmAt = frame + 1 runtime.scoreAttemptAt = nil runtime.fillPending = nil runtime.probeRejected = nil elseif #runtime.sessions == 0 then local survived = frame - (runtime.attachedFrame or frame) runtime.sessions = nil runtime.reconcile = nil runtime.fillPending = nil if survived >= (options.stableFrames or 600) then runtime.reArm = 1 else runtime.reArm = (runtime.reArm or 0) + 1 end local delay = math.min(options.maxReArmFrames or 600, (options.reArmFrames or 60) * runtime.reArm) runtime.rearmAt = frame + delay logger("[physbone][LIFECYCLE] 场景已变（存活 %d 帧）⇒ 退避 %d 帧后重扫", survived, delay) else if dropped > 0 then logger("[physbone][LIFECYCLE] 掉了 %d 个会话，剩 %d 个继续跑，随后补挂缺的", dropped, #runtime.sessions) runtime.reconcile = frame end local validateFrames = options.validateFrames == nil and 60 or options.validateFrames if validateFrames > 0 and (frame % validateFrames) == 0 and avatarSetChanged(runtime) then runtime.reconcile = frame end end end if runtime.reconcile ~= nil and runtime.sessions ~= nil and #runtime.sessions > 0 then if frame >= runtime.reconcile then local poll = options.reconcilePollFrames or (options.pollFrames or 20) phase(runtime, "tryAttach 前") if tryAttach(runtime) then runtime.reconcile = runtime.fillPending and (frame + poll) or runtime.negativeRetryAt runtime.negativeRetryAt = nil else runtime.reconcile = frame + poll end end end if runtime.sessions == nil then if runtime.rearmAt ~= nil and frame < runtime.rearmAt then note_wait(runtime, "退避等待重扫") return end runtime.waitSince = runtime.waitSince or frame local waited = frame - runtime.waitSince local poll = options.pollFrames or 20 if waited > (options.waitSlowAfter or 200) and not runtime.fillPending then poll = poll * 3 end if (frame % poll) ~= 0 then return end if not tryAttach(runtime) then return end runtime.waitSince = nil else runtime.waitSince = nil end phase(runtime, "refresh_avatar_distances 前") refresh_avatar_distances(S, runtime) phase(runtime, "refresh_avatar_distances 后") phase(runtime, "identity_watch 前") pcall(identity_watch, S, runtime) phase(runtime, "identity_watch 后") -- R15: FP lock removed
 phase(runtime, "scheduler_watch 前") scheduler_watch(S, runtime, runtime.dt) phase(runtime, "scheduler_watch 后") local budget = options.maxChainsPerFrame or 600 local nearMetres = sched_settings(runtime).metres local nearLimit2 = nearMetres * nearMetres local primaryChains, nearChains, farChains = 0, 0, 0 local staleOwners = 0 for index = 1, #runtime.sessions do local session = runtime.sessions[index] local chains = #(session.sessions or {}) if (session.ownerOrder or 99) <= 1 then primaryChains = primaryChains + chains else local ownerDistance = owner_distance_sq(runtime, session) if ownerDistance == math.huge then staleOwners = staleOwners + 1 end if ownerDistance <= nearLimit2 then nearChains = nearChains + chains else farChains = farChains + chains end end end if staleOwners > 0 and runtime.reconcile == nil then runtime.reconcile = frame if not runtime.staleOwnerLogged then runtime.staleOwnerLogged = true logger("[physbone][玩家] %d 个会话的主人已不在名单里 ⇒ 重新归属一次", staleOwners) end end local nearStride, farStride = schedule_budget(primaryChains, nearChains, farChains, budget) local primaryStride = 1 local throttled = (nearStride > 1) or (farStride > 1) local changed = (nearStride ~= runtime.nearStride) or (farStride ~= runtime.farStride) runtime.nearStride, runtime.farStride = nearStride, farStride runtime.primaryStride = primaryStride if throttled and changed then logger("[physbone][预算] 自己 %d 链/帧（不分帧）· %.0f m 内队友 %d 链（每 %d 帧）· 远处 %d 链（每 %d 帧）· 每帧预算 %d", primaryChains, nearMetres, nearChains, nearStride, farChains, farStride, budget) end if primaryChains > budget and runtime.budgetOverLogged ~= true then runtime.budgetOverLogged = true logger("[physbone][预算] 自己身上 %d 链已超过每帧预算 %d：**不分帧**（分帧会让自己的物理闪烁）", primaryChains, budget) end local written, skippedSame, engineCalls, staticChains = 0, 0, 0, 0 local attempted = 0 local dt = runtime.dt or (1 / 60) phase(runtime, "写骨 前（" .. tostring(#runtime.sessions) .. " 个会话）") for index = 1, #runtime.sessions do local session = runtime.sessions[index] session.skippedSame, session.engineCalls = 0, 0 local pending = (session.pendingDt or 0) + dt local order = session.ownerOrder or 99 local due = true if order > 1 then local stride = owner_distance_sq(runtime, session) <= nearLimit2 and nearStride or farStride if stride > 1 and ((frame + index) % stride) ~= 0 then due = false end end if due and runtime.driveHoldUntil ~= nil and frame < runtime.driveHoldUntil then due = false end if due and (tune_values(runtime).writeOff or 0) ~= 0 then if not runtime.writeOffLogged then runtime.writeOffLogged = true logger("[physbone][诊断] writeOff=1 ⇒ 只挂不写（用于分辨崩溃是否由写骨触发）") end due = false end if due and session.unit ~= nil and type(Compat.unit_alive) == "function" then local okAlive, alive = pcall(Compat.unit_alive, S, session.unit) if okAlive and alive == false then due = false end end if not due then session.pendingDt = pending else session.pendingDt = 0 attempted = attempted + 1 local ok, out = pcall(Compat.update, session, pending) if ok then if type(out) == "number" then written = written + out end elseif not session.updateErrorLogged then session.updateErrorLogged = true logger("[physbone][错误] unit=%s 驱动抛错：%s", tostring(session.unitTag or "?"), tostring(out)) end skippedSame = skippedSame + (session.skippedSame or 0) engineCalls = engineCalls + (session.engineCalls or 0) end for _, item in ipairs(session.sessions) do if (item.staticFrames or 0) > 0 then staticChains = staticChains + 1 end end end runtime.driveFrames = (runtime.driveFrames or 0) + 1 runtime.beatFrames = (runtime.beatFrames or 0) + 1 apply_lift(runtime) runtime.callsAccum = (runtime.callsAccum or 0) + engineCalls runtime.staticChains = staticChains runtime.lastChainTotal = primaryChains + nearChains + farChains runtime.lastAttempted = attempted local attemptedAny = attempted > 0 local framePeak, worstName, worstLimit = 0, nil, 0 for _, session in ipairs(runtime.sessions) do for _, item in ipairs(session.sessions) do local rotations = item.lastRotations if rotations ~= nil then for index = 1, #rotations do local angle = rotations[index][4] if angle > framePeak then framePeak = angle local chainBone = item.chain and item.chain[index] worstName = chainBone and chainBone.name or nil local simBone = item.bones and item.bones[index] local gains = simBone and simBone.gains worstLimit = (gains and gains.limit or 0) * 180 / math.pi end end end end end local framePeakDeg = framePeak * 180 / math.pi if framePeakDeg > (runtime.peakAngle or 0) then runtime.peakAngle = framePeakDeg end local tune = tune_values(runtime) local heartbeat = math.floor(tune.heartbeatFrames or options.heartbeatFrames or 600) if heartbeat < 1 then heartbeat = 0 end if heartbeat > 0 and (runtime.beatFrames % heartbeat) == 0 then local chains = 0 for _, session in ipairs(runtime.sessions) do chains = chains + #session.sessions end logger("[physbone] 驱动心跳 unit=%d 链=%d 玩家=%d 分帧=%d/%d 本帧驱动=%d 驱动=%.2f ms dt=%.4f 本帧 写入=%d 跳过=%d 引擎调用=%d 累计/帧=%.0f 静止链=%d 偏离绑定峰值=%.1f°(史上%.1f°) 最离谱=%s(限%.0f°) 同拍重复=%d", #runtime.sessions, chains, #(runtime.avatars or {}), runtime.nearStride or 1, runtime.farStride or 1, attempted, (os.clock() - driveClock) * 1000, runtime.dt or 0, written, skippedSame, engineCalls, runtime.callsAccum / runtime.driveFrames, staticChains, framePeakDeg, runtime.peakAngle or 0, worstName ~= nil and tostring(worstName) or "-", worstLimit, runtime.repeatCalls or 0) end local chainLog = options.debug or (tune.chainLog or 0) ~= 0 local detailEvery = math.floor(options.debugDetailFrames or 240) if detailEvery < 1 then detailEvery = 0 end if chainLog and detailEvery > 0 and (runtime.beatFrames % detailEvery) == 0 then local peak, pieces = 0, {} for _, session in ipairs(runtime.sessions) do local chainPeaks = {} local sessionPeak = 0 for _, item in ipairs(session.sessions) do local rotations = item.lastRotations local itemPeak = 0 if rotations ~= nil then for index = 1, #rotations do local angle = rotations[index][4] * 180 / math.pi if angle > itemPeak then itemPeak = angle end end end if itemPeak > sessionPeak then sessionPeak = itemPeak end chainPeaks[#chainPeaks + 1] = { name = tostring(item.chain and item.chain[1] and item.chain[1].name or "?"), peak = itemPeak, live = rotations ~= nil, } end if sessionPeak > peak then peak = sessionPeak end table.sort(chainPeaks, function(a, b) return a.peak > b.peak end) local top = {} for index = 1, math.min(3, #chainPeaks) do local entry = chainPeaks[index] top[#top + 1] = string.format("%s=%s", entry.name, entry.live and string.format("%.1f°", entry.peak) or "未驱动") end pieces[#pieces + 1] = string.format("%s[%d链 峰%.1f° %s]", tostring(session.unitTag or "?"), #session.sessions, sessionPeak, table.concat(top, " ")) end logger("[physbone][debug] 逐件峰值（全体 %.1f°）%s", peak, table.concat(pieces, " ")) end phase(runtime, "写骨 后") local handled = written + skippedSame if not attemptedAny then elseif handled == 0 then runtime.zeroFrames = (runtime.zeroFrames or 0) + 1 else runtime.zeroFrames = 0 end local tripped = false for _, session in ipairs(runtime.sessions) do for _, item in ipairs(session.sessions) do if item.disabled == true then tripped = true end end end if runtime.zeroFrames >= (options.zeroLimit or 45) or tripped then logger("[physbone][驱动失效] 连续 %d 帧一条骨都没处理（护栏=%s）⇒ 退回等待重挂", runtime.zeroFrames, tostring(tripped)) runtime.sessions = nil runtime.zeroFrames = 0 runtime.reArm = (runtime.reArm or 0) + 1 local delay = math.min(options.maxReArmFrames or 600, (options.reArmFrames or 60) * runtime.reArm) runtime.rearmAt = frame + delay end snapshot_poll(S, runtime, options) phase(runtime, "裙摆 前") skirt_apply(S, runtime) phase(runtime, "裙摆 后") end function M.install(stingray, options) local existing = rawget(_G, INSTALL_KEY) if existing ~= nil then return existing end S = stingray options = options or {} local compat = options.compat if compat == nil then error("physbone runtime: 缺少 physbone_compat 模块（install 的 options.compat）", 2) end Compat = compat local logger, logContext = makeLogger(options) state = { options = options, logger = logger, logContext = logContext, cache = {}, carriers = nil, sessions = nil, avatars = nil, reconcile = nil, nearStride = 1, farStride = 1, frame = 0, dt = options.dt or (1 / 60), reArm = 0, rearmAt = nil, driveFrames = 0, beatFrames = 0, callsAccum = 0, zeroFrames = 0, waitReason = nil, waitRepeat = 0, installed = true, } rawset(_G, INSTALL_KEY, state) local driver = state originalRender = rawget(_G, "render") rawset(_G, "render", function(...) local result if originalRender ~= nil then result = originalRender(...) end if driver.installed then driver.frame = driver.frame + 1 local ok, err = pcall(drive, driver) if not ok and not driver.driveErrorLogged then driver.driveErrorLogged = true driver.logger("[physbone][错误] 驱动失败：%s", tostring(err)) end end return result end) logger("[physbone] 运行时 %s 已安装（%s）启动于 %s", M.VERSION, options.mode == "boot" and "独占 boot" or "外置模块", os.date("%Y-%m-%d %H:%M:%S")) return state end function M.uninstall() local runtime = state if runtime == nil then return false end runtime.installed = false for _, session in ipairs(runtime.sessions or {}) do pcall(Compat.release, session) end runtime.sessions = nil rawset(_G, "render", originalRender) rawset(_G, INSTALL_KEY, nil) state = nil return true end function M.setOptions(patch) if state == nil or type(patch) ~= "table" then return false end for key, value in pairs(patch) do state.options[key] = value end return true end M.install_ = M.install M.tune_values_ = tune_values M.lift_unit_ = lift_unit M.lift_bone_ = lift_bone M.apply_lift_ = apply_lift M.make_logger_ = makeLogger M.snapshot_parse_ = parse_snapshot_request M.snapshot_ids_ = snapshot_ids M.snapshot_json_ = snapshot_json M.snapshot_poll_ = snapshot_poll M.snapshot_dir_ = snapshot_dir M.redistribute_ = redistribute M.scheduler_watch_ = scheduler_watch M.sched_poll_ = sched_poll M.sched_settings_ = sched_settings M.schedule_budget_ = schedule_budget M.key_edge_ = key_edge M.fp_probe_poll_ = fp_probe_poll M.fp_lock_watch_ = fp_lock_watch M.probe_identity_link_ = probe_identity_link return M
end)()
local PhysicsRoutes = (function()
-- Two independent physics pipelines. Accepted skeleton code is not edited or shared with direct math.
local M = { VERSION = "1.0.0", DIRECT = "direct-v1", SKELETON = "skeleton-v1" }
local INSTALL_KEY = "__hd2physbone_routes"

-- Pure routing: no node-count/bind guessing. Missing/invalid legacy metadata stays local.
function M.classify(rig, marker)
	if type(rig) == "table" then
		if type(rig.drivers) == "table" and rig.drivers.version == 3 then return M.SKELETON end
		for _, bone in ipairs(rig.bones or {}) do
			if type(bone.name) == "string" and bone.name:match("^hd2n_%x+_") then return M.SKELETON end
		end
	end
	if marker == M.DIRECT then return M.DIRECT end
	return M.SKELETON
end

local function marker_at(compat, path)
	if type(compat._read_container_bytes) ~= "function" then return nil end
	local bytes = compat._read_container_bytes(path)
	if bytes == nil then return nil end
	local container = compat.parse_container(bytes)
	local record = container and compat.find_record(container, "hd2_physics_route.txt")
	return record and record.data or nil
end

function M.new(localCompat, skeletonRuntime, directCompat, directRuntime)
	local active
	local api = { VERSION = skeletonRuntime.VERSION, DIRECT_VERSION = directRuntime.VERSION,
		ROUTING_VERSION = M.VERSION }
	local function filtered(base, wanted)
		local view = setmetatable({}, { __index = base })
		view.load_rig = function(paths, logger)
			for _, path in ipairs(paths or localCompat.default_search_paths()) do
				local rig = localCompat.load_rig({ path })
				if rig ~= nil and M.classify(rig, marker_at(localCompat, path)) == wanted then
					-- The direct branch uses the exact upstream parser, not the local solver's objects.
					return base.load_rig({ path }, logger)
				end
			end
			return nil
		end
		return view
	end
	local skeletonView = filtered(localCompat, M.SKELETON)
	local directView = filtered(directCompat, M.DIRECT)
	local function options_for(options, compat, direct)
		local clone = {}
		for key, value in pairs(options or {}) do clone[key] = value end
		clone.compat = compat
		if type(clone.carriers) == "table" then
			local owned = {}
			for _, carrier in ipairs(clone.carriers) do
				local marker = carrier.physicsRoute
				if marker == nil and type(carrier.path) == "string" then marker = marker_at(localCompat, carrier.path) end
				local route = M.classify(carrier.rig, marker)
				if route == (direct and M.DIRECT or M.SKELETON) then owned[#owned + 1] = carrier end
			end
			clone.carriers = owned
		end
		if direct then
			-- Never install local attachment/VRD ownership in the direct pipeline.
			clone.attachmentModule, clone.attachmentProfile = nil, nil
		end
		return clone
	end
	function api.install(engine, options)
		local existing = rawget(_G, INSTALL_KEY)
		if existing ~= nil then return existing end
		-- Do not reuse an older unfiltered state and then drive its units a second time.
		if rawget(_G, "__hd2physbone_runtime") ~= nil or rawget(_G, "__hd2physbone_direct_runtime") ~= nil then
			error("Another physics runtime is installed; restart with one matching physics package", 2)
		end
		local skeleton = skeletonRuntime.install(engine, options_for(options, skeletonView, false))
		local ok, direct = pcall(directRuntime.install, engine, options_for(options, directView, true))
		if not ok then
			pcall(directRuntime.uninstall)
			skeletonRuntime.uninstall()
			error(direct, 2)
		end
		active = { skeleton = skeleton, direct = direct, installed = true }
		rawset(_G, INSTALL_KEY, active)
		return active
	end
	function api.uninstall()
		if active == nil then return false end
		-- LIFO: direct wraps skeleton wraps the pre-existing render callback.
		directRuntime.uninstall()
		skeletonRuntime.uninstall()
		active.installed = false
		active = nil
		rawset(_G, INSTALL_KEY, nil)
		return true
	end
	function api.setOptions(patch)
		if active == nil or type(patch) ~= "table" then return false end
		skeletonRuntime.setOptions(options_for(patch, skeletonView, false))
		directRuntime.setOptions(options_for(patch, directView, true))
		return true
	end
	api.install_ = api.install
	return api
end
return M

end)()

-- ==== R17: VRD hot path (post-compat additive overrides) ====
-- Frozen PhysBoneCompat/R10 numerical bodies above stay byte-identical.
-- Only the per-frame driver loop and its pure-Lua helpers are replaced here:
--   * no r8Observe/r8Delta per-frame table allocation;
--   * reusable rule-weight / control / smoothing scratch tables;
--   * input-pose static skip (only when v3 smoothing has converged and the last
--     evaluation did not write), bounded to the 0.9999999 dedup tolerance;
--   * one world_rotation read per node per frame (set_local_* does not refresh
--     world transforms before World.update_unit, so reads are frame-stable);
--   * opt-in eval/skip/write counters in the state file.
-- Contract tests: outputs/r17-chef-vrd-perf-20261123/verify_contracts.py

local function r17_qmul(ax,ay,az,aw,bx,by,bz,bw)
 return aw*bx+ax*bw+ay*bz-az*by,aw*by-ax*bz+ay*bw+az*bx,
  aw*bz+ax*by-ay*bx+az*bw,aw*bw-ax*bx-ay*by-az*bz
end

local function r17_quat_axis_angle(x,y,z,w)
 if w<0 then x,y,z,w=-x,-y,-z,-w end
 local n=math.sqrt(x*x+y*y+z*z)
 if n<1e-10 then return 0,0,1,0 end
 return x/n,y/n,z/n,2*math.atan2(n,w)
end

local function r17_world_quat(S,unit,node)
 local q=S.Unit.world_rotation(unit,node)
 if q==nil then return nil end
 return S.Quaternion.to_elements(q)
end

local function r17_read_quat4(S,unit,node)
 if unit==nil or node==nil then return nil end
 if type(S.Quaternion)~='table' or type(rawget(S.Quaternion,'to_elements'))~='function' then return nil end
 -- pcall target is a shared function: no per-call closure allocation.
 local ok,x,y,z,w=pcall(r17_world_quat,S,unit,node)
 if not ok or type(x)~='number' or type(w)~='number' then return nil end
 local length=math.sqrt(x*x+y*y+z*z+w*w)
 if length<1e-9 then return nil end
 return x/length,y/length,z/length,w/length
end

-- Reused across every driver every frame; quatinterp reads it synchronously.
local R17_WEIGHTS={}
local R17_CONTROL={0,0,0,0}

local function r17_quatinterp(control,procedure)
 local rules=procedure.rules
 local weights,total,reference=R17_WEIGHTS,0,nil
 for i,rule in ipairs(rules)do
  local dot=control[1]*rule.trigger[1]+control[2]*rule.trigger[2]
   +control[3]*rule.trigger[3]+control[4]*rule.trigger[4]
  local weight=math.max(0,1-2*math.acos(math.min(1,math.abs(dot)))*rule.invTolerance)
  weights[i]=weight;total=total+weight
  if weight>0 and reference==nil then reference=rule.rotation end
 end
 if total<1e-8 or reference==nil then return nil end
 local qx,qy,qz,qw=0,0,0,0
 for i,rule in ipairs(rules)do
  local weight=weights[i]/total
  local dot=reference[1]*rule.rotation[1]+reference[2]*rule.rotation[2]
   +reference[3]*rule.rotation[3]+reference[4]*rule.rotation[4]
  local sign=dot<0 and -1 or 1
  qx=qx+weight*sign*rule.rotation[1]
  qy=qy+weight*sign*rule.rotation[2]
  qz=qz+weight*sign*rule.rotation[3]
  qw=qw+weight*sign*rule.rotation[4]
 end
 local length=math.sqrt(qx*qx+qy*qy+qz*qz+qw*qw)
 if length<1e-8 then return nil end
 qx,qy,qz,qw=qx/length,qy/length,qz/length,qw/length
 if procedure.fadeOutside and total<0.1 then
  local t=total/0.1
  t=t*t*(3-2*t)
  if qw<0 then qx,qy,qz,qw=-qx,-qy,-qz,-qw end
  qx,qy,qz,qw=qx*t,qy*t,qz*t,1-t+qw*t
  length=math.sqrt(qx*qx+qy*qy+qz*qz+qw*qw)
  qx,qy,qz,qw=qx/length,qy/length,qz/length,qw/length
 end
 return qx,qy,qz,qw
end

local function r17_write_driver_pose(S,unit,node,qx,qy,qz,qw,base,live)
 if R8Lifecycle.matrixUnits[unit]then
  if live==nil then live=R8Lifecycle:member(unit)and PhysBoneCompat.unit_alive(S,unit) end
  if not live then return false end
  local q=S.Quaternion.from_elements(qx,qy,qz,qw)
  local pose=S.Matrix4x4.from_quaternion_position(q,S.Vector3(base.px,base.py,base.pz))
  S.Unit.set_local_pose(unit,node,pose);return true
 end
 if PhysBoneCompat._fastWrite==true then
  local q=S.Quaternion.from_elements(qx,qy,qz,qw)
  if q==nil then return false end
  S.Unit.set_local_rotation(unit,node,q);return true
 end
 local ax,ay,az,angle=r17_quat_axis_angle(qx,qy,qz,qw)
 local q=S.Quaternion.axis_angle(S.Vector3(ax,ay,az),angle)
 if q==nil then return false end
 local pose=S.Matrix4x4.from_quaternion_position(q,S.Vector3(base.px,base.py,base.pz))
 if pose==nil then return false end
 S.Unit.set_local_pose(unit,node,pose);return true
end

local R17_CONV=0.9999999

local function r17_state(session)
 local st=session.r17
 if st==nil then
  st={gen=0,node={},inQ={},outQ={},conv={},eval=0,skip=0,reads=0,writes=0}
  session.r17=st
 end
 return st
end

local function r17_cached(st,S,unit,node)
 if R15.vrdNodeCache==false then return r17_read_quat4(S,unit,node) end
 local e=st.node[node]
 if e and e.g==st.gen then return e[1],e[2],e[3],e[4] end
 local x,y,z,w=r17_read_quat4(S,unit,node)
 if x==nil then return nil end
 st.reads=st.reads+1
 if e==nil then e={};st.node[node]=e end
 e.g=st.gen;e[1],e[2],e[3],e[4]=x,y,z,w
 return x,y,z,w
end

local function r17_update_drivers(session,dt)
 if session==nil or session.vrdPolicyBlocked==true or session.singleRemoteVrdExcluded==true then return 0 end
 local drivers=session.drivers
 if drivers==nil or #drivers==0 then return 0 end
 local S=session.S
 local unit=session.unit
 local version=(session.rig~=nil and session.rig.drivers~=nil)and session.rig.drivers.version or 1
 local st=r17_state(session)
 st.gen=st.gen+1
 local written=0
 local dedup=version>=3 and 0.9999999 or 0.99999
 local inEps=version>=3 and 0.9999999 or 0.999999999999
 local staticSkip=R15.vrdStaticSkip~=false
 local control=R17_CONTROL
 local live
 if R8Lifecycle.matrixUnits[unit]then live=(R8Lifecycle:member(unit)and PhysBoneCompat.unit_alive(S,unit))or false end
 for index=1,#drivers do
  local row=drivers[index]
  local px,py,pz,pw=r17_cached(st,S,unit,row.parentNode)
  local cx,cy,cz,cw=r17_cached(st,S,unit,row.controlNode)
  local ix,iy,iz,iw
  if px~=nil and cx~=nil then
   ix,iy,iz,iw=r17_qmul(-px,-py,-pz,pw,cx,cy,cz,cw)
   if version>=2 then
    if row.controlQ0==nil then row.controlQ0={ix,iy,iz,iw} end
    local b=version>=3 and row.controlBindQ or row.controlQ0
    ix,iy,iz,iw=r17_qmul(ix,iy,iz,iw,-b[1],-b[2],-b[3],b[4])
   end
  end
  local skip=false
  if staticSkip and ix~=nil and row.lastWritten~=nil then
   local lastIn=st.inQ[row]
   if lastIn~=nil then
    local d=lastIn[1]*ix+lastIn[2]*iy+lastIn[3]*iz+lastIn[4]*iw
    if d<0 then d=-d end
    if d>=inEps and(version<3 or st.conv[row]==true)then skip=true end
   end
  end
  if skip then
   st.skip=st.skip+1;row.r17Skipped=(row.r17Skipped or 0)+1
  else
   st.eval=st.eval+1
   local qx,qy,qz,qw
   if ix~=nil then
    control[1],control[2],control[3],control[4]=ix,iy,iz,iw
    qx,qy,qz,qw=r17_quatinterp(control,row)
   end
   local apply=false
   if qx==nil then
    if version>=3 then qx,qy,qz,qw=0,0,0,1;apply=true
    elseif version<2 then local bind=row.base.bindQ;qx,qy,qz,qw=bind[1],bind[2],bind[3],bind[4];apply=true end
   else apply=true end
   if apply then
    if version>=2 then
     local bind=row.base.bindQ
     qx,qy,qz,qw=r17_qmul(qx,qy,qz,qw,bind[1],bind[2],bind[3],bind[4])
    end
    local norm=math.sqrt(qx*qx+qy*qy+qz*qz+qw*qw)
    local retry=false
    if qx~=qx or norm<0.5 or norm>1.5 then
     session.skippedWrites=(session.skippedWrites or 0)+1
     if session.firstFailReason==nil then session.firstFailReason=string.format('driver %s 输入自检未通过',tostring(row.name)) end
     st.inQ[row]=nil;st.conv[row]=nil;retry=true
    else
     if version>=3 then
      local h=dt or 1/60
      if h~=h or h<=0 then h=1/60 end
      if h>0.25 then h=0.25 end
      local previousQ=row.smoothedQ or row.base.bindQ
      local dot=previousQ[1]*qx+previousQ[2]*qy+previousQ[3]*qz+previousQ[4]*qw
      if dot<0 then qx,qy,qz,qw=-qx,-qy,-qz,-qw;dot=-dot end
      if dot>1 then dot=1 end
      local targetX,targetY,targetZ,targetW=qx,qy,qz,qw
      local halfAngle=math.acos(dot)
      local t=1-math.exp(-24*h)
      if halfAngle>1e-8 then t=math.min(t,(3*math.pi*h)/(2*halfAngle)) end
      local a,b=1-t,t
      if halfAngle>1e-6 then
       local sn=math.sin(halfAngle)
       a=math.sin((1-t)*halfAngle)/sn;b=math.sin(t*halfAngle)/sn
      end
      qx,qy,qz,qw=a*previousQ[1]+b*qx,a*previousQ[2]+b*qy,a*previousQ[3]+b*qz,a*previousQ[4]+b*qw
      local n=math.sqrt(qx*qx+qy*qy+qz*qz+qw*qw)
      qx,qy,qz,qw=qx/n,qy/n,qz/n,qw/n
      local sm=row.smoothedQ
      if sm==nil then sm={qx,qy,qz,qw};row.smoothedQ=sm else sm[1],sm[2],sm[3],sm[4]=qx,qy,qz,qw end
      st.conv[row]=((targetX*qx+targetY*qy+targetZ*qz+targetW*qw)>=R17_CONV)
     else
      st.conv[row]=true
     end
     local previous=row.lastWritten
     local same=false
     if previous~=nil then
      local dot=previous[1]*qx+previous[2]*qy+previous[3]*qz+previous[4]*qw
      if dot<0 then dot=-dot end
      same=dot>dedup
     end
     if not same then
      local okWrite,didWrite=pcall(r17_write_driver_pose,S,unit,row.node,qx,qy,qz,qw,row.base,live)
      if okWrite and didWrite==true then
       written=written+1;st.writes=st.writes+1
       if previous==nil then previous={};row.lastWritten=previous end
       previous[1],previous[2],previous[3],previous[4]=qx,qy,qz,qw
      else
       session.skippedWrites=(session.skippedWrites or 0)+1
       if session.firstFailReason==nil then session.firstFailReason=string.format('driver %s 写入失败 %s',tostring(row.name),tostring(didWrite)) end
       retry=true
      end
     end
     if ix~=nil and not retry then
      local s=st.inQ[row]
      if s==nil then s={0,0,0,0};st.inQ[row]=s end
      s[1],s[2],s[3],s[4]=ix,iy,iz,iw
     else st.inQ[row]=nil end
     local o=st.outQ[row]
     if o==nil then o={0,0,0,0};st.outQ[row]=o end
     o[1],o[2],o[3],o[4]=qx,qy,qz,qw
    end
   else
    st.inQ[row]=nil;st.conv[row]=nil
   end
  end
 end
 if written>0 then session.driverWrites=(session.driverWrites or 0)+written end
 if R15.vrdStatsEnabled==true then
  local f=PhysBoneCompat.frame or 0
  local every=math.max(120,math.floor((R15.vrdStatsSeconds or 10)*60))
  if f-(st.lastFrame or -every)>=every then
   st.lastFrame=f
   r15_state(__hd2_loader,'vrd_stats',string.format(
    'drivers=%d eval=%d skip=%d writes=%d reads=%d cumulative=%d failedWrites=%d epoch=%d kb=%.0f',
    #drivers,st.eval,st.skip,st.writes,st.reads,session.driverWrites or 0,
    session.skippedWrites or 0,session.singleState and session.singleState.physicsEpoch or 0,
    collectgarbage('count')))
  end
 end
 return written
end

PhysBoneCompat.quatinterp=r17_quatinterp
PhysBoneCompat.update_drivers=r17_update_drivers

local PhysBoneRuntime = SkeletonRuntime -- R15 R2 targets only certified single-skeleton rigs; no empty direct scanner.

-- Release only current, living, same-resource/same-layout units before forgetting state.
R15.restoreRuntime=function(runtime,compat,S,originalOnly)
 local restored=0;local w=runtime and runtime.world
 if not w or type(S.Application.worlds)~='function'then return 0 end
 local ok,worlds=pcall(S.Application.worlds);if not ok or type(worlds)~='table'then return 0 end
 local found=false;for _,v in ipairs(worlds)do if v==w then found=true;break end end
 if not found then return 0 end
 local good,units=pcall(S.World.units,w);if not good or type(units)~='table'then return 0 end
 local live={};for _,u in ipairs(units)do live[u]=true end
 for _,s in ipairs(runtime.sessions or{})do if live[s.unit]then
  local a,isAlive=pcall(S.Unit.alive,s.unit)
  if a and isAlive==true then
   local r,rid=pcall(function()return S.IdString64.to_hex(S.Unit.resource_name(s.unit)):lower()end)
   local spec=r and R7Layouts[rid]
   local n,count=pcall(S.Unit.num_scene_graph_items,s.unit)
    local original=s.originalResource and r and rid==s.originalResource and n and count==s.nodeCount
    local registered=not originalOnly and spec and n and count==spec.count and s.r5Resource==rid
     and s.rigSource=='embedded:'..spec.profile
    if original or registered then
    local released,v=pcall(compat.release,s);if released then restored=restored+(tonumber(v)or 0)end
   end
  end
 end end
 return restored
end
local function r15_idle_runtime(runtime,compat,engine)
 if not runtime then return end
 local n=R15.restoreRuntime(runtime,compat,engine)
 runtime.activeDispatch=nil;runtime.sessions=nil;runtime.avatars=nil;runtime.avatar=nil;runtime.avatarTag=nil
 runtime.liveUnits=nil;runtime.world=nil;runtime.physicsOwnerChecked=nil;runtime.cache={}
 runtime.fillCursor=0;runtime.fillPending=nil;runtime.reconcile=nil;runtime.reArm=0;runtime.rearmAt=nil
 runtime.singleState=nil;runtime.singleLiveIndex=nil;runtime.singleLiveWanted=nil;runtime.lastTime=nil
 runtime.lastChainTotal=0;runtime.zeroFrames=0
 if type(compat.clear_attach_cache)=='function'then compat.clear_attach_cache()end
 return n
end
-- The original route has springs only. Restore and detach it when physical
-- goes off even if certified VRD is still running. Re-enable by fresh attach.
local function r27_pause_originals(runtime,engine)
 if not runtime or not runtime.sessions then return end
 local kept={}
 for _,s in ipairs(runtime.sessions)do if not s.originalResource then kept[#kept+1]=s end end
 if #kept==#runtime.sessions then return end
 local n=R15.restoreRuntime(runtime,PhysBoneCompat,engine,true)
 runtime.sessions=#kept>0 and kept or nil
 runtime.activeDispatch=nil
 runtime.rearmAt=nil
 r15_state(__hd2_loader,'original_idle','restored='..n)
end
local function r15_physics_render(render,engine)
 return function(...)
  r15_flush();r15_control_poll(__hd2_loader);r15_toggle(engine)
  if not R15.physical and not R15.vrd then
   if not R15.physicsIdle then
    local n=(r15_idle_runtime(rawget(_G,'__hd2physbone_runtime'),PhysBoneCompat,engine)or 0)
     +(r15_idle_runtime(rawget(_G,'__hd2physbone_direct_runtime'),DirectCompat,engine)or 0)
    R15.physicsIdle=true;r15_state(__hd2_loader,'physical_idle','restored='..n..' scanning=0 solver=0')
   end
   return
  end
  if R15.physicsIdle then R15.physicsIdle=false;r15_state(__hd2_loader,'physical_resume','fresh bind required')end
  local runtime=rawget(_G,'__hd2physbone_runtime')
  if not R15.physical and not R15.originalsPaused then
   r27_pause_originals(runtime,engine)
   R15.originalsPaused=true
  elseif R15.physical and R15.originalsPaused then
   R15.originalsPaused=nil
   if runtime then runtime.reconcile=runtime.frame+1;runtime.fillCursor=0 end
  end
  if type(render)=='function'then return render(...)end
 end
end

-- ==== 自动安装 ====
-- 游戏自身的 VM 里 `stingray` 一定存在；外部加载器环境下同样如此。
local ok, err = pcall(function()
	local engine = rawget(_G, 'stingray')
	if engine == nil then return end
	local options = { compat = PhysBoneCompat, mode = 'external', snapshot=false }
	if type(__hd2_loader) == 'table' and type(__hd2_loader.log_directory) == 'string' and __hd2_loader.log_directory ~= '' then
		options.logPath = __hd2_loader.log_directory .. '/hd2physbone_compact.log'
	end
	PhysBoneRuntime.install(engine, options)
	if __hd2_chef then
		PhysBoneRuntime.version = PhysBoneRuntime.VERSION
		local gated=r15_physics_render(rawget(_G, 'render'),engine);rawset(_G,'render',gated);PhysBoneRuntime.render=gated
		PhysBoneRuntime.shutdown = PhysBoneRuntime.uninstall
		PhysBoneRuntime.on_stop = PhysBoneRuntime.uninstall
	end
end)
if not ok then
	local real = rawget(_G, 'print')
	if type(real) == 'function' then real('[physbone] 安装失败: ' .. tostring(err)) end
end

return PhysBoneRuntime
