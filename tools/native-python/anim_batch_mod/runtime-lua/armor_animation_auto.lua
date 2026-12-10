-- TEST ONLY. Per-instance state-machine routing; no model animation API or pose writes.
local M={VERSION='1.2.0-test.armor-animation-preview-r5'}
local function finite(v)return type(v)=='number'and v==v and math.abs(v)<1e12 end
local function pack(...)return {n=select('#',...),...}end
local unpack=unpack or table.unpack
function M.new(S,cfg,logger,context)
 local U,A=S.Unit or {},S.Application or {};context=context or {}
 local self={enabled=true,items={},active={},attempts={},writeFaults={},sequence=0,nonce=nil,lastScan=nil,lastSample=nil}
 local function emit(row,critical)
  row.version=M.VERSION;row.schema='hd2-armor-animation-route-v1';row.poseWrites=0
  row.captureNonce=self.nonce;row.time=self.now;return logger(row,critical==true)
 end
 local function scene(now)
  if type(context.world)~='function'or type(A.main_world)~='function'or type(S.World.num_levels)~='function'then return nil,'scene_api_missing'end
  local ok,w=pcall(context.world);if not ok or not w then return nil,'loader_world_unstable'end
  local good,main=pcall(A.main_world);if not good or main~=w then return nil,'not_loader_main_world'end
  local levels,n=pcall(S.World.num_levels,w)
  if not levels or not finite(n)or n%1~=0 or n<1 then return nil,'loading_or_title'end
  local inMission=false
  if type(context.inMission)=='function'then local found,v=pcall(context.inMission);inMission=found and v==true end
  local kind=inMission and'mission'or(n<=2 and'ship'or nil)
  if not kind then return nil,'unclassified_scene'end
  if self.sceneWorld~=w or self.sceneKind~=kind then
   self.sceneWorld=w;self.sceneKind=kind;self.sceneSince=now;self.sceneRevision=(self.sceneRevision or 0)+1
   self.lastScan=nil;self.ready={}
   emit({event='scene_changed',scene=kind,levels=n,sceneRevision=self.sceneRevision},true)
  end
  if now-self.sceneSince<cfg.sceneStableSeconds then return nil,'scene_warmup'end
  return w,kind
 end
 local function safeScene(item)
  return self.currentWorld~=nil and self.allowedWorlds and self.allowedWorlds[item.world]~=nil and(self.sceneKind=='ship'or self.sceneKind=='mission')
 end
 local function alive(u)local ok,v=pcall(U.alive,u);return ok and v==true end
 local function resource(u)
  local ok,v=pcall(function()return S.IdString64.to_hex(U.resource_name(u))end)
  if ok and type(v)=='string'and #v==16 then return v:lower()end
 end
 local function valid(item)
  if self.items[item.unit]~=item or not self.allowedWorlds or not self.allowedWorlds[item.world] then return false end
  if not alive(item.unit)or resource(item.unit)~=item.resource then return false end
  local ok,n=pcall(U.num_scene_graph_items,item.unit);return ok and n==item.spec.count
 end
 local function native(item)
  if item.spec.kind~='native_avatar'or not valid(item)then return false end
  if type(U.has_animation_state_machine)~='function'then return false end
  local ok,v=pcall(U.has_animation_state_machine,item.unit);return ok and v==true
 end
 local function visible(u)
  if not(U.num_meshes and U.mesh and S.Mesh and S.Mesh.visibility)then return false end
  local ok,v=pcall(function()
   local n=U.num_meshes(u);if not finite(n)or n<1 or n>128 then return false end
   for i=1,n do if S.Mesh.visibility(U.mesh(u,i))==true then return true end end
   return false
  end);return ok and v==true
 end
 local function pose(item)
  assert(safeScene(item)and self.phase=='render','verified_main_scene_render_required')
  assert(valid(item),'unit_identity_changed')
  if item.spec.kind=='native_avatar'then assert(native(item),'native_animator_not_confirmed')
  else assert(visible(item.unit),'model_visibility_unconfirmed')end
  if not item.poseStarted then emit({event='pose_read_begin',instance=item.id,resource=item.resource,scene=self.sceneKind,mainWorldVerified=true,namedOnly=true},true);item.poseStarted=true end
  local out={}
  for _,n in ipairs(item.spec.nodes)do
   assert(valid(item),'identity_changed_during_pose_read')
   local has,ref=false,n.name
   if type(U.has_node)=='function'then local ok,v=pcall(U.has_node,item.unit,n.name);has=ok and v==true end
   if not has and type(A.string_to_id32)=='function'then
    local made,h=pcall(A.string_to_id32,n.name)
    if made and h~=nil then local ok,v=pcall(U.has_node,item.unit,h);has=ok and v==true;ref=h end
   end
   assert(has,'node_missing:'..n.name)
   local ok,index=pcall(U.node,item.unit,ref)
   assert(ok and finite(index)and index%1==0 and index>=1 and index<=item.spec.count,'invalid_lua_node_index:'..n.name)
   assert(index==n.index,'node_identity_changed:'..n.name..' expected='..tostring(n.index)..' actual='..tostring(index))
   local values={S.Matrix4x4.to_elements(U.world_pose(item.unit,n.index))}
   assert(#values==12,'matrix_layout:'..tostring(#values))
   for _,v in ipairs(values)do assert(finite(v),'matrix_nonfinite')end
   out[#out+1]=values -- Copy temporary matrix before the next engine call.
  end
  if not item.poseReady then item.poseReady=true;emit({event='pose_ready',instance=item.id,resource=item.resource,nodes=item.spec.nodes,luaIndexBase=1},true)end
  return out
 end
 local function safePose(item)
  local ok,value=pcall(pose,item)
  if ok then item.poseError=nil;return value end
  local errorText=tostring(value):sub(1,300)
  if item.poseError~=errorText then item.poseError=errorText;emit({event='pose_read_error',instance=item.id,resource=item.resource,kind=item.spec.kind,role=item.spec.role,error=errorText,animationWrites=0},true)end
  return nil
 end
 local function agreement(a,b)
  if #a~=#b then return false end
  local position,basis=0,0
  for i=1,#a do for k=1,12 do
   local d=math.abs(a[i][k]-b[i][k])
   if k>=10 then position=math.max(position,d)else basis=math.max(basis,d)end
  end end
  return position<=cfg.positionTolerance and basis<=cfg.basisTolerance,position,basis
 end
 local function snapshot(item)
  assert(native(item),'snapshot_non_native')
  local row={variables={},states=nil}
  if type(U.animation_get_state)=='function'and type(U.animation_set_state)=='function'then
   local ok,v=pcall(function()return pack(U.animation_get_state(item.unit))end)
   if ok and v.n>0 and v.n<=cfg.layerCount then
    local good=true;for i=1,v.n do if v[i]~=nil and(not finite(v[i])or v[i]%1~=0)then good=false end end
    if good then row.states=v end
   end
  end
  for _,name in ipairs(cfg.variableNames)do
   if U.animation_has_variable and U.animation_find_variable and U.animation_get_variable and U.animation_set_variable then
    local ok,has=pcall(U.animation_has_variable,item.unit,name)
    if ok and has==true then
     local good,index=pcall(U.animation_find_variable,item.unit,name)
     if good and finite(index)and index%1==0 and index>=0 and index<4096 then
      local got,value=pcall(U.animation_get_variable,item.unit,index)
      if got and finite(value)then row.variables[#row.variables+1]={name=name,value=value}end
     end
    end
   end
  end
  return row
 end
 local function machineObserved(item,expected)
  if type(U.animation_state_machine)~='function'then return false,'getter_missing'end
  local ok,v=pcall(U.animation_state_machine,item.unit)
  if not ok then return false,'getter_error'end
  if type(v)=='string'then return v==expected,'string_result',v end
  local good,h=pcall(S.IdString64.to_hex,v)
  return good and type(h)=='string'and h:lower()==cfg.machineIds[expected],'resource_id_result',good and h or nil
 end
 local function change(item,path,reason)
  if not safeScene(item)or self.phase~='render'or not native(item)then return false,'guard_failed'end
  if type(U.set_animation_state_machine)~='function'then return false,'setter_missing'end
  local ok,saved=pcall(snapshot,item);if not ok then return false,'snapshot_failed'end
  emit({event='route_write_begin',instance=item.id,resource=item.resource,targetMachine=path,reason=reason,
   ownership='unique_same_world_three_node_geometric_match_not_player_api',torsoResource=item.matchedTorso,profile=item.targetProfile,scene=item.sceneKind or self.sceneKind,animationWrite=true},true)
  local written,err=pcall(U.set_animation_state_machine,item.unit,path)
  if not written then self.writeFaults[item.unit]=true;emit({event='route_write_error',instance=item.id,error=tostring(err):sub(1,240),requiresRestart=true},true);return false,'setter_error'end
  if not native(item)then self.writeFaults[item.unit]=true;emit({event='route_animator_lost',instance=item.id,requiresRestart=true},true);return true,'animator_lost'end
  local stateRestored=false
  if saved.states then stateRestored=pcall(U.animation_set_state,item.unit,unpack(saved.states,1,saved.states.n))end
  local variablesRestored=0
  for _,v in ipairs(saved.variables)do
   -- Refresh the index AFTER every FSM recreation. Never reuse old indexes.
   local good,index=pcall(U.animation_find_variable,item.unit,v.name)
   if good and finite(index)and index%1==0 and index>=0 and index<4096 and pcall(U.animation_set_variable,item.unit,index,v.value)then variablesRestored=variablesRestored+1 end
  end
  local confirmed,proof=machineObserved(item,path)
  emit({event=reason~='restore'and'route_selected'or'route_restored',instance=item.id,targetMachine=path,
   profile=item.targetProfile,scene=item.sceneKind or self.sceneKind,setterReturned=true,machineResourceVerified=confirmed,machineVerification=proof,stateTupleRestored=stateRestored,
   variablesCaptured=#saved.variables,variablesRestored=variablesRestored,variableSnapshotComplete=false,
   playheadRestored=false,constraintTargetsRestored=false,currentClipIdAvailable=false,
   seamlessSwitchProven=false,animationWrite=true},true)
  if item.world==self.currentWorld and type(context.routeChanged)=='function'then
   local notified,why=pcall(context.routeChanged,item.resource,item.matchedTorso,path,self.now)
   emit({event='physics_epoch',notified=notified,error=not notified and tostring(why)or nil,physicsWrites=0},true)
  end
  return true
 end
 local function scan(now)
  self.lastScan=now;local worlds={self.currentWorld};if not self.currentWorld then return end
  self.allowedWorlds={[self.currentWorld]=self.sceneKind}
  if cfg.previewEnabled and self.sceneKind=='ship'and type(A.worlds)=='function'then
   local ok,all=pcall(A.worlds)
   if ok and type(all)=='table'then for _,w in ipairs(all)do
    if w~=self.currentWorld and#worlds<(cfg.maxWorlds or 8)then
     local good,n=pcall(S.World.num_levels,w)
     if good and finite(n)and n>=0 and n<=2 then worlds[#worlds+1]=w;self.allowedWorlds[w]='preview_candidate'end
    end
   end end
  end
  local seen,natives,models={},{},{};local inventory={};local inventoryDue=not self.lastInventory or now-self.lastInventory>=5
  for _,world in ipairs(worlds)do
   local ok,units=pcall(S.World.units,world)
   if ok and type(units)=='table'then for _,u in ipairs(units)do
    if alive(u)then
     local rid=resource(u);local spec=rid and cfg.layouts[rid]
     if cfg.previewEnabled and inventoryDue and#inventory<48 then
      local ok,n=pcall(U.num_scene_graph_items,u)
      if ok and finite(n)and n>=90 and n<=256 then inventory[#inventory+1]={resource=rid,nodes=n,worldRole=self.allowedWorlds[world],registered=spec~=nil,animatorRead=false,poseRead=false}end
     end
     if spec then
      local counted,n=pcall(U.num_scene_graph_items,u)
      if counted and n==spec.count then
       local item=self.items[u]
       if not item or item.resource~=rid or item.world~=world then
        self.sequence=self.sequence+1;item={unit=u,resource=rid,spec=spec,world=world,id=self.sequence,firstSeen=now,sceneKind=self.allowedWorlds[world]};self.items[u]=item
       end
       seen[u]=true
       if spec.kind=='native_avatar'and#natives<cfg.maxActors then natives[#natives+1]=item
       elseif spec.kind~='native_avatar'and#models<cfg.maxModels and visible(u)then models[#models+1]=item end
      end
     end
    end
   end end
  end
  for u in pairs(self.items)do if not seen[u]then self.items[u]=nil;self.active[u]=nil;self.attempts[u]=nil;self.writeFaults[u]=nil end end
  self.natives=natives;self.models=models
  if cfg.previewEnabled and inventoryDue then self.lastInventory=now;emit({event='preview_inventory',candidates=inventory,worldCount=#worlds,unknownAnimationWrites=0},true)end
 end
 function self:tick(phase,now)
  if not finite(now)then return end;self.now=now;self.phase=phase
  
  if not self.enabled and not next(self.active)then return end
  if phase~='render'then return end
  local world,why=scene(now);self.currentWorld=world
  if not world then return end
  if type(U.set_animation_state_machine)~='function'then
   if self.blockReason~='setter_missing'then self.blockReason='setter_missing';emit({event='blocked',reason='setter_missing',animationWrites=0},true)end;return
  end
  if self.lastMatch and now>=self.lastMatch and now-self.lastMatch<(cfg.matchSeconds or .25)then return end
  self.lastMatch=now
  if not self.lastScan or now<self.lastScan or now-self.lastScan>=cfg.scanSeconds then scan(now)end
  local poses,selected,blocked={},{},{};local verifiedAnimators=0
  for _,item in ipairs(self.natives or {})do
   if now-item.firstSeen>=cfg.warmupSeconds and native(item)then
    verifiedAnimators=verifiedAnimators+1
    local v=safePose(item);if v then poses[item]=v end
   end
  end
  if not next(poses)then
   local reason=verifiedAnimators>0 and'native_pose_validation_failed'or'no_verified_native_avatar'
   if self.blockReason~=reason then self.blockReason=reason;emit({event='blocked',reason=reason,verifiedAnimators=verifiedAnimators,animationWrites=0,modelPoseReads=0},true)end
   return
  end
  local pairingDiagnostics={}
  for _,model in ipairs(self.models or {})do
   if now-model.firstSeen>=cfg.warmupSeconds and valid(model)then
    local v=safePose(model);local ok=v~=nil;local matches={};local diag={instance=model.id,resource=model.resource,role=model.spec.role,profile=model.spec.profile,poseAvailable=ok}
    if ok then for actor,p in pairs(poses)do if actor.world==model.world then
     local matched,position,basis=agreement(p,v)
     if matched then matches[#matches+1]=actor end
     if finite(position)and finite(basis)and(not diag.score or position+basis<diag.score)then
      diag.score=position+basis;diag.closestActor=actor.id;diag.maxPositionDelta=position;diag.maxBasisDelta=basis
     end
    end end end
    diag.matchCount=#matches;diag.score=nil;pairingDiagnostics[#pairingDiagnostics+1]=diag
    if #matches==1 then
     local actor=matches[1];selected[actor]=selected[actor]or{}
     local key=model.spec.profile;selected[actor][key]=selected[actor][key]or{};selected[actor][key][model.spec.role]=model.resource
    elseif #matches>1 then for _,actor in ipairs(matches)do blocked[actor]=true end end
   end
  end
  local eligible=0
  for actor,groups in pairs(selected)do
   local count,profile,parts=0,nil,nil
   for id,v in pairs(groups)do if v.Torso then count=count+1;profile=id;parts=v end end
   local available=profile and type(context.profileReady)=='function'and context.profileReady(profile)==true
   if not blocked[actor]and count==1 and available then
    eligible=eligible+1;actor.matchedTorso=parts.Torso;actor.targetProfile=profile
    local pending=self.ready[actor.unit]
    if not pending or pending.profile~=profile then pending={profile=profile,since=now};self.ready[actor.unit]=pending end
    local active=self.active[actor.unit]
    local changed=not active or active.item~=actor or active.profile~=profile or active.sceneRevision~=self.sceneRevision
    if changed and not self.writeFaults[actor.unit]and now-pending.since>=cfg.stableSeconds then
     local path=cfg.profiles[profile].machine
     local done,why=change(actor,path,'select')
     if done then self.active[actor.unit]={item=actor,profile=profile,path=path,lastSeen=now,sceneRevision=self.sceneRevision}
     else emit({event='route_rejected',instance=actor.id,profile=profile,reason=why,animationWrites=0},true)end
    elseif active and active.profile==profile then active.lastSeen=now end
   else
    self.ready[actor.unit]=nil
    -- An old and new model may overlap while the wardrobe rebuilds. Preserve
    -- the old route until exactly one torso profile has stayed unique.
    if self.active[actor.unit]and count>1 then self.active[actor.unit].lastSeen=now end
   end
  end
  for actor in pairs(poses)do if not selected[actor]then self.ready[actor.unit]=nil end end
  for u,record in pairs(self.active)do
   if now-record.lastSeen>=cfg.detachSeconds then
    local done,why=change(record.item,cfg.originalMachine,'restore')
    if done or why~='guard_failed'then self.active[u]=nil end
   end
  end
  if not self.lastSample or now-self.lastSample>=cfg.sampleSeconds then
   self.lastSample=now;local rows={}
   for u,record in pairs(self.active)do
    local item=record.item;local row={instance=item.id,available=false,layers={}}
    if native(item)then
     local verified,proof,observed=machineObserved(item,record.path)
     row.machineResourceVerified=verified;row.machineVerification=proof;row.observedMachine=observed
    end
    if native(item)and type(U.animation_get_state)=='function'and type(U.animation_layer_info)=='function'then
     local ok,states=pcall(function()return pack(U.animation_get_state(item.unit))end)
     if ok then for i=1,3 do if finite(states[i])then
      local good,t,length=pcall(U.animation_layer_info,item.unit,i)
      if good and finite(t)and finite(length)and length>0 then row.layers[#row.layers+1]={layer=i,time=t,length=length,normalized=t/length};row.available=true end
     end end end
    end;rows[#rows+1]=row
   end
   emit({event='sample',eligibleActors=eligible,actors=rows,pairing=pairingDiagnostics,scene=self.sceneKind,autoEnabled=true,ownershipProven=false,currentClipIdAvailable=false},false)
  end
 end
 function self:shutdown()
  local n=0;for _ in pairs(self.active)do n=n+1 end
  emit({event='shutdown',unrestoredInstances=n,requiresRestart=n>0},true);self.enabled=false
 end
 emit({event='loaded',autoEnabled=true,manualStartRequired=false,shipEnabled=true,profiles=cfg.profileSummary,
  capabilities={setter=type(U.set_animation_state_machine)=='function',stateRead=type(U.animation_get_state)=='function',
   stateRestore=type(U.animation_set_state)=='function',machineGetter=type(U.animation_state_machine)=='function'},
  luaNodeIndexBase=1,activationPolicy='automatic_unique_torso_profile',nativeWritesOnly=true,externalAnimatorCalls=false,shipNodeReads='verified_loader_main_world_only',gameTested=false},true)
 return self
end
return M
