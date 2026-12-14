using System.Drawing.Drawing2D;
using System.Drawing.Text;
using VoiceFlow.Core.Pipeline;
using VoiceFlow.Windows;

namespace VoiceFlow.App.UI;

/// <summary>
/// A small, no-activate status island shown next to the text caret (or the focused input) while
/// dictating. It keeps one fixed size and a slightly translucent surface. Listening is only a
/// waveform; AI work is a neural pulse; other states show a short label. Rendered with per-pixel
/// alpha.
/// </summary>
public sealed class IndicatorForm : Form
{
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private const float FullCanvasWidth = 248f;
    private const float FullCanvasHeight = 76f;
    private const float FullPillWidth = 208f;
    private const float FullPillHeight = 52f;
    private const float FullCornerRadius = 13f;

    private const float CompactCanvasWidth = 92f;
    private const float CompactCanvasHeight = 30f;
    private const float CompactPillWidth = 76f;
    private const float CompactPillHeight = 20f;
    private const float CompactCornerRadius = 6f;

    private const float MaxOpacity = 0.9f;

    private static readonly Color SurfaceTop = Color.FromArgb(22, 27, 34);
    private static readonly Color SurfaceBottom = Color.FromArgb(13, 16, 21);
    private static readonly Color BorderColor = Color.FromArgb(38, 255, 255, 255);
    private static readonly Color TextPrimary = Color.FromArgb(242, 245, 249);
    private static readonly Color Accent = Color.FromArgb(174, 196, 218);
    private static readonly Color AccentBright = Color.FromArgb(220, 232, 243);
    private static readonly Color Success = Color.FromArgb(126, 201, 168);
    private static readonly Color Warning = Color.FromArgb(224, 164, 106);

    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 33 };
    private readonly double[] _levels = new double[15];
    private readonly Font _textFont = new("Segoe UI Variable Text", 10f, FontStyle.Bold, GraphicsUnit.Point);

    private DictationState _state = DictationState.Ready;
    private string _message = string.Empty;
    private string? _recoveryText;
    private double _phase;
    private float _opacity;
    private float _audioLevel;
    private float _levelSmooth;
    private bool _hiding;
    private float _scale = 1f;
    private Size _bitmapSize;
    private Point _windowLocation;
    private Point _anchor;
    private Rectangle _screenArea = Rectangle.Empty;
    private bool _hasAnchor;
    private bool _compact = true;
    private int _anchorVersion;

    private float CanvasWidth => _compact ? CompactCanvasWidth : FullCanvasWidth;

    private float CanvasHeight => _compact ? CompactCanvasHeight : FullCanvasHeight;

    private float PillWidth => _compact ? CompactPillWidth : FullPillWidth;

    private float PillHeight => _compact ? CompactPillHeight : FullPillHeight;

    private float CornerRadius => _compact ? CompactCornerRadius : FullCornerRadius;

    private float PillLeft => (CanvasWidth - PillWidth) / 2f;

    private float PillTop => (CanvasHeight - PillHeight) / 2f;

    public IndicatorForm()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer,
            true);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        Cursor = Cursors.Hand;
        Size = new Size(1, 1);

        _animation.Tick += (_, _) => Tick();
    }

    public event EventHandler? RecoveryRequested;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExLayered | WsExNoActivate | WsExToolWindow | WsExTopMost;
            return parameters;
        }
    }

    public void ShowState(
        DictationState state,
        string? message,
        string? recoveryText = null,
        nint targetWindow = 0)
    {
        if (state == DictationState.Ready)
        {
            BeginHide();
            return;
        }

        var wasVisible = Visible;
        var wasCompact = _compact;
        _state = state;
        _compact = state != DictationState.Error;
        _message = message ?? string.Empty;
        _recoveryText = recoveryText;
        if (state != DictationState.Listening)
        {
            _audioLevel = 0f;
        }

        if (!wasVisible)
        {
            _hiding = false;
            _opacity = 0f;
            _anchorVersion++;
            // The caret is exact; the focused input rectangle is the next best thing. The pointer is
            // only a last resort for targets that expose no focus at all (e.g. a transient message).
            var hasNativeAnchor = CaretLocator.TryGetNativeAnchor(targetWindow, out var anchor, out var isCaret);
            _anchor = hasNativeAnchor ? anchor : Cursor.Position;
            _screenArea = Screen.FromPoint(_anchor).WorkingArea;
            _hasAnchor = true;
            UpdateScale();
            PlaceFromAnchor();
            Show();

            if (!hasNativeAnchor || !isCaret)
            {
                BeginAnchorLookup(targetWindow, _anchorVersion);
            }
        }
        else if (wasCompact != _compact)
        {
            UpdateScale();
            PlaceFromAnchor();
        }

        _animation.Start();
        Render();
    }

    public void ShowTransient(string text)
    {
        ShowState(DictationState.Completed, text);
    }

    /// <summary>Live 0..1 microphone level. The waveform follows it, with a small idle motion.</summary>
    public void SetAudioLevel(float level)
    {
        _audioLevel = Math.Clamp(level, 0f, 1f);
    }

    public void HideIndicator()
    {
        _animation.Stop();
        _anchorVersion++;
        if (Visible)
        {
            Hide();
        }

        _opacity = 0f;
        _hiding = false;
        _screenArea = Rectangle.Empty;
        _hasAnchor = false;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateScale();
        if (_hasAnchor)
        {
            PlaceFromAnchor();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateScale();
        if (_hasAnchor)
        {
            PlaceFromAnchor();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _state == DictationState.Error && !string.IsNullOrEmpty(_recoveryText))
        {
            RecoveryRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            m.Result = MaNoActivate;
            return;
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animation.Dispose();
            _textFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Tick()
    {
        _phase += 0.17;
        _levelSmooth += (_audioLevel - _levelSmooth) * 0.3f;

        if (_hiding)
        {
            _opacity -= 0.16f;
            if (_opacity <= 0f)
            {
                _opacity = 0f;
                _animation.Stop();
                _hiding = false;
                _screenArea = Rectangle.Empty;
                _hasAnchor = false;
                Hide();
                return;
            }
        }
        else if (_opacity < MaxOpacity)
        {
            _opacity = Math.Min(MaxOpacity, _opacity + 0.16f);
        }

        Render();
    }

    private void BeginHide()
    {
        if (!Visible)
        {
            return;
        }

        _hiding = true;
        _animation.Start();
    }

    private void UpdateScale()
    {
        var dpi = DeviceDpi <= 0 ? 96 : DeviceDpi;
        _scale = dpi / 96f;
        _bitmapSize = new Size(
            (int)Math.Ceiling(CanvasWidth * _scale),
            (int)Math.Ceiling(CanvasHeight * _scale));

        if (Width != _bitmapSize.Width || Height != _bitmapSize.Height)
        {
            Size = _bitmapSize;
        }
    }

    private void PlaceFromAnchor()
    {
        if (!_hasAnchor || _screenArea.IsEmpty)
        {
            return;
        }

        var area = _screenArea;
        var pillWidth = PillWidth * _scale;
        var pillHeight = PillHeight * _scale;
        var gap = (_compact ? 8f : 16f) * _scale;

        // Prefer the left side of the text caret; flip to the right only when there is no room.
        var pillLeft = _anchor.X - gap - pillWidth;
        if (pillLeft < area.Left + 8f * _scale)
        {
            pillLeft = _anchor.X + gap;
        }

        var pillTop = _anchor.Y - pillHeight / 2f;

        var canvasLeft = pillLeft - PillLeft * _scale;
        var canvasTop = pillTop - PillTop * _scale;
        var canvasWidth = CanvasWidth * _scale;
        var canvasHeight = CanvasHeight * _scale;

        canvasLeft = Math.Clamp(canvasLeft, area.Left, Math.Max(area.Left, area.Right - canvasWidth));
        canvasTop = Math.Clamp(canvasTop, area.Top, Math.Max(area.Top, area.Bottom - canvasHeight));

        _windowLocation = new Point((int)Math.Round(canvasLeft), (int)Math.Round(canvasTop));
        Location = _windowLocation;
    }

    /// <summary>
    /// Modern applications draw their own caret and do not expose it to GetGUIThreadInfo. UI
    /// Automation is too slow to block the first paint, so the pill appears immediately at the
    /// native anchor and moves to the exact caret when the lookup finishes.
    /// </summary>
    private void BeginAnchorLookup(nint targetWindow, int version)
    {
        _ = Task.Run(() =>
                CaretLocator.TryGetUiAutomationAnchor(targetWindow, out var anchor, out _)
                    ? anchor
                    : (Point?)null)
            .ContinueWith(
                task =>
                {
                    if (!task.IsCompletedSuccessfully || task.Result is not { } point)
                    {
                        return;
                    }

                    try
                    {
                        if (IsDisposed || !IsHandleCreated)
                        {
                            return;
                        }

                        BeginInvoke(() => ApplyAnchor(point, version));
                    }
                    catch (InvalidOperationException)
                    {
                        // The indicator was closed while the lookup was running.
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
    }

    private void ApplyAnchor(Point point, int version)
    {
        if (version != _anchorVersion
            || !Visible
            || _hiding
            || _state == DictationState.Error)
        {
            return;
        }

        if (point == Point.Empty || !SystemInformation.VirtualScreen.Contains(point))
        {
            return;
        }

        _anchor = point;
        _screenArea = Screen.FromPoint(point).WorkingArea;
        PlaceFromAnchor();
        Render();
    }

    private void Render()
    {
        if (!IsHandleCreated || _bitmapSize.Width <= 0 || _bitmapSize.Height <= 0)
        {
            return;
        }

        using var bitmap = new Bitmap(_bitmapSize.Width, _bitmapSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.ScaleTransform(_scale, _scale);

            DrawShadow(graphics);
            DrawSurface(graphics, PillLeft, PillTop, PillWidth, PillHeight, CornerRadius);
            DrawContent(graphics);
        }

        var alpha = (byte)Math.Clamp((int)(_opacity * 255f), 0, 255);
        LayeredWindow.Render(this, bitmap, _windowLocation, alpha);
    }

    private void DrawShadow(Graphics graphics)
    {
        var steps = _compact ? 2 : 4;
        for (var i = steps; i >= 1; i--)
        {
            var alpha = 6 + (steps - i) * 5;
            using var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
            var bounds = new RectangleF(
                PillLeft - i,
                PillTop - i + 2f,
                PillWidth + i * 2,
                PillHeight + i * 2);
            using var path = RoundedRectangle(bounds, CornerRadius + i);
            graphics.FillPath(brush, path);
        }
    }

    private static void DrawSurface(Graphics graphics, float left, float top, float width, float height, float radius)
    {
        var bounds = new RectangleF(left, top, width, height);
        using var path = RoundedRectangle(bounds, radius);

        using var gradient = new LinearGradientBrush(
            new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height + 1),
            SurfaceTop,
            SurfaceBottom,
            LinearGradientMode.Vertical);
        graphics.FillPath(gradient, path);

        using var border = new Pen(BorderColor, 1f);
        graphics.DrawPath(border, path);
    }

    private void DrawContent(Graphics graphics)
    {
        var centerX = PillLeft + PillWidth / 2f;
        var centerY = PillTop + PillHeight / 2f;

        switch (_state)
        {
            case DictationState.Listening:
                DrawWaveform(graphics, centerX, centerY);
                break;

            case DictationState.Initializing:
            case DictationState.Processing:
            case DictationState.Inserting:
                DrawAiThinking(graphics, centerX, centerY);
                break;

            case DictationState.Completed:
                if (_compact)
                {
                    DrawCheck(graphics, centerX, centerY, 11f);
                }
                else
                {
                    DrawCompleted(graphics, centerX, centerY);
                }

                break;

            case DictationState.Error:
                DrawError(graphics, centerX, centerY);
                break;
        }
    }

    private void DrawWaveform(Graphics graphics, float centerX, float centerY)
    {
        var count = _compact ? 9 : 15;
        var barWidth = _compact ? 2f : 3f;
        var gap = _compact ? 3.2f : 6.5f;
        var totalWidth = count * barWidth + (count - 1) * gap;
        var left = centerX - totalWidth / 2f;

        for (var i = 0; i < count; i++)
        {
            var offset = (i - (count - 1) / 2.0) / ((count - 1) / 2.0);
            var envelope = 1.0 - 0.55 * offset * offset;
            var energy = 0.25 + 0.75 * _levelSmooth;
            var target = (0.12 + 0.88 * Math.Abs(Math.Sin(_phase * 1.15 + i * 0.45)) * envelope) * energy;
            _levels[i] += (target - _levels[i]) * 0.3;

            var height = (_compact ? 1.8f : 3.5f) + (float)_levels[i] * (_compact ? 8.8f : 22f);
            var x = left + i * (barWidth + gap);
            var bounds = new RectangleF(x, centerY - height / 2f, barWidth, height);
            using var path = RoundedRectangle(bounds, barWidth / 2f);
            var isCenter = Math.Abs(offset) < 0.2;
            var color = isCenter ? AccentBright : Accent;
            var alpha = isCenter ? 245 : (int)(135 + 70 * envelope);
            using var brush = new SolidBrush(Color.FromArgb(alpha, color));
            graphics.FillPath(brush, path);
        }
    }

    /// <summary>A compact neural pulse: four nodes joined by links with packets travelling along them.</summary>
    private void DrawAiThinking(Graphics graphics, float centerX, float centerY)
    {
        var s = _compact ? 0.36f : 1f;
        PointF[] nodes =
        [
            new(centerX - 46f * s, centerY + 4f * s),
            new(centerX - 15f * s, centerY - 7f * s),
            new(centerX + 15f * s, centerY + 7f * s),
            new(centerX + 46f * s, centerY - 4f * s),
        ];

        using var linkPen = new Pen(Color.FromArgb(42, Accent), Math.Max(0.7f, 1f * s));
        for (var i = 0; i < nodes.Length - 1; i++)
        {
            graphics.DrawLine(linkPen, nodes[i], nodes[i + 1]);
        }

        for (var packet = 0; packet < 2; packet++)
        {
            var segment = packet;
            var progress = (float)((_phase * 0.55 + packet * 0.5) % 1.0);
            var from = nodes[segment];
            var to = nodes[segment + 1];
            var px = from.X + (to.X - from.X) * progress;
            var py = from.Y + (to.Y - from.Y) * progress;

            using var glow = new SolidBrush(Color.FromArgb(55, AccentBright));
            graphics.FillEllipse(glow, px - 3.2f * s, py - 3.2f * s, 6.4f * s, 6.4f * s);
            using var dot = new SolidBrush(AccentBright);
            graphics.FillEllipse(dot, px - 1.3f * s, py - 1.3f * s, 2.6f * s, 2.6f * s);
        }

        for (var i = 0; i < nodes.Length; i++)
        {
            var pulse = 0.5 + 0.5 * Math.Sin(_phase * 1.5 - i * 0.9);
            var radius = (2.4f + 1.4f * (float)pulse) * s;
            using var halo = new SolidBrush(Color.FromArgb((int)(28 + 30 * pulse), Accent));
            graphics.FillEllipse(halo, nodes[i].X - radius - 2.5f * s, nodes[i].Y - radius - 2.5f * s, (radius + 2.5f * s) * 2, (radius + 2.5f * s) * 2);
            using var dot = new SolidBrush(Color.FromArgb((int)(150 + 90 * pulse), AccentBright));
            graphics.FillEllipse(dot, nodes[i].X - radius, nodes[i].Y - radius, radius * 2, radius * 2);
        }
    }

    private void DrawCompleted(Graphics graphics, float centerX, float centerY)
    {
        var text = string.IsNullOrWhiteSpace(_message) ? "Inserted" : _message;
        var size = graphics.MeasureString(text, _textFont);
        var groupWidth = 16f + 10f + size.Width;
        var startX = centerX - groupWidth / 2f;

        DrawCheck(graphics, startX + 8f, centerY);
        DrawText(graphics, text, TextPrimary, startX + 26f, size.Width + 4f);
    }

    private void DrawError(Graphics graphics, float centerX, float centerY)
    {
        const float textOffset = 52f;
        var text = Shorten(_message, 21);
        var size = graphics.MeasureString(text, _textFont);
        var available = PillWidth - textOffset - 38f;
        var textWidth = Math.Min(size.Width + 2f, available);
        var groupWidth = 16f + 8f + textWidth;

        // Center the icon+message in the area left of the copy glyph.
        var startX = PillLeft + Math.Max(18f, (PillWidth - 34f - groupWidth) / 2f);
        DrawAlert(graphics, startX + 8f, centerY);
        DrawText(graphics, text, TextPrimary, startX + 26f, textWidth);
        DrawCopyGlyph(graphics, centerY);
    }

    private void DrawCheck(Graphics graphics, float centerX, float centerY, float size = 16f)
    {
        var bounds = new RectangleF(centerX - size / 2f, centerY - size / 2f, size, size);
        var unit = size / 16f;
        using var circle = new Pen(Success, 1.8f * unit);
        using var check = new Pen(Success, 2.2f * unit)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        graphics.DrawEllipse(circle, bounds);
        graphics.DrawLines(check,
        [
            new PointF(centerX - 3.4f * unit, centerY + 0.4f * unit),
            new PointF(centerX - 0.7f * unit, centerY + 2.9f * unit),
            new PointF(centerX + 3.6f * unit, centerY - 3.0f * unit),
        ]);
    }

    private void DrawAlert(Graphics graphics, float centerX, float centerY)
    {
        const float size = 16f;
        var bounds = new RectangleF(centerX - size / 2f, centerY - size / 2f, size, size);
        using var circle = new Pen(Warning, 1.8f);
        using var mark = new Pen(Warning, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.DrawEllipse(circle, bounds);
        graphics.DrawLine(mark, centerX, centerY - 3.6f, centerX, centerY + 0.9f);
        using var dot = new SolidBrush(Warning);
        graphics.FillEllipse(dot, centerX - 1.1f, centerY + 3.1f, 2.2f, 2.2f);
    }

    private void DrawText(Graphics graphics, string text, Color color, float x, float width)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat
        {
            LineAlignment = StringAlignment.Center,
            Alignment = StringAlignment.Near,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        var bounds = new RectangleF(x, PillTop, width, PillHeight);
        graphics.DrawString(text, _textFont, brush, bounds, format);
    }

    private void DrawCopyGlyph(Graphics graphics, float centerY)
    {
        using var pen = new Pen(Accent, 1.3f);
        var left = PillLeft + PillWidth - 26f;
        var top = centerY - 6.5f;
        var back = new RectangleF(left - 3f, top - 1.5f, 9f, 11f);
        var front = new RectangleF(left + 1f, top + 2.5f, 9f, 11f);
        using var backPath = RoundedRectangle(back, 2f);
        using var frontPath = RoundedRectangle(front, 2f);
        graphics.DrawPath(pen, backPath);
        using var fill = new SolidBrush(SurfaceTop);
        graphics.FillPath(fill, frontPath);
        graphics.DrawPath(pen, frontPath);
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Max(0.5f, radius * 2f);
        if (diameter >= bounds.Width || diameter >= bounds.Height)
        {
            path.AddEllipse(bounds);
            return path;
        }

        var arc = new RectangleF(bounds.X, bounds.Y, diameter, diameter);
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static string Shorten(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)].TrimEnd() + "…";
}
