static void Equal<T>(T actual, T expected, string scenario)
{
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new InvalidOperationException($"{scenario}: expected {expected}, got {actual}");
    Console.WriteLine($"PASS {scenario}");
}

var state = new BatteryAlertState();
Equal(state.Record(71, 20, 10), null, "normal charge");
Equal(state.Record(20, 20, 10), 20, "low threshold inclusive");
Equal(state.Record(19, 20, 10), null, "low alert does not repeat");
Equal(state.Record(10, 20, 10), 10, "critical after a low alert");
Equal(state.Record(0, 20, 10), null, "zero is a reported percentage");
Equal(state.Record(12, 20, 10), null, "recovery margin");
Equal(state.Record(9, 20, 10), null, "jitter does not re-trigger critical alert");
state.Record(23, 20, 10);
Equal(state.Record(3, 35, 15), 15, "custom threshold and direct drop");
Equal(state.Record(20, 35, 15), null, "direct critical alert covers low alert");
Equal(Releases.ParseTag("v1.2.3"), new Version(1, 2, 3, 0), "stable release tag");
Equal(Releases.ParseTag("v1.2.3-preview"), null, "reject pre-release tag");
Equal(Releases.ParseTag("v1.2"), null, "reject abbreviated version");

var bar = new System.Drawing.Rectangle(0, 1032, 1920, 48);
var tray = new System.Drawing.Rectangle(1670, 1032, 250, 48);
var taskbar = new TaskbarLayout(0, bar, tray, 1, CenterAligned: true);
var indicator = taskbar.Battery(2);
Equal(indicator.Right < tray.Left && bar.Contains(indicator), true, "battery stays clear of the notification area");
Equal(taskbar.Battery(0).IsEmpty, true, "hide battery indicator with no devices");
Equal((taskbar with { Tray = tray with { X = 1220 } }).Battery(5).IsEmpty, true, "hide battery indicator when space is limited");
