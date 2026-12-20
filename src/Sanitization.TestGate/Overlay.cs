using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Sanitization.TestGate;

public sealed class OverlayApp : Application
{
    public static Host? Host { get; set; }

    public static int Result { get; private set; } = Exit.Error;

    public override void Initialize()
    {
        Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Host is { } host)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = new Overlay(host);
            window.Show();
            new Thread(() =>
            {
                Result = host.Run();
                Dispatcher.UIThread.Post(() => window.Finish(Result, () => desktop.Shutdown(Result)));
            }) { IsBackground = true }.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public sealed class Overlay : Window
{
    private static readonly IBrush Surface = Brush.Parse("#1e293b");
    private static readonly IBrush Panel = Brush.Parse("#273548");
    private static readonly IBrush Muted = Brush.Parse("#94a3b8");
    private static readonly IBrush Text = Brush.Parse("#e2e8f0");
    private static readonly IBrush Accent = Brush.Parse("#60a5fa");
    private static readonly IBrush Good = Brush.Parse("#4ade80");
    private static readonly IBrush Bad = Brush.Parse("#f87171");
    private static readonly IBrush Warn = Brush.Parse("#fbbf24");

    private readonly Host _host;
    private readonly TextBlock _title = Label(17, FontWeight.Bold);
    private readonly TextBlock _status = Label(13, FontWeight.SemiBold);
    private readonly TextBlock _check = Label(13);
    private readonly TextBlock _current = Label(12);
    private readonly TextBlock _counts = Label(13, FontWeight.SemiBold);
    private readonly TextBlock _percent = Label(22, FontWeight.Bold);
    private readonly TextBlock _failures = Label(12);
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Height = 14, Foreground = Accent, Background = Panel };
    private readonly Button _pause = Action("⏸  Pause");
    private readonly Button _stop = Action("⏹  Stop");
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly OverlaySettings _settings = OverlaySettings.Load();
    private readonly Button _mute = new() { FontSize = 18, Padding = new Thickness(8, 4), Background = Brush.Parse("#273548"), Foreground = Brush.Parse("#e2e8f0"), Focusable = false, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Center, MinHeight = 90, Focusable = false };
    private readonly TextBlock _volumeText = Label(11);
    private readonly AutoResetEvent _audioWake = new(false);
    private volatile bool _done;
    private bool _placed;
    private int _slot;

    public Overlay(Host host)
    {
        _host = host;
        Title = "Tests - " + host.State.Project;
        Width = _settings.Width;
        MinWidth = OverlaySettings.MinWidth;
        MinHeight = OverlaySettings.MinHeight;
        if (_settings.Height is { } savedHeight) { Height = savedHeight; SizeToContent = SizeToContent.Manual; }
        else SizeToContent = SizeToContent.Height;
        CanResize = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowDecorations = Avalonia.Controls.WindowDecorations.BorderOnly;
        Background = Surface;
        _failures.Foreground = Bad;
        _failures.MaxLines = 4;
        _current.Foreground = Muted;
        _check.Foreground = Text;
        _pause.Click += (_, _) => Gate.SetPaused(!Gate.Paused);
        _stop.Click += (_, _) => { Gate.SetStopped(host.State.Project); host.RequestStop(); };
        _title.Text = "Tests  ·  " + host.State.Project;
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_pause);
        Grid.SetColumn(_stop, 2);
        buttons.Children.Add(_stop);
        var grip = new Border
        {
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeAll), Padding = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = "⠿", FontSize = 22, Foreground = Muted },
        };
        ToolTip.SetTip(grip, "Drag to move. Drag an edge or corner to resize. Size and place are remembered.");
        grip.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        header.Children.Add(grip);
        var titles = new StackPanel { Spacing = 2, Children = { _title, _status } };
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        Grid.SetColumn(_percent, 2);
        header.Children.Add(_percent);
        _volume.Value = _settings.Volume;
        ToolTip.SetTip(_volume, "Volume of the sound the tests make (only theirs, not the rest of the PC).");
        ToolTip.SetTip(_mute, "Mute or unmute the sound the tests make.");
        _volume.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty) return;
            _settings.Volume = (int)Math.Round(_volume.Value);
            if (_settings.Volume > 0 && _settings.Muted && e.OldValue is double old && old < _volume.Value) _settings.Muted = false;
            AudioChanged();
        };
        _mute.Click += (_, _) => { _settings.Muted = !_settings.Muted; AudioChanged(); };
        var sound = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(14, 0, 0, 0) };
        sound.Children.Add(_mute);
        Grid.SetRow(_volume, 1);
        sound.Children.Add(_volume);
        _volumeText.Foreground = Muted;
        _volumeText.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(_volumeText, 2);
        sound.Children.Add(_volumeText);
        var main = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                header, _bar, _counts, _check, _current, _failures, buttons,
                new TextBlock { Text = "Pause freezes the tests at once. Stop ends them; the AI agent then works without tests and reminds you at the end.", FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap },
            },
        };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        body.Children.Add(new ScrollViewer { Content = main, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Grid.SetColumn(sound, 1);
        body.Children.Add(sound);
        Content = new Border { BorderBrush = Accent, BorderThickness = new Thickness(0, 4, 0, 0), Padding = new Thickness(14, 12, 14, 14), Child = body };
        ShowSound();
        Place();
        Opened += (_, _) => { Native.NoActivate(TryGetPlatformHandle()?.Handle ?? 0); _placed = true; };
        PositionChanged += (_, e) =>
        {
            if (!_placed || _slot != 0) return;
            _settings.X = e.Point.X;
            _settings.Y = e.Point.Y;
            _settings.Save();
        };
        Resized += (_, e) =>
        {
            if (!_placed || e.Reason != WindowResizeReason.User) return;
            _settings.Width = e.ClientSize.Width;
            _settings.Height = e.ClientSize.Height;
            _settings.Save();
        };
        Closed += (_, _) => { _done = true; _audioWake.Set(); };
        new Thread(AudioLoop) { IsBackground = true, Name = "test-audio" }.Start();
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private static TextBlock Label(double size, FontWeight weight = FontWeight.Normal) =>
        new() { FontSize = size, FontWeight = weight, Foreground = Text, TextWrapping = TextWrapping.Wrap };

    private static Button Action(string text) => new()
    {
        Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
        FontSize = 15, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 9), Background = Panel, Foreground = Text, Focusable = false,
    };

    private void Place()
    {
        var all = Screens.All;
        var target = all.FirstOrDefault(s => !s.IsPrimary) ?? Screens.Primary ?? all.FirstOrDefault();
        if (target is null) return;
        var secondary = !target.IsPrimary;
        Topmost = secondary;
        var slot = Math.Max(0, Gate.Running().Count(r => r.Pid != Environment.ProcessId));
        _slot = slot;
        if (_settings.X is { } x && _settings.Y is { } y && all.Any(sc => sc.WorkingArea.Contains(new PixelPoint(x + 40, y + 20))))
        {
            var here = all.First(sc => sc.WorkingArea.Contains(new PixelPoint(x + 40, y + 20)));
            Topmost = !here.IsPrimary;
            var step = (int)(((_settings.Height ?? 330) + 16) * here.Scaling);
            Position = new PixelPoint(x, Math.Max(here.WorkingArea.Y, y - slot * step));
            return;
        }
        var scale = target.Scaling;
        var area = target.WorkingArea;
        var width = (int)(Width * scale);
        var height = (int)(330 * scale);
        var margin = (int)(16 * scale);
        Position = new PixelPoint(area.Right - width - margin, Math.Max(area.Y, area.Bottom - height - margin - slot * (height + margin)));
    }

    private void AudioChanged()
    {
        _settings.Save();
        ShowSound();
        _audioWake.Set();
    }

    private void ShowSound()
    {
        _mute.Content = _settings.Muted || _settings.Volume == 0 ? "🔇" : "🔊";
        _volumeText.Text = _settings.Muted ? "muted" : _settings.Volume + "%";
    }

    private void AudioLoop()
    {
        TestAudio.InitThread();
        while (!_done)
        {
            try { TestAudio.Apply(_host.TestProcesses(), _settings.Volume, _settings.Muted); }
            catch (Exception) when (!_done) { }
            _audioWake.WaitOne(1000);
        }
    }

    private void Refresh()
    {
        var s = _host.State;
        var paused = s.Phase == "paused";
        _bar.Value = s.Percent;
        _bar.IsIndeterminate = s.Total == 0 && !paused && !s.Final;
        _bar.Foreground = paused ? Warn : s.Failed > 0 ? Bad : Accent;
        _percent.Text = s.Percent + "%";
        _status.Text = s.Phase switch
        {
            "paused" => "PAUSED  ·  press Play to continue",
            "running" or "starting" => "RUNNING",
            _ => s.Phase.ToUpperInvariant(),
        };
        _status.Foreground = paused ? Warn : s.Failed > 0 ? Bad : Accent;
        _check.Text = s.CheckCount > 0 ? $"Check {s.CheckIndex} of {s.CheckCount}:  {s.Check}" : "Preparing...";
        _current.Text = s.Current.Length > 0 ? "Now: " + s.Current : " ";
        var left = s.Total > 0 ? Math.Max(0, s.Total - s.Passed - s.Failed - s.Skipped) : -1;
        _counts.Text = $"✔ {s.Passed} passed    ✖ {s.Failed} failed    ↷ {s.Skipped} skipped" + (left >= 0 ? $"    ⧗ {left} left" : "");
        _failures.Text = s.Failures.Count > 0 ? "Failed: " + string.Join(", ", s.Failures.TakeLast(4).Select(f => f.Length > 60 ? f[^60..] : f)) : "";
        _failures.IsVisible = s.Failures.Count > 0;
        _pause.Content = paused ? "▶  Play" : "⏸  Pause";
        _pause.Background = paused ? Brush.Parse("#14532d") : Panel;
    }

    public void Finish(int result, Action close)
    {
        Refresh();
        _pause.IsEnabled = false;
        _stop.IsEnabled = false;
        _done = true;
        _audioWake.Set();
        _bar.Foreground = result == Exit.Passed ? Good : result == Exit.Stopped ? Warn : Bad;
        _status.Foreground = _bar.Foreground;
        _status.Text = result switch
        {
            Exit.Passed => "ALL PASSED  ·  closing in a few seconds",
            Exit.Stopped => "STOPPED by you  ·  the AI agent will work without tests",
            Exit.Failed => "SOME TESTS FAILED  ·  the AI agent sees the list",
            _ => "COULD NOT RUN  ·  the AI agent sees why",
        };
        DispatcherTimer.RunOnce(close, TimeSpan.FromSeconds(result == Exit.Passed ? 5 : 12));
    }
}
