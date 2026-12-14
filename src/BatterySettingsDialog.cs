internal sealed class BatterySettingsDialog : Form
{
    internal BatterySettingsDialog(DesktopSettings settings, string product, Color background, Color surface, Color foreground)
    {
        string T(string en, string ru) => settings.Text(en, ru);
        Text = T("Bluetooth Battery settings", "Настройки Bluetooth Battery");
        Font = new Font("Segoe UI", 10);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = background;
        ForeColor = foreground;
        var grid = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Padding = new(20), MinimumSize = new(420, 0)
        };
        Controls.Add(grid);

        void Row(string caption, Control control)
        {
            int row = grid.RowCount++;
            var label = new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left };
            grid.Controls.Add(label, 0, row);
            control.Margin = new(12, 4, 0, 4);
            control.Anchor = AnchorStyles.Left;
            control.BackColor = surface;
            control.ForeColor = foreground;
            control.AccessibleName = caption;
            grid.Controls.Add(control, 1, row);
        }

        ComboBox Choices(string caption, string[] labels, int selected)
        {
            var combo = new ComboBox { Width = 160, DropDownStyle = ComboBoxStyle.DropDownList };
            combo.Items.AddRange(labels);
            combo.SelectedIndex = Math.Max(0, selected);
            Row(caption, combo);
            return combo;
        }

        string[] themes = ["system", "dark", "light"];
        string[] languages = ["system", "en", "ru"];
        var theme = Choices(T("Appearance", "Оформление"),
            [T("System", "Системное"), T("Dark", "Тёмное"), T("Light", "Светлое")], Array.IndexOf(themes, settings.Theme));
        var language = Choices(T("Language", "Язык"),
            [T("System", "Системный"), "English", "Русский"], Array.IndexOf(languages, settings.Language));
        var alerts = new CheckBox { Checked = settings.Alerts, AutoSize = true };
        Row(T("Low battery notifications", "Уведомления о низком заряде"), alerts);
        var low = new NumericUpDown { Minimum = 2, Maximum = 95, Value = settings.Low, Width = 75 };
        var critical = new NumericUpDown { Minimum = 1, Maximum = 94, Value = settings.Critical, Width = 75 };
        Row(T("Low threshold (%)", "Низкий заряд (%)"), low);
        Row(T("Critical threshold (%)", "Критический заряд (%)"), critical);
        var startup = new CheckBox { Checked = DesktopSettings.StartsWithWindows(product), AutoSize = true };
        Row(T("Start with Windows", "Запускать вместе с Windows"), startup);
        var taskbar = new CheckBox { Checked = settings.Taskbar, AutoSize = true };
        Row(T("Show levels on the taskbar", "Заряд на панели задач"), taskbar);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new(0, 12, 0, 0) };
        var save = new Button { Text = T("Save", "Сохранить"), AutoSize = true };
        var cancel = new Button { Text = T("Cancel", "Отмена"), AutoSize = true, DialogResult = DialogResult.Cancel };
        actions.Controls.Add(save);
        actions.Controls.Add(cancel);
        int last = grid.RowCount++;
        grid.Controls.Add(actions, 0, last);
        grid.SetColumnSpan(actions, 2);
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += (_, _) =>
        {
            if (critical.Value >= low.Value)
            {
                MessageBox.Show(this, T("The critical threshold must be lower than the low threshold.",
                    "Критический порог должен быть ниже порога низкого заряда."), Text);
                return;
            }
            try
            {
                var next = new DesktopSettings
                {
                    Theme = themes[theme.SelectedIndex], Language = languages[language.SelectedIndex], Taskbar = taskbar.Checked,
                    Alerts = alerts.Checked, Low = (int)low.Value, Critical = (int)critical.Value
                };
                DesktopSettings.SetStartWithWindows(product, startup.Checked);
                next.Save(product);
                settings.Theme = next.Theme;
                settings.Language = next.Language;
                settings.Taskbar = next.Taskbar;
                settings.Alerts = next.Alerts;
                settings.Low = next.Low;
                settings.Critical = next.Critical;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or
                System.Runtime.InteropServices.COMException)
            {
                MessageBox.Show(this, T("Could not save settings.", "Не удалось сохранить настройки."), Text);
            }
        };
    }
}
