using System.Drawing;
using System.Windows.Forms;

namespace Smz.MirrorMaster;

internal enum ProgramHotkeyAction
{
    RefreshPorts,
    ToggleConnection,
    StartBroadcast,
    StopBroadcast,
    SelectSmzLine,
    ClearSmzLine
}

internal sealed class HotkeySettingsForm : Form
{
    private static readonly Keys EmergencyStop = Keys.Control | Keys.Shift | Keys.F12;
    private readonly Dictionary<ProgramHotkeyAction, Keys> _bindings;
    private readonly Dictionary<ProgramHotkeyAction, Label> _valueLabels = new();
    private readonly Label _hint = new()
    {
        AutoSize = true,
        MaximumSize = new Size(560, 0),
        Text = "Shortcuts work globally and are intercepted by Windows, even when MirrorMaster is in the background. Ctrl+Shift+F12 remains the emergency stop."
    };
    private ProgramHotkeyAction? _capturingAction;

    internal HotkeySettingsForm(IReadOnlyDictionary<ProgramHotkeyAction, Keys> bindings)
    {
        Text = "MirrorMaster shortcuts";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        ClientSize = new Size(620, 420);

        _bindings = Enum.GetValues<ProgramHotkeyAction>()
            .ToDictionary(action => action,
                action => bindings.TryGetValue(action, out Keys value) ? value : Keys.None);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14),
            ColumnCount = 3,
            RowCount = Enum.GetValues<ProgramHotkeyAction>().Length + 3
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(_hint, 0, 0);
        root.SetColumnSpan(_hint, 3);

        int row = 1;
        foreach (ProgramHotkeyAction action in Enum.GetValues<ProgramHotkeyAction>())
        {
            var name = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Text = GetActionLabel(action)
            };
            var value = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Text = Format(_bindings[action])
            };
            _valueLabels[action] = value;
            var set = new Button { Text = "Set…", AutoSize = true, Anchor = AnchorStyles.Left };
            set.Click += (_, _) => BeginCapture(action);
            var clear = new Button { Text = "Clear", AutoSize = true, Anchor = AnchorStyles.Left };
            clear.Click += (_, _) =>
            {
                if (_capturingAction == action) _capturingAction = null;
                SetBinding(action, Keys.None);
            };

            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(name, 0, row);
            root.Controls.Add(value, 1, row);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.Add(set);
            buttons.Controls.Add(clear);
            root.Controls.Add(buttons, 2, row);
            row++;
        }

        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            WrapContents = false
        };
        footer.Controls.Add(cancel);
        footer.Controls.Add(save);
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(footer, 0, row);
        root.SetColumnSpan(footer, 3);
        Controls.Add(root);
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += (_, _) =>
        {
            if (_capturingAction is not null)
            {
                _hint.Text = "Finish or cancel the active shortcut capture before saving.";
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };
        KeyDown += HandleCaptureKeyDown;
    }

    internal IReadOnlyDictionary<ProgramHotkeyAction, Keys> Bindings =>
        new Dictionary<ProgramHotkeyAction, Keys>(_bindings);

    internal static Dictionary<ProgramHotkeyAction, Keys> CreateDefaults() => new()
    {
        [ProgramHotkeyAction.RefreshPorts] = Keys.Control | Keys.Alt | Keys.P,
        [ProgramHotkeyAction.ToggleConnection] = Keys.Control | Keys.Alt | Keys.C,
        [ProgramHotkeyAction.StartBroadcast] = Keys.Control | Keys.Alt | Keys.B,
        [ProgramHotkeyAction.StopBroadcast] = Keys.Control | Keys.Alt | Keys.S,
        [ProgramHotkeyAction.SelectSmzLine] = Keys.Control | Keys.Alt | Keys.L,
        [ProgramHotkeyAction.ClearSmzLine] = Keys.Control | Keys.Alt | Keys.X
    };

    internal static bool IsValidBinding(Keys binding)
    {
        if (binding == Keys.None) return true;
        Keys key = binding & Keys.KeyCode;
        Keys modifiers = binding & Keys.Modifiers;
        bool isModifierKey = key is Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin;
        return !isModifierKey && modifiers != Keys.None && binding != EmergencyStop;
    }

    private void BeginCapture(ProgramHotkeyAction action)
    {
        _capturingAction = action;
        _hint.Text = $"Press a key combination for {GetActionLabel(action)} (Ctrl, Alt, or Shift required; Esc cancels).";
        Focus();
    }

    private void HandleCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (_capturingAction is not ProgramHotkeyAction action) return;
        e.Handled = true;
        e.SuppressKeyPress = true;

        if (e.KeyCode == Keys.Escape)
        {
            _capturingAction = null;
            _hint.Text = "Capture cancelled. Shortcuts work globally when saved.";
            return;
        }
        if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
        {
            _hint.Text = "Hold Ctrl, Alt, or Shift, then press a non-modifier key. Esc cancels.";
            return;
        }

        Keys combination = e.KeyCode | e.Modifiers;
        if (!IsValidBinding(combination))
        {
            _hint.Text = "That key is reserved or incomplete. Use Ctrl/Alt/Shift plus a key; Ctrl+Shift+F12 is reserved.";
            return;
        }
        if (_bindings.Any(pair => pair.Key != action && pair.Value == combination))
        {
            _hint.Text = "That shortcut is already assigned to another action. Choose a different combination.";
            return;
        }

        SetBinding(action, combination);
        _capturingAction = null;
        _hint.Text = "Shortcut set. Save to apply it globally. Avoid combinations used by other apps.";
    }

    private void SetBinding(ProgramHotkeyAction action, Keys binding)
    {
        _bindings[action] = binding;
        _valueLabels[action].Text = Format(binding);
    }

    private static string GetActionLabel(ProgramHotkeyAction action) => action switch
    {
        ProgramHotkeyAction.RefreshPorts => "Refresh COM ports",
        ProgramHotkeyAction.ToggleConnection => "Connect / disconnect",
        ProgramHotkeyAction.StartBroadcast => "Start broadcast",
        ProgramHotkeyAction.StopBroadcast => "Stop / release",
        ProgramHotkeyAction.SelectSmzLine => "Select SMZDATA line",
        ProgramHotkeyAction.ClearSmzLine => "Clear screen source",
        _ => action.ToString()
    };

    private static string Format(Keys binding)
    {
        if (binding == Keys.None) return "Not set";
        var parts = new List<string>();
        if ((binding & Keys.Control) != 0) parts.Add("Ctrl");
        if ((binding & Keys.Alt) != 0) parts.Add("Alt");
        if ((binding & Keys.Shift) != 0) parts.Add("Shift");
        parts.Add((binding & Keys.KeyCode).ToString());
        return string.Join("+", parts);
    }
}
