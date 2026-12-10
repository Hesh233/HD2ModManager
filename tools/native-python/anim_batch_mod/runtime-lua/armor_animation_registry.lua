-- Data-only registrations, never loadstring/dofile downloaded profile text.
local Registry={}
function Registry.decode(s)
 local i=1;local function ws()local _,b=s:find('^%s*',i);i=(b or i-1)+1 end
 local value
 local function stringValue()
  assert(s:sub(i,i)=='"','json_string');i=i+1;local out={}
  while i<=#s do
   local c=s:sub(i,i);i=i+1
   if c=='"'then return table.concat(out)end
   if c=='\\'then
    c=s:sub(i,i);i=i+1;local escapes={['"']='"',['\\']='\\',['/']='/',b='\b',f='\f',n='\n',r='\r',t='\t'}
    if c=='u'then local hex=s:sub(i,i+3);assert(hex:match('^%x%x%x%x$'),'unicode');local n=tonumber(hex,16);assert(n<128,'profile_ascii_only');c=string.char(n);i=i+4
    else c=assert(escapes[c],'json_escape')end
   else assert(c:byte()>=32,'json_control')end
   out[#out+1]=c
  end;error('json_unclosed')
 end
 function value(depth)
  assert(depth<24,'json_depth');ws();local c=s:sub(i,i)
  if c=='"'then return stringValue()end
  if c=='{'or c=='['then
   local array=c=='[';local close=array and']'or'}';i=i+1;ws();local t={};local seen={};local n=0
   if s:sub(i,i)==close then i=i+1;return t end
   while true do
    ws();local k;if array then n=n+1;k=n else k=stringValue();assert(not seen[k],'json_duplicate');seen[k]=true;ws();assert(s:sub(i,i)==':','json_colon');i=i+1 end
    t[k]=value(depth+1);ws();c=s:sub(i,i);i=i+1
    if c==close then return t end;assert(c==',','json_separator')
   end
  end
  for word,v in pairs({['true']=true,['false']=false})do if s:sub(i,i+#word-1)==word then i=i+#word;return v end end
  local x=s:match('^-?%d+%.?%d*[eE]?[+-]?%d*',i);assert(x,'json_value');i=i+#x;return assert(tonumber(x),'json_number')
 end
 local result=value(0);ws();assert(i>#s,'json_trailing');return result
end
function Registry.discover(cfg,logger,opener)
 opener=opener or io.open;local chosen={};local magic='--[=[HD2-Route-Profile-v1\n';local count=0
 local function u32(s,i)local a,b,c,d=string.byte(s,i,i+3);assert(d,'short_toc');return a+b*256+c*65536+d*16777216 end
 local function offset(s,i)local lo,hi=u32(s,i),u32(s,i+4);assert(hi<=1,'profile_offset');return lo+hi*4294967296 end
 local luaType='\226\23\209\44\250\141\78\161'
 for n=0,4095 do
  local f=opener('data/9ba626afa44a3aa3.patch_'..n,'rb')
  if f then
   local ok,err=pcall(function()
    local h=f:read(72);assert(h and#h==72 and u32(h,1)==0xf0000011,'profile_toc');local nt,total=u32(h,5),u32(h,9);assert(nt<4096 and total<100000,'profile_limits')
    local t=f:read(nt*32+total*80);assert(t and#t==nt*32+total*80,'profile_table')
    for j=0,total-1 do
     local at=nt*32+j*80+1
     if t:sub(at+8,at+15)==luaType then
      local size=u32(t,at+56)
      if size>8+#magic and size<=262144 then
       f:seek('set',offset(t,at+16)+8);local start=f:read(#magic)
       if start==magic then
        local tail=assert(f:read(size-8-#magic),'profile_read');local text=tail:match('^(.-)\n%]=%]\nreturn {}$');assert(text,'profile_delimiter')
        local key=t:sub(at,at+7);if not chosen[key]then count=count+1;assert(count<=32,'profile_count')end;chosen[key]={index=n,cfg=Registry.decode(text)}
       end
      end
     end
    end
   end);f:close();if not ok then error('Profile registration rejected: '..tostring(err))end
  end
 end
 local keys={};for k in pairs(chosen)do keys[#keys+1]=k end;table.sort(keys)
 for _,k in ipairs(keys)do
  local p=chosen[k].cfg;assert(p.originalMachine==cfg.originalMachine and p.layerCount==cfg.layerCount,'profile_machine_contract')
  for rid,spec in pairs(p.layouts)do
   assert(type(rid)=='string'and#rid==16 and rid:match('^%x+$'),'layout_resource_id')
   assert(type(spec.count)=='number'and spec.count>=90 and spec.count<=256 and spec.count%1==0,'layout_count')
   assert(type(spec.nodes)=='table'and#spec.nodes==3,'layout_nodes')
   for i,name in ipairs({'root','boss','hips'})do
    local node=spec.nodes[i];assert(node.name==name and type(node.index)=='number'and node.index>=1 and node.index<=spec.count and node.index%1==0,'layout_node_identity')
   end
   local old=cfg.layouts[rid]
   -- Registrations cannot grant native Animator access to an arbitrary Unit.
   if spec.kind=='native_avatar'then assert(old and old.kind=='native_avatar','unregistered_native_animator')
   else assert(spec.kind=='independent_model'and p.profiles[spec.profile],'model_profile_reference')end
   if old then
    assert(old.count==spec.count and old.profile==spec.profile,'profile_alias_conflict')
    for i,node in ipairs(old.nodes)do assert(node.name==spec.nodes[i].name and node.index==spec.nodes[i].index,'profile_node_conflict')end
   else cfg.layouts[rid]=spec end
  end
  for id,spec in pairs(p.profiles)do assert(not cfg.profiles[id],'profile_duplicate');cfg.profiles[id]=spec end
  for path,id in pairs(p.machineIds)do assert(not cfg.machineIds[path]or cfg.machineIds[path]==id,'machine_id_conflict');cfg.machineIds[path]=id end
  for _,spec in ipairs(p.profileSummary)do cfg.profileSummary[#cfg.profileSummary+1]=spec end
 end
 logger({event='profile_registry',registrations=count,dataOnly=true,gameWrites=false},true)
end
