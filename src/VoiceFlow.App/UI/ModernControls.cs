using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace VoiceFlow.App.UI;

/// <summary>
/// A label that wraps to the available width and grows in height. TableLayoutPanel rows set to
/// AutoSize use it to keep long descriptions readable at 100 %, 125 % and 150 % DPI.
/// </summary>
internal sealed class AutoHeightLabel : Label
{
    public AutoHeightLabel()
    {
        AutoSize = false;
        UseMnemonic = false;
        DoubleBuffered = true;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AdjustHeight();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        AdjustHeight();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        AdjustHeight();
    }

    protected override void OnPaddingChanged(EventArgs e)
    {
        base.OnPaddingChanged(e);
        AdjustHeight();
    }

    private void AdjustHeight()
    {
        if (Width <= 0)
        {
            return;
        }

        var available = Math.Max(1, Width - Padding.Horizontal);
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
        var measured = TextRenderer.MeasureText(Text ?? string.Empty, Font, new Size(available, int.MaxValue), flags);
        var target = Math.Max(Font.Height, measured.Height) + Padding.Vertical + Theme.Scale(this, 2);
        if (Height != target)
        {
            Height = target;
        }
    }
}

/// <summary>A white card with a 12 px radius and the #E5E9F2 border used by every settings section.</summary>
internal sealed class CardPanel : Panel
{
    public CardPanel()
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        BackColor = Theme.Background;
        Padding = new Padding(24);
        Margin = new Padding(0, 0, 0, 16);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var radius = Theme.Scale(this, 12);
        var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using var path = Theme.RoundedRectangle(bounds, radius);
        using var fill = new SolidBrush(Theme.Panel);
        e.Graphics.FillPath(fill, path);
        using var border = new Pen(Theme.Border);
        e.Graphics.DrawPath(border, path);
    }
}

/// <summary>
/// Rounded field frame. The actual editor stays a normal WinForms TextBox/NumericUpDown, so every
/// existing event and property keeps working; the frame only supplies the 32 px height and border.
/// </summary>
internal sealed class FieldShell : Panel
{
    private readonly Control _inner;
    private readonly bool _drawBorder;

    public FieldShell(Control inner, int height = 32, bool drawBorder = true)
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        _inner = inner;
        _drawBorder = drawBorder;
        BackColor = Theme.Panel;
        Height = height;
        Margin = Padding.Empty;

        switch (inner)
        {
            case TextBoxBase textBoxBase:
                textBoxBase.BorderStyle = BorderStyle.None;
                break;
            case NumericUpDown numeric:
                numeric.BorderStyle = BorderStyle.None;
                break;
        }

        inner.BackColor = Theme.Panel;
        inner.ForeColor = Theme.TextPrimary;
        if (inner is not ComboBox)
        {
            inner.Font = Theme.UiFont(10f);
        }

        inner.GotFocus += (_, _) => Invalidate();
        inner.LostFocus += (_, _) => Invalidate();
        inner.EnabledChanged += (_, _) => Invalidate();
        Controls.Add(inner);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Controls.Count == 0)
        {
            return;
        }

        var horizontal = Padding.Horizontal > 0 ? Padding.Horizontal : Theme.Scale(this, 20);
        var vertical = Padding.Vertical > 0 ? Padding.Vertical : Theme.Scale(this, 10);
        var innerHeight = _inner is TextBox textBox && textBox.Multiline
            ? Math.Max(1, ClientSize.Height - vertical)
            : Math.Min(_inner.Height, Math.Max(1, ClientSize.Height - Theme.Scale(this, 8)));
        _inner.SetBounds(horizontal / 2, (ClientSize.Height - innerHeight) / 2, Math.Max(1, ClientSize.Width - horizontal), innerHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.Clear(BackColor);
        if (!_drawBorder)
        {
            return;
        }

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var focused = _inner.Focused;
        var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        var radius = Theme.Scale(this, 8);
        using var path = Theme.RoundedRectangle(bounds, radius);
        using var fill = new SolidBrush(_inner.Enabled ? Theme.Panel : Theme.DisabledSurface);
        e.Graphics.FillPath(fill, path);
        using var pen = new Pen(focused ? Theme.Accent : Theme.InputBorder, focused ? 1.6f : 1f);
        e.Graphics.DrawPath(pen, path);

        if (Focused)
        {
            var focus = Rectangle.Inflate(bounds, -Theme.Scale(this, 2), -Theme.Scale(this, 2));
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, Theme.TextPrimary, Theme.Panel);
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }
}

/// <summary>Small fixed-height frame that centres a combo box and gives it the same rounded field border.</summary>
internal sealed class ComboFrame : Panel
{
    private readonly Control _inner;

    public ComboFrame(ComboBox inner, int height = 32)
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        _inner = inner;
        Height = height;
        Margin = Padding.Empty;
        BackColor = Theme.Panel;
        inner.Dock = DockStyle.Fill;
        inner.GotFocus += (_, _) => Invalidate();
        inner.LostFocus += (_, _) => Invalidate();
        inner.EnabledChanged += (_, _) => Invalidate();
        Controls.Add(inner);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Controls.Count == 0)
        {
            return;
        }

        var inset = Theme.Scale(this, 10);
        var innerHeight = Math.Min(
            Math.Max(_inner.PreferredSize.Height, Theme.Scale(this, 22)),
            Math.Max(1, ClientSize.Height - Theme.Scale(this, 4)));
        _inner.SetBounds(
            inset,
            (ClientSize.Height - innerHeight) / 2,
            Math.Max(1, ClientSize.Width - inset * 2),
            innerHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var focused = _inner.Focused;
        var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using var path = Theme.RoundedRectangle(bounds, Theme.Scale(this, 8));
        using var fill = new SolidBrush(_inner.Enabled ? Theme.Panel : Theme.DisabledSurface);
        e.Graphics.FillPath(fill, path);
        using var pen = new Pen(focused ? Theme.Accent : Theme.InputBorder, focused ? 1.6f : 1f);
        e.Graphics.DrawPath(pen, path);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }
}

/// <summary>
/// Pill switch used for every boolean setting. It derives from <see cref="CheckBox"/> so Windows
/// exposes the standard CheckBox role, checked state and Toggle pattern to accessibility tools,
/// while the painting is completely custom (no text or check glyph is drawn).
/// </summary>
internal sealed class ToggleSwitch : CheckBox
{
    private bool _hover;

    public ToggleSwitch()
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable
            | ControlStyles.SupportsTransparentBackColor,
            true);

        Appearance = Appearance.Normal;
        FlatStyle = FlatStyle.Flat;
        AutoSize = false;
        Size = new Size(44, 24);
        MinimumSize = new Size(44, 24);
        MaximumSize = new Size(44, 24);
        TabStop = true;
        Cursor = Cursors.Hand;
        BackColor = Theme.Panel;
        Margin = new Padding(16, 0, 0, 0);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            Checked = !Checked;
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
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

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var track = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        var radius = track.Height / 2;
        using var path = Theme.RoundedRectangle(track, radius);

        var trackColor = !Enabled
            ? Theme.DisabledSurface
            : Checked
                ? _hover ? Theme.AccentHover : Theme.SwitchOn
                : _hover ? Theme.SwitchOffHover : Theme.SwitchOff;
        using var trackBrush = new SolidBrush(trackColor);
        e.Graphics.FillPath(trackBrush, path);

        var knobSize = Math.Max(1, Height - Theme.Scale(this, 6));
        var knobX = Checked ? Width - knobSize - Theme.Scale(this, 3) : Theme.Scale(this, 3);
        var knob = new Rectangle(knobX, Theme.Scale(this, 3), knobSize, knobSize);
        using var knobBrush = new SolidBrush(Enabled ? Theme.SwitchKnob : Theme.Disabled);
        e.Graphics.FillEllipse(knobBrush, knob);
        using var knobBorder = new Pen(Color.FromArgb(50, 0, 0, 0));
        e.Graphics.DrawEllipse(knobBorder, knob);

        if (Focused)
        {
            var focus = Rectangle.Inflate(track, Theme.Scale(this, 3), Theme.Scale(this, 3));
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, Theme.TextPrimary, BackColor);
        }
    }
}

internal enum ModernButtonKind
{
    Primary,
    Secondary,
    Danger,
}

/// <summary>Flat button with an 8 px radius and explicit primary/secondary/danger variants.</summary>
internal sealed class ModernButton : Button
{
    private bool _hover;

    public ModernButton()
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        BackColor = Theme.Panel;
        Font = Theme.UiFont(9.5f, FontStyle.Bold);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(0, 34);
        Padding = new Padding(14, 0, 14, 0);
        Margin = new Padding(0, 0, 8, 0);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ModernButtonKind Kind { get; set; } = ModernButtonKind.Secondary;

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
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

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Paint the full client with the card surface first. Without this, the pixels outside the
        // rounded path show the Button's default system colour and look like coloured fringes.
        e.Graphics.Clear(BackColor);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using var path = Theme.RoundedRectangle(bounds, Theme.Scale(this, 8));

        var (background, foreground, border) = Colors();
        using var fill = new SolidBrush(background);
        e.Graphics.FillPath(fill, path);
        if (border is { } borderColor)
        {
            using var pen = new Pen(borderColor);
            e.Graphics.DrawPath(pen, path);
        }

        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            bounds,
            foreground,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        if (Focused)
        {
            var focus = Rectangle.Inflate(bounds, -Theme.Scale(this, 3), -Theme.Scale(this, 3));
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, foreground, background);
        }
    }

    private (Color Background, Color Foreground, Color? Border) Colors()
    {
        if (!Enabled)
        {
            return (Theme.DisabledSurface, Theme.Disabled, Theme.Border);
        }

        return Kind switch
        {
            ModernButtonKind.Primary => (_hover ? Theme.AccentHover : Theme.Accent, Theme.OnAccent, null),
            ModernButtonKind.Danger => (_hover ? Theme.DangerHover : Theme.DangerFill, Color.White, null),
            _ => (_hover ? Theme.Hover : Theme.Panel, Theme.TextPrimary, Theme.InputBorder),
        };
    }
}

/// <summary>Sidebar entry. Selection is shown with an accent bar, a soft background and bold text.</summary>
internal sealed class SidebarNavButton : Control
{
    private bool _selected;
    private bool _hover;

    public SidebarNavButton(string text, int index)
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable,
            true);

        Text = text;
        TabIndex = index;
        TabStop = true;
        Height = 42;
        Dock = DockStyle.Top;
        Margin = new Padding(10, 2, 10, 2);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PageTab;
        AccessibleName = text;
        Font = Theme.UiFont(10f);
        BackColor = Theme.Panel;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
            {
                return;
            }

            _selected = value;
            Font = Theme.UiFont(10f, value ? FontStyle.Bold : FontStyle.Regular);
            Invalidate();
        }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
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

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using var path = Theme.RoundedRectangle(bounds, Theme.Scale(this, 8));
        if (Selected)
        {
            using var fill = new SolidBrush(Theme.AccentSoft);
            e.Graphics.FillPath(fill, path);
        }
        else if (_hover)
        {
            using var fill = new SolidBrush(Theme.Hover);
            e.Graphics.FillPath(fill, path);
        }

        if (Selected)
        {
            var bar = new Rectangle(Theme.Scale(this, 3), Theme.Scale(this, 10), Theme.Scale(this, 3), Math.Max(1, Height - Theme.Scale(this, 20)));
            using var barBrush = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(barBrush, bar);
        }

        var textBounds = new Rectangle(Theme.Scale(this, 16), 0, Math.Max(1, Width - Theme.Scale(this, 24)), Height);
        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            textBounds,
            Selected ? Theme.Accent : Theme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        if (Focused)
        {
            var focus = Rectangle.Inflate(bounds, -Theme.Scale(this, 3), -Theme.Scale(this, 3));
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, Theme.TextPrimary, Selected ? Theme.AccentSoft : Theme.Panel);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new NavAccessibleObject(this);

    private sealed class NavAccessibleObject(SidebarNavButton owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleRole Role => AccessibleRole.PageTab;

        public override AccessibleStates State =>
            base.State | (owner.Selected ? AccessibleStates.Selected : AccessibleStates.None);
    }
}
