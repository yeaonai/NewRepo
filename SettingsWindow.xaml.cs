using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Newtonsoft.Json;
using System.Linq;

namespace BackupMaster
{
    public partial class SettingsWindow : Window
    {
        // Controls created at runtime
        private CheckBox chkAutoStart;
        private CheckBox chkAutoCheckUpdate;
        private CheckBox chkMinimizeToTray;

        // use different names to avoid conflicts with XAML-defined fields
        private CheckBox runtimeChkEnableLog;
        private TextBox runtimeTxtLogRetentionDays;
        private TextBox runtimeTxtLogFrequency;

        private TextBox runtimeTxtDefaultTimeout;
        private TextBox runtimeTxtBackupVersions;

        private string settingsFile;

        public SettingsWindow()
        {
            InitializeComponent();

            // Determine settings file location (AppData) to match MainWindow behavior
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string appFolder = Path.Combine(appData, "海天备份大师");
            if (!Directory.Exists(appFolder)) Directory.CreateDirectory(appFolder);
            settingsFile = Path.Combine(appFolder, "appsettings.json");

            BindControls();
            LoadSettingsToUi();
        }

        // Bind runtime fields to XAML-defined controls to avoid creating duplicate logical children
        private void BindControls()
        {
            try
            {
                // Find existing Grid inside the ScrollViewer (XAML layout)
                var sv = this.Content as ScrollViewer;
                Grid grid = null;
                if (sv?.Content is Grid g) grid = g;

                // If the basic settings group is not present, insert it at row 0 and shift others down
                bool basicGroupExists = false;
                if (grid != null)
                {
                    foreach (var child in grid.Children.OfType<GroupBox>())
                    {
                        try { if ((child.Header as string) == "基本设置") { basicGroupExists = true; break; } } catch { }
                    }

                    if (!basicGroupExists)
                    {
                        // shift existing children row indexes >=0 by +1
                        foreach (FrameworkElement child in grid.Children)
                        {
                            int row = Grid.GetRow(child);
                            Grid.SetRow(child, row + 1);
                        }

                        // create basic group
                        var basicGroup = new GroupBox { Header = "基本设置", Margin = new Thickness(0, 0, 0, 20) };
                        Grid.SetRow(basicGroup, 0);
                        var basicPanel = new StackPanel { Margin = new Thickness(10) };
                        var cbAutoStart = new CheckBox { Content = "开机自动启动 (开机时自动运行程序)", Margin = new Thickness(5) };
                        var cbAutoCheck = new CheckBox { Content = "自动检查更新", Margin = new Thickness(5) };
                        var cbMinimize = new CheckBox { Content = "最小化到托盘", Margin = new Thickness(5) };
                        basicPanel.Children.Add(cbAutoStart);
                        basicPanel.Children.Add(cbAutoCheck);
                        basicPanel.Children.Add(cbMinimize);
                        basicGroup.Content = basicPanel;

                        // add to grid
                        grid.Children.Add(basicGroup);

                        // register names so FindName can locate them
                        try { this.RegisterName("chkAutoStartXaml", cbAutoStart); } catch { }
                        try { this.RegisterName("chkAutoCheckUpdateXaml", cbAutoCheck); } catch { }
                        try { this.RegisterName("chkMinimizeToTrayXaml", cbMinimize); } catch { }
                    }
                }

                // basic settings (may now exist in XAML)
                chkAutoStart = this.FindName("chkAutoStartXaml") as CheckBox ?? this.FindName("chkAutoStart") as CheckBox;
                chkAutoCheckUpdate = this.FindName("chkAutoCheckUpdateXaml") as CheckBox ?? this.FindName("chkAutoCheckUpdate") as CheckBox;
                chkMinimizeToTray = this.FindName("chkMinimizeToTrayXaml") as CheckBox ?? this.FindName("chkMinimizeToTray") as CheckBox;

                // logs and defaults (existing XAML names)
                runtimeChkEnableLog = this.FindName("chkEnableLog") as CheckBox ?? this.FindName("chkEnableLogXaml") as CheckBox;
                runtimeTxtLogRetentionDays = this.FindName("txtLogRetentionDays") as TextBox ?? this.FindName("txtLogRetentionDaysXaml") as TextBox;
                runtimeTxtLogFrequency = this.FindName("txtLogFrequency") as TextBox ?? this.FindName("txtLogFrequencyXaml") as TextBox;

                runtimeTxtDefaultTimeout = this.FindName("txtDefaultTimeout") as TextBox ?? this.FindName("txtDefaultTimeoutXaml") as TextBox;
                runtimeTxtBackupVersions = this.FindName("txtBackupVersions") as TextBox ?? this.FindName("txtBackupVersionsXaml") as TextBox;
                // txtOrgNameSettings is defined in XAML; no need to fallback
                // ensure it's available via FindName in case of dynamic insertion
                var tmpOrg = this.FindName("txtOrgNameSettings") as TextBox;
                if (tmpOrg != null) txtOrgNameSettings = tmpOrg;

                // If some controls are still null, create lightweight fallbacks (not added to visual tree)
                if (chkAutoStart == null) chkAutoStart = new CheckBox();
                if (chkAutoCheckUpdate == null) chkAutoCheckUpdate = new CheckBox();
                if (chkMinimizeToTray == null) chkMinimizeToTray = new CheckBox();

                if (runtimeChkEnableLog == null) runtimeChkEnableLog = new CheckBox();
                if (runtimeTxtLogRetentionDays == null) runtimeTxtLogRetentionDays = new TextBox();
                if (runtimeTxtLogFrequency == null) runtimeTxtLogFrequency = new TextBox();

                if (runtimeTxtDefaultTimeout == null) runtimeTxtDefaultTimeout = new TextBox();
                if (runtimeTxtBackupVersions == null) runtimeTxtBackupVersions = new TextBox();
                // if (txtOrgNameSettings == null) { /* XAML provides this control; fallback not needed */ }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"绑定设置控件失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Wrapper methods for XAML named handlers (forward to implementations)
        private void btnSaveSettings_Click(object sender, RoutedEventArgs e)
        {
            BtnSaveSettings_Click(sender, e);
        }

        private void btnResetSettings_Click(object sender, RoutedEventArgs e)
        {
            BtnResetSettings_Click(sender, e);
        }

        private void BuildUi()
        {
            // Build UI programmatically and replace XAML content to ensure new controls exist
            var scroll = new ScrollViewer();
            var grid = new Grid { Margin = new Thickness(20) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Basic settings group
            var basicGroup = new GroupBox { Header = "基本设置", Margin = new Thickness(0, 0, 0, 20) };
            Grid.SetRow(basicGroup, 0);
            var basicPanel = new StackPanel { Margin = new Thickness(10) };
            chkAutoStart = new CheckBox { Name = "chkAutoStart", Content = "开机自动启动 (启动时自动运行程序)", Margin = new Thickness(5) };
            chkAutoCheckUpdate = new CheckBox { Name = "chkAutoCheckUpdate", Content = "自动检查更新", Margin = new Thickness(5) };
            chkMinimizeToTray = new CheckBox { Name = "chkMinimizeToTray", Content = "最小化到托盘", Margin = new Thickness(5) };
            basicPanel.Children.Add(chkAutoStart);
            basicPanel.Children.Add(chkAutoCheckUpdate);
            basicPanel.Children.Add(chkMinimizeToTray);
            basicGroup.Content = basicPanel;

            // Log settings group
            var logGroup = new GroupBox { Header = "日志设置", Margin = new Thickness(0, 0, 0, 20) };
            Grid.SetRow(logGroup, 1);
            var logPanel = new StackPanel { Margin = new Thickness(10) };
            runtimeChkEnableLog = new CheckBox { Content = "启用日志记录", IsChecked = true, Margin = new Thickness(5) };
            var logRow1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5) };
            logRow1.Children.Add(new TextBlock { Text = "日志保留天数：", VerticalAlignment = VerticalAlignment.Center, Width = 120 });
            runtimeTxtLogRetentionDays = new TextBox { Text = "30", Width = 100, Height = 25 };
            logRow1.Children.Add(runtimeTxtLogRetentionDays);
            var logRow2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5) };
            logRow2.Children.Add(new TextBlock { Text = "日志频率：", VerticalAlignment = VerticalAlignment.Center, Width = 120 });
            runtimeTxtLogFrequency = new TextBox { Text = "15", Width = 100, Height = 25 };
            logRow2.Children.Add(runtimeTxtLogFrequency);
            logRow2.Children.Add(new TextBlock { Text = "分钟", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
            logPanel.Children.Add(runtimeChkEnableLog);
            logPanel.Children.Add(logRow1);
            logPanel.Children.Add(logRow2);
            logGroup.Content = logPanel;

            // Backup defaults group
            var backupGroup = new GroupBox { Header = "备份默认设置", Margin = new Thickness(0, 0, 0, 20) };
            Grid.SetRow(backupGroup, 2);
            var backupPanel = new StackPanel { Margin = new Thickness(10) };
            var btRow1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5) };
            btRow1.Children.Add(new TextBlock { Text = "默认超时时间：", VerticalAlignment = VerticalAlignment.Center, Width = 120 });
            runtimeTxtDefaultTimeout = new TextBox { Text = "600", Width = 100, Height = 25 };
            btRow1.Children.Add(runtimeTxtDefaultTimeout);
            btRow1.Children.Add(new TextBlock { Text = "秒", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
            var btRow2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5) };
            btRow2.Children.Add(new TextBlock { Text = "默认备份保留版本：", VerticalAlignment = VerticalAlignment.Center, Width = 120 });
            runtimeTxtBackupVersions = new TextBox { Text = "7", Width = 100, Height = 25 };
            btRow2.Children.Add(runtimeTxtBackupVersions);
            btRow2.Children.Add(new TextBlock { Text = "个", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
            backupPanel.Children.Add(btRow1);
            backupPanel.Children.Add(btRow2);
            backupGroup.Content = backupPanel;

            // Buttons
            var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetRow(buttonPanel, 3);
            var btnSave = new Button { Name = "btnSaveSettings", Content = "保存设置", Width = 100, Height = 35, Background = System.Windows.Media.Brushes.DodgerBlue, Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(10) };
            btnSave.Click += BtnSaveSettings_Click;
            var btnReset = new Button { Name = "btnResetSettings", Content = "恢复默认", Width = 100, Height = 35, Margin = new Thickness(10) };
            btnReset.Click += BtnResetSettings_Click;
            buttonPanel.Children.Add(btnSave);
            buttonPanel.Children.Add(btnReset);

            grid.Children.Add(basicGroup);
            grid.Children.Add(logGroup);
            grid.Children.Add(backupGroup);
            grid.Children.Add(buttonPanel);

            scroll.Content = grid;
            this.Content = scroll;
        }

        private void LoadSettingsToUi()
        {
            try
            {
                if (File.Exists(settingsFile))
                {
                    string json = File.ReadAllText(settingsFile, Encoding.UTF8);
                    var settings = JsonConvert.DeserializeObject<MainWindow.AppSettings>(json);
                    if (settings != null)
                    {
                        chkAutoStart.IsChecked = settings.AutoStart;
                        chkAutoCheckUpdate.IsChecked = settings.AutoCheckUpdate;
                        chkMinimizeToTray.IsChecked = settings.MinimizeToTray;

                        txtOrgNameSettings.Text = settings.OrgName ?? "";

                        runtimeChkEnableLog.IsChecked = settings.LogRetentionDays > 0;
                        runtimeTxtLogRetentionDays.Text = settings.LogRetentionDays.ToString();
                        runtimeTxtLogFrequency.Text = settings.LogFrequencyMinutes.ToString();

                        runtimeTxtDefaultTimeout.Text = settings.DefaultTimeout.ToString();
                        runtimeTxtBackupVersions.Text = settings.BackupVersions.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"加载设置失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Save button handler
        private void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var settings = new MainWindow.AppSettings();
                settings.AutoStart = chkAutoStart.IsChecked == true;
                settings.AutoCheckUpdate = chkAutoCheckUpdate.IsChecked == true;
                settings.MinimizeToTray = chkMinimizeToTray.IsChecked == true;
                settings.OrgName = txtOrgNameSettings.Text ?? "";

                settings.LogRetentionDays = int.TryParse(runtimeTxtLogRetentionDays.Text, out var days) ? days : 30;
                settings.LogFrequencyMinutes = int.TryParse(runtimeTxtLogFrequency.Text, out var freq) ? freq : 15;
                settings.DefaultTimeout = int.TryParse(runtimeTxtDefaultTimeout.Text, out var to) ? to : 600;
                settings.BackupVersions = int.TryParse(runtimeTxtBackupVersions.Text, out var bv) ? bv : 7;

                string json = JsonConvert.SerializeObject(settings, Formatting.Indented);
                File.WriteAllText(settingsFile, json, Encoding.UTF8);

                // Apply auto start setting (HKCU Run)
                try
                {
                    ApplyAutoStart(settings.AutoStart);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"设置开机自启失败: {ex.Message}", "警告", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                // If owner is MainWindow, try apply minimize-to-tray immediately
                if (this.Owner is MainWindow mw)
                {
                    try
                    {
                        if (mw.chkMinimizeToTray != null)
                        {
                            mw.chkMinimizeToTray.IsChecked = settings.MinimizeToTray;
                        }
                    }
                    catch { }
                }

                MessageBox.Show("设置已保存", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
                this.DialogResult = true;
                this.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存设置失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnResetSettings_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show("确定要恢复默认设置吗？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            try
            {
                chkAutoStart.IsChecked = false;
                chkAutoCheckUpdate.IsChecked = false;
                chkMinimizeToTray.IsChecked = false;

                runtimeChkEnableLog.IsChecked = true;
                runtimeTxtLogRetentionDays.Text = "30";
                runtimeTxtLogFrequency.Text = "15";

                txtOrgNameSettings.Text = "";

                runtimeTxtDefaultTimeout.Text = "600";
                runtimeTxtBackupVersions.Text = "7";

                // Remove auto start if exists
                try { ApplyAutoStart(false); } catch { }

                // Persist defaults
                BtnSaveSettings_Click(this, new RoutedEventArgs());
            }
            catch (Exception ex)
            {
                MessageBox.Show($"恢复默认失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApplyAutoStart(bool enable)
        {
            try
            {
                string runKey = "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run";
                using (var key = Registry.CurrentUser.OpenSubKey(runKey, true))
                {
                    if (key == null) throw new InvalidOperationException("无法打开注册表项来设置开机自启");

                    string appName = "海天备份大师";
                    string exePath = System.Windows.Forms.Application.ExecutablePath;

                    if (enable)
                    {
                        key.SetValue(appName, '"' + exePath + '"');
                    }
                    else
                    {
                        if (key.GetValue(appName) != null)
                            key.DeleteValue(appName);
                    }
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"修改注册表失败: {ex.Message}");
            }
        }
    }
}
