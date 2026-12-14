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
    private readonly List<Bitmap> glyphs = new();
    private TaskbarBatteryStrip? strip;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Windows.Devices.Enumeration.DeviceWatcher[] watchers;
    private readonly WindowsFormsSynchronizationContext ui = new();
    private readonly RegisteredWaitHandle showSignal;
    private readonly Icon brand;
    private Button refreshButton = new();
    private BatteryReading[] readings = [];
    private bool startedHidden, quitting, refreshing, pending, failed, attempted;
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
        Font = new Font("Segoe UI", 10);
        ClientSize = new(544, 448);
        MinimumSize = new(510, 398);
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
        timer.Tick += (_, _) => RefreshReadings();
        connectionDelay.Tick += (_, _) => { connectionDelay.Stop(); RefreshReadings(); };
        try { watchers = BatteryReader.WatchConnections(); }
        catch (Exception ex) when (IsBluetoothError(ex)) { watchers = []; }
        foreach (var watcher in watchers)
        {
            watcher.Added += (_, _) => QueueRefresh();
            watcher.Removed += (_, _) => QueueRefresh();
            watcher.Updated += (_, _) => QueueRefresh();
            try { watcher.Start(); }
            catch (Exception ex) when (IsBluetoothError(ex)) { }
        }
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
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
    private void QueueRefresh() => Post(() => connectionDelay.Start());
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

    private Label Label(string value, float size, Color color, bool bold = false) => new()
    {
        AutoSize = true, Text = value, ForeColor = color, Margin = new(0, 0, 0, 5),
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular)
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
        frame.Controls.Add(Label("GALDREN STUDIO", 9, accent, true), 0, 0);
        frame.Controls.Add(Label(Product, 26, fg, true), 0, 1);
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
        Render();
        frame.ResumeLayout();
    }

    private void Render()
    {
        UpdateStrip();
        refreshButton.Enabled = !refreshing;
        summary.Text = refreshing ? T("Reading connected devices…", "Читаем данные устройств…") :
            failed ? T("Bluetooth is unavailable. Try refreshing.", "Bluetooth недоступен. Попробуйте обновить данные.") :
            readings.Length == 0 ? T("No Bluetooth devices connected", "Нет подключённых Bluetooth-устройств") :
            T($"Connected devices · {readings.Length}", $"Подключённые устройства · {readings.Length}");
        tray.Text = $"{Product} · {readings.Length}";
        devices.SuspendLayout();
        foreach (Control old in devices.Controls.Cast<Control>().ToArray()) old.Dispose();
        foreach (Bitmap image in glyphs) image.Dispose();
        glyphs.Clear();
        devices.RowStyles.Clear();
        devices.RowCount = 0;
        if (readings.Length == 0 && attempted && !failed)
            devices.Controls.Add(Label(T("Connect an accessory in Windows Bluetooth settings.",
                "Подключите устройство в параметрах Bluetooth Windows."), 10, muted));
        foreach (BatteryReading reading in readings)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 3, Dock = DockStyle.Top, AutoSize = true, BackColor = surface,
                Padding = new(12, 8, 12, 8), Margin = new(0, 0, 0, 6)
            };
            row.ColumnStyles.Add(new(SizeType.Absolute, 40));
            row.ColumnStyles.Add(new(SizeType.Percent, 100));
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            var glyph = TrayGlyph.Draw(TrayGlyph.GetKind(reading.Name), 24);
            if (!settings.Dark && !SystemInformation.HighContrast)
            {
                for (int y = 0; y < glyph.Height; y++)
                for (int x = 0; x < glyph.Width; x++)
                    glyph.SetPixel(x, y, Color.FromArgb(glyph.GetPixel(x, y).A, accent));
            }
            glyphs.Add(glyph);
            row.Controls.Add(new PictureBox { Size = new(24, 24), Image = glyph, Anchor = AnchorStyles.Left }, 0, 0);
            var name = Label(string.IsNullOrWhiteSpace(reading.Name) ? "Bluetooth" : reading.Name, 10, fg, true);
            name.UseMnemonic = false;
            name.MaximumSize = new(240, 0);
            name.Anchor = AnchorStyles.Left;
            row.Controls.Add(name, 1, 0);
            var value = Label(reading.Level is int level ? $"{level}%" : T("Not reported", "Нет данных"), 10, accent, true);
            value.Anchor = AnchorStyles.Right;
            row.Controls.Add(value, 2, 0);
            devices.Controls.Add(row, 0, devices.RowCount++);
        }
        devices.ResumeLayout();
    }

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

    private async void RefreshReadings()
    {
        if (quitting || IsDisposed) return;
        if (refreshing) { pending = true; return; }
        refreshing = true;
        refreshButton.Enabled = false;
        if (Visible) summary.Text = T("Reading connected devices…", "Читаем данные устройств…");
        try
        {
            var values = (await BatteryReader.ReadAsync()).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (quitting || IsDisposed) return;
            foreach (string removed in alerts.Keys.Except(values.Select(x => x.Id)).ToArray()) alerts.Remove(removed);
            if (settings.Alerts)
            {
                foreach (BatteryReading item in values)
                {
                    if (item.Level is not int level) continue;
                    if (!alerts.TryGetValue(item.Id, out var alert)) alerts[item.Id] = alert = new();
                    if (alert.Record(level, settings.Low, settings.Critical) is not int threshold) continue;
                    tray.ShowBalloonTip(4500, T("Low Bluetooth battery", "Низкий заряд Bluetooth"),
                        $"{item.Name} · {level}% ({threshold}%)", ToolTipIcon.Warning);
                }
            }
            bool changed = failed || !attempted || !readings.SequenceEqual(values);
            readings = values;
            failed = false;
            attempted = true;
            if (changed) Render();
        }
        catch (Exception ex) when (IsBluetoothError(ex))
        {
            if (quitting || IsDisposed) return;
            failed = true;
            attempted = true;
            readings = [];
            Render();
        }
        finally
        {
            refreshing = false;
            if (!quitting && !IsDisposed)
            {
                refreshButton.Enabled = true;
                summary.Text = failed ? T("Bluetooth is unavailable. Try refreshing.", "Bluetooth недоступен. Попробуйте обновить данные.") :
                    readings.Length == 0 ? T("No Bluetooth devices connected", "Нет подключённых Bluetooth-устройств") :
                    T($"Connected devices · {readings.Length}", $"Подключённые устройства · {readings.Length}");
                if (pending) { pending = false; connectionDelay.Start(); }
            }
        }
    }

    private static bool IsBluetoothError(Exception ex) =>
        ex is COMException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException;

    private void ShowSettings()
    {
        using var dialog = new BatterySettingsDialog(settings, Product, bg, surface, fg);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        alerts.Clear();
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
            foreach (Bitmap image in glyphs) image.Dispose();
            lifetime.Dispose();
            ui.Dispose();
        }
        base.Dispose(disposing);
    }
}
