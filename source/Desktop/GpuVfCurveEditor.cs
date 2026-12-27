using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MROToolkit.Gpu;

namespace MROToolkit.Desktop;

public sealed class GpuVfCurveEditor : Control
{
    private NvapiVfPoint[] _original = Array.Empty<NvapiVfPoint>();
    private NvapiVfPoint[] _points = Array.Empty<NvapiVfPoint>();
    private readonly HashSet<int> _selected = new();
    private int[]? _dragFrequencies;
    private Point _start;
    private Point _end;
    private bool _selecting;
    private int _focusIndex = -1;
    private NvapiVfPoint[]? _editStartPoints;
    private readonly List<NvapiVfPoint[]> _undoHistory = new();
    private double _minimumFrequency;
    private double _maximumFrequency;
    internal bool FullRange { get; private set; }
    private double MinimumVoltage => FullRange && _points.Length > 0 ? _points[0].VoltageMv : 700;
    private double MaximumVoltage => FullRange && _points.Length > 0 ? _points[^1].VoltageMv : 1250;

    private bool IsEditable(int index) => index > 0
        && (FullRange || _points[index].VoltageMv is >= 700 and <= 1250);

    internal void SetFullRange(bool enabled)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        FullRange = enabled;
        _selected.Clear();
        _focusIndex = -1;
        for (int i = 0; i < _points.Length; i++)
        {
            if (!IsEditable(i)) _points[i] = _original[i];
        }
        ResetFrequencyAxis();
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal event EventHandler? Edited;
    internal event EventHandler? SelectionChanged;
    internal IReadOnlyList<NvapiVfPoint> Points => _points.ToArray();
    internal int SelectedCount => _selected.Count;
    internal bool IsDirty => !_points.SequenceEqual(_original);

    public GpuVfCurveEditor()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    internal void SetPoints(IReadOnlyList<NvapiVfPoint> points)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        _original = points.ToArray();
        _points = points.ToArray();
        _editStartPoints = null;
        _undoHistory.Clear();
        _selected.Clear();
        _focusIndex = -1;
        ResetFrequencyAxis();
        ToolTip = null;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private Rect Plot => new(54, 22, Math.Max(1, ActualWidth - 72), Math.Max(1, ActualHeight - 56));

    private Point Position(int index)
    {
        Rect plot = Plot;
        double voltageRange = Math.Max(1, MaximumVoltage - MinimumVoltage);
        double frequencyRange = Math.Max(1, _maximumFrequency - _minimumFrequency);
        return new Point(
            plot.Left + (_points[index].VoltageMv - MinimumVoltage) / voltageRange * plot.Width,
            plot.Bottom - (_points[index].FrequencyMhz - _minimumFrequency) / frequencyRange * plot.Height);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.DrawRectangle(Background ?? Brushes.Transparent, null, new Rect(RenderSize));
        if (_points.Length < 2) return;
        Rect plot = Plot;
        Brush gridBrush = (BorderBrush ?? Brushes.Gray).Clone();
        gridBrush.Opacity *= 0.22;
        Pen grid = new(gridBrush, 0.5);
        const int frequencyStep = 100;
        double lastFrequencyLabelY = double.PositiveInfinity;
        int firstFrequency = (int)_minimumFrequency;
        for (int frequency = firstFrequency; frequency <= _maximumFrequency; frequency += frequencyStep)
        {
            double y = plot.Bottom - (frequency - _minimumFrequency) / (_maximumFrequency - _minimumFrequency) * plot.Height;
            drawing.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            if ((lastFrequencyLabelY - y >= 12 && y - plot.Top >= 12) || frequency == _maximumFrequency)
            {
                DrawLabel(drawing, frequency.ToString(CultureInfo.InvariantCulture), new Point(8, y - 5), 8);
                lastFrequencyLabelY = y;
            }
        }
        const int voltageStep = 25;
        int firstVoltage = (int)Math.Ceiling(MinimumVoltage / voltageStep) * voltageStep;
        double previousLabelRight = double.NegativeInfinity;
        for (int voltage = firstVoltage; voltage <= MaximumVoltage; voltage += voltageStep)
        {
            double x = plot.Left + (voltage - MinimumVoltage) / Math.Max(1, MaximumVoltage - MinimumVoltage) * plot.Width;
            drawing.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            string voltageText = voltage.ToString(CultureInfo.InvariantCulture);
            double labelWidth = MeasureLabel(voltageText, 8).Width;
            if (x - labelWidth / 2 >= previousLabelRight + 4)
            {
                DrawLabel(drawing, voltageText, new Point(x - labelWidth / 2, plot.Bottom + 7), 8);
                previousLabelRight = x + labelWidth / 2;
            }
        }
        DrawLabel(drawing, "MHz", new Point(2, 1));
        DrawLabel(drawing, "mV", new Point(plot.Right - 18, ActualHeight - 15));
        Brush accent = Foreground ?? Brushes.DodgerBlue;
        Pen curve = new(accent, 1.5);
        drawing.PushClip(new RectangleGeometry(plot));
        for (int i = 1; i < _points.Length; i++)
        {
            drawing.DrawLine(curve, Position(i - 1), Position(i));
        }
        for (int i = 0; i < _points.Length; i++)
        {
            if (_points[i].VoltageMv < MinimumVoltage || _points[i].VoltageMv > MaximumVoltage) continue;
            bool selected = _selected.Contains(i);
            double radius = selected ? 4 : 2.5;
            drawing.DrawEllipse(i == 0 ? BorderBrush : accent, selected ? new Pen(accent, 2) : null,
                Position(i), radius, radius);
        }
        drawing.Pop();
        if (_focusIndex >= 0 && _selected.Contains(_focusIndex))
        {
            int index = _focusIndex;
            Point point = Position(index);
            Pen guide = new(accent, 0.8) { DashStyle = new DashStyle(new[] { 2.0, 3.0 }, 0) };
            drawing.DrawLine(guide, new Point(point.X, plot.Top), new Point(point.X, plot.Bottom));
            drawing.DrawLine(guide, new Point(plot.Left, point.Y), new Point(plot.Right, point.Y));
            string text = $"{_points[index].VoltageMv} mV · {_points[index].DeltaMhz:+0;-0;0} MHz · {_points[index].FrequencyMhz} MHz";
            DrawLabel(drawing, text, new Point(Math.Clamp(point.X - 34, plot.Left, plot.Right - 95), Math.Max(2, point.Y - 22)));
            DrawAxisLabel(drawing, $"{_points[index].VoltageMv} mV",
                new Point(Math.Clamp(point.X - 24, plot.Left, plot.Right - 54), plot.Bottom + 7), accent);
            DrawAxisLabel(drawing, $"{_points[index].FrequencyMhz} MHz",
                new Point(2, Math.Clamp(point.Y - 8, plot.Top, plot.Bottom - 18)), accent);
        }
        if (_selecting)
        {
            Brush shade = accent.Clone();
            shade.Opacity = 0.12;
            drawing.DrawRectangle(shade, new Pen(accent, 1), new Rect(
                new Point(Math.Min(_start.X, _end.X), plot.Top),
                new Point(Math.Max(_start.X, _end.X), plot.Bottom)));
        }
    }

    private FormattedText MeasureLabel(string text, double fontSize) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), fontSize,
            BorderBrush ?? Brushes.Gray, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawLabel(DrawingContext drawing, string text, Point position, double fontSize = 11)
    {
        FormattedText label = MeasureLabel(text, fontSize);
        drawing.DrawText(label, position);
    }

    private void DrawAxisLabel(DrawingContext drawing, string text, Point position, Brush accent)
    {
        FormattedText label = new(text, CultureInfo.CurrentUICulture, FlowDirection,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), 11,
            Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        Rect background = new(position.X - 3, position.Y - 2, label.Width + 6, label.Height + 4);
        Brush fill = accent.Clone();
        fill.Opacity = 0.85;
        drawing.DrawRoundedRectangle(fill, null, background, 2, 2);
        drawing.DrawText(label, position);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (!IsEnabled || _points.Length < 2 || e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        Focus();
        Point mouse = e.GetPosition(this);
        if (!Plot.Contains(mouse)) return;
        _start = _end = mouse;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        _selecting = shift || e.ChangedButton == MouseButton.Right;
        if (_selecting)
        {
            _selected.Clear();
            _focusIndex = -1;
        }
        else
        {
            int hit = HitPoint(_start);
            if (hit >= 0) _focusIndex = hit;
            if (!_selected.Contains(hit)) _selected.Clear();
            if (hit >= 0 && IsEditable(hit)) _selected.Add(hit);
            _dragFrequencies = hit >= 0 && IsEditable(hit) ? _points.Select(p => p.FrequencyMhz).ToArray() : null;
            _editStartPoints = _dragFrequencies == null ? null : _points.ToArray();
        }
        CaptureMouse();
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point mouse = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            int hit = HitPoint(mouse);
            ToolTip = hit >= 0 ? $"{_points[hit].VoltageMv} mV · {_points[hit].FrequencyMhz} MHz ({_points[hit].DeltaMhz:+0;-0;0} MHz)" : null;
            return;
        }
        if (_selecting)
        {
            _end = new Point(Math.Clamp(mouse.X, Plot.Left, Plot.Right), Math.Clamp(mouse.Y, Plot.Top, Plot.Bottom));
            Rect selection = new(
                new Point(Math.Min(_start.X, _end.X), Plot.Top),
                new Point(Math.Max(_start.X, _end.X), Plot.Bottom));
            _selected.Clear();
            for (int i = 1; i < _points.Length; i++)
            {
                if (IsEditable(i) && selection.Contains(Position(i))) _selected.Add(i);
            }
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
        else if (_dragFrequencies != null)
        {
            int delta = (int)Math.Round((_start.Y - mouse.Y) / Plot.Height * (_maximumFrequency - _minimumFrequency));
            MoveSelection(delta, _dragFrequencies);
        }
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (!IsMouseCaptured || e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (_selecting && (_end - _start).Length < 4)
        {
            int hit = HitPoint(e.GetPosition(this));
            if (hit >= 0 && IsEditable(hit))
            {
                _focusIndex = hit;
                _selected.Add(hit);
            }
        }
        ReleaseMouseCapture();
        CommitPendingEdit();
        ExpandFrequencyAxis();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CommitPendingEdit();
        _selecting = false;
        _dragFrequencies = null;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Z)
        {
            UndoLastEdit();
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down) || _selected.Count == 0) return;
        NvapiVfPoint[] before = _points.ToArray();
        MoveSelection(e.Key == Key.Up ? 1 : -1, _points.Select(p => p.FrequencyMhz).ToArray());
        PushUndo(before);
        ExpandFrequencyAxis();
        e.Handled = true;
    }

    private void CommitPendingEdit()
    {
        if (_editStartPoints is not { } before) return;
        _editStartPoints = null;
        PushUndo(before);
    }

    private void PushUndo(NvapiVfPoint[] before)
    {
        if (before.SequenceEqual(_points)) return;
        if (_undoHistory.Count == 5) _undoHistory.RemoveAt(0);
        _undoHistory.Add(before);
    }

    private void UndoLastEdit()
    {
        if (_undoHistory.Count == 0) return;
        _points = _undoHistory[^1];
        _undoHistory.RemoveAt(_undoHistory.Count - 1);
        _selected.RemoveWhere(index => index < 0 || index >= _points.Length || !IsEditable(index));
        if (_focusIndex < 0 || !_selected.Contains(_focusIndex)) _focusIndex = -1;
        ResetFrequencyAxis();
        InvalidateVisual();
        Edited?.Invoke(this, EventArgs.Empty);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private int HitPoint(Point mouse)
    {
        int hit = -1;
        double nearest = 9;
        for (int i = 0; i < _points.Length; i++)
        {
            if (!Plot.Contains(Position(i))) continue;
            double distance = (Position(i) - mouse).Length;
            if (distance < nearest) { hit = i; nearest = distance; }
        }
        return hit;
    }

    private void MoveSelection(int delta, int[] baseline)
    {
        _selected.RemoveWhere(index => !IsEditable(index));
        if (_selected.Count == 0) return;
        long minimum = int.MinValue;
        long maximum = int.MaxValue;
        foreach (int i in _selected)
        {
            long stock = (long)_original[i].FrequencyMhz - _original[i].DeltaMhz;
            minimum = Math.Max(minimum, Math.Max(1, stock + int.MinValue / 1000) - baseline[i]);
            maximum = Math.Min(maximum, Math.Min(int.MaxValue, stock + int.MaxValue / 1000) - baseline[i]);
        }
        if (minimum > maximum) return;
        delta = (int)Math.Clamp((long)delta, minimum, maximum);
        bool changed = false;
        foreach (int i in _selected)
        {
            int frequency = baseline[i] + delta;
            int stock = _original[i].FrequencyMhz - _original[i].DeltaMhz;
            changed |= frequency != _points[i].FrequencyMhz;
            _points[i] = _points[i] with { FrequencyMhz = frequency, DeltaMhz = frequency - stock };
        }
        if (!changed) return;
        InvalidateVisual();
        Edited?.Invoke(this, EventArgs.Empty);
    }

    private void ExpandFrequencyAxis()
    {
        if (!FullRange || _points.Length == 0) return;
        _minimumFrequency = Math.Min(_minimumFrequency, Math.Floor(_points.Min(p => p.FrequencyMhz) / 100.0) * 100);
        _maximumFrequency = Math.Max(_maximumFrequency, Math.Ceiling((_points.Max(p => p.FrequencyMhz) + 100.0) / 100) * 100);
        InvalidateVisual();
    }

    private void ResetFrequencyAxis()
    {
        _minimumFrequency = 500;
        _maximumFrequency = 3500;
        ExpandFrequencyAxis();
    }

}
