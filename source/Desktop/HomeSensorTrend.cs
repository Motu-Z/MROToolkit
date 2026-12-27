using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MROToolkit.Desktop;

internal readonly record struct HomeTrendRates(
    double? ReceiveBytesPerSecond,
    double? SendBytesPerSecond,
    double? DiskReadBytesPerSecond,
    double? DiskWriteBytesPerSecond);

internal sealed class HomeSensorTrendRateReader(
    Func<bool, CancellationToken, HomeTrendRates> sample,
    Action? reportSlowRead = null)
{
    private const int StaleAfterMs = 10000;
    private bool _reading;
    private bool _needsBaseline = true;
    private bool _reportedStale;
    private long _startedAt;

    internal void ResetBaseline() => _needsBaseline = true;

    internal async Task<HomeTrendRates?> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_reading)
            return Environment.TickCount64 - _startedAt >= StaleAfterMs ? MarkStale() : null;
        _reading = true;
        _reportedStale = false;
        _startedAt = Environment.TickCount64;
        bool resetBaseline = _needsBaseline;
        try
        {
            HomeTrendRates rates = await Task.Run(() => sample(resetBaseline, cancellationToken), cancellationToken);
            if (cancellationToken.IsCancellationRequested) return null;
            if (Environment.TickCount64 - _startedAt >= StaleAfterMs)
                return MarkStale();
            _needsBaseline = false;
            return rates;
        }
        finally { _reading = false; }
    }

    private HomeTrendRates MarkStale()
    {
        _needsBaseline = true;
        if (!_reportedStale)
        {
            _reportedStale = true;
            reportSlowRead?.Invoke();
        }
        return default;
    }
}

internal sealed class HomeSensorTrendSampler : IDisposable
{
    private readonly object _networkGate = new();
    private readonly object _diskGate = new();
    private PerformanceCounter? _diskRead;
    private PerformanceCounter? _diskWrite;
    private long _diskReadRetryAt;
    private long _diskWriteRetryAt;
    private readonly Action<string>? _reportError;
    private readonly Dictionary<string, long> _lastErrorTicks = new();
    private readonly Dictionary<string, (long Received, long Sent, long Tick)> _networkBaselines = new(StringComparer.Ordinal);
    private volatile bool _disposed;

    internal HomeSensorTrendSampler(Action<string>? reportError = null) => _reportError = reportError;

    private double? ReadDiskCounter(ref PerformanceCounter? counter, ref long retryAt, string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Environment.TickCount64 < retryAt) return null;
        try
        {
            if (counter == null)
            {
                counter = new PerformanceCounter("PhysicalDisk", name, "_Total", readOnly: true);
                counter.NextValue();
                return null;
            }
            double value = counter.NextValue();
            return double.IsFinite(value) && value >= 0 ? value : null;
        }
        catch (Exception ex)
        {
            retryAt = Environment.TickCount64 + 30000;
            try { counter?.Dispose(); } catch { }
            counter = null;
            ReportFailure(name, ex);
            return null;
        }
    }

    private void ReportFailure(string source, Exception error)
    {
        long now = Environment.TickCount64;
        lock (_lastErrorTicks)
        {
            if (_lastErrorTicks.TryGetValue(source, out long previous) && now - previous < 30000) return;
            _lastErrorTicks[source] = now;
        }
        _reportError?.Invoke("[sensor-trends] read failed · " + source + " · " + error.Message);
    }

    internal HomeTrendRates SampleNetwork(bool resetBaseline = false, CancellationToken cancellationToken = default)
    {
        lock (_networkGate)
        {
            if (_disposed) return default;
            cancellationToken.ThrowIfCancellationRequested();
            long now = Environment.TickCount64;
            if (resetBaseline) _networkBaselines.Clear();
            HomeTrendRates next = default;
            try
            {
                double receivedRate = 0;
                double sentRate = 0;
                bool hasRate = false;
                HashSet<string> activeAdapters = new(StringComparer.Ordinal);
                foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel
                        || adapter.OperationalStatus != OperationalStatus.Up) continue;
                    activeAdapters.Add(adapter.Id);
                    try
                    {
                        IPInterfaceStatistics statistics = adapter.GetIPStatistics();
                        long received = statistics.BytesReceived;
                        long sent = statistics.BytesSent;
                        if (_networkBaselines.TryGetValue(adapter.Id, out var previous)
                            && now > previous.Tick && now - previous.Tick <= 15000
                            && received >= previous.Received && sent >= previous.Sent)
                        {
                            double seconds = (now - previous.Tick) / 1000.0;
                            receivedRate += (received - previous.Received) / seconds;
                            sentRate += (sent - previous.Sent) / seconds;
                            hasRate = true;
                        }
                        _networkBaselines[adapter.Id] = (received, sent, now);
                    }
                    catch (Exception ex)
                    {
                        ReportFailure("network-adapter", ex);
                    }
                }
                foreach (string id in _networkBaselines.Keys.Where(id => !activeAdapters.Contains(id)).ToArray())
                    _networkBaselines.Remove(id);
                if (hasRate || activeAdapters.Count == 0)
                {
                    next = next with
                    {
                        ReceiveBytesPerSecond = receivedRate,
                        SendBytesPerSecond = sentRate
                    };
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _networkBaselines.Clear();
                ReportFailure("network", ex);
            }

            if (resetBaseline) return default;
            return next;
        }
    }

    internal HomeTrendRates SampleDisk(bool resetBaseline = false, CancellationToken cancellationToken = default)
    {
        lock (_diskGate)
        {
            if (_disposed) return default;
            double? read = ReadDiskCounter(ref _diskRead, ref _diskReadRetryAt, "Disk Read Bytes/sec", cancellationToken);
            double? write = ReadDiskCounter(ref _diskWrite, ref _diskWriteRetryAt, "Disk Write Bytes/sec", cancellationToken);
            return resetBaseline ? default : new HomeTrendRates(null, null, read, write);
        }
    }

    internal static string FormatRate(double? bytesPerSecond)
    {
        if (!bytesPerSecond.HasValue || !double.IsFinite(bytesPerSecond.Value) || bytesPerSecond.Value < 0) return "—";
        double value = bytesPerSecond.Value;
        string[] units = { "B/s", "KB/s", "MB/s", "GB/s" };
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString(value >= 100 ? "0" : "0.0", CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_diskGate)
        {
            _diskRead?.Dispose();
            _diskWrite?.Dispose();
            _diskRead = null;
            _diskWrite = null;
        }
    }
}

internal sealed class HomeSensorTrendCard : Border
{
    private readonly TextBlock _value;
    private readonly TextBlock _detail;
    private readonly TrendSparkline _chart;

    internal HomeSensorTrendCard(string title)
    {
        SetResourceReference(StyleProperty, "Card");
        Padding = new Thickness(12, 10, 12, 9);
        Margin = new Thickness(2);
        MinHeight = 122;
        Child = BuildContent(title, out _value, out _detail, out _chart);
    }

    private static StackPanel BuildContent(string title, out TextBlock value, out TextBlock detail, out TrendSparkline chart)
    {
        TextBlock titleBlock = new() { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        value = new TextBlock { Text = "—", FontSize = 24, FontWeight = FontWeights.Light, Margin = new Thickness(0, 1, 0, 0) };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        detail = new TextBlock { Text = "", FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 2) };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        chart = new TrendSparkline { Height = 38, Margin = new Thickness(0, 1, 0, 0) };
        StackPanel content = new();
        content.Children.Add(titleBlock);
        content.Children.Add(value);
        content.Children.Add(detail);
        content.Children.Add(chart);
        return content;
    }

    internal void Update(double? value, string unit, string detail, double? maximum = null)
    {
        _value.Text = value.HasValue ? Math.Round(value.Value).ToString(CultureInfo.CurrentCulture) + unit : "—";
        _detail.Text = detail;
        _chart.Push(value, null, maximum);
    }

    internal void UpdatePair(int first, int second)
    {
        _value.Text = (first >= 0 ? first.ToString(CultureInfo.CurrentCulture) : "—")
            + " / " + (second >= 0 ? second.ToString(CultureInfo.CurrentCulture) : "—") + " RPM";
        _detail.Text = "CPU / GPU";
        _chart.Push(first >= 0 ? first : null, second >= 0 ? second : null);
    }

    internal void UpdatePairRate(double? first, double? second, string firstLabel = "↓", string secondLabel = "↑")
    {
        _value.Text = first.HasValue || second.HasValue
            ? HomeSensorTrendSampler.FormatRate((first ?? 0) + (second ?? 0)) : "—";
        _detail.Text = firstLabel + " " + HomeSensorTrendSampler.FormatRate(first)
            + "  " + secondLabel + " " + HomeSensorTrendSampler.FormatRate(second);
        _chart.Push(first, second);
    }

    internal void ClearHistory() => _chart.ClearHistory();
    internal void StopAnimation() => _chart.StopAnimation();
}

internal sealed class TrendSparkline : Control
{
    private const int HistoryCapacity = 60;
    private readonly TranslateTransform _scrollTransform = new();
    private readonly Queue<double?> _first = new();
    private readonly Queue<double?> _second = new();
    private double? _fixedMaximum;
    private DrawingGroup? _seriesDrawing;
    private Size _seriesSize;

    internal TrendSparkline()
    {
        IsHitTestVisible = false;
        SetResourceReference(ForegroundProperty, "AccentBrush");
        SetResourceReference(BorderBrushProperty, "MutedBrush");
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty || e.Property == BorderBrushProperty)
        {
            _seriesDrawing = null;
            InvalidateVisual();
        }
    }

    internal void ClearHistory()
    {
        StopAnimation();
        _first.Clear();
        _second.Clear();
        _fixedMaximum = null;
        _seriesDrawing = null;
        InvalidateVisual();
    }

    internal void Push(double? first, double? second, double? maximum = null)
    {
        Add(_first, first);
        Add(_second, second);
        _fixedMaximum = maximum;
        _seriesDrawing = null;
        if (IsVisible && _first.Count > 1)
        {
            double step = Math.Max(1, ActualWidth - 2) / (HistoryCapacity - 1);
            DoubleAnimation animation = new(step, 0, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(animation, 30);
            _scrollTransform.BeginAnimation(TranslateTransform.XProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }
        InvalidateVisual();
    }

    internal void StopAnimation() => _scrollTransform.BeginAnimation(TranslateTransform.XProperty, null);

    private static void Add(Queue<double?> queue, double? value)
    {
        queue.Enqueue(value is >= 0 && double.IsFinite(value.Value) ? value : null);
        while (queue.Count > HistoryCapacity) queue.Dequeue();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        Rect area = new(1, 2, Math.Max(1, ActualWidth - 2), Math.Max(1, ActualHeight - 4));
        if (area.Width < 2 || area.Height < 2) return;
        Brush gridBrush = (TryFindResource("CardBorderBrush") as Brush ?? Brushes.Gray).Clone();
        gridBrush.Opacity = 0.22;
        Pen grid = new(gridBrush, 0.5);
        for (int i = 1; i <= 2; i++)
        {
            double y = area.Top + area.Height * i / 3;
            drawing.DrawLine(grid, new Point(area.Left, y), new Point(area.Right, y));
        }
        if (_seriesDrawing == null || _seriesSize != RenderSize)
        {
            double maximum = _fixedMaximum ?? Math.Max(1, _first.Concat(_second).Where(value => value.HasValue).Select(value => value!.Value).DefaultIfEmpty(1).Max());
            DrawingGroup series = new();
            using (DrawingContext context = series.Open())
            {
                DrawSeries(context, _first, area, maximum, (Foreground ?? Brushes.DodgerBlue).CloneCurrentValue(), 1.6);
                DrawSeries(context, _second, area, maximum, (BorderBrush ?? Brushes.MediumPurple).CloneCurrentValue(), 1.3);
            }
            series.Freeze();
            _seriesDrawing = series;
            _seriesSize = RenderSize;
        }
        drawing.PushClip(new RectangleGeometry(new Rect(area.Left, 0, area.Width, ActualHeight)));
        drawing.PushTransform(_scrollTransform);
        drawing.DrawDrawing(_seriesDrawing);
        drawing.Pop();
        drawing.Pop();
    }

    private static void DrawSeries(DrawingContext drawing, IEnumerable<double?> values, Rect area, double maximum, Brush brush, double thickness)
    {
        double?[] points = values.ToArray();
        if (points.Length == 0) return;
        Pen pen = new(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        List<List<Point>> runs = new();
        int previous = -1;
        for (int i = 0; i < points.Length; i++)
        {
            if (!points[i].HasValue) continue;
            if (previous < 0 || i - previous > 2) runs.Add(new List<Point>());
            runs[^1].Add(Position(i, points.Length, points[i]!.Value, area, maximum));
            previous = i;
        }
        foreach (List<Point> run in runs)
        {
            if (run.Count == 1) drawing.DrawEllipse(brush, null, run[0], thickness / 2, thickness / 2);
            else drawing.DrawGeometry(null, pen, CreateCurve(run));
        }
    }

    private static StreamGeometry CreateCurve(IReadOnlyList<Point> points)
    {
        double[] slopes = new double[points.Count - 1];
        double[] tangents = new double[points.Count];
        for (int i = 0; i < slopes.Length; i++)
            slopes[i] = (points[i + 1].Y - points[i].Y) / (points[i + 1].X - points[i].X);
        tangents[0] = slopes[0];
        tangents[^1] = slopes[^1];
        // Monotone cubic interpolation preserves sample peaks and zero baselines.
        for (int i = 1; i < points.Count - 1; i++)
        {
            double leftSlope = slopes[i - 1];
            double rightSlope = slopes[i];
            if (leftSlope * rightSlope <= 0) continue;
            double leftSpan = points[i].X - points[i - 1].X;
            double rightSpan = points[i + 1].X - points[i].X;
            double leftWeight = 2 * rightSpan + leftSpan;
            double rightWeight = rightSpan + 2 * leftSpan;
            tangents[i] = (leftWeight + rightWeight) / (leftWeight / leftSlope + rightWeight / rightSlope);
        }
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 0; i < slopes.Length; i++)
            {
                Point start = points[i];
                Point end = points[i + 1];
                double controlSpan = (end.X - start.X) / 3;
                context.BezierTo(new Point(start.X + controlSpan, start.Y + tangents[i] * controlSpan),
                    new Point(end.X - controlSpan, end.Y - tangents[i + 1] * controlSpan),
                    end, isStroked: true, isSmoothJoin: true);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static Point Position(int index, int count, double value, Rect area, double maximum) =>
        new(area.Right - area.Width * (count - 1 - index) / (HistoryCapacity - 1),
            area.Bottom - area.Height * Math.Clamp(value / maximum, 0, 1));
}
