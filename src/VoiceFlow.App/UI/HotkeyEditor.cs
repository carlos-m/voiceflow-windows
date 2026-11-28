using System.ComponentModel;
using System.Drawing.Drawing2D;
using VoiceFlow.Core.Input;

namespace VoiceFlow.App.UI;

/// <summary>
/// Records a real key combination instead of offering a fixed key list. Ctrl, Alt and Shift are
/// captured from the key event; Win is a checkbox because Windows normally consumes it before
/// KeyDown. The status line tells the user whether the shortcut can be registered.
/// </summary>
internal sealed class HotkeyEditor : Panel
{
    private readonly CheckBox _control = Modifier("Ctrl", true);
    private readonly CheckBox _alt = Modifier("Alt");
    private readonly CheckBox _shift = Modifier("Shift");
    private readonly CheckBox _windows = Modifier("Win");
    private readonly HotkeyRecorder _recorder = new();
    private readonly Label _preview = new()
    {
        AutoSize = true,
        ForeColor = Theme.TextSecondary,
        Font = Theme.UiFont(9.5f, FontStyle.Bold),
        Margin = new Padding(8, 0, 0, 0),
    };

    private readonly AutoHeightLabel _status = new()
    {
        Font = Theme.UiFont(8.75f),
        ForeColor = Theme.TextSecondary,
        Margin = new Padding(0, 6, 0, 0),
        Text = "Click the box and press the shortcut you want.",
    };

    private bool _updating;

    public HotkeyEditor()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;
        BackColor = Theme.Panel;

        var modifiers = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = Padding.Empty,
            BackColor = Theme.Panel,
        };
        modifiers.Controls.AddRange([_control, _alt, _shift, _windows, _recorder, _preview]);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Top,
            Margin = Padding.Empty,
            BackColor = Theme.Panel,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(modifiers, 0, 0);
        layout.Controls.Add(_status, 0, 1);
        _status.Dock = DockStyle.Fill;

        Controls.Add(layout);

        _control.CheckedChanged += (_, _) => RefreshPreviewIfNotUpdating();
        _alt.CheckedChanged += (_, _) => RefreshPreviewIfNotUpdating();
        _shift.CheckedChanged += (_, _) => RefreshPreviewIfNotUpdating();
        _windows.CheckedChanged += (_, _) => RefreshPreviewIfNotUpdating();
        _recorder.KeyCaptured += (_, gesture) => OnKeyCaptured(gesture);
        _recorder.Enter += (_, _) => RecorderFocusEntered?.Invoke(this, EventArgs.Empty);
        _recorder.Leave += (_, _) => RecorderFocusLeft?.Invoke(this, EventArgs.Empty);
        RefreshPreview();
    }

    public event EventHandler? GestureChanged;

    /// <summary>Raised when the recorder gets focus; the app pauses its global shortcut meanwhile.</summary>
    public event EventHandler? RecorderFocusEntered;

    /// <summary>Raised when the recorder loses focus; the app restores the previous shortcut.</summary>
    public event EventHandler? RecorderFocusLeft;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public HotkeyGesture Gesture
    {
        get
        {
            var modifiers = CurrentModifiers();
            return new HotkeyGesture(modifiers, _recorder.Gesture.VirtualKey);
        }
        set
        {
            _updating = true;
            try
            {
                _control.Checked = value.Modifiers.HasFlag(HotkeyModifiers.Control);
                _alt.Checked = value.Modifiers.HasFlag(HotkeyModifiers.Alt);
                _shift.Checked = value.Modifiers.HasFlag(HotkeyModifiers.Shift);
                _windows.Checked = value.Modifiers.HasFlag(HotkeyModifiers.Windows);
                _recorder.Gesture = new HotkeyGesture(CurrentModifiers(), value.VirtualKey);
            }
            finally
            {
                _updating = false;
            }

            RefreshPreview();
        }
    }

    public bool IsValid => Gesture.IsValid;

    /// <summary>Shows the result of the availability probe under the recorder.</summary>
    public void SetStatus(string? message, bool available)
    {
        _status.Text = message ?? string.Empty;
        _status.ForeColor = available ? Theme.Success : Theme.Danger;
    }

    private static CheckBox Modifier(string text, bool isChecked = false) => new()
    {
        Text = text,
        AutoSize = true,
        Checked = isChecked,
        FlatStyle = FlatStyle.Flat,
        Font = Theme.UiFont(9.5f),
        ForeColor = Theme.TextPrimary,
        Margin = new Padding(0, 0, 12, 0),
        AccessibleName = text + " modifier",
    };

    private HotkeyModifiers CurrentModifiers()
    {
        var modifiers = HotkeyModifiers.None;
        if (_control.Checked) modifiers |= HotkeyModifiers.Control;
        if (_alt.Checked) modifiers |= HotkeyModifiers.Alt;
        if (_shift.Checked) modifiers |= HotkeyModifiers.Shift;
        if (_windows.Checked) modifiers |= HotkeyModifiers.Windows;
        return modifiers;
    }

    private void OnKeyCaptured(HotkeyGesture captured)
    {
        // The recorder knows Ctrl/Alt/Shift from the key event. Win is preserved from the checkbox.
        _updating = true;
        try
        {
            _control.Checked = captured.Modifiers.HasFlag(HotkeyModifiers.Control);
            _alt.Checked = captured.Modifiers.HasFlag(HotkeyModifiers.Alt);
            _shift.Checked = captured.Modifiers.HasFlag(HotkeyModifiers.Shift);
            _recorder.Gesture = new HotkeyGesture(CurrentModifiers(), captured.VirtualKey);
        }
        finally
        {
            _updating = false;
        }

        RefreshPreview();
    }

    private void RefreshPreviewIfNotUpdating()
    {
        if (!_updating)
        {
            RefreshPreview();
        }
    }

    private void RefreshPreview()
    {
        var gesture = Gesture;
        _recorder.Gesture = gesture;
        _preview.Text = "→ " + HotkeyFormat.FormatKeys(gesture);
        GestureChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>A focusable box that captures the next key combination and displays it.</summary>
internal sealed class HotkeyRecorder : Control
{
    private HotkeyGesture _gesture = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20);

    public HotkeyRecorder()
    {
        SetStyle(
            ControlStyles.Selectable
            | ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        TabStop = true;
        Size = new Size(190, 32);
        Margin = Padding.Empty;
        Cursor = Cursors.Hand;
        Font = Theme.UiFont(9.5f, FontStyle.Bold);
        BackColor = Theme.Panel;
        AccessibleRole = AccessibleRole.Text;
        AccessibleName = "Shortcut recorder";
        AccessibleDescription = "Click and press the key combination you want to use.";
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public HotkeyGesture Gesture
    {
        get => _gesture;
        set
        {
            _gesture = value;
            Invalidate();
        }
    }

    public event EventHandler<HotkeyGesture>? KeyCaptured;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using var path = Theme.RoundedRectangle(bounds, Theme.Scale(this, 8));
        using var fill = new SolidBrush(Theme.Panel);
        e.Graphics.FillPath(fill, path);
        using var pen = new Pen(Focused ? Theme.Accent : Theme.InputBorder, Focused ? 1.6f : 1f);
        e.Graphics.DrawPath(pen, path);

        var text = _gesture.VirtualKey == 0
            ? "Press a shortcut"
            : HotkeyFormat.FormatKeys(_gesture);
        TextRenderer.DrawText(
            e.Graphics,
            text,
            Font,
            new Rectangle(Theme.Scale(this, 10), 0, Math.Max(1, Width - Theme.Scale(this, 20)), Height),
            Theme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (Focused)
        {
            var focus = Rectangle.Inflate(bounds, -Theme.Scale(this, 3), -Theme.Scale(this, 3));
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, Theme.TextPrimary, Theme.Panel);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        base.OnMouseDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        TryCapture(keyData) || base.ProcessCmdKey(ref msg, keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (TryCapture(e.KeyData))
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private bool TryCapture(Keys keyData)
    {
        if (!Focused)
        {
            return false;
        }

        var keyCode = keyData & Keys.KeyCode;
        if (keyCode == Keys.None)
        {
            return false;
        }

        // Swallow the modifier alone so it neither changes focus nor triggers a menu; the user has
        // to press the non-modifier key that completes the shortcut.
        if (IsModifierKey(keyCode))
        {
            return true;
        }

        var modifiers = HotkeyModifiers.None;
        if ((keyData & Keys.Control) != 0) modifiers |= HotkeyModifiers.Control;
        if ((keyData & Keys.Alt) != 0) modifiers |= HotkeyModifiers.Alt;
        if ((keyData & Keys.Shift) != 0) modifiers |= HotkeyModifiers.Shift;

        // Bare navigation keys keep their normal dialog behaviour. With a modifier they are valid
        // shortcuts and are captured like any other key.
        if (modifiers == HotkeyModifiers.None && keyCode is Keys.Tab or Keys.Escape or Keys.Enter)
        {
            return false;
        }

        var gesture = new HotkeyGesture(modifiers, (int)keyCode);
        Gesture = gesture;
        KeyCaptured?.Invoke(this, gesture);
        return true;
    }

    private static bool IsModifierKey(Keys key) => key is
        Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
        or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey
        or Keys.Menu or Keys.LMenu or Keys.RMenu
        or Keys.LWin or Keys.RWin;
}
