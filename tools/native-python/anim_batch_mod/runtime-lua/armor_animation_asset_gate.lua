-- Automatic router's read-only presence gate. Never reads animation bodies or writes data.
local M={}
local function u32(s,i)
 local a,b,c,d=string.byte(s,i,i+3);assert(d,'short_u32');return a+b*256+c*65536+d*16777216
end
local function raw64(hex)
 assert(type(hex)=='string'and#hex==16,'id_hex')
 local out={};for at=15,1,-2 do local value=tonumber(hex:sub(at,at+1),16);assert(value,'id_hex');out[#out+1]=string.char(value)end
 return table.concat(out)
end
function M.new(cfg,logger,opener)
 opener=opener or io.open
 local expected,wanted={},{};local state={ready={},checked=false,lastCheck=nil,allReady=false}
 for id,p in pairs(cfg.profiles)do
  local keys={};local blob=p.animationIdsHex
  assert(type(blob)=='string'and#blob%16==0,'animation_id_blob')
  for at=1,#blob,16 do local key=raw64('931e336d7646cc26')..raw64(blob:sub(at,at+15));keys[key]=true;wanted[key]=true end
  local key=raw64('a486d4045106165c')..raw64(p.machineId);keys[key]=true;wanted[key]=true
  expected[id]=keys;state.ready[id]=false
 end
 local function read(path,found)
  local f=opener(path,'rb');if not f then return false end
  local ok,err=pcall(function()
   local h=f:read(72)or'';assert(#h==72 and u32(h,1)==0xf0000011,'bad_header')
   local nt,n=u32(h,5),u32(h,9);assert(nt<=4096 and n<=100000,'table_limits')
   local t=f:read(nt*32+n*80)or'';assert(#t==nt*32+n*80,'short_table')
   for i=0,n-1 do
    local at=nt*32+i*80+1;local key=t:sub(at+8,at+15)..t:sub(at,at+7)
    if wanted[key]then found[key]=true end
   end
  end)
  pcall(f.close,f);if not ok then return true,tostring(err):sub(1,160)end
  return true
 end
 function state:refresh(now)
  if self.allReady then return end -- deployment changes require a full game restart
  if self.lastCheck and now>=self.lastCheck and now-self.lastCheck<cfg.assetCheckSeconds then return end
  self.lastCheck=now;local found={};local bad={};local files=0
  for _,archive in ipairs({'9ba626afa44a3aa3','18235e0c9ec0e636'})do
   local misses=0
   for n=0,4095 do
    local path='data/'..archive..'.patch_'..n;local exists,why=read(path,found)
    if exists then files=files+1;misses=0;if why then bad[#bad+1]={path=path,error=why}end
    else misses=misses+1;if misses>=64 then break end end
   end
  end
  local all=true
  for id,keys in pairs(expected)do
   local missing=0;for key in pairs(keys)do if not found[key]then missing=missing+1 end end
   local ready=#bad==0 and missing==0
   if not self.checked or self.ready[id]~=ready then
    logger({event='asset_gate',profile=id,ready=ready,missingResources=missing,patchFiles=files,badFiles=bad,
     diskPresenceOnly=true,payloadHashVerifiedInGame=false},true)
   end;self.ready[id]=ready;if not ready then all=false end
  end;self.checked=true;self.allReady=all
 end
 return state
end
return M
