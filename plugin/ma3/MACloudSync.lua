-- MA Cloud Sync for grandMA3 (onPC and consoles)
-- Talks to the MA Cloud Sync Windows app, which stores the files in OneDrive and/or on a NAS.
-- MA3's Lua has no HTTPS, so it cannot reach OneDrive directly.

local DEFAULT = { host = "@HOST@", port = "@PORT@", code = "@CODE@" }
local TITLE = "MA Cloud Sync"
local PAGE = 8
local VERSION = "1.6.0"
local NEEDS_APP = "1.6.0" -- oldest Windows app or hub this plugin works with

-- Same sorting as the app: cloud category, folder inside gma3_library. The last one takes everything else.
local KINDS = {
  { "Macros", "datapools/macros" },
  { "Plugins", "datapools/plugins" },
  { "Users", "users" },
  { "User Profiles", "userprofiles" },
  { "Fixture Profiles", "fixturetypes" },
  { "Fixture Resources", "fixturetyperesources" },
  { "MVR", "mvr" },
  { "Library", "" },
}
local ORDER = { "Showfiles", "Macros", "Plugins", "Fixture Profiles", "Fixture Resources", "MVR", "Users", "User Profiles", "Library", "Show Backups", "Other" }
local LABEL = { MVR = "MVR files", Library = "Everything else in the library", Other = "Files from other folders" }

local display
local socket

-- ---------- small helpers ----------

local function say(text) (Printf or print)(TITLE .. ": " .. tostring(text)) end

local function box(message, commands)
  return MessageBox({ title = TITLE, message = message, commands = commands or { { value = 1, name = "OK" } } })
end

local function getVar(key)
  local ok, v = pcall(function() return GetVar(GlobalVars(), "MACloudSync_" .. key) end)
  return ok and v ~= nil and tostring(v) or ""
end

local function setVar(key, value)
  pcall(function() SetVar(GlobalVars(), "MACloudSync_" .. key, value) end)
end

-- ---------- connections: laptops and hubs this station knows ----------

local function clean(s) return (tostring(s):gsub("[|;]", "_")) end

local function connections()
  local list = {}
  for entry in getVar("connections"):gmatch("[^;]+") do
    local name, host, port, code = entry:match("^(.-)|(.-)|(.-)|(.-)$")
    if name then list[#list + 1] = { name = name, host = host, port = port, code = code } end
  end
  return list
end

-- The one in use is always first.
local function saveConnections(list)
  local out = {}
  for i, c in ipairs(list) do out[i] = table.concat({ clean(c.name), clean(c.host), clean(c.port), clean(c.code) }, "|") end
  setVar("connections", table.concat(out, ";"))
end

local function use(c)
  local list = { c }
  for _, o in ipairs(connections()) do
    if o.host ~= c.host or o.port ~= c.port then list[#list + 1] = o end
  end
  saveConnections(list)
end

local function current() return connections()[1] end

-- Installing the plugin again with a new address or code makes that the one in use.
local function loadDefault()
  local id = DEFAULT.host .. ":" .. DEFAULT.port .. ":" .. DEFAULT.code
  if getVar("installed") ~= id or #connections() == 0 then
    use({ name = DEFAULT.host == "127.0.0.1" and "This PC" or DEFAULT.host, host = DEFAULT.host, port = DEFAULT.port, code = DEFAULT.code })
    setVar("installed", id)
  end
end

local function slashes(p) return (tostring(p):gsub("\\", "/"):gsub("/+$", "")) end

local function encode(s)
  return (s:gsub("[^%w%-%._~]", function(c) return string.format("%%%02X", c:byte()) end))
end

local function folder(kind)
  local ok, p = pcall(function() return GetPath(Enums.PathType[kind]) end)
  if ok and p and p ~= "" then return slashes(p) end
  error("grandMA3 did not report its " .. kind .. " folder")
end

local function isConsole()
  local ok, t = pcall(function() return HostType() end)
  return ok and t == "Console"
end

local function stationName()
  local ok, name = pcall(function() return Root().ManetSocket.HostName end)
  if not ok or not name or name == "" then ok, name = pcall(function() return socket.dns.gethostname() end) end
  name = (ok and name and tostring(name) or "console"):gsub("[^%w%-_ ]", "_")
  return name
end

-- ---------- talking to the app ----------

-- body: nil or { file = handle, size = n }.  sink: nil or a file handle that receives the reply.
-- Returns text, or nil, error, status. Status is nil when the app could not be reached at all.
local function request(method, path, body, sink, progress, conn)
  conn = conn or current()
  local c = assert(socket.tcp())
  c:settimeout(4)
  local ok, err = c:connect(conn.host, tonumber(conn.port))
  if not ok then
    c:close()
    return nil, "Cannot reach " .. conn.name .. " at " .. conn.host .. " (" .. tostring(err) .. ")"
  end
  c:settimeout(120) -- the PC may have to fetch a file from OneDrive first
  local size = body and body.size or 0
  local head = table.concat({
    method .. " " .. path .. " HTTP/1.1", "Host: " .. conn.host, "X-Code: " .. conn.code,
    "X-Console: " .. stationName(), "X-Stamp: " .. (body and body.stamp or ""), "Content-Length: " .. string.format("%d", size), "Connection: close", "", "" }, "\r\n")
  local sent, sendErr = c:send(head)
  if sent and body then
    local done = 0
    while done < size do
      local chunk = body.file:read(math.min(65536, size - done))
      if not chunk then c:close() return nil, "The file changed while it was being sent" end
      sent, sendErr = c:send(chunk)
      if not sent then break end
      done = done + #chunk
      if progress then progress(done, size) end
    end
  end
  -- On a refused upload the app may answer and hang up early, so still look for its reply.
  local statusLine, e = c:receive("*l")
  if not statusLine then c:close() return nil, "No answer from the app (" .. tostring(sendErr or e) .. ")" end
  local status = tonumber(statusLine:match("^HTTP/%S+ (%d+)")) or 0
  local length = 0
  while true do
    local line = c:receive("*l")
    if not line or line == "" then break end
    local n = line:match("^[Cc]ontent%-[Ll]ength:%s*(%d+)")
    if n then length = tonumber(n) end
  end
  local parts, got = {}, 0
  while got < length do
    local data, readErr, partial = c:receive(math.min(65536, length - got))
    data = data or partial
    if not data or #data == 0 then c:close() return nil, "Connection lost (" .. tostring(readErr) .. ")" end
    got = got + #data
    if sink and status == 200 then
      local written, writeErr = sink:write(data)
      if not written then c:close() return nil, "Cannot write the file: " .. tostring(writeErr) end
    else
      parts[#parts + 1] = data
    end
    if progress then progress(got, length) end
  end
  c:close()
  local text = table.concat(parts)
  if status ~= 200 then return nil, text ~= "" and text or ("Error " .. status), status end
  return text
end

-- "1.10.0" is newer than "1.9.0".
local function older(a, b)
  local x, y = a:gmatch("%d+"), b:gmatch("%d+")
  for _ = 1, 3 do
    local p, q = tonumber(x() or 0), tonumber(y() or 0)
    if p ~= q then return p < q end
  end
  return false
end

-- Asks who is there. Returns name, app version, version of the plugin that comes with that app;
-- or nil, error, status. Status is "old" when the app is too old for this plugin.
local function hello(conn)
  local text, err, status = request("GET", "/hello", nil, nil, nil, conn)
  local name, app, bundled = (text or ""):match("^(.-)\t([%d%.]+)\t([%d%.]+)$")
  if name and not older(app, NEEDS_APP) then return name, app, bundled end
  if text or status == 404 then
    return nil, "The app on " .. (conn or current()).name .. " is too old for this plugin.\n\nPlugin: " .. VERSION ..
      "\nApp: " .. (app or "older than 1.6.0") .. "\nNeeded: " .. NEEDS_APP .. " or newer\n\nUpdate the Windows app, then open this plugin again.", "old"
  end
  return nil, err, status
end

local function withProgress(label, fn)
  local ok, bar = pcall(function() return StartProgress(TITLE .. ": " .. label) end)
  if not ok then bar = nil end
  if bar then pcall(function() SetProgressRange(bar, 0, 100) end) end
  local last = -1
  local results = table.pack(pcall(fn, function(done, total)
    local pct = total > 0 and math.floor(done * 100 / total) or 100
    if pct ~= last then
      last = pct
      if bar then pcall(function() SetProgress(bar, pct) end) end
      if coroutine.isyieldable() then coroutine.yield() end -- keeps the desk responsive
    end
  end))
  if bar then pcall(function() StopProgress(bar) end) end
  if not results[1] then return nil, tostring(results[2]) end
  return table.unpack(results, 2, results.n)
end

local function sendFile(fullPath, installPath, stamp)
  -- onPC on the same PC: the app can read the file itself and already watches the folder.
  if not isConsole() and (current().host == "127.0.0.1" or current().host == "localhost") then
    local res, err, status = request("POST", "/local?path=" .. encode(fullPath))
    if res or status ~= 404 then return res, err, status end
  end
  local f, openErr = io.open(fullPath, "rb")
  if not f then return nil, "Cannot open " .. fullPath .. ": " .. tostring(openErr) end
  local size = f:seek("end")
  f:seek("set", 0)
  local res, err, status = withProgress("sending " .. installPath:match("[^/]+$"), function(progress)
    return request("PUT", "/file?path=" .. encode(installPath), { file = f, size = size, stamp = stamp }, nil, progress)
  end)
  f:close()
  return res, err, status
end

-- ---------- files on this station ----------

local function files(dir, prefix, out)
  out, prefix = out or {}, prefix or ""
  local ok, lfs = pcall(require, "lfs")
  if ok and lfs and lfs.dir then
    local good, iter, state = pcall(lfs.dir, dir)
    if not good then return out end
    for name in iter, state do
      if name:sub(1, 1) ~= "." then
        local a = lfs.attributes(dir .. "/" .. name)
        if a and a.mode == "directory" then files(dir .. "/" .. name, prefix .. name .. "/", out)
        elseif a and a.mode == "file" then out[#out + 1] = { name = prefix .. name, time = a.modification or 0, size = a.size or 0 } end
      end
    end
  else
    local good, list = pcall(DirList, dir)
    if good and type(list) == "table" then
      for _, e in pairs(list) do
        if e.name and e.name:match("%.%w+$") then out[#out + 1] = { name = prefix .. e.name, time = tonumber(e.time) or 0, size = tonumber(e.size) or 0 } end
      end
    end
  end
  return out
end

local function exists(path)
  local f = io.open(path, "rb")
  if f then f:close() return true end
  return false
end

-- The show that is loaded: ask grandMA3, and fall back to the file that was saved last.
local function currentShow(dir)
  local ok, name = pcall(function() return Root().ManetSocket.Showfile end)
  if ok and name and tostring(name) ~= "" then
    name = tostring(name):gsub("\\", "/"):match("[^/]+$"):gsub("%.show$", "") .. ".show"
    if exists(dir .. "/" .. name) then return name end
  end
  local newest
  for _, f in ipairs(files(dir)) do
    if f.name:match("%.show$") and (not newest or f.time > newest.time) then newest = f end
  end
  return newest and newest.name
end

local function localPath(installPath)
  local shows = installPath:match("^shared/shows/(.+)$")
  if shows then return folder("Showfiles") .. "/" .. shows end
  local backups = installPath:match("^shared/backups/(.+)$")
  if backups then return folder("Backupfiles") .. "/" .. backups end
  return folder("Library") .. "/" .. installPath:match("^gma3_library/(.+)$")
end

-- Everything on this station, by category: { Macros = { { name, install, time }, ... }, ... }
local function stationFiles()
  local all = {}
  local function add(kind, f, install)
    local name = f.name
    if name:match("%.tmp$") or name:match("MACloudSync%.%w+$") then return end
    if kind == "Library" and name:lower():match("%.mvr$") then kind = "MVR" end
    all[kind] = all[kind] or {}
    table.insert(all[kind], { name = name, install = install, time = f.time, size = f.size })
  end
  for _, f in ipairs(files(folder("Showfiles"))) do add("Showfiles", f, "shared/shows/" .. f.name) end
  local lib = folder("Library")
  local hasLfs = pcall(require, "lfs")
  for _, k in ipairs(KINDS) do
    for _, f in ipairs(files(lib .. (k[2] ~= "" and "/" .. k[2] or ""))) do
      local taken = f.name:match("^cloud_downloads/")
      if k[2] == "" and hasLfs then
        for _, other in ipairs(KINDS) do
          if other[2] ~= "" and f.name:sub(1, #other[2] + 1) == other[2] .. "/" then taken = true end
        end
      end
      if not taken then add(k[1], f, "gma3_library/" .. (k[2] ~= "" and k[2] .. "/" or "") .. f.name) end
    end
  end
  for _, list in pairs(all) do table.sort(list, function(a, b) return a.time > b.time end) end
  return all
end

-- ---------- lists ----------

-- Shows a scrolling list and returns the number of the chosen line, or nil.
local function choose(title, lines)
  local ok, _, value = pcall(PopupInput, { title = title, caller = display, items = lines, selectedValue = "", add_args = { FilterSupport = "Yes" } })
  if ok then
    for i, l in ipairs(lines) do if l == value then return i end end
    return nil
  end
  -- Versions without that list: pages of numbered buttons.
  local page = 0
  while true do
    local commands, text = {}, {}
    for i = page * PAGE + 1, math.min(#lines, (page + 1) * PAGE) do
      commands[#commands + 1] = { value = i, name = tostring(i) }
      text[#text + 1] = i .. ".  " .. lines[i]
    end
    if page > 0 then commands[#commands + 1] = { value = -1, name = "Previous" } end
    if (page + 1) * PAGE < #lines then commands[#commands + 1] = { value = -2, name = "More" } end
    commands[#commands + 1] = { value = 0, name = "Cancel" }
    local r = box(title .. "\n\n" .. table.concat(text, "\n"), commands)
    if not r or not r.success or r.result == 0 then return nil
    elseif r.result == -1 then page = page - 1
    elseif r.result == -2 then page = page + 1
    else return r.result end
  end
end

local function sizeText(n)
  n = tonumber(n) or 0
  if n < 1048576 then return string.format("%.0f KB", math.max(1, n / 1024)) end
  return string.format("%.1f MB", n / 1048576)
end

-- Category list, then file list. act(files) gets one file, or all of them. Returns when the user backs out.
local function browse(where, verb, load, act, extra)
  while true do
    local all, err = load()
    if not all then return box(err) end
    local kinds, lines = {}, {}
    local known = {}
    for _, k in ipairs(ORDER) do known[k] = true if all[k] then kinds[#kinds + 1] = k end end
    local own = {} -- folders somebody added in the Windows app
    for k in pairs(all) do if not known[k] then own[#own + 1] = k end end
    table.sort(own)
    for _, k in ipairs(own) do kinds[#kinds + 1] = k end
    for i, k in ipairs(kinds) do lines[i] = (LABEL[k] or k) .. "  (" .. #all[k] .. ")" end
    if #kinds == 0 and not extra then return box("There is nothing " .. where .. " yet.") end
    if extra then lines[#lines + 1] = extra[1] end
    local pick = choose("Files " .. where, lines)
    if not pick then return end
    local list = all[kinds[pick]]
    if not list then extra[2]() goto again end
    lines = { "< Back" }
    if #list > 1 then lines[2] = verb .. " all " .. #list end
    local first = #lines
    for _, f in ipairs(list) do lines[#lines + 1] = f.name .. (f.detail and "   -   " .. f.detail or "") end
    pick = choose((LABEL[kinds[pick]] or kinds[pick]) .. " " .. where, lines)
    if not pick then return end
    if pick > first then act({ list[pick - first] })
    elseif pick == 2 then act(list) end
    ::again::
  end
end

-- ---------- uploads that could not be sent ----------

local function waiting()
  local list = {}
  for p in getVar("waiting"):gmatch("[^|]+") do list[#list + 1] = p end
  return list
end

local function setWaiting(list) setVar("waiting", table.concat(list, "|")) end

local function addWaiting(installPath)
  local list = waiting()
  for _, p in ipairs(list) do if p == installPath then return end end
  list[#list + 1] = installPath
  setWaiting(list)
end

local function sendWaiting()
  local left, sent = {}, 0
  for _, p in ipairs(waiting()) do
    local path = localPath(p)
    if exists(path) then
      if sendFile(path, p) then sent = sent + 1 else left[#left + 1] = p end
    end
  end
  setWaiting(left)
  box(sent .. " waiting file(s) sent." .. (#left > 0 and ("\n" .. #left .. " still waiting.") or ""))
end

-- ---------- menu actions ----------

local function saveAndUpload()
  Cmd("SaveShow")
  local dir = folder("Showfiles")
  local show = currentShow(dir)
  if not show then return box("No show file was found in\n" .. dir) end
  local install = "shared/shows/" .. show
  local res, err, status = sendFile(dir .. "/" .. show, install)
  say(res and ("uploaded " .. show) or err)
  if res then return box(show .. "\n\n" .. res) end
  addWaiting(install)
  box("The show is saved on this station, but is not in the cloud yet.\n" .. tostring(err) ..
    "\n\nIt is on the waiting list. Open this plugin again when " .. (status and "the problem is fixed" or "there is a connection") .. " to send it.")
end

local function upload(list)
  local sent, failed, lastErr = 0, 0, nil
  for _, f in ipairs(list) do
    local res, err, status = sendFile(localPath(f.install), f.install, f.stamp)
    if res then sent = sent + 1
    else
      failed, lastErr = failed + 1, err
      if not status then for _, g in ipairs(list) do addWaiting(g.install) end break end -- no connection: no point trying the rest
    end
  end
  if failed == 0 then box(sent .. " file(s) sent to the cloud.")
  else box(sent .. " file(s) sent. The rest did not go through.\n\n" .. tostring(lastErr)) end
end

local function cloudFiles()
  local text, err = request("GET", "/list")
  if not text then return nil, err end
  local all = {}
  for line in text:gmatch("[^\n]+") do
    local cloud, install, size, date = line:match("^([^\t]*)\t([^\t]*)\t([^\t]*)\t([^\t]*)$")
    if cloud then
      local kind, name = cloud:match("^MA3/([^/]+)/(.+)$")
      if not kind then kind, name = "Other", cloud:match("^Other/(.+)$") end
      if name then
        all[kind] = all[kind] or {}
        table.insert(all[kind], { cloud = cloud, install = install, name = name, detail = date .. "   " .. sizeText(size) })
      end
    end
  end
  return all
end

local function same(a, b)
  local x, y = io.open(a, "rb"), io.open(b, "rb")
  local equal = x and y and x:seek("end") == y:seek("end")
  if equal then
    x:seek("set", 0) y:seek("set", 0)
    repeat
      local p, q = x:read(65536), y:read(65536)
      if p ~= q then equal = false end
    until not equal or not p
  end
  if x then x:close() end
  if y then y:close() end
  return equal
end

local function fetch(f)
  local target = localPath(f.install)
  pcall(function() CreateDirectoryRecursive(target:match("^(.*)/[^/]+$")) end)
  local part = target .. ".download.tmp"
  local h, openErr = io.open(part, "wb")
  if not h then return nil, "Cannot write to " .. target .. "\n" .. tostring(openErr) end
  local ok, err = withProgress("getting " .. f.name, function(progress)
    return request("GET", "/file?path=" .. encode(f.cloud), nil, h, progress)
  end)
  h:close()
  if not ok then os.remove(part) return nil, err end
  if same(part, target) then os.remove(part) return true end
  if exists(target) then
    local stem, ext = target:match("^(.*)(%.[^%./]+)$")
    local moved, moveErr = os.rename(target, (stem or target) .. " (before download " .. os.date("%Y-%m-%d %H.%M.%S") .. ")" .. (ext or ""))
    if not moved then os.remove(part) return nil, "Could not keep the existing file, so nothing was changed.\n" .. tostring(moveErr) end
  end
  local placed, placeErr = os.rename(part, target)
  if not placed then return nil, "Could not save the file: " .. tostring(placeErr) end
  say("downloaded " .. f.name)
  return true
end

local function download(list)
  local here = 0
  for _, f in ipairs(list) do if exists(localPath(f.install)) then here = here + 1 end end
  if here > 0 then
    local r = box((#list == 1 and list[1].name .. " is" or here .. " of these files are") ..
      " already on this station.\nIf they differ, what is here now is renamed and kept.",
      { { value = 1, name = "Continue" }, { value = 0, name = "Cancel" } })
    if not r or not r.success or r.result ~= 1 then return end
  end
  local done = 0
  for _, f in ipairs(list) do
    local ok, err = fetch(f)
    if not ok then return box(done .. " of " .. #list .. " downloaded, then it stopped.\n\n" .. tostring(err)) end
    done = done + 1
  end
  pcall(function() SyncFS() end)
  local hint = "Import it from the matching pool or menu."
  if list[1].install:match("^shared/") then hint = "Open it from Menu > Backup > Load."
  elseif list[1].install:match("/cloud_downloads/") then hint = "It is in gma3_library/cloud_downloads." end
  box((#list == 1 and list[1].name .. " is" or done .. " files are") .. " now on this station.\n\n" .. hint)
end

-- ---------- everything in one go ----------

-- Pool items live inside the show, so they only become files when exported. The show name goes in front, so this
-- never overwrites something exported by hand or from another show.
local function exportShow(show)
  local prefix = show:gsub("%.show$", "") .. " - "
  local sources = {
    { "datapools/macros", function() return DataPool().Macros end },
    { "datapools/plugins", function() return DataPool().Plugins end },
    { "fixturetypes", function() return Patch().FixtureTypes end },
    { "users", function() return ShowData().Users end },
    { "userprofiles", function() return ShowData().UserProfiles end },
  }
  local count, problems = 0, {}
  for _, src in ipairs(sources) do
    local ok, items = pcall(function() return src[2]():Children() end)
    if not ok or type(items) ~= "table" then
      problems[#problems + 1] = src[1]:match("[^/]+$")
    else
      local dir, used = folder("Library") .. "/" .. src[1], {}
      pcall(function() CreateDirectoryRecursive(dir) end)
      for i, item in pairs(items) do
        local named, name = pcall(function() return item.Name end)
        name = named and name and tostring(name) or ""
        -- This plugin holds the pairing code, so it stays out.
        if name ~= "" and not name:lower():match("^ma ?cloud ?sync") then
          local file = (prefix .. name):gsub('[%c<>:"/\\|?*]', "_")
          if used[file:lower()] then file = file .. " " .. tostring(i) end
          used[file:lower()] = true
          file = file .. ".xml"
          local good = pcall(function() item:Export(dir, file) end)
          if good and exists(dir .. "/" .. file) then count = count + 1
          else problems[#problems + 1] = name end
        end
        if coroutine.isyieldable() then coroutine.yield() end
      end
    end
  end
  return count, problems
end

local function exportReport(count, problems)
  local text = count .. " item(s) exported from this show."
  if #problems > 0 then
    text = text .. "\nNot exported: " .. table.concat(problems, ", ", 1, math.min(#problems, 6)) .. (#problems > 6 and " and " .. #problems - 6 .. " more" or "")
  end
  return text
end

local function syncEverything()
  Cmd("SaveShow")
  local show = currentShow(folder("Showfiles"))
  if not show then return box("No show file was found in\n" .. folder("Showfiles")) end
  local summary = exportReport(exportShow(show))

  -- Skip what this laptop or hub already received from this station.
  local already = {}
  local text, err, status = request("GET", "/sent")
  for line in (text or ""):gmatch("[^\n]+") do
    local install, stamp = line:match("^(.-)\t(.+)$")
    if install then already[install] = stamp end
  end
  local sent, unchanged, failed, lastErr = 0, 0, 0, nil
  local offline = not text and not status
  if offline then lastErr = err end
  local all = stationFiles()
  for _, kind in ipairs(ORDER) do
    for _, f in ipairs(all[kind] or {}) do
      local stamp = string.format("%.0f:%.0f", f.size, f.time)
      if offline then
        failed = failed + 1
        -- The rest is found again by the next Sync everything; the show and its items must not be forgotten.
        if f.install == "shared/shows/" .. show or f.name:sub(1, #show - 2) == show:gsub("%.show$", "") .. " - " then addWaiting(f.install) end
      elseif f.time > 0 and already[f.install] == stamp then unchanged = unchanged + 1
      else
        local res, e, st = sendFile(localPath(f.install), f.install, stamp)
        if res then sent = sent + 1
        else
          failed, lastErr = failed + 1, e
          if not st and not exists(localPath(f.install)) then lastErr = f.name .. " could not be read"
          elseif not st then offline = true addWaiting(f.install) end
        end
      end
    end
  end
  say("sync everything: " .. sent .. " sent, " .. unchanged .. " unchanged, " .. failed .. " not sent")
  box(summary .. "\n\n" .. sent .. " file(s) sent, " .. unchanged .. " already in the cloud." ..
    (failed > 0 and "\n" .. failed .. " not sent: " .. tostring(lastErr) .. (offline and "\nRun Sync everything again when there is a connection." or "") or ""))
end

-- ---------- connection ----------

-- Tests a connection, asking for the code if it is wrong, and makes it the one in use when it works.
local function connect(c)
  while true do
    local name, err, status = hello(c)
    if name then
      c.name = name
      use(c)
      box("Connected to " .. name .. " at " .. c.host)
      return true
    end
    if status ~= 403 then box(tostring(err)) return false end
    local r = MessageBox({ title = TITLE, message = "The pairing code is not right for " .. c.host .. ".\nIt is shown in the Windows app under MA3 plugin.",
      commands = { { value = 1, name = "Connect" }, { value = 0, name = "Cancel" } }, inputs = { { name = "Code", value = "" } } })
    if not r or not r.success or r.result ~= 1 then return false end
    c.code = r.inputs.Code:gsub("%s", ""):upper()
  end
end

local function find()
  local u = assert(socket.udp())
  u:setsockname("*", 0)
  u:setoption("broadcast", true)
  u:settimeout(0.3)
  local port = tonumber(current().port)
  for _ = 1, 2 do
    u:sendto("MACLOUDSYNC?", "255.255.255.255", port)
    if not isConsole() then u:sendto("MACLOUDSYNC?", "127.0.0.1", port) end
  end
  local found, seen, stop = {}, {}, socket.gettime() + 2
  while socket.gettime() < stop do
    local data, host = u:receivefrom()
    local name, p = tostring(data):match("^MACLOUDSYNC\t(.-)\t(%d+)$")
    if name and not seen[host] then
      seen[host] = true
      found[#found + 1] = { name = name, host = host, port = p, code = current().code }
    end
    if coroutine.isyieldable() then coroutine.yield() end
  end
  u:close()
  return found
end

local function findAndConnect()
  local found = find()
  if #found == 0 then
    return box("Nothing answered on this network.\n\nCheck that the laptop or hub is on the same network as this station, that the app is running, " ..
      "that Consoles can connect is switched on, and that Windows Firewall allows MACloudSync.")
  end
  local lines = {}
  for i, c in ipairs(found) do lines[i] = c.name .. "   -   " .. c.host end
  local pick = choose("Found on this network", lines)
  if pick then connect(found[pick]) end
end

local function typeAddress()
  local r = MessageBox({
    title = TITLE,
    message = "Enter what the Windows app shows under MA3 plugin.",
    commands = { { value = 1, name = "Connect" }, { value = 0, name = "Cancel" } },
    inputs = { { name = "Address", value = current().host }, { name = "Code", value = current().code }, { name = "Port", value = current().port, whiteFilter = "0123456789" } },
  })
  if not r or not r.success or r.result ~= 1 then return end
  local host = r.inputs.Address:gsub("%s", "")
  connect({ name = host, host = host, port = tostring(tonumber(r.inputs.Port) or DEFAULT.port), code = r.inputs.Code:gsub("%s", ""):upper() })
end

local function stationReport()
  local function has(m) return pcall(require, m) and "yes" or "no" end
  local function try(f) local ok, v = pcall(f) return ok and tostring(v) or "unknown" end
  box(table.concat({
    "Plugin " .. VERSION, "grandMA3 " .. try(Version), "Station: " .. try(HostType) .. ", " .. try(HostOS),
    "Network: " .. has("socket") .. "   Secure network (HTTPS): " .. has("ssl.https") .. "   File access: " .. has("lfs"),
    "Shows: " .. try(function() return folder("Showfiles") end), "Library: " .. try(function() return folder("Library") end),
  }, "\n"))
end

local function connection()
  local saved = connections()
  local lines = { "Find automatically", "Type an address" }
  for i, c in ipairs(saved) do lines[#lines + 1] = (i == 1 and "In use:  " or "Switch to:  ") .. c.name .. "   -   " .. c.host end
  lines[#lines + 1] = "Forget all except the one in use"
  lines[#lines + 1] = "About this station"
  local pick = choose("Connection", lines)
  if not pick then return end
  if pick == 1 then findAndConnect()
  elseif pick == 2 then typeAddress()
  elseif pick == #lines then stationReport()
  elseif pick == #lines - 1 then saveConnections({ saved[1] }) box("Only " .. saved[1].name .. " is left.")
  else connect(saved[pick - 2]) end
end

local function main(displayHandle)
  display = displayHandle
  local ok, s = pcall(require, "socket")
  if not ok then ok, s = pcall(require, "socket.core") end
  if not ok then return box("This grandMA3 version has no network support for plugins.\nSave to a USB stick and sync that instead.") end
  socket = s
  loadDefault()
  local offered = false
  while true do
    local name, err, bundled = hello()
    if bundled == "old" then
      local r = box(err, { { value = 1, name = "Connection" }, { value = 0, name = "Close" } })
      if not r or not r.success or r.result ~= 1 then return end
      local good, problem = pcall(connection)
      if not good then say(problem) box("Something went wrong.\n\n" .. tostring(problem)) end
      goto again
    end
    local count = #waiting()
    if name and count > 0 and not offered then
      offered = true
      local r = box(count .. " file(s) are waiting to go to the cloud.", { { value = 1, name = "Send now" }, { value = 0, name = "Later" } })
      if r and r.success and r.result == 1 then pcall(sendWaiting) end
      count = #waiting()
    end
    local update = name and older(VERSION, bundled) and "\nA newer plugin (" .. bundled .. ") comes with this app. Install it again." or ""
    local r = box("Plugin " .. VERSION .. (name and "   App " .. err or "") .. "\n" .. (name and "Connected to " .. name .. update or "Not connected. " .. tostring(err) .. "\nYou can still save. The show goes on the waiting list.") ..
      (count > 0 and "\n" .. count .. " file(s) waiting to be sent" or ""), {
      { value = 1, name = "Save + upload show" },
      { value = 2, name = "Sync everything" },
      { value = 3, name = "Get from cloud" },
      { value = 4, name = "Send to cloud" },
      { value = 5, name = "Connection" },
      { value = 0, name = "Close" },
    })
    if not r or not r.success or r.result == 0 then return end
    local good, problem = pcall(({
      saveAndUpload,
      syncEverything,
      function() browse("in the cloud", "Get", cloudFiles, download) end,
      function() browse("on this station", "Send", stationFiles, upload, { "+ Export macros, plugins, users and fixtures from this show", function()
        local show = currentShow(folder("Showfiles"))
        if show then box(exportReport(exportShow(show))) else box("Save the show first.") end
      end }) end,
      connection,
    })[r.result])
    if not good then say(problem) box("Something went wrong.\n\n" .. tostring(problem)) end
    ::again::
  end
end

return main
