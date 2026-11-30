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

local function CreatePanel()
    local frame = CreateFrame("Frame", "SMZCoordTelemetryFrame", UIParent)
    frame:SetSize(430, 132)
    frame:SetPoint("TOP", UIParent, "TOP", 0, -180)
    frame:SetFrameStrata("HIGH")
    frame:EnableMouse(true)
    frame:SetMovable(true)
    frame:RegisterForDrag("LeftButton")
    frame:SetScript("OnDragStart", function(self) self:StartMoving() end)
    frame:SetScript("OnDragStop", function(self) self:StopMovingOrSizing() end)

    local background = frame:CreateTexture(nil, "BACKGROUND")
    background:SetAllPoints()
    background:SetColorTexture(0.025, 0.035, 0.055, 0.94)

    local accent = frame:CreateTexture(nil, "ARTWORK")
    accent:SetPoint("TOPLEFT", frame, "TOPLEFT", 0, 0)
    accent:SetPoint("TOPRIGHT", frame, "TOPRIGHT", 0, 0)
    accent:SetHeight(4)
    accent:SetColorTexture(0.12, 0.55, 0.82, 1)

    local title = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalLarge")
    title:SetPoint("TOPLEFT", frame, "TOPLEFT", 12, -12)
    title:SetText("SMZ Coordinate Telemetry — LOCAL SAMPLE")

    local context = frame:CreateFontString(nil, "OVERLAY", "GameFontNormal")
    context:SetPoint("TOPLEFT", title, "BOTTOMLEFT", 0, -9)
    context:SetWidth(406)
    context:SetJustifyH("LEFT")

    local position = frame:CreateFontString(nil, "OVERLAY", "GameFontNormal")
    position:SetPoint("TOPLEFT", context, "BOTTOMLEFT", 0, -5)
    position:SetWidth(406)
    position:SetJustifyH("LEFT")

    local facing = frame:CreateFontString(nil, "OVERLAY", "GameFontNormal")
    facing:SetPoint("TOPLEFT", position, "BOTTOMLEFT", 0, -5)
    facing:SetWidth(406)
    facing:SetJustifyH("LEFT")

    local transport = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    transport:SetPoint("TOPLEFT", facing, "BOTTOMLEFT", 0, -5)
    transport:SetWidth(406)
    transport:SetJustifyH("LEFT")
    transport:SetTextColor(1, 0.75, 0.25)

    frame.ContextText = context
    frame.PositionText = position
    frame.FacingText = facing
    frame.TransportText = transport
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
        panel.ContextText:SetText("Context: waiting for PLAYER_LOGIN")
        panel.ContextText:SetTextColor(1, 0.8, 0.2)
        panel.PositionText:SetText("Position: no sample yet")
        panel.FacingText:SetText("Facing: no sample yet")
        panel.TransportText:SetText("Transport: not connected — addon local sample only")
        return
    end

    if not snapshot.inWorld then
        panel.ContextText:SetText("Context: NOT IN WORLD / waiting for login")
        panel.ContextText:SetTextColor(1, 0.8, 0.2)
    elseif not snapshot.instanceKnown then
        panel.ContextText:SetText("Context: UNKNOWN (instance API unavailable)")
        panel.ContextText:SetTextColor(1, 0.55, 0.2)
    elseif snapshot.inInstance then
        panel.ContextText:SetText("Context: IN INSTANCE (" .. tostring(snapshot.instanceType) .. ")")
        panel.ContextText:SetTextColor(1, 0.7, 0.15)
    else
        panel.ContextText:SetText("Context: OUTSIDE INSTANCE")
        panel.ContextText:SetTextColor(0.35, 0.9, 0.45)
    end

    if snapshot.position2DValid then
        panel.PositionText:SetText(string.format(
            "Position: LIVE  map=%s  x=%s  y=%s  z=%s (Retail placeholder)",
            tostring(snapshot.mapID), FormatNumber(snapshot.x, 2),
            FormatNumber(snapshot.y, 2), FormatNumber(snapshot.z, 2)))
        panel.PositionText:SetTextColor(0.35, 0.9, 0.45)
    elseif not snapshot.inWorld then
        panel.PositionText:SetText("Position: waiting for player to enter the world")
        panel.PositionText:SetTextColor(1, 0.8, 0.2)
    elseif snapshot.inInstance then
        panel.PositionText:SetText("Position: UNAVAILABLE from Retail UnitPosition in this instance")
        panel.PositionText:SetTextColor(1, 0.55, 0.2)
    else
        panel.PositionText:SetText("Position: UNAVAILABLE (not in world or API returned nil)")
        panel.PositionText:SetTextColor(1, 0.35, 0.35)
    end

    if snapshot.facingValid then
        panel.FacingText:SetText("Character facing: LIVE  " .. FormatNumber(snapshot.facingDegrees, 2) .. "°")
        panel.FacingText:SetTextColor(0.35, 0.9, 0.45)
    else
        panel.FacingText:SetText("Character facing: UNAVAILABLE")
        panel.FacingText:SetTextColor(1, 0.55, 0.2)
    end

    local ageMs = math.max(0, (GetTime() - snapshot.sampleTime) * 1000)
    panel.TransportText:SetText(string.format(
        "Sample: %d  age: %.0f ms  rate: 20 Hz  |  Pico/MirrorMaster: NOT CONNECTED",
        snapshot.sequence, ageMs))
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
    elseif command == "hide" then
        panel:Hide()
    elseif command == "status" then
        PrintStatus()
    elseif command == "sample" then
        Sample()
        PrintStatus()
    else
        print("SMZCoord: /smzcoord [show|hide|status|sample]")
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
