using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SecondScreenAssistant.Interop;
using SecondScreenAssistant.Services;

namespace SecondScreenAssistant;

public sealed class AppSessionViewModel : INotifyPropertyChanged
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;

    private double _volumePercent;
    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            if (Math.Abs(_volumePercent - value) > 0.1)
            {
                _volumePercent = value;
                OnPropertyChanged(nameof(VolumePercent));
                OnPropertyChanged(nameof(VolumeLabel));
            }
        }
    }

    private bool _isMuted;
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted != value)
            {
                _isMuted = value;
                OnPropertyChanged(nameof(IsMuted));
                OnPropertyChanged(nameof(MuteIcon));
            }
        }
    }

    public string VolumeLabel => $"{(int)Math.Round(VolumePercent)}%";
    public string MuteIcon => IsMuted ? "🔇" : "🔊";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private readonly AudioService _audioService = new();
    private readonly SystemMonitorService _monitorService = new();
    private readonly WindowDockService _dockService = new();

    private readonly ObservableCollection<AppSessionViewModel> _appSessions = new();
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly DispatcherTimer _pomodoroTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private List<DisplayMonitorInfo> _monitors = new();
    private int _currentMonitorIndex;
    private bool _noActivateEnabled = true;
    private bool _isFullscreen;
    private bool _isMediaExpanded;
    private bool _isFocusMode;
    private bool _preventSleep;
    private bool _suppressSliderEvents;
    private int _statusTickCount;

    private int _pomodoroTotalSeconds = 25 * 60;
    private int _pomodoroSeconds = 25 * 60;
    private bool _pomodoroRunning;

    public MainWindow()
    {
        InitializeComponent();
        AppSessionsList.ItemsSource = _appSessions;

        _dockService.DragHoverChanged += OnDockDragHoverChanged;
        _dockService.WindowDocked += OnWindowDocked;
        _dockService.WindowReleased += OnWindowReleased;

        _statusTimer.Tick += (_, _) => UpdateSystemStatus();
        _pomodoroTimer.Tick += PomodoroTimer_Tick;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;

        int dark = 1;
        int corner = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        ApplyNoActivateStyle(hwnd, _noActivateEnabled);
        PositionOnPreferredMonitor();

        _dockService.Initialize(hwnd);
        RefreshAudioUI();
        RefreshBrightnessUI();
        UpdateSystemStatus();
        _statusTimer.Start();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _statusTimer.Stop();
        _pomodoroTimer.Stop();
        if (_preventSleep) SystemMonitorService.SetPreventSleep(false);
        _dockService.Dispose();
        _audioService.Dispose();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isMediaExpanded)
        {
            UpdateMediaSlotHeight(animate: false);
        }
        UpdateMediaSlotScreenRect();
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        UpdateMediaSlotScreenRect();
    }

    #region 窗口定位、全屏占用与不抢焦点

    private void ApplyNoActivateStyle(IntPtr hwnd, bool enable)
    {
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if (enable)
            exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        else
            exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    private void PositionOnPreferredMonitor()
    {
        _monitors = MonitorService.GetMonitors();
        if (_monitors.Count == 0) return;

        var preferred = MonitorService.GetPreferredSecondaryMonitor();
        _currentMonitorIndex = preferred != null ? _monitors.IndexOf(preferred) : 0;
        if (_currentMonitorIndex < 0) _currentMonitorIndex = 0;

        MoveToMonitor(_monitors[_currentMonitorIndex]);
    }

    private void MoveToMonitor(DisplayMonitorInfo monitor)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        var rect = _isFullscreen ? monitor.Bounds : monitor.WorkArea;
        int pad = _isFullscreen ? 0 : 16;

        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            rect.Left + pad,
            rect.Top + pad,
            Math.Max(480, rect.Width - pad * 2),
            Math.Max(600, rect.Height - pad * 2),
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

        SwitchMonitorBtn.Content = monitor.IsPrimary ? "当前: 主屏" : "当前: 副屏";
    }

    private void FullscreenBtn_Click(object sender, RoutedEventArgs e)
    {
        _isFullscreen = !_isFullscreen;
        FullscreenBtn.Content = _isFullscreen ? "全屏: 开" : "全屏: 关";
        if (_monitors.Count > 0 && _currentMonitorIndex < _monitors.Count)
        {
            MoveToMonitor(_monitors[_currentMonitorIndex]);
        }
    }

    private void SwitchMonitorBtn_Click(object sender, RoutedEventArgs e)
    {
        _monitors = MonitorService.GetMonitors();
        if (_monitors.Count <= 1) return;

        _currentMonitorIndex = (_currentMonitorIndex + 1) % _monitors.Count;
        MoveToMonitor(_monitors[_currentMonitorIndex]);
        RefreshBrightnessUI();
    }

    private void FocusModeBtn_Click(object sender, RoutedEventArgs e)
    {
        _noActivateEnabled = !_noActivateEnabled;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        ApplyNoActivateStyle(hwnd, _noActivateEnabled);
        FocusModeBtn.Content = _noActivateEnabled ? "不抢焦点: 开" : "不抢焦点: 关";
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isFullscreen && e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    #endregion

    #region 16:9 可折叠媒体镶嵌框与全局媒体控制

    private void MediaPrevBtn_Click(object sender, RoutedEventArgs e) => NativeMethods.SendMediaKey(NativeMethods.VK_MEDIA_PREV_TRACK);
    private void MediaPlayPauseBtn_Click(object sender, RoutedEventArgs e) => NativeMethods.SendMediaKey(NativeMethods.VK_MEDIA_PLAY_PAUSE);
    private void MediaNextBtn_Click(object sender, RoutedEventArgs e) => NativeMethods.SendMediaKey(NativeMethods.VK_MEDIA_NEXT_TRACK);

    private void MediaHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParentButton(d) != null)
            return;

        ToggleMediaExpanded(!_isMediaExpanded);
    }

    private void ExpandMediaBtn_Click(object sender, RoutedEventArgs e)
    {
        ToggleMediaExpanded(!_isMediaExpanded);
    }

    private void ToggleMediaExpanded(bool expand)
    {
        _isMediaExpanded = expand;
        ExpandMediaBtn.Content = expand ? "收起 ▴" : "展开 16:9 ▾";

        if (expand)
        {
            MediaSlotContainer.Visibility = Visibility.Visible;
            UpdateMediaSlotHeight(animate: true);
            _dockService.SetCollapsed(false);
        }
        else
        {
            _dockService.SetCollapsed(true);
            var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            anim.Completed += (_, _) =>
            {
                if (!_isMediaExpanded)
                {
                    MediaSlotContainer.Visibility = Visibility.Collapsed;
                }
                UpdateMediaSlotScreenRect();
            };
            MediaSlotContainer.BeginAnimation(HeightProperty, anim);
        }
    }

    private void UpdateMediaSlotHeight(bool animate)
    {
        double width = MediaCardBorder.ActualWidth - 28;
        if (width <= 100) width = Math.Max(400, ActualWidth - 64);
        double targetHeight = Math.Round(width * 9.0 / 16.0);

        if (animate)
        {
            var anim = new DoubleAnimation(targetHeight, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            anim.Completed += (_, _) => UpdateMediaSlotScreenRect();
            MediaSlotContainer.BeginAnimation(HeightProperty, anim);
        }
        else
        {
            MediaSlotContainer.BeginAnimation(HeightProperty, null);
            MediaSlotContainer.Height = targetHeight;
        }
    }

    private void MediaSlotContainer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMediaSlotScreenRect();
    }

    private void UpdateMediaSlotScreenRect()
    {
        if (!IsLoaded) return;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget == null) return;

        var dpiMatrix = source.CompositionTarget.TransformToDevice;
        Point topLeftDip = MediaCardBorder.TranslatePoint(new Point(14, 54), this);
        Point screenOrigin = PointToScreen(new Point(0, 0));

        double widthDip = Math.Max(320, MediaCardBorder.ActualWidth - 28);
        double heightDip = Math.Round(widthDip * 9.0 / 16.0);

        int left = (int)Math.Round(screenOrigin.X + topLeftDip.X * dpiMatrix.M11);
        int top = (int)Math.Round(screenOrigin.Y + topLeftDip.Y * dpiMatrix.M22);
        int right = left + (int)Math.Round(widthDip * dpiMatrix.M11);
        int bottom = top + (int)Math.Round(heightDip * dpiMatrix.M22);

        _dockService.UpdateTargetRect(new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = right,
            Bottom = bottom
        });
    }

    private void OnDockDragHoverChanged(bool isHovering)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (isHovering)
            {
                if (_isFocusMode) SetFocusOverlay(false);
                if (!_isMediaExpanded) ToggleMediaExpanded(true);
                MediaSlotContainer.BorderBrush = (Brush)FindResource("CyanGlowBrush");
                MediaSlotContainer.BorderThickness = new Thickness(2);
                DropHintTitle.Text = "松手即可镶嵌到 16:9 媒体框";
                DropHintTitle.Foreground = (Brush)FindResource("CyanGlowBrush");
            }
            else
            {
                MediaSlotContainer.BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x31, 0x42));
                MediaSlotContainer.BorderThickness = new Thickness(1.5);
                DropHintTitle.Text = "拖入任意视频 / 浏览器窗口到此区域";
                DropHintTitle.Foreground = (Brush)FindResource("TextSecondaryBrush");
            }
        });
    }

    private void OnWindowDocked(string title)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isMediaExpanded) ToggleMediaExpanded(true);
            MediaTitleText.Text = $"已镶嵌: {title}";
            ReleaseWindowBtn.Visibility = Visibility.Visible;
            ToggleBorderlessBtn.Visibility = Visibility.Visible;
            ToggleBorderlessBtn.Content = _dockService.IsBorderless ? "还原边框" : "无边框";
        });
    }

    private void OnWindowReleased()
    {
        Dispatcher.BeginInvoke(() =>
        {
            MediaTitleText.Text = "16:9 媒体镶嵌框 · 点击展开或拖入视频窗口";
            ReleaseWindowBtn.Visibility = Visibility.Collapsed;
            ToggleBorderlessBtn.Visibility = Visibility.Collapsed;
        });
    }

    private void ReleaseWindowBtn_Click(object sender, RoutedEventArgs e) => _dockService.ReleaseWindow();

    private void ToggleBorderlessBtn_Click(object sender, RoutedEventArgs e)
    {
        bool next = !_dockService.IsBorderless;
        _dockService.ToggleBorderless(next);
        ToggleBorderlessBtn.Content = next ? "还原边框" : "无边框";
    }

    private static Button? FindParentButton(DependencyObject? child)
    {
        while (child != null)
        {
            if (child is Button btn) return btn;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    #endregion

    #region 音量与滚轮微调

    private void Slider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is Slider slider && slider.IsEnabled)
        {
            double step = e.Delta > 0 ? 4 : -4;
            slider.Value = Math.Clamp(slider.Value + step, slider.Minimum, slider.Maximum);
            e.Handled = true;
        }
    }

    private void RefreshAudioUI()
    {
        _suppressSliderEvents = true;
        try
        {
            float master = _audioService.GetMasterVolume();
            bool muted = _audioService.GetMasterMute();
            MasterVolumeSlider.Value = Math.Round(master * 100);
            MasterVolumeText.Text = $"{(int)MasterVolumeSlider.Value}%";
            MasterMuteBtn.Content = muted ? "🔇" : "🔊";

            var devices = _audioService.GetOutputDevices();
            var current = devices.FirstOrDefault(d => d.IsDefault);
            CurrentOutputDeviceText.Text = current != null ? $"输出设备: {current.Name}" : "输出设备: 未检测到";

            _appSessions.Clear();
            foreach (var s in _audioService.GetActiveAppSessions())
            {
                _appSessions.Add(new AppSessionViewModel
                {
                    Id = s.Id,
                    DisplayName = s.DisplayName,
                    VolumePercent = Math.Round(s.Volume * 100),
                    IsMuted = s.IsMuted
                });
            }
        }
        finally
        {
            _suppressSliderEvents = false;
        }
    }

    private void SyncAppSessionsIfChanged()
    {
        if (Mouse.LeftButton == MouseButtonState.Pressed) return;
        var latest = _audioService.GetActiveAppSessions();
        if (latest.Count == _appSessions.Count &&
            latest.Select(x => x.Id).SequenceEqual(_appSessions.Select(x => x.Id)))
        {
            return;
        }

        _suppressSliderEvents = true;
        try
        {
            _appSessions.Clear();
            foreach (var s in latest)
            {
                _appSessions.Add(new AppSessionViewModel
                {
                    Id = s.Id,
                    DisplayName = s.DisplayName,
                    VolumePercent = Math.Round(s.Volume * 100),
                    IsMuted = s.IsMuted
                });
            }
        }
        finally
        {
            _suppressSliderEvents = false;
        }
    }

    private void MasterVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents || !IsLoaded) return;
        _audioService.SetMasterVolume((float)(e.NewValue / 100.0));
        MasterVolumeText.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private void MasterMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        bool next = !_audioService.GetMasterMute();
        _audioService.SetMasterMute(next);
        MasterMuteBtn.Content = next ? "🔇" : "🔊";
        FocusMiniMuteBtn.Content = next ? "🔇 已静音" : "🔊 静音切换";
    }

    private void SwitchOutputBtn_Click(object sender, RoutedEventArgs e)
    {
        var devices = _audioService.GetOutputDevices();
        if (devices.Count <= 1) return;

        int idx = devices.FindIndex(d => d.IsDefault);
        int nextIdx = (idx + 1) % devices.Count;
        if (_audioService.SetDefaultOutputDevice(devices[nextIdx].Id))
        {
            RefreshAudioUI();
        }
    }

    private void RefreshAudioBtn_Click(object sender, RoutedEventArgs e) => RefreshAudioUI();

    private void AppSessionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents || sender is not Slider slider || slider.Tag is not string id)
            return;
        _audioService.SetSessionVolume(id, (float)(e.NewValue / 100.0));
    }

    private void AppSessionMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id) return;
        var vm = _appSessions.FirstOrDefault(x => x.Id == id);
        if (vm == null) return;

        vm.IsMuted = !vm.IsMuted;
        _audioService.SetSessionMute(id, vm.IsMuted);
    }

    #endregion

    #region 亮度、网络与监控

    private void RefreshBrightnessUI()
    {
        _suppressSliderEvents = true;
        try
        {
            int? internalB = BrightnessService.GetInternalDisplayBrightness();
            if (internalB.HasValue)
            {
                InternalBrightnessSlider.IsEnabled = true;
                InternalBrightnessSlider.Value = internalB.Value;
                InternalBrightnessText.Text = $"{internalB.Value}%";
            }
            else
            {
                InternalBrightnessSlider.IsEnabled = false;
                InternalBrightnessText.Text = "不支持";
            }

            var extMonitor = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
            int? extB = extMonitor != null ? BrightnessService.GetMonitorDdcBrightness(extMonitor.Handle) : null;
            if (extB.HasValue)
            {
                ExternalBrightnessSlider.IsEnabled = true;
                ExternalBrightnessSlider.Value = extB.Value;
                ExternalBrightnessText.Text = $"{extB.Value}%";
            }
            else
            {
                ExternalBrightnessSlider.IsEnabled = false;
                ExternalBrightnessText.Text = "无DDC";
            }
        }
        finally
        {
            _suppressSliderEvents = false;
        }
    }

    private void InternalBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents || !IsLoaded) return;
        int val = (int)Math.Round(e.NewValue);
        InternalBrightnessText.Text = $"{val}%";
        BrightnessService.SetInternalDisplayBrightness(val);
    }

    private void ExternalBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvents || !IsLoaded) return;
        int val = (int)Math.Round(e.NewValue);
        ExternalBrightnessText.Text = $"{val}%";
        var extMonitor = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
        if (extMonitor != null)
        {
            BrightnessService.SetMonitorDdcBrightness(extMonitor.Handle, val);
        }
    }

    private void PreventSleepBtn_Click(object sender, RoutedEventArgs e)
    {
        _preventSleep = !_preventSleep;
        SystemMonitorService.SetPreventSleep(_preventSleep);
        PreventSleepBtn.Content = _preventSleep ? "防休眠: 开" : "防休眠: 关";
    }

    private void UpdateSystemStatus()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("MM/dd ddd");

        var snap = _monitorService.Capture();
        CpuText.Text = $"{snap.CpuPercent:F0}%";
        CpuBar.Value = snap.CpuPercent;

        RamText.Text = $"{snap.MemoryUsedGb:F1}/{snap.MemoryTotalGb:F0} GB ({snap.MemoryPercent:F0}%)";
        RamBar.Value = snap.MemoryPercent;

        WifiText.Text = $"网络: {snap.WifiSsid}";
        NetSpeedText.Text = $"↓ {snap.DownloadMbps:F1} Mbps  ↑ {snap.UploadMbps:F1} Mbps";

        BatteryText.Text = $"电量: {snap.BatteryPercent}%";
        PowerStateText.Text = snap.IsCharging ? "正在充电 / AC" : "电池供电";

        if (_isFocusMode)
        {
            int vol = (int)Math.Round(MasterVolumeSlider.Value);
            FocusMiniSummaryText.Text =
                $"CPU {snap.CpuPercent:F0}%  ·  内存 {snap.MemoryPercent:F0}%  ·  音量 {vol}%  ·  {snap.WifiSsid}  ·  电量 {snap.BatteryPercent}%";
        }

        _statusTickCount++;
        if (_statusTickCount % 4 == 0 && !_isFocusMode)
        {
            SyncAppSessionsIfChanged();
        }
    }

    #endregion

    #region 番茄钟与中心专注模式

    private void SetFocusOverlay(bool enterFocus)
    {
        _isFocusMode = enterFocus;
        if (enterFocus)
        {
            if (_isMediaExpanded)
            {
                ToggleMediaExpanded(false);
            }
            DashboardScroll.Visibility = Visibility.Collapsed;
            FocusOverlayGrid.Visibility = Visibility.Visible;
            UpdatePomodoroDisplay();
            UpdateSystemStatus();
        }
        else
        {
            FocusOverlayGrid.Visibility = Visibility.Collapsed;
            DashboardScroll.Visibility = Visibility.Visible;
        }
    }

    private void PomodoroToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        _pomodoroRunning = !_pomodoroRunning;
        if (_pomodoroRunning)
        {
            if (_pomodoroSeconds <= 0)
            {
                _pomodoroTotalSeconds = 25 * 60;
                _pomodoroSeconds = _pomodoroTotalSeconds;
            }
            _pomodoroTimer.Start();
            PomodoroToggleBtn.Content = "暂停";
            FocusPauseBtn.Content = "暂停";
            FocusStatusTitle.Text = "专注心流中";
            SetFocusOverlay(true);
        }
        else
        {
            _pomodoroTimer.Stop();
            PomodoroToggleBtn.Content = "继续";
            FocusPauseBtn.Content = "继续";
            FocusStatusTitle.Text = "专注已暂停";
        }
    }

    private void FocusAdd5MinBtn_Click(object sender, RoutedEventArgs e)
    {
        _pomodoroSeconds += 5 * 60;
        if (_pomodoroSeconds > _pomodoroTotalSeconds)
            _pomodoroTotalSeconds = _pomodoroSeconds;
        UpdatePomodoroDisplay();
    }

    private void ExitFocusModeBtn_Click(object sender, RoutedEventArgs e)
    {
        SetFocusOverlay(false);
    }

    private void PomodoroResetBtn_Click(object sender, RoutedEventArgs e)
    {
        _pomodoroRunning = false;
        _pomodoroTimer.Stop();
        _pomodoroTotalSeconds = 25 * 60;
        _pomodoroSeconds = _pomodoroTotalSeconds;
        PomodoroToggleBtn.Content = "开始专注";
        FocusPauseBtn.Content = "继续";
        UpdatePomodoroDisplay();
        SetFocusOverlay(false);
    }

    private void PomodoroTimer_Tick(object? sender, EventArgs e)
    {
        if (_pomodoroSeconds > 0)
        {
            _pomodoroSeconds--;
            UpdatePomodoroDisplay();
        }
        else
        {
            _pomodoroRunning = false;
            _pomodoroTimer.Stop();
            PomodoroToggleBtn.Content = "开始专注";
            FocusPauseBtn.Content = "再来一轮";
            FocusStatusTitle.Text = "本轮专注完成";
        }
    }

    private void UpdatePomodoroDisplay()
    {
        int m = _pomodoroSeconds / 60;
        int s = _pomodoroSeconds % 60;
        string text = $"{m:D2}:{s:D2}";
        PomodoroText.Text = text;
        FocusPomodoroText.Text = text;
        FocusProgressBar.Maximum = Math.Max(1, _pomodoroTotalSeconds);
        FocusProgressBar.Value = _pomodoroSeconds;
    }

    #endregion
}
