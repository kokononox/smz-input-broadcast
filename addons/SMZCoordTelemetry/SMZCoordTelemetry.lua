-- SMZ Coordinate Telemetry
-- Retail 12.1.5 diagnostic collector. This addon samples local API data only.
-- Retail addons cannot write to USB/serial or open sockets; MirrorMaster transport
-- must be implemented outside this file.

local ADDON_NAME = ...
local SAMPLE_INTERVAL = 0.05       -- 20 Hz telemetry sampling
local DISPLAY_INTERVAL = 0.10      -- 10 Hz status panel refresh
local TWO_PI = 2 * math.pi

local state = {
    sequence = 0,
    snapshot = nil,
    listeners = {},
    ticker = nil,
    displayElapsed = 0,
}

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

    for i = 1, #state.listeners do
        local listener = state.listeners[i]
        local ok, err = pcall(listener, snapshot)
        if not ok and DEFAULT_CHAT_FRAME then
            DEFAULT_CHAT_FRAME:AddMessage("SMZ telemetry listener error: " .. tostring(err))
        end
    end

    return snapshot
end

local function FormatNumber(value, decimals)
    if type(value) ~= "number" then
        return "—"
    end
    return string.format("%.*f", decimals or 2, value)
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
    local frame = CreateFrame("Frame", "SMZCoordTelemetryFrame", UIParent)
    frame:SetSize(610, 238)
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
    title:SetText("SMZ TELEMETRY  |  LIVE STATUS")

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
    note:SetText("Collector only: local game data; no live bridge is connected.")
    note:SetTextColor(1, 0.75, 0.25)
    frame.NoteText = note

    frame:Hide()
    return frame
end
local panel = CreatePanel()

local function UpdatePanel()
    if not panel:IsShown() then
        return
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
local function StartSampling()
    if state.ticker then
        return
    end
    Sample()
    state.ticker = C_Timer.NewTicker(SAMPLE_INTERVAL, function()
        Sample()
    end)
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
    print(string.format("SMZ telemetry #%d | %s | %s | %s | transport=local-only",
        snapshot.sequence, context, positionText, facingText))
end

_G.SMZCoordTelemetry = {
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

SLASH_SMZCOORDTELEMETRY1 = "/smzcoord"
SlashCmdList.SMZCOORDTELEMETRY = function(message)
    local command = (message or ""):lower():match("^%s*(%S*)") or ""
    if command == "show" then
        panel:Show()
        UpdatePanel()
    elseif command == "toggle" then
        if panel:IsShown() then panel:Hide() else panel:Show(); UpdatePanel() end
    elseif command == "hide" then
        panel:Hide()
    elseif command == "status" then
        PrintStatus()
    elseif command == "sample" then
        Sample()
        PrintStatus()
    else
        print("SMZCoord: /smzcoord [show|hide|toggle|status|sample]")
    end
end

local events = CreateFrame("Frame")
events:RegisterEvent("PLAYER_LOGIN")
events:RegisterEvent("PLAYER_ENTERING_WORLD")
events:RegisterEvent("PLAYER_LOGOUT")
events:RegisterEvent("ZONE_CHANGED_NEW_AREA")
events:RegisterEvent("PLAYER_MAP_CHANGED")
events:SetScript("OnEvent", function(_, event)
    if event == "PLAYER_LOGOUT" then
        StopSampling()
        return
    end
    if event == "PLAYER_LOGIN" or event == "PLAYER_ENTERING_WORLD" then
        StartSampling()
    elseif state.ticker then
        Sample()
        UpdatePanel()
    end
end)
