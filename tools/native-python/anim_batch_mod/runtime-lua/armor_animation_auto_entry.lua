-- HD2-Addon: mods/hd2modmanager/armor_animation_route_test_r1
-- Automatic per-instance routing in verified ship/mission main worlds. No PS1 START.
local loader=...
assert(type(loader)=='table'and loader.loader=='Chef Shared Loader','Chef Shared Loader required')
if __hd2_armor_animation_auto_r5 then return {version='1.2.0-test.armor-animation-preview-r5',duplicate=true}end
local Router=(function()
-- INSERT AUTO ROUTER
end)()
local Gate=(function()
-- INSERT ASSET GATE
end)()
local cfg=(function()
-- INSERT AUTO PROFILE
end)()
local function quote(v)
 return '"'..tostring(v):gsub('[%z\1-\31\\"]',function(c)
  if c=='"'then return '\\"'elseif c=='\\'then return '\\\\'end
  return string.format('\\u%04x',string.byte(c))end)..'"'
end
local function json(v)
 local t=type(v)
 if t=='nil'then return'null'elseif t=='boolean'then return v and'true'or'false'
 elseif t=='number'then return v==v and math.abs(v)<1e12 and tostring(v)or'null'
 elseif t=='string'then return quote(v)elseif t=='table'then
  local out={}
  if #v>0 then for i=1,#v do out[#out+1]=json(v[i])end;return'['..table.concat(out,',')..']'end
  local keys={};for k in pairs(v)do keys[#keys+1]=k end;table.sort(keys)
  for _,k in ipairs(keys)do out[#out+1]=quote(k)..':'..json(v[k])end;return'{'..table.concat(out,',')..'}'
 end;return'null'
end
local directory=assert(loader.log_directory,'Chef log directory missing')
local stem=directory..'/hd2_armor_animation_auto_R5_'..os.date('%Y%m%d_%H%M%S')
local part=1
local handle=assert(io.open(stem..'.part01.log','a'))
if type(handle.setvbuf)=='function'then pcall(handle.setvbuf,handle,'full',65536)end
local closed,bytes,lastFlush,failed=false,0,0,false
local function now()
 local ok,t=pcall(stingray.Application.time_since_launch)
 if ok and type(t)=='number'and t==t then return t end
end
local function emit(row,critical)
 if closed then return false end
 row.schema='hd2-armor-animation-auto-v1';row.version=Router.VERSION;row.time=row.time or now()
 local text=json(row)..'\n'
 if #text>49152 then return false end
 if bytes+#text>8388608 then
  handle:flush();handle:close();part=part+1;bytes=0
  handle=assert(io.open(stem..string.format('.part%02d.log',part),'a'),'Cannot rotate automatic route log')
  if type(handle.setvbuf)=='function'then pcall(handle.setvbuf,handle,'full',65536)end
 end
 handle:write(text);bytes=bytes+#text
 if critical then handle:flush();lastFlush=now()or 0 end
 return true
end
local gate=Gate.new(cfg,emit)
local function routeChanged(native,torso,path,t)
 local f=assert(io.open(directory..'/armor_animation_route_epoch_r5.txt','w'))
 f:write(string.format('HD2ROUTE5 %.6f %s %s\n',t or 0,native,torso or '-'));f:flush();f:close()
end
local runtime=Router.new(stingray,cfg,emit,{world=loader.world,inMission=loader.in_mission,routeChanged=routeChanged,profileReady=function(id)return gate.ready[id]==true end})
local function step(phase)
 if closed or failed then return end;local t=now();if not t then return end
 local ok,err=pcall(function()gate:refresh(t);runtime:tick(phase,t)end)
 if not ok then
  failed=true;emit({event='callback_error',error=tostring(err):sub(1,300),requiresRestart=true},true)
  -- Never retry a native failure automatically and never write a guessed fallback.
 end
 if t-lastFlush>=5 then handle:flush();lastFlush=t end
end
local function close()
 if closed then return end;runtime:shutdown();handle:flush();handle:close();closed=true
 if __hd2_armor_animation_auto_r5==runtime then __hd2_armor_animation_auto_r5=nil end
end
__hd2_armor_animation_auto_r5=runtime
return{version=Router.VERSION,update=function()step('update')end,render=function()step('render')end,shutdown=close,on_stop=close}
