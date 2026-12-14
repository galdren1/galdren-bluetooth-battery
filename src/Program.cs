using System.Runtime.InteropServices;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Win32;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\GaldrenStudio.BluetoothBattery.1", out bool first);
        using var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\GaldrenStudio.BluetoothBattery.Open.1");
        bool background = args.Contains("--background");
        if (!first)
        {
            if (!background) reopen.Set();
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var app = new BatteryWindow(background, reopen);
        Application.Run(app);
    }
}

internal sealed class BatteryAlertState
{
    private bool lowReported;
    private bool criticalReported;
    internal long LastSeen { get; set; }

    internal int? Record(int level, int low, int critical)
    {
        if (level >= low + 3) lowReported = false;
        if (level >= critical + 3) criticalReported = false;
        if (level <= critical && !criticalReported)
        {
            lowReported = criticalReported = true;
            return critical;
        }
        if (level <= low && !lowReported)
        {
            lowReported = true;
            return low;
        }
        return null;
    }
}

internal sealed class BatteryWindow : Form
{
    private const string Product = "Bluetooth Battery";
    private const string Repo = "galdren-bluetooth-battery";
    private readonly DesktopSettings settings = DesktopSettings.Load(Product);
    private readonly NotifyIcon tray = new();
    private readonly ContextMenuStrip menu = new();
    private readonly Timer timer = new() { Interval = 45_000 };
    private readonly Timer connectionDelay = new() { Interval = 550 };
    private readonly Dictionary<string, BatteryAlertState> alerts = new();
    private readonly TableLayoutPanel frame = new() { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new(24) };
    private readonly TableLayoutPanel devices = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
    private readonly Label summary = new() { AutoSize = true };
    private readonly Dictionary<DeviceGlyph, Bitmap> glyphs = new();
    private readonly List<(BatteryReading Reading, Label Percentage, BatteryMeter Meter)> displayed = new();
    private readonly Font headingFont = new("Segoe UI", 26, FontStyle.Bold);
    private readonly Font brandFont = new("Segoe UI", 9, FontStyle.Bold);
    private readonly Font nameFont = new("Segoe UI", 10, FontStyle.Bold);
    private readonly Font valueFont = new("Segoe UI", 17, FontStyle.Bold);
    private readonly Font uiFont = new("Segoe UI", 10);
    private TaskbarBatteryStrip? strip;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Windows.Devices.Enumeration.DeviceWatcher[] watchers;
    private readonly WindowsFormsSynchronizationContext ui = new();
    private readonly RegisteredWaitHandle showSignal;
    private readonly Icon brand;
    private Button refreshButton = new();
    private BatteryReading[] readings = [];
    private bool startedHidden, quitting, refreshing, pending, failed, attempted, manualRefresh, rowsDirty = true;
    private int refreshPosted;
    private Color bg, surface, fg, muted, accent;

    internal BatteryWindow(bool background, EventWaitHandle reopen)
    {
        settings.Low = Math.Clamp(settings.Low, 2, 95);
        settings.Critical = Math.Clamp(settings.Critical, 1, settings.Low - 1);
        startedHidden = background;
        brand = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Icon)SystemIcons.Application.Clone();
        Icon = brand;
        Text = Product;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = uiFont;
        ClientSize = new(522, 414);
        MinimumSize = new(470, 340);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(frame);
        tray.Icon = brand;
        tray.Text = Product;
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Open(); };
        tray.Visible = true;
        Build();

        showSignal = ThreadPool.RegisterWaitForSingleObject(reopen,
            (_, _) => Post(Open), null, Timeout.Infinite, executeOnlyOnce: false);
        timer.Tick += (_, _) => RefreshReadings(showProgress: false);
        connectionDelay.Tick += (_, _) => { connectionDelay.Stop(); RefreshReadings(showProgress: false); };
        try { watchers = BatteryReader.WatchConnections(); }
        catch (Exception ex) when (IsBluetoothError(ex)) { watchers = []; }
        foreach (var watcher in watchers)
        {
            watcher.Added += (_, _) => QueueRefresh();
            watcher.Removed += (_, _) => QueueRefresh();
            watcher.Updated += (_, update) =>
            {
                if (update.Properties.ContainsKey("System.Devices.Aep.IsConnected")) QueueRefresh();
            };
            try { watcher.Start(); }
            catch (Exception ex) when (IsBluetoothError(ex)) { }
        }
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        VisibleChanged += (_, _) => RenderDeferredRows();
        Resize += (_, _) => RenderDeferredRows();
        Shown += (_, _) => { timer.Start(); BeginInvoke(RefreshReadings); };
    }

    protected override void SetVisibleCore(bool value)
    {
        if (value && startedHidden)
        {
            startedHidden = false;
            CreateHandle();
            timer.Start();
            BeginInvoke(RefreshReadings);
            return;
        }
        base.SetVisibleCore(value);
    }

    private void Post(Action action) => ui.Post(_ => { if (!quitting && !IsDisposed) action(); }, null);
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref refreshPosted, 1) != 0) return;
        Post(() =>
        {
            Interlocked.Exchange(ref refreshPosted, 0);
            connectionDelay.Start();
        });
    }

    private void OnPowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Resume) QueueRefresh();
    }
    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
            Post(Build);
    }

    private void Open()
    {
        if (quitting) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    private string T(string en, string ru) => settings.Text(en, ru);

    private static Label Label(string value, Font font, Color color) => new()
    {
        AutoSize = true, Text = value, ForeColor = color, Margin = new(0, 0, 0, 5),
        Font = font
    };

    private Button ActionButton(string caption, Action action)
    {
        var control = new Button
        {
            Text = caption, AutoSize = true, MinimumSize = new(82, 34), FlatStyle = FlatStyle.Flat,
            Padding = new(8, 0, 8, 0), BackColor = surface, ForeColor = fg, Margin = new(0, 0, 8, 0)
        };
        control.FlatAppearance.BorderColor = muted;
        control.Click += (_, _) => action();
        return control;
    }

    private void Build()
    {
        bool dark = settings.Dark;
        bool hc = SystemInformation.HighContrast;
        bg = hc ? SystemColors.Window : dark ? Color.FromArgb(21, 20, 29) : Color.FromArgb(246, 244, 251);
        surface = hc ? SystemColors.Control : dark ? Color.FromArgb(34, 31, 47) : Color.White;
        fg = hc ? SystemColors.WindowText : dark ? Color.FromArgb(245, 241, 252) : Color.FromArgb(33, 27, 49);
        muted = hc ? SystemColors.WindowText : dark ? Color.FromArgb(181, 172, 201) : Color.FromArgb(87, 79, 110);
        accent = hc ? SystemColors.WindowText : dark ? Color.FromArgb(199, 178, 255) : Color.FromArgb(89, 55, 153);
        ClearRows();
        frame.SuspendLayout();
        devices.Parent?.Controls.Remove(devices);
        frame.Controls.Remove(summary);
        foreach (Control old in frame.Controls.Cast<Control>().ToArray()) old.Dispose();
        frame.RowStyles.Clear();
        frame.RowCount = 5;
        frame.RowStyles.Add(new(SizeType.AutoSize));
        frame.RowStyles.Add(new(SizeType.AutoSize));
        frame.RowStyles.Add(new(SizeType.AutoSize));
        frame.RowStyles.Add(new(SizeType.Percent, 100));
        frame.RowStyles.Add(new(SizeType.AutoSize));
        BackColor = frame.BackColor = bg;
        frame.Controls.Add(Label("GALDREN STUDIO", brandFont, muted), 0, 0);
        frame.Controls.Add(Label(Product, headingFont, fg), 0, 1);
        summary.ForeColor = muted;
        summary.Margin = new(0, 2, 0, 13);
        frame.Controls.Add(summary, 0, 2);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new(0, 0, 0, 13) };
        scroll.Controls.Add(devices);
        frame.Controls.Add(scroll, 0, 3);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        refreshButton = ActionButton(T("Refresh", "Обновить"), RefreshReadings);
        actions.Controls.Add(refreshButton);
        actions.Controls.Add(ActionButton(T("Settings", "Настройки"), ShowSettings));
        actions.Controls.Add(ActionButton(T("Check for updates", "Проверить версию"), CheckUpdates));
        frame.Controls.Add(actions, 0, 4);
        foreach (ToolStripItem old in menu.Items.Cast<ToolStripItem>().ToArray()) old.Dispose();
        menu.Items.Add(T("Open Bluetooth Battery", "Открыть Bluetooth Battery"), null, (_, _) => Open());
        menu.Items.Add(T("Refresh", "Обновить"), null, (_, _) => RefreshReadings());
        menu.Items.Add(T("Exit", "Выход"), null, (_, _) => { quitting = true; Close(); });
        UpdateStrip();
        RenderStatus();
        if (Visible) RenderRows();
        frame.ResumeLayout();
    }

    private void RenderStatus()
    {
        bool showProgress = refreshing && (manualRefresh || !attempted);
        refreshButton.Enabled = !showProgress;
        summary.Text = showProgress ? T("Reading connected devices…", "Читаем данные устройств…") :
            failed ? T("Bluetooth is unavailable. Try refreshing.", "Bluetooth недоступен. Попробуйте обновить данные.") :
            readings.Length == 0 ? T("No Bluetooth devices connected", "Нет подключённых Bluetooth-устройств") :
            T($"Connected devices · {readings.Length}", $"Подключённые устройства · {readings.Length}");
        string trayLabel = $"{Product} · {readings.Length}";
        if (tray.Text != trayLabel) tray.Text = trayLabel;
    }

    private void ClearRows()
    {
        foreach (Control old in devices.Controls.Cast<Control>().ToArray()) old.Dispose();
        displayed.Clear();
        foreach (Bitmap image in glyphs.Values) image.Dispose();
        glyphs.Clear();
        devices.RowStyles.Clear();
        devices.RowCount = 0;
        rowsDirty = true;
    }

    private void RenderRows()
    {
        rowsDirty = false;
        if (displayed.Count > 0 && displayed.Count == readings.Length &&
            displayed.Select(x => (x.Reading.Id, x.Reading.Name)).SequenceEqual(readings.Select(x => (x.Id, x.Name))))
        {
            for (int i = 0; i < readings.Length; i++)
            {
                var existing = displayed[i];
                var reading = readings[i];
                if (existing.Reading.Level == reading.Level) continue;
                existing.Percentage.Text = LevelText(reading);
                existing.Percentage.Font = reading.Level.HasValue ? valueFont : uiFont;
                existing.Meter.SetLevel(reading.Level);
                displayed[i] = (reading, existing.Percentage, existing.Meter);
            }
            return;
        }
        devices.SuspendLayout();
        ClearRows();
        rowsDirty = false;
        if (readings.Length == 0 && attempted && !failed)
            devices.Controls.Add(Label(T("Connect an accessory in Windows Bluetooth settings.",
                "Подключите устройство в параметрах Bluetooth Windows."), uiFont, muted));
        foreach (BatteryReading reading in readings)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 3, RowCount = 2, Dock = DockStyle.Top, AutoSize = true, BackColor = surface,
                Padding = new(14, 10, 14, 10), Margin = new(0, 0, 0, 8)
            };
            row.ColumnStyles.Add(new(SizeType.Absolute, 40));
            row.ColumnStyles.Add(new(SizeType.Percent, 100));
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            var kind = TrayGlyph.GetKind(reading.Name);
            if (!glyphs.TryGetValue(kind, out var glyph))
            {
                glyph = TrayGlyph.Draw(kind, 24);
                if (!settings.Dark || SystemInformation.HighContrast)
                {
                    for (int y = 0; y < glyph.Height; y++)
                    for (int x = 0; x < glyph.Width; x++)
                        glyph.SetPixel(x, y, Color.FromArgb(glyph.GetPixel(x, y).A, accent));
                }
                glyphs.Add(kind, glyph);
            }
            row.Controls.Add(new PictureBox { Size = new(24, 24), Image = glyph, Anchor = AnchorStyles.Left }, 0, 0);
            var name = Label(string.IsNullOrWhiteSpace(reading.Name) ? "Bluetooth" : reading.Name, nameFont, fg);
            name.UseMnemonic = false;
            name.MaximumSize = new(240, 0);
            name.Anchor = AnchorStyles.Left;
            row.Controls.Add(name, 1, 0);
            row.SetRowSpan(row.GetControlFromPosition(0, 0)!, 2);
            var meter = new BatteryMeter(accent, Color.FromArgb(90, muted)) { Dock = DockStyle.Fill,
                Height = 4, Margin = new(0, 1, 16, 1), TabStop = false };
            meter.SetLevel(reading.Level);
            row.Controls.Add(meter, 1, 1);
            var value = Label(LevelText(reading), reading.Level.HasValue ? valueFont : uiFont, accent);
            value.Anchor = AnchorStyles.Right;
            row.Controls.Add(value, 2, 0);
            row.SetRowSpan(value, 2);
            devices.Controls.Add(row, 0, devices.RowCount++);
            displayed.Add((reading, value, meter));
        }
        devices.ResumeLayout();
    }

    private string LevelText(BatteryReading reading) =>
        reading.Level is int level ? $"{level}%" : T("Not reported", "Нет данных");

    private void UpdateStrip()
    {
        if (!settings.Taskbar)
        {
            strip?.Dispose();
            strip = null;
            return;
        }
        if (strip is null && readings.Length == 0) return;
        (strip ??= new()).SetReadings(readings);
    }

    private void RefreshReadings() => RefreshReadings(showProgress: true);

    private async void RefreshReadings(bool showProgress)
    {
        if (quitting || IsDisposed) return;
        if (refreshing) { pending = true; return; }
        refreshing = true;
        manualRefresh = showProgress;
        if (Visible) RenderStatus();
        try
        {
            var values = (await BatteryReader.ReadAsync(lifetime.Token)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
            if (quitting || IsDisposed) return;
            long now = Environment.TickCount64;
            foreach (string expired in alerts.Where(pair => now - pair.Value.LastSeen >= 1_200_000).Select(pair => pair.Key).ToArray())
                alerts.Remove(expired);
            if (settings.Alerts)
            {
                foreach (BatteryReading item in values)
                {
                    if (!alerts.TryGetValue(item.Id, out var alert)) alerts[item.Id] = alert = new();
                    alert.LastSeen = now;
                    if (item.Level is not int level) continue;
                    if (alert.Record(level, settings.Low, settings.Critical) is not int threshold) continue;
                    tray.ShowBalloonTip(4500, T("Low Bluetooth battery", "Низкий заряд Bluetooth"),
                        $"{item.Name} · {level}% ({threshold}%)", ToolTipIcon.Warning);
                }
            }
            bool changed = failed || !attempted || !readings.SequenceEqual(values);
            readings = values;
            failed = false;
            attempted = true;
            if (changed) ReadingsChanged();
        }
        catch (Exception ex) when (IsBluetoothError(ex))
        {
            if (quitting || IsDisposed) return;
            bool changed = !failed || !attempted || readings.Length > 0;
            failed = true;
            attempted = true;
            readings = [];
            if (changed) ReadingsChanged();
        }
        finally
        {
            refreshing = false;
            if (!quitting && !IsDisposed)
            {
                int interval = readings.Length == 0 ? 180_000 : 45_000;
                if (timer.Interval != interval) timer.Interval = interval;
                RenderStatus();
                if (pending) { pending = false; connectionDelay.Start(); }
            }
        }
    }

    private void ReadingsChanged()
    {
        UpdateStrip();
        rowsDirty = true;
        RenderDeferredRows();
    }

    private void RenderDeferredRows()
    {
        if (Visible && WindowState != FormWindowState.Minimized && rowsDirty) RenderRows();
    }

    private static bool IsBluetoothError(Exception ex) =>
        ex is COMException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException;

    private void ShowSettings()
    {
        var oldAlerts = (settings.Alerts, settings.Low, settings.Critical);
        using var dialog = new BatterySettingsDialog(settings, Product, bg, surface, fg);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (oldAlerts != (settings.Alerts, settings.Low, settings.Critical)) alerts.Clear();
        Build();
        RefreshReadings();
    }

    private async void CheckUpdates()
    {
        try
        {
            var latest = await Releases.LatestAsync(Repo, lifetime.Token);
            if (quitting || IsDisposed) return;
            if (latest > Releases.Current)
            {
                if (MessageBox.Show(this, T($"Version {latest.ToString(3)} is available. Open GitHub Releases?",
                    $"Доступна версия {latest.ToString(3)}. Открыть GitHub Releases?"), Product,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) Releases.Open(Repo);
            }
            else MessageBox.Show(this, latest is null ? T("No stable release is available yet.", "Пока нет стабильного релиза.") :
                T("You are using the latest version.", "У вас последняя версия."), Product);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or
            InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            if (!quitting && !IsDisposed) MessageBox.Show(this, T("Could not check for updates.", "Не удалось проверить версию."), Product);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            quitting = true;
            lifetime.Cancel();
            showSignal.Unregister(null);
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            SystemEvents.PowerModeChanged -= OnPowerChanged;
            foreach (var watcher in watchers)
            {
                try
                {
                    if (watcher.Status is Windows.Devices.Enumeration.DeviceWatcherStatus.Started or
                        Windows.Devices.Enumeration.DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
                }
                catch (Exception ex) when (IsBluetoothError(ex)) { }
            }
            timer.Dispose();
            connectionDelay.Dispose();
            strip?.Dispose();
            tray.Dispose();
            menu.Dispose();
            brand.Dispose();
            ClearRows();
            headingFont.Dispose();
            brandFont.Dispose();
            nameFont.Dispose();
            valueFont.Dispose();
            uiFont.Dispose();
            lifetime.Dispose();
            ui.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class BatteryMeter(Color full, Color empty) : Control
{
    private int? level;

    internal void SetLevel(int? value)
    {
        if (level == value) return;
        level = value;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (level is not int percentage || ClientSize.Width < 1 || ClientSize.Height < 1) return;
        using var track = new SolidBrush(empty);
        using var fill = new SolidBrush(full);
        e.Graphics.FillRectangle(track, ClientRectangle);
        e.Graphics.FillRectangle(fill, 0, 0, ClientSize.Width * percentage / 100f, ClientSize.Height);
    }
}
