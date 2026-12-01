using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Drawing;
using System.Text.Json;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Threading;
using System.Collections.Concurrent;

namespace Smz.MirrorMaster;

internal sealed class MainForm : Form
{
    private const int WmInput = 0x00FF;
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x534D;
    private const int UserHotkeyIdBase = 0x5600;
    private const uint RidInput = 0x10000003;
    private const uint RidevRemove = 0x00000001;
    private const uint RidevInputSink = 0x00000100;
    private const uint RiKeyBreak = 0x0001;
    private const uint RiKeyE0 = 0x0002;
    private const uint RiKeyE1 = 0x0004;
    private const uint MouseMoveAbsolute = 0x0001;
    private const uint MouseVirtualDesktop = 0x0002;
    private const ushort LeftDown = 0x0001, LeftUp = 0x0002;
    private const ushort RightDown = 0x0004, RightUp = 0x0008;
    private const ushort MiddleDown = 0x0010, MiddleUp = 0x0020;
    private const ushort Button4Down = 0x0040, Button4Up = 0x0080;
    private const ushort Button5Down = 0x0100, Button5Up = 0x0200;
    private const ushort Wheel = 0x0400, HorizontalWheel = 0x0800;
    private const uint ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004, ModNoRepeat = 0x4000;
    private const uint VkF12 = 0x7B;

    private readonly ComboBox _ports = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly Button _refresh = new() { Text = "Refresh ports", AutoSize = true };
    private readonly Button _connect = new() { Text = "Connect", AutoSize = true };
    private readonly Button _start = new() { Text = "Start broadcast", AutoSize = true, Enabled = false };
    private readonly Button _stop = new() { Text = "STOP / release", AutoSize = true, Enabled = false };
    private readonly Button _selectSmzLine = new() { Text = "Select SMZDATA line", AutoSize = true };
    private readonly Button _clearSmzLine = new() { Text = "Clear screen source", AutoSize = true };
    private readonly Button _selectMacroFile = new() { Text = "Select macro file…", AutoSize = true };
    private readonly Button _clearMacroFile = new() { Text = "Clear macro source", AutoSize = true };
    private readonly Button _configureHotkeys = new() { Text = "Hotkeys…", AutoSize = true };
    private readonly Label _smzSourceStatus = new()
    {
        AutoSize = true,
        MaximumSize = new Size(760, 0),
        Text = "SMZ screen source: not selected"
    };
    private readonly Label _status = new() { AutoSize = true, Text = "Disconnected" };
    private readonly Label _warning = new()
    {
        AutoSize = true,
        MaximumSize = new Size(840, 0),
        Text = "Broadcast is off. Choose the visible SMZDATA row or select WoW's macro cache file for the non-OCR test. Macro output updates only out of combat. C:\\temp\\smz_coords.txt remains available. Ctrl+Shift+F12 is the emergency stop."
    };

    private SerialPort? _serial;
    private MirrorTransport? _transport;
    private IntPtr _rawBuffer;
    private volatile bool _capturing;
    private readonly bool[] _keysDown = new bool[256];
    private byte _modifiers;
    private byte _mouseButtons;
    private bool _absolutePositionReady;
    private bool _emergencyStopHotkeyRegistered;
    private int _absoluteX, _absoluteY;
    private const string CoordinateSourcePath = @"C:\temp\smz_coords.txt";
    private readonly object _coordinateLock = new();
    private FileSystemWatcher? _coordinateWatcher;
    private System.Windows.Forms.Timer? _coordinateRefreshTimer;
    private int? _lastCoordinateMapId, _lastCoordinateX, _lastCoordinateY, _lastCoordinateZ;
    private readonly object _smzDataLock = new();
    private Rectangle? _smzCaptureRegion;
    private string? _macroFilePath;
    private SmzScreenSample? _latestMacroSample;
    private int? _lastForwardedMacroSequence;
    private ScreenOcrReader? _smzOcrReader;
    private System.Windows.Forms.Timer? _smzOcrTimer;
    private SmzScreenSample? _latestSmzSample;
    private int? _lastForwardedSmzSequence;
    private int _smzReadInProgress;
    private static readonly TimeSpan SmzScreenSampleMaxAge = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan SmzMacroSampleMaxAge = TimeSpan.FromMilliseconds(1500);
    private Dictionary<ProgramHotkeyAction, Keys> _hotkeyBindings = HotkeySettingsForm.CreateDefaults();
    private readonly Dictionary<int, ProgramHotkeyAction> _registeredUserHotkeys = new();
    private static string HotkeySettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SMZ", "MirrorMaster.settings.json");

    public MainForm()
    {
        Text = "SMZ Mirror Master";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(760, 270);
        ClientSize = new Size(940, 310);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 5,
            AutoSize = false
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var connection = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        connection.Controls.Add(new Label { Text = "Pico master COM:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
        connection.Controls.Add(_ports);
        connection.Controls.Add(_refresh);
        connection.Controls.Add(_connect);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        actions.Controls.Add(_start);
        actions.Controls.Add(_stop);
        var screenSource = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        screenSource.Controls.Add(_selectSmzLine);
        screenSource.Controls.Add(_clearSmzLine);
        screenSource.Controls.Add(_selectMacroFile);
        screenSource.Controls.Add(_clearMacroFile);
        screenSource.Controls.Add(_configureHotkeys);
        screenSource.Controls.Add(_smzSourceStatus);
        root.Controls.Add(connection, 0, 0);
        root.Controls.Add(actions, 0, 1);
        root.Controls.Add(screenSource, 0, 2);
        root.Controls.Add(_status, 0, 3);
        root.Controls.Add(_warning, 0, 4);
        Controls.Add(root);

        _refresh.Click += (_, _) => RefreshPorts();
        _connect.Click += (_, _) => ToggleConnection();
        _start.Click += (_, _) => StartBroadcast();
        _stop.Click += (_, _) => StopBroadcast();
        _selectSmzLine.Click += (_, _) => SelectSmzLine();
        _clearSmzLine.Click += (_, _) => ClearSmzLine();
        _selectMacroFile.Click += (_, _) => SelectMacroFile();
        _clearMacroFile.Click += (_, _) => ClearMacroFile();
        _configureHotkeys.Click += (_, _) => ConfigureHotkeys();
        Shown += (_, _) => RefreshPorts();
        FormClosing += (_, _) =>
        {
            UnregisterConfiguredHotkeys();
            Disconnect();
        };
        _rawBuffer = Marshal.AllocHGlobal(256);
        InitializeSmzScreenSource();
        InitializeCoordinateSource();
        LoadHotkeys();
        if (RegisterConfiguredHotkeys() is string hotkeyWarning) SetStatus(hotkeyWarning);
    }

    private void RefreshPorts()
    {
        string? selected = _ports.SelectedItem as string;
        _ports.Items.Clear();
        try
        {
            foreach (string name in SerialPort.GetPortNames().OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                _ports.Items.Add(name);
        }
        catch (Exception ex)
        {
            SetStatus("Could not enumerate COM ports: " + ex.Message);
        }
        if (selected is not null && _ports.Items.Contains(selected)) _ports.SelectedItem = selected;
        else if (_ports.Items.Count > 0) _ports.SelectedIndex = 0;
    }

    private void ToggleConnection()
    {
        if (_serial is not null)
        {
            Disconnect();
            return;
        }
        if (_ports.SelectedItem is not string portName)
        {
            SetStatus("Select the Pico master COM port first.");
            return;
        }
        try
        {
            var serial = new SerialPort(portName, 1_000_000, Parity.None, 8, StopBits.One)
            {
                DtrEnable = true,
                RtsEnable = false,
                Handshake = Handshake.None,
                ReadTimeout = 100,
                WriteTimeout = 250
            };
            serial.Open();
            _serial = serial;
            _transport = new MirrorTransport(serial, SetStatus);
            _connect.Text = "Disconnect";
            _ports.Enabled = _refresh.Enabled = false;
            _start.Enabled = true;
            SetStatus($"Connected to {portName}; broadcast is OFF.");
        }
        catch (Exception ex)
        {
            SetStatus("Connect failed: " + ex.Message);
            _serial?.Dispose();
            _serial = null;
        }
    }

    private void StartBroadcast()
    {
        if (_transport is null || _serial?.IsOpen != true || _capturing) return;
        if (GetSmzCaptureRegion().HasValue && !TryGetFreshSmzSample(out _))
        {
            SetSmzSourceStatus("Screen source is not fresh/valid yet. Keep the SMZDATA row visible and wait for a live read.", Color.DarkOrange);
            SetStatus("Broadcast was not started: waiting for a fresh, valid outdoor SMZ sample.");
            return;
        }
        if (GetMacroFilePath() is not null && !TryGetFreshMacroSample(out _))
        {
            SetSmzSourceStatus("Macro file has no fresh, valid SMZDATA payload. Enable /smzcoord macro on out of combat and wait for LIVE.", Color.DarkOrange);
            SetStatus("Broadcast was not started: waiting for a fresh macro-file sample.");
            return;
        }
        var answer = MessageBox.Show(
            "This will mirror live keyboard and mouse input to the connected client until stopped. Start only for your authorized test setup.\n\nStart broadcasting?",
            "Confirm input broadcast", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        if (!RegisterRawInput())
        {
            SetStatus("Could not register Windows Raw Input; broadcast was not started.");
            return;
        }
        Array.Clear(_keysDown);
        _modifiers = 0;
        _mouseButtons = 0;
        _absolutePositionReady = false;
        _transport.Start();
        _capturing = true;
        lock (_smzDataLock) _lastForwardedSmzSequence = null;
        SendCoordinateFile();
        bool hotkeyOk = RegisterHotKey(Handle, HotkeyId, ModControl | ModShift | ModNoRepeat, VkF12);
        _emergencyStopHotkeyRegistered = hotkeyOk;
        _start.Enabled = false;
        _stop.Enabled = true;
        SetStatus(hotkeyOk
            ? "BROADCAST ON — Ctrl+Shift+F12 or STOP / release ends it."
            : "BROADCAST ON — emergency hotkey unavailable; use STOP / release.");
    }

    private void StopBroadcast()
    {
        if (!_capturing) return;
        _capturing = false;
        UnregisterRawInput();
        if (_emergencyStopHotkeyRegistered)
        {
            UnregisterHotKey(Handle, HotkeyId);
            _emergencyStopHotkeyRegistered = false;
        }
        Array.Clear(_keysDown);
        _modifiers = 0;
        _mouseButtons = 0;
        _absolutePositionReady = false;
        _transport?.StopAndRelease();
        _start.Enabled = _serial?.IsOpen == true;
        _stop.Enabled = false;
        SetStatus("Broadcast OFF; release state sent. Client watchdog is the fallback.");
    }

    private void Disconnect()
    {
        StopBroadcast();
        if (_capturing) return;
        _transport?.Dispose();
        _transport = null;
        _serial?.Dispose();
        _serial = null;
        _connect.Text = "Connect";
        _ports.Enabled = _refresh.Enabled = true;
        _start.Enabled = _stop.Enabled = false;
        if (!IsDisposed) SetStatus("Disconnected.");
    }

    private void SetStatus(string text)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => _status.Text = text)); }
            catch (InvalidOperationException) { }
            return;
        }
        _status.Text = text;
    }

    private bool RegisterRawInput()
    {
        var devices = new[]
        {
            new RawInputDevice { UsagePage = 1, Usage = 2, Flags = RidevInputSink, Target = Handle },
            new RawInputDevice { UsagePage = 1, Usage = 6, Flags = RidevInputSink, Target = Handle }
        };
        return RegisterRawInputDevices(devices, (uint)devices.Length,
            (uint)Marshal.SizeOf<RawInputDevice>());
    }

    private static void UnregisterRawInput()
    {
        var devices = new[]
        {
            new RawInputDevice { UsagePage = 1, Usage = 2, Flags = RidevRemove, Target = IntPtr.Zero },
            new RawInputDevice { UsagePage = 1, Usage = 6, Flags = RidevRemove, Target = IntPtr.Zero }
        };
        RegisterRawInputDevices(devices, (uint)devices.Length,
            (uint)Marshal.SizeOf<RawInputDevice>());
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        foreach (var binding in _hotkeyBindings)
        {
            int id = UserHotkeyIdBase + (int)binding.Key;
            if (binding.Value != Keys.None && binding.Value == keyData &&
                !_registeredUserHotkeys.ContainsKey(id))
            {
                RunHotkeyAction(binding.Key);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RunHotkeyAction(ProgramHotkeyAction action)
    {
        switch (action)
        {
            case ProgramHotkeyAction.RefreshPorts: _refresh.PerformClick(); break;
            case ProgramHotkeyAction.ToggleConnection: _connect.PerformClick(); break;
            case ProgramHotkeyAction.StartBroadcast: _start.PerformClick(); break;
            case ProgramHotkeyAction.StopBroadcast: _stop.PerformClick(); break;
            case ProgramHotkeyAction.SelectSmzLine: _selectSmzLine.PerformClick(); break;
            case ProgramHotkeyAction.ClearSmzLine: _clearSmzLine.PerformClick(); break;
        }
    }

    private void ConfigureHotkeys()
    {
        if (_capturing)
        {
            SetStatus("Stop broadcasting before editing shortcut settings.");
            return;
        }
        UnregisterConfiguredHotkeys();
        using var dialog = new HotkeySettingsForm(_hotkeyBindings);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            if (RegisterConfiguredHotkeys() is string warning) SetStatus(warning);
            return;
        }
        _hotkeyBindings = dialog.Bindings.ToDictionary(pair => pair.Key, pair => pair.Value);
        string? saveWarning = null;
        try
        {
            string directory = Path.GetDirectoryName(HotkeySettingsPath)!;
            Directory.CreateDirectory(directory);
            var serialized = _hotkeyBindings.ToDictionary(pair => pair.Key.ToString(), pair => (int)pair.Value);
            File.WriteAllText(HotkeySettingsPath, JsonSerializer.Serialize(serialized, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            saveWarning = "Shortcuts applied for this session but could not be saved: " + ex.Message;
        }
        string? registrationWarning = RegisterConfiguredHotkeys();
        SetStatus(registrationWarning ?? saveWarning ?? "Global shortcuts saved and active.");
    }

    private string? RegisterConfiguredHotkeys()
    {
        UnregisterConfiguredHotkeys();
        var unavailable = new List<string>();
        foreach (var binding in _hotkeyBindings)
        {
            if (binding.Value == Keys.None) continue;
            int id = UserHotkeyIdBase + (int)binding.Key;
            uint modifiers = ModNoRepeat;
            if ((binding.Value & Keys.Control) != 0) modifiers |= ModControl;
            if ((binding.Value & Keys.Alt) != 0) modifiers |= ModAlt;
            if ((binding.Value & Keys.Shift) != 0) modifiers |= ModShift;
            uint virtualKey = (uint)(binding.Value & Keys.KeyCode);
            if (RegisterHotKey(Handle, id, modifiers, virtualKey))
                _registeredUserHotkeys[id] = binding.Key;
            else
                unavailable.Add(binding.Key.ToString());
        }
        return unavailable.Count == 0
            ? null
            : "Some global shortcuts are already in use and could not be registered: " + string.Join(", ", unavailable) + ".";
    }

    private void UnregisterConfiguredHotkeys()
    {
        foreach (int id in _registeredUserHotkeys.Keys)
            UnregisterHotKey(Handle, id);
        _registeredUserHotkeys.Clear();
    }

    private void LoadHotkeys()
    {
        if (!File.Exists(HotkeySettingsPath)) return;
        try
        {
            var stored = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(HotkeySettingsPath));
            if (stored is null) return;
            var loaded = HotkeySettingsForm.CreateDefaults();
            foreach (var pair in stored)
            {
                if (!Enum.TryParse(pair.Key, ignoreCase: true, out ProgramHotkeyAction action) ||
                    !Enum.IsDefined(action)) continue;
                var binding = (Keys)pair.Value;
                if (HotkeySettingsForm.IsValidBinding(binding)) loaded[action] = binding;
            }
            var active = loaded.Where(pair => pair.Value != Keys.None)
                .GroupBy(pair => pair.Value).ToArray();
            foreach (var duplicate in active.Where(group => group.Count() > 1))
                foreach (var pair in duplicate.Skip(1)) loaded[pair.Key] = Keys.None;
            _hotkeyBindings = loaded;
        }
        catch (Exception ex)
        {
            SetStatus("Saved shortcut settings could not be loaded; defaults are active: " + ex.Message);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey)
        {
            int id = m.WParam.ToInt32();
            if (id == HotkeyId)
            {
                StopBroadcast();
                return;
            }
            if (_registeredUserHotkeys.TryGetValue(id, out ProgramHotkeyAction action))
            {
                RunHotkeyAction(action);
                return;
            }
        }
        if (m.Msg == WmInput && _capturing)
            ProcessRawInput(m.LParam);
        base.WndProc(ref m);
    }

    private void ProcessRawInput(IntPtr rawHandle)
    {
        if (_rawBuffer == IntPtr.Zero) return;
        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        uint first = GetRawInputData(rawHandle, RidInput, IntPtr.Zero, ref size, headerSize);
        if (first != 0 || size < headerSize || size > 256) return;
        uint read = GetRawInputData(rawHandle, RidInput, _rawBuffer, ref size, headerSize);
        if (read == uint.MaxValue || read < headerSize) return;
        RawInputHeader header = Marshal.PtrToStructure<RawInputHeader>(_rawBuffer);
        IntPtr data = IntPtr.Add(_rawBuffer, (int)headerSize);
        if (header.Type == 0u)
            ProcessMouse(Marshal.PtrToStructure<RawMouse>(data));
        else if (header.Type == 1u)
            ProcessKeyboard(Marshal.PtrToStructure<RawKeyboard>(data));
    }

    private void ProcessKeyboard(RawKeyboard key)
    {
        if (_transport is null || key.MakeCode == 0xFF) return;
        byte usage = HidUsageFromScanCode(key.MakeCode, key.Flags);
        if (usage == 0) return;
        bool down = (key.Flags & RiKeyBreak) == 0;
        if (usage >= 0xE0 && usage <= 0xE7)
        {
            byte mask = (byte)(1 << (usage - 0xE0));
            byte next = down ? (byte)(_modifiers | mask) : (byte)(_modifiers & ~mask);
            if (next == _modifiers) return;
            _modifiers = next;
        }
        else
        {
            if (_keysDown[usage] == down) return;
            _keysDown[usage] = down;
        }
        _transport.Enqueue(BuildStateSnapshot());
    }

    private void ProcessMouse(RawMouse mouse)
    {
        if (_transport is null) return;
        int dx = mouse.LastX, dy = mouse.LastY;
        if ((mouse.Flags & MouseMoveAbsolute) != 0)
        {
            bool virtualDesktop = (mouse.Flags & MouseVirtualDesktop) != 0;
            int left = virtualDesktop ? GetSystemMetrics(76) : 0;
            int top = virtualDesktop ? GetSystemMetrics(77) : 0;
            int width = Math.Max(1, GetSystemMetrics(virtualDesktop ? 78 : 0));
            int height = Math.Max(1, GetSystemMetrics(virtualDesktop ? 79 : 1));
            int absoluteX = left + (int)((long)mouse.LastX * (width - 1) / 65535);
            int absoluteY = top + (int)((long)mouse.LastY * (height - 1) / 65535);
            if (_absolutePositionReady)
            {
                dx = absoluteX - _absoluteX;
                dy = absoluteY - _absoluteY;
            }
            else
            {
                dx = dy = 0;
                _absolutePositionReady = true;
            }
            _absoluteX = absoluteX;
            _absoluteY = absoluteY;
        }
        if (dx != 0 || dy != 0)
            _transport.Enqueue(MakeMouseMove(dx, dy));

        bool buttonsChanged = false;
        ApplyButton(mouse.ButtonFlags, LeftDown, LeftUp, 1, ref buttonsChanged);
        ApplyButton(mouse.ButtonFlags, RightDown, RightUp, 2, ref buttonsChanged);
        ApplyButton(mouse.ButtonFlags, MiddleDown, MiddleUp, 3, ref buttonsChanged);
        ApplyButton(mouse.ButtonFlags, Button4Down, Button4Up, 4, ref buttonsChanged);
        ApplyButton(mouse.ButtonFlags, Button5Down, Button5Up, 5, ref buttonsChanged);
        if (buttonsChanged) _transport.Enqueue(BuildStateSnapshot());

        if ((mouse.ButtonFlags & Wheel) != 0)
            _transport.Enqueue(MakeWheel(unchecked((short)mouse.ButtonData), 0));
        if ((mouse.ButtonFlags & HorizontalWheel) != 0)
            _transport.Enqueue(MakeWheel(unchecked((short)mouse.ButtonData), 1));
    }

    private void ApplyButton(ushort flags, ushort downFlag, ushort upFlag, int button,
                             ref bool changed)
    {
        byte mask = (byte)(1 << (button - 1));
        if ((flags & downFlag) != 0 && (_mouseButtons & mask) == 0)
        {
            _mouseButtons |= mask;
            changed = true;
        }
        if ((flags & upFlag) != 0 && (_mouseButtons & mask) != 0)
        {
            _mouseButtons &= (byte)~mask;
            changed = true;
        }
    }

    private void InitializeSmzScreenSource()
    {
        try
        {
            _smzOcrReader = new ScreenOcrReader();
            _smzSourceStatus.Text = "SMZ screen source: not selected (Windows OCR ready)";
        }
        catch (Exception ex)
        {
            _smzSourceStatus.Text = "Windows OCR unavailable: " + ex.Message;
            _smzSourceStatus.ForeColor = Color.Firebrick;
        }

        _smzOcrTimer = new System.Windows.Forms.Timer { Interval = 100 };
        _smzOcrTimer.Tick += async (_, _) => await PollSmzScreenAsync();
    }

    private void SelectSmzLine()
    {
        if (_capturing)
        {
            SetStatus("Stop broadcasting before changing the coordinate source.");
            return;
        }

        FormWindowState previousState = WindowState;
        Hide();
        Rectangle? selected = null;
        try
        {
            using var selector = new ScreenRegionSelector();
            if (selector.ShowDialog() == DialogResult.OK && selector.SelectedRegion is Rectangle pickedRegion)
                selected = pickedRegion;
        }
        catch (Exception ex)
        {
            SetSmzSourceStatus("Screen selection failed: " + ex.Message, Color.Firebrick);
        }
        finally
        {
            if (!IsDisposed)
            {
                WindowState = previousState == FormWindowState.Minimized ? FormWindowState.Normal : previousState;
                Show();
                Activate();
            }
        }

        if (selected is not Rectangle region) return;
        if (_smzOcrReader is null)
        {
            SetSmzSourceStatus("Windows OCR is unavailable. Check Windows language/OCR settings.", Color.Firebrick);
            return;
        }
        lock (_smzDataLock)
        {
            _smzCaptureRegion = region;
            _latestSmzSample = null;
            _lastForwardedSmzSequence = null;
            _macroFilePath = null;
            _latestMacroSample = null;
            _lastForwardedMacroSequence = null;
        }
        _smzOcrTimer?.Start();
        SetSmzSourceStatus($"Region selected ({region.Width}×{region.Height}); waiting for SMZDATA…", Color.DarkOrange);
    }

    private void ClearSmzLine()
    {
        if (_capturing)
        {
            SetStatus("Stop broadcasting before changing the coordinate source.");
            return;
        }
        _smzOcrTimer?.Stop();
        lock (_smzDataLock)
        {
            _smzCaptureRegion = null;
            _latestSmzSample = null;
            _lastForwardedSmzSequence = null;
        }
        SetSmzSourceStatus("SMZ screen source cleared; file input is active if available.", SystemColors.ControlText);
    }

    private void SelectMacroFile()
    {
        if (_capturing)
        {
            SetStatus("Stop broadcasting before changing the coordinate source.");
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "Select the WoW macro cache file",
            Filter = "WoW macro cache (macros-cache.txt)|macros-cache.txt|Text files (*.txt)|*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
            FileName = "macros-cache.txt"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        _smzOcrTimer?.Stop();
        lock (_smzDataLock)
        {
            _macroFilePath = dialog.FileName;
            _latestMacroSample = null;
            _lastForwardedMacroSequence = null;
            _smzCaptureRegion = null;
            _latestSmzSample = null;
            _lastForwardedSmzSequence = null;
        }
        PollMacroFile();
        UpdateSmzSourceStatus();
        SetStatus("Macro file selected. Waiting for live SMZDATA updates; the file is read-only in MirrorMaster.");
    }

    private void ClearMacroFile()
    {
        if (_capturing)
        {
            SetStatus("Stop broadcasting before changing the coordinate source.");
            return;
        }
        lock (_smzDataLock)
        {
            _macroFilePath = null;
            _latestMacroSample = null;
            _lastForwardedMacroSequence = null;
        }
        UpdateSmzSourceStatus();
        SetStatus("Macro file source cleared.");
    }

    private string? GetMacroFilePath()
    {
        lock (_smzDataLock) return _macroFilePath;
    }

    private void PollMacroFile()
    {
        string? path = GetMacroFilePath();
        if (string.IsNullOrWhiteSpace(path)) return;

        long capturedAt = Stopwatch.GetTimestamp();
        if (!SmzMacroFileReader.TryRead(path, capturedAt, out SmzScreenSample? sample) || sample is null)
            return;

        lock (_smzDataLock)
        {
            SmzScreenSample? previous = _latestMacroSample;
            if (previous is not null && previous.Sequence == sample.Sequence && previous.MapId == sample.MapId &&
                previous.XHundredths == sample.XHundredths && previous.YHundredths == sample.YHundredths &&
                previous.ZHundredths == sample.ZHundredths && previous.FacingHundredths == sample.FacingHundredths &&
                previous.InWorld == sample.InWorld && previous.InstanceKnown == sample.InstanceKnown &&
                previous.InInstance == sample.InInstance && previous.PositionValid == sample.PositionValid &&
                previous.FacingValid == sample.FacingValid)
                return;
            _latestMacroSample = sample;
        }
    }

    private Rectangle? GetSmzCaptureRegion()
    {
        lock (_smzDataLock) return _smzCaptureRegion;
    }

    private bool TryGetFreshMacroSample(out SmzScreenSample? sample)
    {
        lock (_smzDataLock) sample = _latestMacroSample;
        return sample is not null && sample.CanForward &&
               sample.AgeMilliseconds <= SmzMacroSampleMaxAge.TotalMilliseconds;
    }

    private bool TryGetFreshSmzSample(out SmzScreenSample? sample)
    {
        lock (_smzDataLock) sample = _latestSmzSample;
        return sample is not null && sample.CanForward &&
               sample.AgeMilliseconds <= SmzScreenSampleMaxAge.TotalMilliseconds;
    }

    private async Task PollSmzScreenAsync()
    {
        Rectangle? region = GetSmzCaptureRegion();
        if (region is not Rectangle captureRegion || _smzOcrReader is null ||
            Interlocked.CompareExchange(ref _smzReadInProgress, 1, 0) != 0)
            return;

        long capturedAt = Stopwatch.GetTimestamp();
        try
        {
            string text = await _smzOcrReader.ReadAsync(captureRegion);
            if (IsDisposed || !SmzScreenSample.TryParse(text, capturedAt, out SmzScreenSample? sample) || sample is null)
            {
                UpdateSmzSourceStatus();
                return;
            }

            lock (_smzDataLock)
            {
                if (_latestSmzSample?.Sequence == sample.Sequence) return;
                _latestSmzSample = sample;
            }
            UpdateSmzSourceStatus();
            if (_capturing) SendCoordinateFile();
        }
        catch (Exception ex)
        {
            if (!IsDisposed) SetSmzSourceStatus("Screen read failed: " + ex.Message, Color.Firebrick);
        }
        finally
        {
            Interlocked.Exchange(ref _smzReadInProgress, 0);
        }
    }

    private void UpdateSmzSourceStatus()
    {
        Rectangle? region = GetSmzCaptureRegion();
        if (region is null)
        {
            string? macroPath = GetMacroFilePath();
            if (macroPath is null)
            {
                SetSmzSourceStatus("SMZ source: not selected (screen OCR, macro file, or legacy coordinate file).", SystemColors.ControlText);
                return;
            }

            SmzScreenSample? macroSample;
            lock (_smzDataLock) macroSample = _latestMacroSample;
            if (macroSample is null)
            {
                SetSmzSourceStatus("Macro file selected; waiting for a valid SMZDATA payload. In WoW run /smzcoord macro on out of combat.", Color.DarkOrange);
                return;
            }
            double macroAge = macroSample.AgeMilliseconds;
            if (macroAge > SmzMacroSampleMaxAge.TotalMilliseconds)
            {
                SetSmzSourceStatus($"SMZ macro source STALE ({macroAge:F0} ms); coordinate sending is paused.", Color.Firebrick);
                return;
            }
            if (!macroSample.CanForward)
            {
                string reason = !macroSample.InWorld ? "not in world" :
                    !macroSample.InstanceKnown ? "instance state unknown" :
                    macroSample.InInstance ? "inside an instance" :
                    !macroSample.PositionValid ? "no valid 2D position" : "invalid map";
                SetSmzSourceStatus($"SMZ macro #{macroSample.Sequence} read, not forwarding: {reason}.", Color.DarkOrange);
                return;
            }

            string macroFacing = macroSample.FacingValid
                ? (macroSample.FacingHundredths / 100.0).ToString("F1", CultureInfo.InvariantCulture) + "°"
                : "n/a";
            SetSmzSourceStatus(
                $"SMZ MACRO LIVE #{macroSample.Sequence} | map {macroSample.MapId} | X {macroSample.XHundredths / 100.0:F2} | Y {macroSample.YHundredths / 100.0:F2} | facing {macroFacing} | {macroAge:F0} ms",
                Color.ForestGreen);
            return;
        }

        if (_smzOcrReader is null)
        {
            SetSmzSourceStatus("Windows OCR unavailable; screen source is disabled.", Color.Firebrick);
            return;
        }

        SmzScreenSample? sample;
        lock (_smzDataLock) sample = _latestSmzSample;
        if (sample is null)
        {
            SetSmzSourceStatus("Selected; waiting for a readable SMZDATA row…", Color.DarkOrange);
            return;
        }

        double age = sample.AgeMilliseconds;
        if (age > SmzScreenSampleMaxAge.TotalMilliseconds)
        {
            SetSmzSourceStatus($"SMZ source STALE ({age:F0} ms); coordinate sending is paused.", Color.Firebrick);
            return;
        }
        if (!sample.CanForward)
        {
            string reason = !sample.InWorld ? "not in world" :
                !sample.InstanceKnown ? "instance state unknown" :
                sample.InInstance ? "inside an instance" :
                !sample.PositionValid ? "no valid 2D position" : "invalid map";
            SetSmzSourceStatus($"SMZ #{sample.Sequence} read, not forwarding: {reason}.", Color.DarkOrange);
            return;
        }

        string facing = sample.FacingValid
            ? (sample.FacingHundredths / 100.0).ToString("F1", CultureInfo.InvariantCulture) + "°"
            : "n/a";
        SetSmzSourceStatus(
            $"SMZ LIVE #{sample.Sequence} read from screen | map {sample.MapId} | X {sample.XHundredths / 100.0:F2} | Y {sample.YHundredths / 100.0:F2} | facing {facing} | {age:F0} ms",
            Color.ForestGreen);
    }

    private void SetSmzSourceStatus(string text, Color color)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => SetSmzSourceStatus(text, color))); }
            catch (InvalidOperationException) { }
            return;
        }
        _smzSourceStatus.Text = text;
        _smzSourceStatus.ForeColor = color;
    }

    private void SendSmzScreenSample()
    {
        if (_transport is null || !TryGetFreshSmzSample(out SmzScreenSample? sample) || sample is null)
        {
            UpdateSmzSourceStatus();
            return;
        }

        lock (_smzDataLock)
        {
            if (_lastForwardedSmzSequence == sample.Sequence) return;
            _lastForwardedSmzSequence = sample.Sequence;
        }
        _transport.EnqueueCoordinate(sample.MapId, sample.XHundredths, sample.YHundredths, sample.ZHundredths);
    }

    private void SendMacroFileSample()
    {
        if (_transport is null || !TryGetFreshMacroSample(out SmzScreenSample? sample) || sample is null)
        {
            UpdateSmzSourceStatus();
            return;
        }

        lock (_smzDataLock)
        {
            if (_lastForwardedMacroSequence == sample.Sequence) return;
            _lastForwardedMacroSequence = sample.Sequence;
        }
        _transport.EnqueueCoordinate(sample.MapId, sample.XHundredths, sample.YHundredths, sample.ZHundredths);
    }

    private void InitializeCoordinateSource()
    {
        // Polling is also used by the macro-cache experiment, so it must not depend
        // on the optional legacy C:\temp file watcher being available.
        _coordinateRefreshTimer = new System.Windows.Forms.Timer { Interval = 100 };
        _coordinateRefreshTimer.Tick += (_, _) =>
        {
            PollMacroFile();
            UpdateSmzSourceStatus();
            SendCoordinateFile(force: true);
        };
        _coordinateRefreshTimer.Start();

        string directory = Path.GetDirectoryName(CoordinateSourcePath)!;
        try
        {
            Directory.CreateDirectory(directory);
            _coordinateWatcher = new FileSystemWatcher(directory, Path.GetFileName(CoordinateSourcePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = false
            };
            _coordinateWatcher.Changed += (_, _) => SendCoordinateFile();
            _coordinateWatcher.Created += (_, _) => SendCoordinateFile();
            _coordinateWatcher.Renamed += (_, _) => SendCoordinateFile();
            _coordinateWatcher.Error += (_, e) => SetStatus("Coordinate file watcher error: " + e.GetException().Message);
            _coordinateWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _coordinateWatcher?.Dispose();
            _coordinateWatcher = null;
            SetStatus("Legacy coordinate file watcher unavailable: " + ex.Message);
        }
    }

    private void SendCoordinateFile(bool force = false)
    {
        if (!_capturing || _transport is null) return;
        if (GetSmzCaptureRegion().HasValue)
        {
            SendSmzScreenSample();
            return;
        }
        if (GetMacroFilePath() is not null)
        {
            SendMacroFileSample();
            return;
        }
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(CoordinateSourcePath)) return;
                string? line = File.ReadLines(CoordinateSourcePath).FirstOrDefault();
                if (string.IsNullOrWhiteSpace(line)) return;
                string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 4 ||
                    !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mapId) ||
                    mapId < 0 || mapId > ushort.MaxValue ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                    !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
                    !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
                {
                    SetStatus("Coordinate input must be: mapID x y z (mapID 0..65535; coordinates signed integers in 0.01-unit scale).");
                    return;
                }

                lock (_coordinateLock)
                {
                    if (!force && _lastCoordinateMapId == mapId && _lastCoordinateX == x &&
                        _lastCoordinateY == y && _lastCoordinateZ == z) return;
                    _lastCoordinateMapId = mapId;
                    _lastCoordinateX = x;
                    _lastCoordinateY = y;
                    _lastCoordinateZ = z;
                }
                _transport.EnqueueCoordinate((ushort)mapId, x, y, z);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(20);
            }
            catch (Exception ex)
            {
                SetStatus("Coordinate input error: " + ex.Message);
                return;
            }
        }
    }

    private byte[] BuildStateSnapshot()
    {
        byte[] payload = new byte[9];
        payload[0] = 0x07;
        payload[1] = _modifiers;
        int slot = 0;
        for (int usage = 1; usage < 0xE0 && slot < 6; usage++)
            if (_keysDown[usage]) payload[2 + slot++] = (byte)usage;
        payload[8] = _mouseButtons;
        return payload;
    }

    private static byte[] MakeMouseMove(int dx, int dy)
    {
        short x = (short)Math.Clamp(dx, -32767, 32767);
        short y = (short)Math.Clamp(dy, -32767, 32767);
        return new byte[] { 0x02, (byte)x, (byte)(x >> 8), (byte)y, (byte)(y >> 8) };
    }

    private static byte[] MakeWheel(short delta, byte axis)
        => new byte[] { 0x04, (byte)delta, (byte)(delta >> 8), axis };

    private static byte HidUsageFromScanCode(ushort scanCode, uint flags)
    {
        byte code = (byte)(scanCode & 0xFF);
        bool extended = (flags & RiKeyE0) != 0;
        if ((flags & RiKeyE1) != 0)
        {
            if (code == 0x1D) return 0x48; // Pause
            return 0;
        }
        if (extended)
        {
            return code switch
            {
                0x1C => 0x58, 0x1D => 0xE4, 0x35 => 0x54, 0x38 => 0xE6,
                0x47 => 0x4A, 0x48 => 0x52, 0x49 => 0x4B, 0x4B => 0x50,
                0x4D => 0x4F, 0x4F => 0x4D, 0x50 => 0x51, 0x51 => 0x4E,
                0x52 => 0x49, 0x53 => 0x4C, 0x5B => 0xE3, 0x5C => 0xE7,
                0x5D => 0x65, _ => 0
            };
        }
        if (code >= 0x02 && code <= 0x0B)
        {
            ReadOnlySpan<byte> digits = [0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27];
            return digits[code - 0x02];
        }
        if (code >= 0x10 && code <= 0x19)
        {
            ReadOnlySpan<byte> row = [0x14, 0x1A, 0x08, 0x15, 0x17, 0x1C, 0x18, 0x0C, 0x12, 0x13];
            return row[code - 0x10];
        }
        if (code >= 0x1E && code <= 0x26)
        {
            ReadOnlySpan<byte> row = [0x04, 0x16, 0x07, 0x09, 0x0A, 0x0B, 0x0D, 0x0E, 0x0F];
            return row[code - 0x1E];
        }
        if (code >= 0x2C && code <= 0x32)
        {
            ReadOnlySpan<byte> row = [0x1D, 0x1B, 0x06, 0x19, 0x05, 0x11, 0x10];
            return row[code - 0x2C];
        }
        if (code >= 0x3B && code <= 0x44) return (byte)(0x3A + code - 0x3B);
        return code switch
        {
            0x01 => 0x29, 0x0C => 0x2D, 0x0D => 0x2E, 0x0E => 0x2A, 0x0F => 0x2B,
            0x1A => 0x2F, 0x1B => 0x30, 0x1C => 0x28, 0x1D => 0xE0,
            0x27 => 0x33, 0x28 => 0x34, 0x29 => 0x35, 0x2A => 0xE1, 0x2B => 0x31,
            0x33 => 0x36, 0x34 => 0x37, 0x35 => 0x38, 0x36 => 0xE5, 0x37 => 0x55,
            0x38 => 0xE2, 0x39 => 0x2C, 0x3A => 0x39, 0x45 => 0x53, 0x46 => 0x47,
            0x47 => 0x5F, 0x48 => 0x60, 0x49 => 0x61, 0x4A => 0x56, 0x4B => 0x5C,
            0x4C => 0x5D, 0x4D => 0x5E, 0x4E => 0x57, 0x4F => 0x59, 0x50 => 0x5A,
            0x51 => 0x5B, 0x52 => 0x62, 0x53 => 0x63, 0x57 => 0x44, 0x58 => 0x45,
            _ => 0
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Disconnect();
            _coordinateRefreshTimer?.Stop();
            _coordinateRefreshTimer?.Dispose();
            _smzOcrTimer?.Stop();
            _smzOcrTimer?.Dispose();
            _coordinateWatcher?.Dispose();
            if (_rawBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_rawBuffer);
                _rawBuffer = IntPtr.Zero;
            }
        }
        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader { public uint Type; public uint Size; public IntPtr Device; public IntPtr WParam; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice { public ushort UsagePage; public ushort Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort Flags;
        [FieldOffset(4)] public ushort ButtonFlags;
        [FieldOffset(6)] public ushort ButtonData;
        [FieldOffset(8)] public uint RawButtons;
        [FieldOffset(12)] public int LastX;
        [FieldOffset(16)] public int LastY;
        [FieldOffset(20)] public uint ExtraInformation;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode; public ushort Flags; public ushort Reserved; public ushort VKey;
        public uint Message; public uint ExtraInformation;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data,
                                               ref uint size, uint headerSize);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}

internal sealed class MirrorTransport : IDisposable
{
    private const int MaxQueue = 4096;
    private const int MaxBatchBytes = 16384;
    private readonly SerialPort _serial;
    private readonly Action<string> _status;
    private readonly ConcurrentQueue<QueuedFrame> _queue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _releaseSent = new(false);
    private readonly Thread _writer;
    private volatile bool _running = true;
    private volatile bool _active;
    private int _generation;
    private int _sequence;
    private int _queuedCount;
    private byte[] _latestStateSnapshot = new byte[] { 0x07, 0, 0, 0, 0, 0, 0, 0, 0 };
    private int _forceRelease;
    private int _faultReported;

    private readonly record struct QueuedFrame(byte[] Bytes, int Generation);

    public MirrorTransport(SerialPort serial, Action<string> status)
    {
        _serial = serial;
        _status = status;
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "SMZ mirror serial writer" };
        _writer.Start();
    }

    public void Start()
    {
        while (_queue.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _queuedCount, 0);
        int generation = Interlocked.Increment(ref _generation);
        _releaseSent.Reset();
        byte[] releaseSnapshot = new byte[] { 0x07, 0, 0, 0, 0, 0, 0, 0, 0 };
        Volatile.Write(ref _latestStateSnapshot, releaseSnapshot);
        _active = true;
        EnqueueCore(releaseSnapshot, generation);
        _wake.Set();
    }

    public void Enqueue(byte[] payload)
    {
        if (!_active || payload.Length == 0 || payload.Length > 16) return;
        if (payload[0] == 0x07)
            Volatile.Write(ref _latestStateSnapshot, payload);
        int generation = Volatile.Read(ref _generation);
        EnqueueCore(payload, generation);
    }

    public void EnqueueCoordinate(ushort mapId, int xHundredths, int yHundredths, int zHundredths)
    {
        byte[] payload = new byte[15];
        payload[0] = 0x0A;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1, 2), mapId);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(3, 4), xHundredths);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(7, 4), yHundredths);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(11, 4), zHundredths);
        Enqueue(payload);
    }

    private void EnqueueCore(byte[] payload, int generation)
    {
        if (!_active && payload[0] != 0x07) return;
        int count = Interlocked.Increment(ref _queuedCount);
        if (count > MaxQueue)
        {
            Interlocked.Decrement(ref _queuedCount);
            _status("Queue limit reached; broadcast stopped. Client watchdog releases held input.");
            StopAndRelease();
            return;
        }
        _queue.Enqueue(new QueuedFrame(BuildFrame(payload), generation));
        _wake.Set();
    }

    public void StopAndRelease()
    {
        Volatile.Write(ref _latestStateSnapshot, new byte[] { 0x07, 0, 0, 0, 0, 0, 0, 0, 0 });
        _active = false;
        Interlocked.Increment(ref _generation);
        while (_queue.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _queuedCount, 0);
        Interlocked.Exchange(ref _forceRelease, 1);
        _releaseSent.Reset();
        _wake.Set();
    }

    private byte[] BuildFrame(byte[] payload)
    {
        byte[] frame = new byte[11 + payload.Length + 2];
        frame[0] = 0xA5; frame[1] = 0x5A; frame[2] = 1; frame[3] = 1;
        ushort sequence = unchecked((ushort)Interlocked.Increment(ref _sequence));
        frame[4] = (byte)sequence; frame[5] = (byte)(sequence >> 8);
        frame[6] = (byte)payload.Length;
        uint timestamp = TimestampMicroseconds();
        frame[7] = (byte)timestamp; frame[8] = (byte)(timestamp >> 8);
        frame[9] = (byte)(timestamp >> 16); frame[10] = (byte)(timestamp >> 24);
        Buffer.BlockCopy(payload, 0, frame, 11, payload.Length);
        ushort crc = Crc16(frame, 2, 9 + payload.Length);
        frame[11 + payload.Length] = (byte)crc;
        frame[12 + payload.Length] = (byte)(crc >> 8);
        return frame;
    }

    private static uint TimestampMicroseconds()
    {
        long ticks = Stopwatch.GetTimestamp();
        long frequency = Stopwatch.Frequency;
        long us = (ticks / frequency) * 1_000_000L +
                  ((ticks % frequency) * 1_000_000L) / frequency;
        return unchecked((uint)us);
    }

    private static ushort Crc16(byte[] bytes, int offset, int length)
    {
        ushort crc = 0xFFFF;
        for (int i = offset; i < offset + length; i++)
        {
            crc ^= (ushort)(bytes[i] << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }

    private void WriterLoop()
    {
        byte[] batch = new byte[MaxBatchBytes];
        long nextSnapshot = Stopwatch.GetTimestamp();
        while (_running)
        {
            if (Interlocked.Exchange(ref _forceRelease, 0) != 0)
            {
                try
                {
                    byte[] release = BuildFrame(new byte[] { 0x07, 0, 0, 0, 0, 0, 0, 0, 0 });
                    if (_serial.IsOpen) _serial.Write(release, 0, release.Length);
                    _releaseSent.Set();
                }
                catch (Exception ex)
                {
                    _releaseSent.Set();
                    ReportFault("Release frame could not be sent: " + ex.Message);
                }
                nextSnapshot = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10;
                continue;
            }

            int used = 0;
            int generation = Volatile.Read(ref _generation);
            int taken = 0;
            while (taken < 256 && _queue.TryDequeue(out QueuedFrame item))
            {
                Interlocked.Decrement(ref _queuedCount);
                taken++;
                if (!_active || item.Generation != generation) continue;
                if (used + item.Bytes.Length > batch.Length) break;
                Buffer.BlockCopy(item.Bytes, 0, batch, used, item.Bytes.Length);
                used += item.Bytes.Length;
            }

            long now = Stopwatch.GetTimestamp();
            if (_active && now >= nextSnapshot)
            {
                // Refresh the receiver's complete key/button state so a lost release frame self-heals.
                byte[] snapshot = BuildFrame(Volatile.Read(ref _latestStateSnapshot));
                if (used + snapshot.Length <= batch.Length)
                {
                    Buffer.BlockCopy(snapshot, 0, batch, used, snapshot.Length);
                    used += snapshot.Length;
                }
                nextSnapshot = now + Stopwatch.Frequency / 10;
            }

            if (used != 0)
            {
                try
                {
                    if (_serial.IsOpen) _serial.Write(batch, 0, used);
                    else throw new IOException("COM port is closed.");
                }
                catch (Exception ex)
                {
                    _active = false;
                    ReportFault("Serial write failed; broadcasting stopped: " + ex.Message);
                }
            }
            else
            {
                int waitMs = _active ? 5 : 50;
                _wake.WaitOne(waitMs);
            }
        }
    }

    private void ReportFault(string message)
    {
        if (Interlocked.Exchange(ref _faultReported, 1) == 0) _status(message);
    }

    public void Dispose()
    {
        StopAndRelease();
        _releaseSent.Wait(300);
        _running = false;
        _wake.Set();
        _writer.Join(500);
        _wake.Dispose();
        _releaseSent.Dispose();
    }
}

