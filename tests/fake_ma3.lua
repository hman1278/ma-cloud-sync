-- Stands in for grandMA3: runs the real plugin with MA3's functions faked.
-- usage: lua fake_ma3.lua plugin.lua stationRoot hostType answer...   (answers are button names, or key=value for inputs)
local plugin, root, hostType = arg[1], arg[2], arg[3]
local answers = { table.unpack(arg, 4) }
-- Station variables survive between runs, as they do in grandMA3.
local vars = {}
local store = root .. "/vars.txt"
for l in (io.open(store) and io.lines(store) or function() end) do local k, v = l:match("^(.-)=(.*)$") vars[k] = v end
Enums = { PathType = { Showfiles = 17, Backupfiles = 18, Library = 56 } }
function GetPath(t) return t == 17 and root .. "/shared/shows" or t == 18 and root .. "/shared/backups" or root .. "/gma3_library" end
function HostType() return hostType end
function GlobalVars() return vars end
function GetVar(t, k) return t[k] end
function SetVar(t, k, v)
  assert(type(v) == "string" and not v:find("\n"))
  t[k] = v
  local f = io.open(store, "w") for a, b in pairs(t) do f:write(a, "=", b, "\n") end f:close()
end
-- Picks the line that starts with the next answer.
if not os.getenv("NO_POPUP") then
  function PopupInput(o)
    assert(o.caller == "display" and #o.items > 0)
    print("LIST " .. o.title .. ": " .. table.concat(o.items, " | "))
    for i, l in ipairs(o.items) do
      if answers[1] and l:sub(1, #answers[1]) == answers[1] then table.remove(answers, 1) return i - 1, l end
    end
  end
end
function Printf(s) print("LOG " .. s) end
function Root() return { ManetSocket = { HostName = "FOH-Desk", Showfile = "Festival" } } end
function CreateDirectoryRecursive(p) os.execute("mkdir -p '" .. p .. "'") end
if os.getenv("NO_LFS") then package.preload.lfs = function() error("no lfs") end end
function DirList(p)
  local out, h = {}, io.popen("ls -1 '" .. p .. "' 2>/dev/null")
  for n in h:lines() do out[#out + 1] = { name = n, size = 1, time = 0 } end
  h:close() return out
end
local function item(name) return { Name = name, Export = function(self, dir, file)
  if name == "Broken" then error("no") end
  local f = assert(io.open(dir .. "/" .. file, "w")) f:write("<x>" .. name .. "</x>") f:close() return true end } end
local function pool(...) local t = {} for i, n in ipairs({ ... }) do t[i] = item(n) end return { Children = function() return t end } end
function DataPool() return { Macros = pool("Blackout", "Go/Stop", "Blackout"), Plugins = pool("MA Cloud Sync", "Picker"), Sequences = pool("Main"),
  PresetPools = { Children = function() local d, c = pool("Full"), pool("Red") d.Name, c.Name = "Dimmer", "Color" return { d, c } end } } end
function Patch() return { FixtureTypes = pool("My Spot") } end
function ShowData() return { Users = pool("Admin"), UserProfiles = pool("Default", "Broken") } end
function SyncFS() end
function StartProgress() return 1 end
function SetProgressRange() end
function SetProgress() end
function StopProgress() end
function Cmd(c)
  print("CMD " .. c)
  if c == "SaveShow" and os.getenv("SHOW_CONTENT") then
    local f = assert(io.open(root .. "/shared/shows/Festival.show", "wb")) f:write(os.getenv("SHOW_CONTENT")) f:close()
  end
end
function MessageBox(o)
  print("BOX " .. o.message:gsub("\n", " | "))
  local inputs = {}
  for _, i in ipairs(o.inputs or {}) do inputs[i.name] = i.value end
  while answers[1] and answers[1]:find("=") do
    local k, v = table.remove(answers, 1):match("^(.-)=(.*)$") inputs[k] = v
  end
  local want = answers[1]
  for _, c in ipairs(o.commands) do
    if c.name == want then table.remove(answers, 1) return { success = true, result = c.value, inputs = inputs } end
  end
  for _, c in ipairs(o.commands) do if c.name == "Close" or c.name == "Cancel" then return { success = true, result = 0, inputs = inputs } end end
  return { success = true, result = o.commands[1].value, inputs = inputs }
end
local main = assert(loadfile(plugin))()
local co = coroutine.create(main)
repeat local ok, err = coroutine.resume(co, "display") if not ok then error(err) end until coroutine.status(co) == "dead"
assert(#answers == 0, "unused answer: " .. tostring(answers[1]))
