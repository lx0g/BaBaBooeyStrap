using System.Diagnostics;
using System.Globalization;
using System.IO.Packaging;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

/// <summary>
/// Zero-dependency STA WPF test runner that manages an isolated <see cref="ApartmentState.STA"/> thread,
/// <see cref="DispatcherSynchronizationContext"/>, <see cref="PackUriHelper.UriSchemePack"/>,
/// <see cref="DispatcherFrame"/> message pumping, <see cref="PresentationTraceSources.DataBindingSource"/>
/// error/warning detection, and deterministic <see cref="Dispatcher.InvokeShutdown"/> cleanup.
/// </summary>
public static class StaWpfRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static readonly object TraceGate = new();
    private static bool _traceInitialized;
    private static int _activeListeners;
    private static SourceLevels _originalTraceLevel;

    private static void AttachListener(TraceListener listener)
    {
        lock (TraceGate)
        {
            if (!_traceInitialized)
            {
                PresentationTraceSources.Refresh();
                _traceInitialized = true;
            }
            var source = PresentationTraceSources.DataBindingSource;
            if (_activeListeners++ == 0)
            {
                _originalTraceLevel = source.Switch.Level;
                source.Switch.Level |= SourceLevels.Warning;
            }
            source.Listeners.Add(listener);
        }
    }

    private static void DetachListener(TraceListener listener)
    {
        lock (TraceGate)
        {
            var source = PresentationTraceSources.DataBindingSource;
            source.Listeners.Remove(listener);
            if (--_activeListeners == 0) source.Switch.Level = _originalTraceLevel;
        }
    }

    public static void Run(Action action, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        Run<object?>(() =>
        {
            action();
            return null;
        }, timeout);
    }

    public static T Run<T>(Func<T> func, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(func);
        var (result, warnings) = RunInternal(func, timeout);
        if (warnings.Count > 0)
        {
            throw new InvalidOperationException(
                $"WPF data-binding errors/warnings detected ({warnings.Count}):{Environment.NewLine}" +
                string.Join(Environment.NewLine, warnings));
        }

        return result;
    }

    public static Task RunAsync(Func<Task> func, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(func);
        Run(() => ExecuteTaskOnCurrentDispatcher(async () =>
        {
            await func().ConfigureAwait(true);
            return (object?)null;
        }), timeout);
        return Task.CompletedTask;
    }

    public static Task<T> RunAsync<T>(Func<Task<T>> func, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(func);
        T result = Run(() => ExecuteTaskOnCurrentDispatcher(func), timeout);
        return Task.FromResult(result);
    }

    /// <summary>
    /// Runs <paramref name="action"/> on an isolated STA dispatcher and returns captured WPF data-binding
    /// warnings/errors instead of throwing on them (used to verify negative binding detection).
    /// </summary>
    public static IReadOnlyList<string> RunCapturingBindingWarnings(Action action, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        var (_, warnings) = RunInternal<object?>(() =>
        {
            action();
            return null;
        }, timeout);
        return warnings;
    }

    /// <summary>
    /// Pumps the current STA <see cref="Dispatcher"/> up to <paramref name="priority"/> using a <see cref="DispatcherFrame"/>.
    /// </summary>
    public static void PumpDispatcher(DispatcherPriority priority = DispatcherPriority.Background)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static T ExecuteTaskOnCurrentDispatcher<T>(Func<Task<T>> func)
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        Task<T> task = func();

        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(
                _ =>
                {
                    frame.Continue = false;
                    if (!dispatcher.HasShutdownStarted)
                    {
                        dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => frame.Continue = false));
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            if (!task.IsCompleted)
            {
                Dispatcher.PushFrame(frame);
            }
        }

        return task.GetAwaiter().GetResult();
    }

    private static (T Result, IReadOnlyList<string> BindingWarnings) RunInternal<T>(Func<T> func, TimeSpan? timeout)
    {
        TimeSpan effectiveTimeout = timeout ?? DefaultTimeout;
        T result = default!;
        Exception? threadException = null;
        var bindingWarnings = new List<string>();
        Dispatcher? staDispatcher = null;
        using var dispatcherReady = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            staDispatcher = dispatcher;
            dispatcherReady.Set();

            SynchronizationContext? previousSyncContext = SynchronizationContext.Current;
            var traceListener = new BindingWarningListener(bindingWarnings);
            AttachListener(traceListener);

            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                _ = PackUriHelper.UriSchemePack;

                result = func();
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
            finally
            {
                try
                {
                    CloseWindowsForDispatcher(dispatcher);
                }
                catch
                {
                }

                traceListener.FlushPending();
                DetachListener(traceListener);
                SynchronizationContext.SetSynchronizationContext(previousSyncContext);

                if (!dispatcher.HasShutdownStarted)
                {
                    try
                    {
                        dispatcher.InvokeShutdown();
                    }
                    catch
                    {
                    }
                }
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        if (!thread.Join(effectiveTimeout))
        {
            dispatcherReady.Wait(TimeSpan.FromSeconds(1));
            try
            {
                staDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
            }
            catch
            {
            }

            if (threadException != null)
            {
                ExceptionDispatchInfo.Capture(threadException).Throw();
            }

            throw new TimeoutException($"STA WPF runner timed out after {effectiveTimeout.TotalSeconds:0.##} seconds.");
        }

        if (threadException != null)
        {
            ExceptionDispatchInfo.Capture(threadException).Throw();
        }

        return (result, bindingWarnings);
    }

    private static void CloseWindowsForDispatcher(Dispatcher dispatcher)
    {
        var windowsToClose = new List<Window>();
        foreach (PresentationSource source in PresentationSource.CurrentSources)
        {
            if (source is HwndSource hwndSource &&
                hwndSource.RootVisual is Window window &&
                window.Dispatcher == dispatcher)
            {
                windowsToClose.Add(window);
            }
        }

        foreach (Window window in windowsToClose)
        {
            try
            {
                window.Content = null;
                window.Close();
            }
            catch
            {
            }
        }
    }

    private sealed class BindingWarningListener : TraceListener
    {
        private readonly List<string> _messages;
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly StringBuilder _pending = new();
        private readonly object _gate = new();

        public BindingWarningListener(List<string> messages)
        {
            _messages = messages;
        }

        public override void Write(string? message)
        {
            if (Environment.CurrentManagedThreadId != _threadId || string.IsNullOrEmpty(message))
            {
                return;
            }

            lock (_gate)
            {
                _pending.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            if (Environment.CurrentManagedThreadId != _threadId) return;
            lock (_gate)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    _pending.Append(message);
                }

                string full = _pending.ToString().Trim();
                _pending.Clear();
                if (!string.IsNullOrEmpty(full))
                {
                    _messages.Add(full);
                }
            }
        }

        public void FlushPending()
        {
            lock (_gate)
            {
                string remaining = _pending.ToString().Trim();
                _pending.Clear();
                if (!string.IsNullOrEmpty(remaining))
                {
                    _messages.Add(remaining);
                }
            }
        }
    }
}

public sealed record LayoutViolation(string Category, string ElementDescription, string Message);

public sealed record LayoutAuditResult(
    double Width,
    double Height,
    double DpiScale,
    IReadOnlyList<LayoutViolation> Violations)
{
    public bool IsValid => Violations.Count == 0;

    public void AssertValid()
    {
        if (Violations.Count > 0)
        {
            string details = string.Join(
                Environment.NewLine,
                Violations.Select(v => $"[{v.Category}] {v.ElementDescription}: {v.Message}"));

            throw new InvalidOperationException(
                $"WPF layout audit failed at {Width}x{Height} (DPI scale {DpiScale:0.##}) with {Violations.Count} violation(s):{Environment.NewLine}{details}");
        }
    }
}

/// <summary>
/// Walks a rendered WPF visual tree across arbitrary viewport dimensions and DPI scales,
/// asserting minimum interactive control size, unwrapped text fit, zero sibling overlap,
/// and viewport containment for non-scrollable elements.
/// </summary>
public static class WpfLayoutAuditor
{
    public static void AssertLayoutClean(
        FrameworkElement root,
        double width,
        double height,
        double dpiScale = 1.0,
        Action? pumpAction = null)
    {
        Audit(root, width, height, dpiScale, pumpAction).AssertValid();
    }

    public static LayoutAuditResult Audit(
        FrameworkElement root,
        double width,
        double height,
        double dpiScale = 1.0,
        Action? pumpAction = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (dpiScale <= 0) throw new ArgumentOutOfRangeException(nameof(dpiScale));

        VisualTreeHelper.SetRootDpi(root, new DpiScale(dpiScale, dpiScale));
        root.LayoutTransform = Math.Abs(dpiScale - 1.0) < 0.0001
            ? Transform.Identity
            : new ScaleTransform(dpiScale, dpiScale);

        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        if (pumpAction != null)
        {
            pumpAction();
        }
        else
        {
            StaWpfRunner.PumpDispatcher(DispatcherPriority.Loaded);
        }

        root.UpdateLayout();

        var violations = new List<LayoutViolation>();
        var interactiveControls = new List<(FrameworkElement Element, Rect Bounds)>();

        WalkVisualTree(
            current: root,
            root: root,
            viewportWidth: width,
            viewportHeight: height,
            dpiScale: dpiScale,
            insideScrollableX: false,
            insideScrollableY: false,
            scrollClipBounds: null,
            interactiveControls: interactiveControls,
            violations: violations);

        CheckPairwiseOverlap(interactiveControls, violations);

        return new LayoutAuditResult(width, height, dpiScale, violations);
    }

    private static void WalkVisualTree(
        DependencyObject current,
        FrameworkElement root,
        double viewportWidth,
        double viewportHeight,
        double dpiScale,
        bool insideScrollableX,
        bool insideScrollableY,
        Rect? scrollClipBounds,
        List<(FrameworkElement Element, Rect Bounds)> interactiveControls,
        List<LayoutViolation> violations)
    {
        if (current is UIElement ui && ui.Visibility != Visibility.Visible)
        {
            return;
        }

        if (current is Popup or AdornerLayer)
        {
            return;
        }

        if (current is FrameworkElement fe && !ReferenceEquals(fe, root))
        {
            bool isAuditedInteractive = IsAuditedInteractiveControl(fe);

            if (isAuditedInteractive && (fe.ActualWidth < 8.0 || fe.ActualHeight < 8.0))
            {
                violations.Add(new LayoutViolation(
                    "InteractiveControlSize",
                    DescribeElement(fe),
                    $"Visible interactive control has ActualWidth={fe.ActualWidth:0.##}, ActualHeight={fe.ActualHeight:0.##} (minimum 8x8 required)."));
            }

            if (fe is TextBlock tb)
            {
                AuditTextBlock(tb, insideScrollableX, violations);
            }

            if (fe.ActualWidth > 0 && fe.ActualHeight > 0 && TryGetScaledBounds(fe, root, dpiScale, out Rect scaledBounds))
            {
                if (isAuditedInteractive)
                {
                    if (scrollClipBounds.HasValue)
                    {
                        Rect clipped = Rect.Intersect(scaledBounds, scrollClipBounds.Value);
                        if (!clipped.IsEmpty && clipped.Width > 0.5 && clipped.Height > 0.5)
                        {
                            interactiveControls.Add((fe, clipped));
                        }
                    }
                    else
                    {
                        interactiveControls.Add((fe, scaledBounds));
                    }
                }

                if (!insideScrollableX &&
                    (scaledBounds.Left < -1.0 || scaledBounds.Right > viewportWidth + 1.0))
                {
                    violations.Add(new LayoutViolation(
                        "ViewportHorizontalBounds",
                        DescribeElement(fe),
                        $"Element bounds X=[{scaledBounds.Left:0.##}, {scaledBounds.Right:0.##}] exceed non-scrollable viewport [0, {viewportWidth:0.##}]."));
                }

                if (!insideScrollableY &&
                    (scaledBounds.Top < -1.0 || scaledBounds.Bottom > viewportHeight + 1.0))
                {
                    violations.Add(new LayoutViolation(
                        "ViewportVerticalBounds",
                        DescribeElement(fe),
                        $"Element bounds Y=[{scaledBounds.Top:0.##}, {scaledBounds.Bottom:0.##}] exceed non-scrollable viewport [0, {viewportHeight:0.##}]."));
                }
            }
        }

        bool childScrollX = insideScrollableX;
        bool childScrollY = insideScrollableY;
        Rect? childScrollClipBounds = scrollClipBounds;
        if (current is ScrollViewer sv)
        {
            bool canScrollX = sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled;
            bool canScrollY = sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
            childScrollX = insideScrollableX || canScrollX;
            childScrollY = insideScrollableY || canScrollY;

            if ((canScrollX || canScrollY) && TryGetScrollViewerViewportBounds(sv, root, dpiScale, out Rect svViewportBounds))
            {
                childScrollClipBounds = scrollClipBounds.HasValue
                    ? Rect.Intersect(scrollClipBounds.Value, svViewportBounds)
                    : svViewportBounds;
            }
        }

        int childCount = VisualTreeHelper.GetChildrenCount(current);
        for (int i = 0; i < childCount; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(current, i);
            WalkVisualTree(
                child,
                root,
                viewportWidth,
                viewportHeight,
                dpiScale,
                childScrollX,
                childScrollY,
                childScrollClipBounds,
                interactiveControls,
                violations);
        }
    }

    private static bool TryGetScrollViewerViewportBounds(
        ScrollViewer sv,
        FrameworkElement root,
        double dpiScale,
        out Rect viewportBounds)
    {
        if (sv.Template?.FindName("PART_ScrollContentPresenter", sv) is FrameworkElement scp &&
            scp.ActualWidth > 0 && scp.ActualHeight > 0 &&
            TryGetScaledBounds(scp, root, dpiScale, out viewportBounds))
        {
            return true;
        }

        if (sv.ActualWidth > 0 && sv.ActualHeight > 0 &&
            TryGetScaledBounds(sv, root, dpiScale, out Rect svBounds))
        {
            double w = sv.ViewportWidth > 0 ? Math.Min(svBounds.Width, sv.ViewportWidth * dpiScale) : svBounds.Width;
            double h = sv.ViewportHeight > 0 ? Math.Min(svBounds.Height, sv.ViewportHeight * dpiScale) : svBounds.Height;
            viewportBounds = new Rect(svBounds.X, svBounds.Y, w, h);
            return true;
        }

        viewportBounds = Rect.Empty;
        return false;
    }

    private static void AuditTextBlock(
        TextBlock tb,
        bool insideScrollableX,
        List<LayoutViolation> violations)
    {
        if (tb.TextTrimming != TextTrimming.None || tb.TextWrapping != TextWrapping.NoWrap)
        {
            return;
        }

        Geometry? layoutClip = LayoutInformation.GetLayoutClip(tb);
        double effectiveWidth = layoutClip != null ? Math.Min(tb.ActualWidth, layoutClip.Bounds.Width) : tb.ActualWidth;
        double effectiveHeight = layoutClip != null ? Math.Min(tb.ActualHeight, layoutClip.Bounds.Height) : tb.ActualHeight;

        if (tb.DesiredSize.Width > effectiveWidth + 1.0 || tb.DesiredSize.Height > effectiveHeight + 1.0)
        {
            violations.Add(new LayoutViolation(
                "TextDesiredSizeOverflow",
                DescribeElement(tb),
                $"DesiredSize=({tb.DesiredSize.Width:0.##}, {tb.DesiredSize.Height:0.##}) exceeds visible bounds ({effectiveWidth:0.##}, {effectiveHeight:0.##})."));
            return;
        }

        if (!insideScrollableX && !string.IsNullOrEmpty(tb.Text))
        {
            double pixelsPerDip = VisualTreeHelper.GetDpi(tb).PixelsPerDip;
            var typeface = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
            var formatted = new FormattedText(
                tb.Text,
                CultureInfo.CurrentUICulture,
                tb.FlowDirection,
                typeface,
                tb.FontSize,
                Brushes.Black,
                pixelsPerDip);

            double requiredWidth = formatted.WidthIncludingTrailingWhitespace + tb.Padding.Left + tb.Padding.Right;
            double requiredHeight = formatted.Height + tb.Padding.Top + tb.Padding.Bottom;

            if (requiredWidth > effectiveWidth + 2.0 || requiredHeight > effectiveHeight + 2.0)
            {
                violations.Add(new LayoutViolation(
                    "TextClipping",
                    DescribeElement(tb),
                    $"Unwrapped text '{TruncateForReport(tb.Text)}' requires ({requiredWidth:0.##}, {requiredHeight:0.##}) but visible bounds are ({effectiveWidth:0.##}, {effectiveHeight:0.##})."));
            }
        }
    }

    private static void CheckPairwiseOverlap(
        List<(FrameworkElement Element, Rect Bounds)> interactiveControls,
        List<LayoutViolation> violations)
    {
        for (int i = 0; i < interactiveControls.Count; i++)
        {
            var (elA, boundsA) = interactiveControls[i];
            for (int j = i + 1; j < interactiveControls.Count; j++)
            {
                var (elB, boundsB) = interactiveControls[j];

                if (elA.IsAncestorOf(elB) || elB.IsAncestorOf(elA))
                {
                    continue;
                }

                Rect intersection = Rect.Intersect(boundsA, boundsB);
                if (!intersection.IsEmpty)
                {
                    double area = intersection.Width * intersection.Height;
                    if (area > 0.5)
                    {
                        violations.Add(new LayoutViolation(
                            "ControlOverlap",
                            $"{DescribeElement(elA)} <-> {DescribeElement(elB)}",
                            $"Interactive controls overlap with intersection area {area:0.##} ({boundsA} vs {boundsB})."));
                    }
                }
            }
        }
    }

    private static bool IsAuditedInteractiveControl(FrameworkElement fe)
    {
        if (fe is RepeatButton repeatBtn && HasAncestor<ScrollBar>(repeatBtn))
        {
            return false;
        }

        if (fe is ToggleButton toggle && toggle.TemplatedParent is ComboBox)
        {
            return false;
        }

        return fe is Button or ToggleButton or CheckBox or RadioButton or ComboBox or Slider or TextBox;
    }

    private static bool HasAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        DependencyObject? current = VisualTreeHelper.GetParent(element);
        while (current != null)
        {
            if (current is T)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static bool TryGetScaledBounds(
        FrameworkElement element,
        FrameworkElement root,
        double dpiScale,
        out Rect scaledBounds)
    {
        try
        {
            GeneralTransform transform = element.TransformToAncestor(root);
            Rect localBounds = new(0, 0, element.ActualWidth, element.ActualHeight);
            Rect transformed = transform.TransformBounds(localBounds);
            scaledBounds = new Rect(
                transformed.X * dpiScale,
                transformed.Y * dpiScale,
                transformed.Width * dpiScale,
                transformed.Height * dpiScale);
            return true;
        }
        catch (InvalidOperationException)
        {
            scaledBounds = Rect.Empty;
            return false;
        }
    }

    private static string DescribeElement(FrameworkElement fe)
    {
        string namePart = string.IsNullOrEmpty(fe.Name) ? string.Empty : $"#{fe.Name}";
        return $"{fe.GetType().Name}{namePart}";
    }

    private static string TruncateForReport(string text)
    {
        return text.Length <= 32 ? text : text[..32] + "...";
    }
}
