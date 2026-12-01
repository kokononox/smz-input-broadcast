-- SMZ addon
-- Retail 12.1.5 diagnostic collector. This addon samples local API data only.
-- This addon never writes arbitrary files, opens sockets, or talks to serial devices.
-- Optional test mode updates one dedicated macro through the game API out of combat.

local ADDON_NAME = ...
local SAMPLE_INTERVAL = 0.05       -- 20 Hz local status sampling
local DISPLAY_INTERVAL = 0.10      -- 10 Hz status panel refresh
local MACRO_UPDATE_INTERVAL = 0.25 -- 4 Hz; only while out of combat
local TWO_PI = 2 * math.pi

local state = {
    sequence = 0,
    snapshot = nil,
    listeners = {},
    ticker = nil,
    displayElapsed = 0,
    macroTicker = nil,
    macroOutputEnabled = false,
    macroLastBody = nil,
    macroMessageShown = false,
    logProbeCounter = 0,
    logProbeStatus = "C_Log probe not run",
}

local settings = nil
local minimapButton = nil
local optionsFrame = nil
local UpdatePanel
local SetMacroOutputEnabled
local panel

local function SafeCall(fn, ...)
    if type(fn) ~= "function" then
        return false
    end
    return pcall(fn, ...)
end

local function NormalizeFacing(radians)
    if type(radians) ~= "number" then
        return nil
    end
    local normalized = radians % TWO_PI
    if normalized < 0 then
        normalized = normalized + TWO_PI
    end
    return normalized
end

local function ScaledInteger(value)
    if type(value) ~= "number" then
        return 0
    elseif value >= 0 then
        return math.floor(value * 100 + 0.5)
    end
    return -math.floor(-value * 100 + 0.5)
end

local function Flag(value)
    return value and 1 or 0
end

local function Sample()
    state.sequence = state.sequence + 1

    local instanceCallOk, inInstance, instanceType = SafeCall(IsInInstance)
    local instanceKnown = instanceCallOk
        and (type(instanceType) == "string" or type(inInstance) == "boolean")
    if not instanceKnown then
        inInstance = nil
        instanceType = "unknown"
    else
        -- Retail may return nil, "none" outside an instance; normalize that to false.
        inInstance = inInstance == true
        instanceType = instanceType or (inInstance and "unknown" or "none")
    end

    local positionCallOk, x, y, z, mapID = SafeCall(UnitPosition, "player")
    local position2DValid = positionCallOk
        and type(x) == "number"
        and type(y) == "number"
        and type(mapID) == "number"
    local position3DValid = false -- Retail UnitPosition documents Z as a placeholder.

    local facingCallOk, facing = SafeCall(GetPlayerFacing)
    local facingValid = facingCallOk and type(facing) == "number"
    local facingRadians = facingValid and NormalizeFacing(facing) or nil

    local loggedInOk, loggedIn = SafeCall(IsLoggedIn)
    local sampleTime = GetTime()
    local snapshot = {
        schemaVersion = 1,
        sequence = state.sequence,
        sampleTime = sampleTime,
        source = "RetailAddonAPI",
        inWorld = loggedInOk and loggedIn == true,
        instanceKnown = instanceKnown,
        inInstance = inInstance,
        instanceType = instanceType,
        positionValid = position2DValid,
        position2DValid = position2DValid,
        position3DValid = position3DValid,
        x = position2DValid and x or nil,
        y = position2DValid and y or nil,
        z = positionCallOk and type(z) == "number" and z or nil,
        zQuality = "retail-placeholder",
        mapID = position2DValid and mapID or nil,
        facingValid = facingValid,
        facingRadians = facingRadians,
        facingDegrees = facingRadians and (facingRadians * 180 / math.pi) or nil,
        transport = "local-only",
    }
    state.snapshot = snapshot
    if panel and panel.ExportText then
        local mapID = snapshot.position2DValid and snapshot.mapID or 0
        local x = snapshot.position2DValid and ScaledInteger(snapshot.x) or 0
        local y = snapshot.position2DValid and ScaledInteger(snapshot.y) or 0
        local z = snapshot.position2DValid and ScaledInteger(snapshot.z) or 0
        local facing = snapshot.facingValid and math.floor(snapshot.facingDegrees * 100 + 0.5) % 36000 or 0
        local worldFlag = Flag(snapshot.inWorld)
        local instanceKnownFlag = Flag(snapshot.instanceKnown)
        local instanceFlag = Flag(snapshot.inInstance)
        local positionFlag = Flag(snapshot.position2DValid)
        local facingFlag = Flag(snapshot.facingValid)
        local sequence = state.sequence % 1000000
        local checksum = (sequence + worldFlag * 3 + instanceKnownFlag * 5 + instanceFlag * 7
            + positionFlag * 11 + facingFlag * 13 + mapID * 17 + x * 19 + y * 23 + z * 29
            + facing * 31) % 997
        panel.ExportText:SetText(string.format(
            "SMZDATA 1 %d %d %d %d %d %d %d %d %d %d %d %d",
            sequence, worldFlag, instanceKnownFlag, instanceFlag, positionFlag, facingFlag,
            mapID, x, y, z, facing, checksum))
    end

    for i = 1, #state.listeners do
        local listener = state.listeners[i]
        local ok, err = pcall(listener, snapshot)
        if not ok and DEFAULT_CHAT_FRAME then
            DEFAULT_CHAT_FRAME:AddMessage("SMZ listener error: " .. tostring(err))
        end
    end

    return snapshot
end

local function UpdateMacroOutput()
    if not state.macroOutputEnabled then
        return
    end

    -- EditMacro is restricted during combat. Do not attempt writes when combat
    -- state is unknown, and only ever modify the dedicated SMZLIVE macro.
    local combatCallOk, inCombat = SafeCall(InCombatLockdown)
    if not combatCallOk or inCombat then
        return
    end
    if type(GetMacroIndexByName) ~= "function" or type(GetMacroInfo) ~= "function" or
        type(EditMacro) ~= "function" then
        if not state.macroMessageShown then
            print("SMZ: macro APIs unavailable; macro-file output is disabled.")
            state.macroMessageShown = true
        end
        return
    end

    local macroIndex = GetMacroIndexByName("SMZLIVE")
    if not macroIndex then
        if not state.macroMessageShown then
            print("SMZ: create a dedicated macro named SMZLIVE, then click Enable in the status window.")
            state.macroMessageShown = true
        end
        return
    end

    local payload = panel and panel.ExportText and panel.ExportText:GetText()
    if type(payload) ~= "string" or not payload:match("^SMZDATA%s+1%s+") then
        return
    end

    -- The short payload is stored as a harmless local-string command. MirrorMaster
    -- scans the macro cache as read-only text; it never edits the file.
    local body = "/run local SMZLIVE='" .. payload .. "'"
    if #body > 255 then
        if not state.macroMessageShown then
            print("SMZ: macro payload exceeds WoW's 255-character macro body limit.")
            state.macroMessageShown = true
        end
        return
    end
    if body == state.macroLastBody then
        return
    end

    local macroName, macroIcon = GetMacroInfo(macroIndex)
    local ok, err = pcall(EditMacro, macroIndex, macroName or "SMZLIVE", macroIcon, body)
    if ok then
        state.macroLastBody = body
        state.macroMessageShown = false
    elseif not state.macroMessageShown then
        print("SMZ: could not update SMZLIVE macro: " .. tostring(err))
        state.macroMessageShown = true
    end
end

SetMacroOutputEnabled = function(enabled)
    enabled = enabled == true
    if state.macroOutputEnabled == enabled then
        if UpdatePanel then UpdatePanel() end
        return
    end

    state.macroOutputEnabled = enabled
    state.macroLastBody = nil
    state.macroMessageShown = false
    if enabled then
        print("SMZ: macro-file test output enabled; updates are out-of-combat only.")
        UpdateMacroOutput()
    else
        print("SMZ: macro-file test output disabled; the last value will age out in MirrorMaster.")
    end
    if UpdatePanel then UpdatePanel() end
end

local function RunLogProbe()
    state.logProbeCounter = state.logProbeCounter + 1
    local marker = string.format("SMZ_CLOG_PROBE_%d_%d", state.logProbeCounter, state.sequence)
    local logApi = C_Log and C_Log.LogMessage

    if type(logApi) ~= "function" then
        state.logProbeStatus = "C_Log.LogMessage unavailable"
        print("SMZ C_Log probe unavailable: C_Log.LogMessage was not found.")
    else
        local ok, err = pcall(logApi, marker)
        if ok then
            state.logProbeStatus = "Sent marker: " .. marker
            print("SMZ C_Log probe marker: " .. marker)
        else
            state.logProbeStatus = "Call failed; see chat for details"
            print("SMZ C_Log probe failed: " .. tostring(err))
        end
    end

    if UpdatePanel then UpdatePanel() end
end

local function FormatNumber(value, decimals)
    if type(value) ~= "number" then
        return "—"
    end
    -- WoW's Lua string.format does not accept dynamic precision via %.*f.
    local digits = math.floor(tonumber(decimals) or 2)
    digits = math.max(0, math.min(digits, 6))
    local format = "%" .. "." .. tostring(digits) .. "f"
    return string.format(format, value)
end

local function CreateStatusCell(parent, label, x, y)
    local cell = CreateFrame("Frame", nil, parent)
    cell:SetSize(188, 48)
    cell:SetPoint("TOPLEFT", parent, "TOPLEFT", x, y)

    local background = cell:CreateTexture(nil, "BACKGROUND")
    background:SetAllPoints()
    background:SetColorTexture(0.075, 0.09, 0.12, 0.96)

    local light = cell:CreateFontString(nil, "OVERLAY", "GameFontNormalLarge")
    light:SetPoint("TOPLEFT", cell, "TOPLEFT", 8, -6)
    light:SetText("●")
    light:SetTextColor(0.55, 0.58, 0.62)

    local heading = cell:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    heading:SetPoint("LEFT", light, "RIGHT", 5, 0)
    heading:SetText(label)
    heading:SetTextColor(0.78, 0.82, 0.88)

    local value = cell:CreateFontString(nil, "OVERLAY", "GameFontNormal")
    value:SetPoint("TOPLEFT", cell, "TOPLEFT", 10, -27)
    value:SetWidth(168)
    value:SetJustifyH("LEFT")
    value:SetWordWrap(false)
    value:SetText("Waiting")
    value:SetTextColor(0.7, 0.72, 0.75)

    cell.Light = light
    cell.Value = value
    return cell
end

local function SetStatusCell(cell, value, r, g, b)
    cell.Value:SetText(value)
    cell.Value:SetTextColor(r, g, b)
    cell.Light:SetTextColor(r, g, b)
end

local function CreatePanel()
    local frame = CreateFrame("Frame", "SMZFrame", UIParent)
    frame:SetSize(610, 340)
    frame:SetPoint("TOP", UIParent, "TOP", 0, -180)
    frame:SetFrameStrata("HIGH")
    frame:EnableMouse(true)
    frame:SetMovable(true)
    frame:RegisterForDrag("LeftButton")
    frame:SetScript("OnDragStart", function(self) self:StartMoving() end)
    frame:SetScript("OnDragStop", function(self) self:StopMovingOrSizing() end)

    local background = frame:CreateTexture(nil, "BACKGROUND")
    background:SetAllPoints()
    background:SetColorTexture(0.025, 0.035, 0.055, 0.96)

    local accent = frame:CreateTexture(nil, "ARTWORK")
    accent:SetPoint("TOPLEFT", frame, "TOPLEFT", 0, 0)
    accent:SetPoint("TOPRIGHT", frame, "TOPRIGHT", 0, 0)
    accent:SetHeight(4)
    accent:SetColorTexture(0.12, 0.55, 0.82, 1)

    local title = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalLarge")
    title:SetPoint("TOPLEFT", frame, "TOPLEFT", 12, -11)
    title:SetText("SMZ  |  LIVE STATUS")

    local subtitle = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    subtitle:SetPoint("TOPLEFT", title, "BOTTOMLEFT", 0, -5)
    subtitle:SetText("Green = available  |  Amber = waiting/context  |  Red = unavailable  |  Gray = not connected")
    subtitle:SetTextColor(0.72, 0.76, 0.82)

    frame.WorldCell = CreateStatusCell(frame, "WORLD", 12, -54)
    frame.InstanceCell = CreateStatusCell(frame, "INSTANCE", 210, -54)
    frame.PositionCell = CreateStatusCell(frame, "POSITION", 408, -54)
    frame.FacingCell = CreateStatusCell(frame, "FACING", 12, -110)
    frame.FreshnessCell = CreateStatusCell(frame, "SAMPLE", 210, -110)
    frame.BridgeCell = CreateStatusCell(frame, "MIRRORMASTER / PICO", 408, -110)

    local coordinates = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    coordinates:SetPoint("TOPLEFT", frame, "TOPLEFT", 14, -171)
    coordinates:SetWidth(582)
    coordinates:SetJustifyH("LEFT")
    coordinates:SetText("Coordinates: waiting for a sample")
    frame.CoordinateText = coordinates

    local note = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    note:SetPoint("TOPLEFT", coordinates, "BOTTOMLEFT", 0, -5)
    note:SetText("Create SMZLIVE for macro test; Test C_Log sends one diagnostic marker.")
    note:SetTextColor(1, 0.75, 0.25)
    frame.NoteText = note

    local exportText = frame:CreateFontString(nil, "OVERLAY", "GameFontNormal")
    exportText:SetPoint("TOPLEFT", frame, "TOPLEFT", 14, -220)
    exportText:SetWidth(582)
    exportText:SetJustifyH("LEFT")
    exportText:SetWordWrap(false)
    exportText:SetText("SMZDATA waiting")
    exportText:SetTextColor(0.95, 0.97, 1)
    frame.ExportText = exportText

    local macroEnableButton = CreateFrame("Button", nil, frame, "UIPanelButtonTemplate")
    macroEnableButton:SetSize(96, 24)
    macroEnableButton:SetPoint("TOPLEFT", frame, "TOPLEFT", 14, -258)
    macroEnableButton:SetText("Enable")
    macroEnableButton:SetScript("OnClick", function()
        SetMacroOutputEnabled(true)
    end)
    frame.MacroEnableButton = macroEnableButton

    local macroDisableButton = CreateFrame("Button", nil, frame, "UIPanelButtonTemplate")
    macroDisableButton:SetSize(96, 24)
    macroDisableButton:SetPoint("LEFT", macroEnableButton, "RIGHT", 6, 0)
    macroDisableButton:SetText("Disable")
    macroDisableButton:SetScript("OnClick", function()
        SetMacroOutputEnabled(false)
    end)
    frame.MacroDisableButton = macroDisableButton

    local logProbeButton = CreateFrame("Button", nil, frame, "UIPanelButtonTemplate")
    logProbeButton:SetSize(96, 24)
    logProbeButton:SetPoint("LEFT", macroDisableButton, "RIGHT", 6, 0)
    logProbeButton:SetText("Test C_Log")
    logProbeButton:SetScript("OnClick", RunLogProbe)
    frame.LogProbeButton = logProbeButton

    local macroOutputStatus = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    macroOutputStatus:SetPoint("LEFT", logProbeButton, "RIGHT", 10, 0)
    macroOutputStatus:SetWidth(270)
    macroOutputStatus:SetJustifyH("LEFT")
    macroOutputStatus:SetText("Macro-file test output: OFF")
    macroOutputStatus:SetTextColor(0.72, 0.76, 0.82)
    frame.MacroOutputStatus = macroOutputStatus

    local logProbeStatus = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    logProbeStatus:SetPoint("TOPLEFT", frame, "TOPLEFT", 14, -290)
    logProbeStatus:SetWidth(582)
    logProbeStatus:SetJustifyH("LEFT")
    logProbeStatus:SetText(state.logProbeStatus)
    logProbeStatus:SetTextColor(0.72, 0.76, 0.82)
    frame.LogProbeStatus = logProbeStatus

    local closeButton = CreateFrame("Button", nil, frame, "UIPanelCloseButton")
    closeButton:SetPoint("TOPRIGHT", frame, "TOPRIGHT", -2, -2)
    closeButton:SetScript("OnClick", function() frame:Hide() end)

    frame:SetClampedToScreen(true)
    frame:Hide()
    return frame
end
panel = CreatePanel()

UpdatePanel = function()
    if not panel:IsShown() then
        return
    end

    panel.LogProbeStatus:SetText(state.logProbeStatus)

    local macroEnabled = state.macroOutputEnabled == true
    panel.MacroEnableButton:SetEnabled(not macroEnabled)
    panel.MacroDisableButton:SetEnabled(macroEnabled)
    if macroEnabled then
        panel.MacroOutputStatus:SetText("Macro-file test output: ON (out-of-combat updates only)")
        panel.MacroOutputStatus:SetTextColor(1, 0.75, 0.25)
    else
        panel.MacroOutputStatus:SetText("Macro-file test output: OFF")
        panel.MacroOutputStatus:SetTextColor(0.72, 0.76, 0.82)
    end

    local snapshot = state.snapshot
    if not snapshot then
        SetStatusCell(panel.WorldCell, "WAITING FOR LOGIN", 1, 0.78, 0.2)
        SetStatusCell(panel.InstanceCell, "UNKNOWN", 1, 0.68, 0.2)
        SetStatusCell(panel.PositionCell, "NO SAMPLE", 1, 0.68, 0.2)
        SetStatusCell(panel.FacingCell, "NO SAMPLE", 1, 0.68, 0.2)
        SetStatusCell(panel.FreshnessCell, "NO SAMPLE", 1, 0.68, 0.2)
        SetStatusCell(panel.BridgeCell, "NOT CONNECTED", 0.62, 0.66, 0.7)
        panel.CoordinateText:SetText("Coordinates: no sample yet")
        return
    end

    if snapshot.inWorld then
        SetStatusCell(panel.WorldCell, "IN WORLD", 0.35, 0.9, 0.45)
    else
        SetStatusCell(panel.WorldCell, "NOT IN WORLD", 1, 0.72, 0.2)
    end

    if not snapshot.instanceKnown then
        SetStatusCell(panel.InstanceCell, "UNKNOWN", 1, 0.68, 0.2)
    elseif snapshot.inInstance then
        SetStatusCell(panel.InstanceCell, "IN: " .. tostring(snapshot.instanceType), 1, 0.72, 0.2)
    else
        SetStatusCell(panel.InstanceCell, "OUTSIDE INSTANCE", 0.35, 0.9, 0.45)
    end

    if snapshot.position2DValid then
        SetStatusCell(panel.PositionCell, "2D POSITION OK", 0.35, 0.9, 0.45)
        panel.CoordinateText:SetText(string.format(
            "Coordinates: map %s  |  X %s  |  Y %s  |  Z %s (Retail placeholder, not 3D)",
            tostring(snapshot.mapID), FormatNumber(snapshot.x, 2),
            FormatNumber(snapshot.y, 2), FormatNumber(snapshot.z, 2)))
    elseif not snapshot.inWorld then
        SetStatusCell(panel.PositionCell, "WAITING FOR WORLD", 1, 0.72, 0.2)
        panel.CoordinateText:SetText("Coordinates: unavailable until the character enters the world")
    elseif snapshot.inInstance then
        SetStatusCell(panel.PositionCell, "UNAVAILABLE HERE", 1, 0.35, 0.35)
        panel.CoordinateText:SetText("Coordinates: Retail UnitPosition did not provide a valid position")
    else
        SetStatusCell(panel.PositionCell, "NO POSITION DATA", 1, 0.35, 0.35)
        panel.CoordinateText:SetText("Coordinates: API returned no valid position")
    end

    if snapshot.facingValid then
        SetStatusCell(panel.FacingCell, "LIVE  " .. FormatNumber(snapshot.facingDegrees, 1) .. " deg", 0.35, 0.9, 0.45)
    else
        SetStatusCell(panel.FacingCell, "UNAVAILABLE", 1, 0.68, 0.2)
    end

    local ageMs = math.max(0, (GetTime() - snapshot.sampleTime) * 1000)
    if ageMs <= 250 then
        SetStatusCell(panel.FreshnessCell,
            string.format("LIVE  #%d  %.0f ms", snapshot.sequence, ageMs), 0.35, 0.9, 0.45)
    elseif ageMs <= 1000 then
        SetStatusCell(panel.FreshnessCell,
            string.format("DELAYED  %.0f ms", ageMs), 1, 0.72, 0.2)
    else
        SetStatusCell(panel.FreshnessCell,
            string.format("STALE  %.0f ms", ageMs), 1, 0.35, 0.35)
    end

    -- This is deliberately gray until a real MirrorMaster/Pico transport exists.
    SetStatusCell(panel.BridgeCell, "NOT CONNECTED", 0.62, 0.66, 0.7)
end

local function PositionMinimapButton()
    if not minimapButton or not Minimap then
        return
    end
    local angle = math.rad((settings and settings.minimapAngle) or 225)
    local radius = math.min(Minimap:GetWidth(), Minimap:GetHeight()) * 0.5 + 8
    minimapButton:ClearAllPoints()
    minimapButton:SetPoint("CENTER", Minimap, "CENTER",
        math.cos(angle) * radius, math.sin(angle) * radius)
end

local function UpdateMinimapButtonVisibility()
    if not minimapButton then
        return
    end
    if settings and settings.showMinimapButton then
        PositionMinimapButton()
        minimapButton:Show()
    else
        minimapButton:Hide()
    end
end

local function TogglePanel()
    if panel:IsShown() then
        panel:Hide()
    else
        panel:Show()
        UpdatePanel()
    end
end

local function CreateOptionsFrame()
    if optionsFrame then
        return optionsFrame
    end

    local frame = CreateFrame("Frame", "SMZOptionsFrame", UIParent)
    frame:SetSize(360, 170)
    frame:SetPoint("CENTER", UIParent, "CENTER", 0, 0)
    frame:SetFrameStrata("DIALOG")
    frame:EnableMouse(true)
    frame:SetMovable(true)
    frame:RegisterForDrag("LeftButton")
    frame:SetScript("OnDragStart", function(self) self:StartMoving() end)
    frame:SetScript("OnDragStop", function(self) self:StopMovingOrSizing() end)
    frame:SetClampedToScreen(true)

    local background = frame:CreateTexture(nil, "BACKGROUND")
    background:SetAllPoints()
    background:SetColorTexture(0.035, 0.045, 0.065, 0.98)

    local accent = frame:CreateTexture(nil, "ARTWORK")
    accent:SetPoint("TOPLEFT", frame, "TOPLEFT", 0, 0)
    accent:SetPoint("TOPRIGHT", frame, "TOPRIGHT", 0, 0)
    accent:SetHeight(4)
    accent:SetColorTexture(0.12, 0.55, 0.82, 1)

    local title = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalLarge")
    title:SetPoint("TOPLEFT", frame, "TOPLEFT", 14, -14)
    title:SetText("SMZ SETTINGS")

    local closeButton = CreateFrame("Button", nil, frame, "UIPanelCloseButton")
    closeButton:SetPoint("TOPRIGHT", frame, "TOPRIGHT", -2, -2)
    closeButton:SetScript("OnClick", function() frame:Hide() end)

    local function AddCheckbox(label, y, getValue, setValue)
        local check = CreateFrame("CheckButton", nil, frame, "UICheckButtonTemplate")
        check:SetPoint("TOPLEFT", frame, "TOPLEFT", 12, y)
        check:SetChecked(getValue())
        check:SetScript("OnClick", function(self)
            setValue(self:GetChecked() == true)
        end)

        local text = frame:CreateFontString(nil, "OVERLAY", "GameFontNormal")
        text:SetPoint("LEFT", check, "RIGHT", 3, 0)
        text:SetText(label)
        text:SetTextColor(0.9, 0.92, 0.96)
        return check
    end

    AddCheckbox("Show minimap button", -54,
        function() return settings.showMinimapButton end,
        function(value)
            settings.showMinimapButton = value
            UpdateMinimapButtonVisibility()
        end)

    AddCheckbox("Show status window when logging in", -92,
        function() return settings.showPanelOnLogin end,
        function(value) settings.showPanelOnLogin = value end)

    local hint = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    hint:SetPoint("BOTTOMLEFT", frame, "BOTTOMLEFT", 14, 12)
    hint:SetText("Minimap: left-click opens status; right-click opens settings; drag to move.")
    hint:SetTextColor(0.72, 0.76, 0.82)

    frame:Hide()
    optionsFrame = frame
    return frame
end

local function ToggleOptions()
    if not optionsFrame then
        return
    end
    if optionsFrame:IsShown() then
        optionsFrame:Hide()
    else
        optionsFrame:Show()
    end
end

local function UpdateMinimapAngleFromCursor()
    if not minimapButton or not Minimap or not settings then
        return
    end
    local centerX, centerY = Minimap:GetCenter()
    if not centerX or not centerY then
        return
    end
    local scale = UIParent:GetEffectiveScale()
    local cursorX, cursorY = GetCursorPosition()
    local angle = math.deg(math.atan2(cursorY / scale - centerY, cursorX / scale - centerX))
    if angle < 0 then
        angle = angle + 360
    end
    settings.minimapAngle = angle
    PositionMinimapButton()
end

local function CreateMinimapButton()
    if minimapButton or not Minimap then
        return minimapButton
    end

    local button = CreateFrame("Button", "SMZMinimapButton", Minimap)
    button:SetSize(32, 32)
    button:SetFrameStrata("MEDIUM")
    button:SetFrameLevel(Minimap:GetFrameLevel() + 8)
    button:EnableMouse(true)
    button:RegisterForClicks("AnyUp")
    button:RegisterForDrag("LeftButton")

    local icon = button:CreateTexture(nil, "BACKGROUND")
    icon:SetTexture("Interface\\Icons\\INV_Misc_Map_01")
    icon:SetSize(18, 18)
    icon:SetPoint("CENTER", button, "CENTER", 0, 0)
    icon:SetTexCoord(0.08, 0.92, 0.08, 0.92)

    local border = button:CreateTexture(nil, "OVERLAY")
    border:SetTexture("Interface\\Minimap\\MiniMap-TrackingBorder")
    border:SetAllPoints(button)

    button:SetHighlightTexture("Interface\\Minimap\\UI-Minimap-ZoomButton-Highlight")
    button:SetScript("OnClick", function(self, mouseButton)
        if self.wasDragged then
            return
        elseif mouseButton == "RightButton" then
            ToggleOptions()
        else
            TogglePanel()
        end
    end)
    button:SetScript("OnDragStart", function(self)
        self.isDragging = true
        self.wasDragged = true
        self:SetScript("OnUpdate", UpdateMinimapAngleFromCursor)
    end)
    button:SetScript("OnDragStop", function(self)
        self.isDragging = false
        self:SetScript("OnUpdate", nil)
        UpdateMinimapAngleFromCursor()
        C_Timer.After(0.2, function()
            if minimapButton then
                minimapButton.wasDragged = false
            end
        end)
    end)
    button:SetScript("OnEnter", function(self)
        GameTooltip:SetOwner(self, "ANCHOR_LEFT")
        GameTooltip:AddLine("SMZ", 0.3, 0.75, 1)
        GameTooltip:AddLine("Left-click: show or hide status", 1, 1, 1)
        GameTooltip:AddLine("Right-click: settings", 1, 1, 1)
        GameTooltip:AddLine("Drag: move around minimap", 0.8, 0.8, 0.8)
        GameTooltip:Show()
    end)
    button:SetScript("OnLeave", function() GameTooltip:Hide() end)

    minimapButton = button
    PositionMinimapButton()
    return button
end

local function InitializeSettings()
    if settings then
        return
    end
    local saved = _G.SMZDB
    if type(saved) ~= "table" then
        saved = {}
        _G.SMZDB = saved
    end
    if saved.showMinimapButton == nil then
        saved.showMinimapButton = true
    end
    if saved.showPanelOnLogin == nil then
        saved.showPanelOnLogin = false
    end
    if type(saved.minimapAngle) ~= "number" then
        saved.minimapAngle = 225
    end
    settings = saved

    CreateOptionsFrame()
    CreateMinimapButton()
    UpdateMinimapButtonVisibility()
end

local function StartSampling()
    if state.ticker then
        return
    end
    Sample()
    state.ticker = C_Timer.NewTicker(SAMPLE_INTERVAL, function()
        Sample()
    end)
    if not state.macroTicker then
        state.macroTicker = C_Timer.NewTicker(MACRO_UPDATE_INTERVAL, UpdateMacroOutput)
    end
    panel:SetScript("OnUpdate", function(self, elapsed)
        state.displayElapsed = state.displayElapsed + elapsed
        if state.displayElapsed >= DISPLAY_INTERVAL then
            state.displayElapsed = 0
            UpdatePanel()
        end
    end)
end

local function StopSampling()
    if state.ticker then
        state.ticker:Cancel()
        state.ticker = nil
    end
    if state.macroTicker then
        state.macroTicker:Cancel()
        state.macroTicker = nil
    end
end

local function PrintStatus()
    local snapshot = state.snapshot or Sample()
    local context = snapshot.instanceKnown
        and (snapshot.inInstance and ("instance/" .. tostring(snapshot.instanceType)) or "outdoor")
        or "unknown"
    local positionText = snapshot.position2DValid
        and string.format("map=%s x=%.2f y=%.2f z=%s", tostring(snapshot.mapID), snapshot.x, snapshot.y, FormatNumber(snapshot.z, 2))
        or "position=unavailable"
    local facingText = snapshot.facingValid
        and string.format("facing=%.2fdeg", snapshot.facingDegrees)
        or "facing=unavailable"
    print(string.format("SMZ sample #%d | %s | %s | %s | transport=local-only",
        snapshot.sequence, context, positionText, facingText))
end

_G.SMZCoord = {
    GetSnapshot = function()
        return state.snapshot
    end,
    RegisterListener = function(callback)
        if type(callback) ~= "function" then
            return false
        end
        state.listeners[#state.listeners + 1] = callback
        return true
    end,
    Version = 1,
}

SLASH_SMZCOORD1 = "/smzcoord"
SlashCmdList.SMZCOORD = function(message)
    local command = (message or ""):lower():match("^%s*(%S*)") or ""
    if command == "show" then
        panel:Show()
        UpdatePanel()
    elseif command == "toggle" then
        TogglePanel()
    elseif command == "options" or command == "config" then
        ToggleOptions()
    elseif command == "hide" then
        panel:Hide()
    elseif command == "status" then
        PrintStatus()
    elseif command == "sample" then
        Sample()
        PrintStatus()
    elseif command == "macro" then
        local action = (message or ""):lower():match("^%s*%S+%s*(%S*)") or ""
        if action == "on" then
            SetMacroOutputEnabled(true)
        elseif action == "off" then
            SetMacroOutputEnabled(false)
        else
            print("SMZ: macro output is " .. (state.macroOutputEnabled and "ON" or "OFF") .. ". Use the Enable/Disable buttons in the status window or /smzcoord macro on|off.")
        end
    else
        print("SMZ: /smzcoord [show|hide|toggle|options|status|sample|macro on|off]")
    end
end

local events = CreateFrame("Frame")
events:RegisterEvent("ADDON_LOADED")
events:RegisterEvent("PLAYER_LOGIN")
events:RegisterEvent("PLAYER_ENTERING_WORLD")
events:RegisterEvent("PLAYER_LOGOUT")
events:RegisterEvent("ZONE_CHANGED_NEW_AREA")
events:RegisterEvent("PLAYER_MAP_CHANGED")
events:SetScript("OnEvent", function(_, event, addonName)
    if event == "ADDON_LOADED" then
        if addonName == ADDON_NAME then
            InitializeSettings()
        end
        return
    end
    if event == "PLAYER_LOGOUT" then
        StopSampling()
        return
    end
    if event == "PLAYER_LOGIN" or event == "PLAYER_ENTERING_WORLD" then
        StartSampling()
        if event == "PLAYER_LOGIN" and settings and settings.showPanelOnLogin then
            panel:Show()
            UpdatePanel()
        end
    elseif state.ticker then
        Sample()
        UpdatePanel()
    end
end)

