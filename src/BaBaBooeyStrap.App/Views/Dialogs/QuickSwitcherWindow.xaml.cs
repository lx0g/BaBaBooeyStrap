using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Integrations.Window;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;

namespace BaBaBooeyStrap.App.Views.Dialogs;

public partial class QuickSwitcherWindow : Window
{
    private sealed class SwitcherRowItem
    {
        public required RunningRobloxInstance Instance { get; init; }
        public required UiSkinPaletteTokens Tokens { get; init; }
        public int ProcessId => Instance.ProcessId;
        public int SlotIndex => Instance.SlotIndex;
        public string SlotText => $"#{Instance.SlotIndex}";
        public string PrimaryTitle => Instance.EffectiveLabel;
        public string MonitorBadge => Instance.MonitorBadge;
        public Brush SlotBackground => Instance.IsFocused
            ? Tokens.AccentBrush
            : UiSkinVisualTokens.FreezeAlpha(Tokens.TextPrimaryColor, Tokens.IsLight ? (byte)28 : (byte)45);
        public Brush SlotForeground => Instance.IsFocused ? Tokens.InkBrush : Tokens.TextPrimaryBrush;
        public Brush TitleForeground => Tokens.TextPrimaryBrush;
        public Brush SubtitleForeground => Tokens.TextMutedBrush;
        public Brush BadgeBackground => UiSkinVisualTokens.FreezeAlpha(Tokens.TextPrimaryColor, Tokens.IsLight ? (byte)20 : (byte)32);
        public Visibility FocusedVisibility => Instance.IsFocused ? Visibility.Visible : Visibility.Collapsed;
        public Visibility MoveMonitorVisibility { get; init; }
        public string Subtitle
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(Instance.Notes))
                {
                    parts.Add(Instance.Notes!);
                }
                if (Instance.IsMinimized)
                {
                    parts.Add(LocalizationService.Instance.GetString("Str_QuickSwitcher_MinimizedState"));
                }
                if (Instance.IsExternal)
                {
                    parts.Add(LocalizationService.Instance.GetString("Str_QuickSwitcher_ExternalState"));
                }
                return string.Join(" · ", parts);
            }
        }
    }

    private readonly Action<int> _onFocusInstance;
    private readonly Action<int> _onMoveNextMonitor;
    private readonly Action<int> _onToggleMinimize;
    private readonly Action<int> _onCloseInstance;
    private readonly Action _onTileAll;

    private List<RunningRobloxInstance> _allInstances = new();
    private int _monitorCount = 1;
    private bool _allowClose;
    private bool _suppressDeactivateHide;
    private int? _pendingDigitPid;
    private Key? _pendingDigitKey;
    private readonly DispatcherTimer _digitReleaseFallbackTimer;

    public QuickSwitcherWindow(
        Action<int> onFocusInstance,
        Action<int> onMoveNextMonitor,
        Action<int> onToggleMinimize,
        Action<int> onCloseInstance,
        Action onTileAll)
    {
        _onFocusInstance = onFocusInstance ?? throw new ArgumentNullException(nameof(onFocusInstance));
        _onMoveNextMonitor = onMoveNextMonitor ?? throw new ArgumentNullException(nameof(onMoveNextMonitor));
        _onToggleMinimize = onToggleMinimize ?? throw new ArgumentNullException(nameof(onToggleMinimize));
        _onCloseInstance = onCloseInstance ?? throw new ArgumentNullException(nameof(onCloseInstance));
        _onTileAll = onTileAll ?? throw new ArgumentNullException(nameof(onTileAll));

        InitializeComponent();
        ApplySkinTokens();

        _digitReleaseFallbackTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _digitReleaseFallbackTimer.Tick += (_, _) =>
        {
            _digitReleaseFallbackTimer.Stop();
            CompletePendingDigitActivation();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != nint.Zero)
        {
            long exStyle = User32.GetWindowLongPtr(hwnd, User32.GWL_EXSTYLE).ToInt64();
            exStyle |= User32.WS_EX_TOOLWINDOW;
            User32.SetWindowLongPtr(hwnd, User32.GWL_EXSTYLE, unchecked((nint)exStyle));
        }
    }

    public void UpdateAndShow(IReadOnlyList<RunningRobloxInstance> instances, MonitorInfo targetMonitor, int monitorCount)
    {
        ClearPendingDigitActivation();
        _monitorCount = Math.Max(1, monitorCount);
        _allInstances = instances.ToList();
        ApplySkinTokens();

        _suppressDeactivateHide = true;
        try
        {
            SearchBox.Text = string.Empty;
            ApplyFilter();

            // Place initially using physical screen coordinates so WPF picks the target monitor's DPI cleanly.
            var helper = new WindowInteropHelper(this);
            nint hwnd = helper.EnsureHandle();
            User32.SetWindowPos(
                hwnd,
                nint.Zero,
                targetMonitor.WorkArea.Left + 40,
                targetMonitor.WorkArea.Top + 40,
                0,
                0,
                User32.SWP_NOSIZE | User32.SWP_NOZORDER | User32.SWP_NOACTIVATE);
            Show();

            UpdateLayout();
            CenterOnMonitorPhysical(targetMonitor);
            Activate();
            SearchBox.Focus();
        }
        finally
        {
            _suppressDeactivateHide = false;
        }
    }

    public void RefreshInstances(IReadOnlyList<RunningRobloxInstance> instances, int monitorCount)
    {
        _monitorCount = Math.Max(1, monitorCount);
        _allInstances = instances.ToList();
        if (IsVisible)
        {
            ApplyFilter();
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private void CenterOnMonitorPhysical(MonitorInfo monitor)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == nint.Zero) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        int physW = Math.Max(200, (int)Math.Round(ActualWidth * dpi.DpiScaleX));
        int physH = Math.Max(140, (int)Math.Round(ActualHeight * dpi.DpiScaleY));

        int x = monitor.WorkArea.Left + Math.Max(0, (monitor.WorkArea.Width - physW) / 2);
        int y = monitor.WorkArea.Top + Math.Max(0, (monitor.WorkArea.Height - physH) / 2);

        User32.SetWindowPos(
            hwnd,
            User32.HWND_TOPMOST,
            x,
            y,
            0,
            0,
            User32.SWP_NOSIZE | User32.SWP_SHOWWINDOW);
    }

    private UiSkinPaletteTokens _activeTokens = UiSkinVisualTokens.ResolveCurrent(surfaceAlpha: 245);

    private void ApplySkinTokens()
    {
        var tokens = UiSkinVisualTokens.ResolveCurrent(surfaceAlpha: 245);
        _activeTokens = tokens;

        CardBorder.Background = tokens.SurfaceBrush;
        CardBorder.BorderBrush = tokens.BorderBrush;
        CardBorder.BorderThickness = new Thickness(tokens.BorderThickness);
        CardBorder.CornerRadius = new CornerRadius(tokens.CornerRadius);

        TitleText.FontFamily = new FontFamily(tokens.DisplayFontFamily);
        TitleText.Foreground = tokens.TextPrimaryBrush;
        ShortcutBadge.Background = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, tokens.IsLight ? (byte)18 : (byte)28);
        ShortcutText.Foreground = tokens.TextMutedBrush;

        TileButton.Foreground = tokens.TextPrimaryBrush;
        TileButton.Background = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, tokens.IsLight ? (byte)20 : (byte)32);
        TileButton.BorderBrush = tokens.BorderBrush;

        EmptyStateText.Foreground = tokens.TextMutedBrush;
        FooterHintText.Foreground = tokens.TextMutedBrush;

        Resources["QSCornerRadius"] = new CornerRadius(Math.Max(4, tokens.CornerRadius * 0.55));
        Resources["QSRowBg"] = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, tokens.IsLight ? (byte)10 : (byte)18);
        Resources["QSRowBorder"] = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, tokens.IsLight ? (byte)22 : (byte)32);
        Resources["QSRowHoverBg"] = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, tokens.IsLight ? (byte)20 : (byte)34);
        Resources["QSRowHoverBorder"] = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, tokens.IsLight ? (byte)45 : (byte)75);
        Resources["QSRowSelBg"] = UiSkinVisualTokens.FreezeAlpha(tokens.AccentColor, tokens.IsLight ? (byte)30 : (byte)46);
        Resources["QSRowSelBorder"] = tokens.AccentBrush;
    }

    private void ApplyFilter()
    {
        string query = SearchBox.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _allInstances
            : _allInstances.Where(i =>
                    i.EffectiveLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(i.Notes) && i.Notes.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                    i.SlotIndex.ToString().Equals(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        var rows = filtered.Select(i => new SwitcherRowItem
        {
            Instance = i,
            Tokens = _activeTokens,
            MoveMonitorVisibility = _monitorCount > 1 ? Visibility.Visible : Visibility.Collapsed
        }).ToList();

        InstanceList.ItemsSource = rows;
        EmptyStateText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InstanceList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (rows.Count > 0)
        {
            int focusedIdx = rows.FindIndex(r => r.Instance.IsFocused);
            int defaultIdx = focusedIdx >= 0 && rows.Count > 1
                ? (focusedIdx + 1) % rows.Count
                : 0;
            InstanceList.SelectedIndex = defaultIdx;
            InstanceList.ScrollIntoView(rows[defaultIdx]);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        ClearPendingDigitActivation();
        if (!_suppressDeactivateHide && IsVisible)
        {
            Hide();
        }
    }

    private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_pendingDigitPid.HasValue)
        {
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_pendingDigitPid.HasValue && e.Key == _pendingDigitKey)
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            ClearPendingDigitActivation();
            e.Handled = true;
            Hide();
            return;
        }

        if (e.Key == Key.Down)
        {
            MoveSelection(1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up)
        {
            MoveSelection(-1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            ActivateSelected();
            e.Handled = true;
            return;
        }

        // Number keys 1-9 jump directly when search box is empty, deferring focus until KeyUp
        // so the target Roblox window does not receive the pressed digit key.
        if (string.IsNullOrEmpty(SearchBox.Text))
        {
            int? slot = e.Key switch
            {
                >= Key.D1 and <= Key.D9 => (e.Key - Key.D1) + 1,
                >= Key.NumPad1 and <= Key.NumPad9 => (e.Key - Key.NumPad1) + 1,
                _ => null
            };

            if (slot.HasValue && InstanceList.ItemsSource is IEnumerable<SwitcherRowItem> rows)
            {
                var match = rows.FirstOrDefault(r => r.SlotIndex == slot.Value);
                if (match != null)
                {
                    e.Handled = true;
                    _pendingDigitPid = match.ProcessId;
                    _pendingDigitKey = e.Key;
                    _digitReleaseFallbackTimer.Stop();
                    _digitReleaseFallbackTimer.Start();
                }
            }
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_pendingDigitPid.HasValue && e.Key == _pendingDigitKey)
        {
            e.Handled = true;
            CompletePendingDigitActivation();
        }
    }

    private void CompletePendingDigitActivation()
    {
        int? pid = _pendingDigitPid;
        ClearPendingDigitActivation();
        if (pid.HasValue)
        {
            ActivateInstance(pid.Value);
        }
    }

    private void ClearPendingDigitActivation()
    {
        _digitReleaseFallbackTimer.Stop();
        _pendingDigitPid = null;
        _pendingDigitKey = null;
    }

    private void MoveSelection(int delta)
    {
        if (InstanceList.Items.Count == 0) return;
        int current = InstanceList.SelectedIndex;
        int count = InstanceList.Items.Count;
        int next = current < 0 ? 0 : (current + delta + count) % count;
        InstanceList.SelectedIndex = next;
        InstanceList.ScrollIntoView(InstanceList.SelectedItem);
    }

    private void ActivateSelected()
    {
        if (InstanceList.SelectedItem is SwitcherRowItem selected)
        {
            ActivateInstance(selected.ProcessId);
        }
        else if (InstanceList.Items.Count > 0 && InstanceList.Items[0] is SwitcherRowItem first)
        {
            ActivateInstance(first.ProcessId);
        }
    }

    private void ActivateInstance(int pid)
    {
        Hide();
        _onFocusInstance(pid);
    }

    private void InstanceList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsClickInsideButton(e.OriginalSource as DependencyObject)) return;
        ActivateSelected();
    }

    private void InstanceList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsClickInsideButton(e.OriginalSource as DependencyObject)) return;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is SwitcherRowItem row)
        {
            ActivateInstance(row.ProcessId);
        }
    }

    private void MoveMonitor_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: int pid })
        {
            _suppressDeactivateHide = true;
            try { _onMoveNextMonitor(pid); }
            finally { _suppressDeactivateHide = false; }
        }
    }

    private void MinimizeItem_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: int pid })
        {
            _suppressDeactivateHide = true;
            try { _onToggleMinimize(pid); }
            finally { _suppressDeactivateHide = false; }
        }
    }

    private void CloseItem_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: int pid })
        {
            _suppressDeactivateHide = true;
            try { _onCloseInstance(pid); }
            finally { _suppressDeactivateHide = false; }
        }
    }

    private void TileAll_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Hide();
        _onTileAll();
    }

    private static bool IsClickInsideButton(DependencyObject? source) =>
        FindAncestor<Button>(source) != null;

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
