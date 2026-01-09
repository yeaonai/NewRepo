using Microsoft.Win32; // 用于打开文件对话框
using Newtonsoft.Json; // 用于JSON处理
using System;
using System.Collections.Concurrent; // 添加并发集合支持
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics; // 用于执行命令
using System.IO;
using System.Linq;
using System.Text; // 用于构建命令输出字符串
using System.Text.RegularExpressions;
using System.Threading; // 用于多线程
using System.Threading.Tasks;
using System.Timers; // 用于定时器
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace BackupMaster
{
    public partial class MainWindow : Window
    {
        // 定义任务列表
        private ObservableCollection<BackupTask> taskList = new ObservableCollection<BackupTask>();

        // 配置文件路径
        private string configFile = "backup_tasks.json";
        private string logFile = "backup_log.txt";

        // 定时器
        private System.Timers.Timer statusTimer;

        // ====== 在这里添加以下3个新变量 ======
        private System.Timers.Timer taskSchedulerTimer;    // 定时任务调度器
        private bool isSchedulerRunning = false;           // 调度器运行状态
        private System.Timers.Timer quickCheckTimer;       // 快速检查定时器（可选）

        // 用于减少重复日志的变量
        private string lastLoggedNextTasks = "";  // 上次记录的最近任务信息
        private DateTime lastLoggedNextTasksTime = DateTime.MinValue;  // 上次记录时间
        private DateTime lastNoTasksLoggedTime = DateTime.MinValue;    // 上次记录"无任务"的时间

        // 新增：用于 ValidateSchedulerStatus 方法的变量
        private int lastEnabledTasksLogMinute = -1;  // 上次记录启用任务日志的分钟数
        private bool schedulerStoppedLogged = false;  // 调度器停止状态是否已记录

        // 添加系统托盘相关变量
        private System.Windows.Forms.NotifyIcon notifyIcon;
        private bool isClosingByUser = true;
        // XAML 控件：最小化到托盘复选框（若在 XAML 中定义，请确保 x:Name="chkMinimizeToTray"）
        internal CheckBox chkMinimizeToTray;

        // 在类级别添加变量
        private System.Timers.Timer highPrecisionTimer;
        private ConcurrentDictionary<string, DateTime> imminentTasks = new ConcurrentDictionary<string, DateTime>();
        // 按任务分目录记录日志的根目录
        private string logsRoot;
        // 当前日志视图的任务ID（null 表示全局日志）
        private string currentViewedTaskId = null;

        // ====================================
        // 初始化系统托盘
        private void InitializeTrayIcon()
        {
            notifyIcon = new System.Windows.Forms.NotifyIcon();
            notifyIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Windows.Forms.Application.ExecutablePath);
            notifyIcon.Text = "海天备份大师";
            notifyIcon.Visible = false;

            // 添加托盘菜单
            var contextMenu = new System.Windows.Forms.ContextMenuStrip();
            var showItem = new System.Windows.Forms.ToolStripMenuItem("显示主窗口");
            var exitItem = new System.Windows.Forms.ToolStripMenuItem("退出程序");

            showItem.Click += (s, e) => ShowMainWindow();
            exitItem.Click += (s, e) => ExitApplication();

            contextMenu.Items.Add(showItem);
            contextMenu.Items.Add(exitItem);

            notifyIcon.ContextMenuStrip = contextMenu;
            notifyIcon.DoubleClick += (s, e) => ShowMainWindow();
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                txtLog.Clear();
                try { File.WriteAllText(logFile, ""); } catch { }
                LogMessage("🧹 日志已清空");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 清空日志失败: {ex.Message}");
            }
        }

        private void BtnExportLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var saveDlg = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = "backup_log.txt",
                    Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*"
                };

                if (saveDlg.ShowDialog() == true)
                {
                    try
                    {
                        if (File.Exists(logFile))
                        {
                            File.Copy(logFile, saveDlg.FileName, true);
                        }
                        else
                        {
                            File.WriteAllText(saveDlg.FileName, txtLog.Text);
                        }
                        LogMessage($"📤 日志已导出到: {saveDlg.FileName}");
                        MessageBox.Show("日志已导出", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"导出日志失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 导出日志失败: {ex.Message}");
            }
        }

        private void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var settings = new AppSettings();
                settings.MinimizeToTray = chkMinimizeToTray?.IsChecked == true;
                settings.LogRetentionDays = int.TryParse(txtLogRetentionDays?.Text, out var days) ? days : 30;
                settings.LogFrequencyMinutes = int.TryParse(txtLogFrequency?.Text, out var freq) ? freq : 15;
                settings.DefaultTimeout = int.TryParse(txtDefaultTimeout?.Text, out var to) ? to : 600;
                settings.BackupVersions = int.TryParse(txtBackupVersions?.Text, out var bv) ? bv : 7;
                // 保存机构名称（如果存在）
                var tbOrg = this.FindName("txtOrgName") as TextBlock;
                settings.OrgName = tbOrg?.Text ?? "";

                string settingsFile = Path.Combine(Path.GetDirectoryName(configFile) ?? ".", "appsettings.json");
                File.WriteAllText(settingsFile, JsonConvert.SerializeObject(settings, Formatting.Indented));

                LogMessage("💾 系统设置已保存");
                MessageBox.Show("设置已保存", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 保存设置失败: {ex.Message}");
                MessageBox.Show($"保存设置失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnResetSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 重置为默认值
                if (chkEnableLog != null) chkEnableLog.IsChecked = true;
                if (txtLogRetentionDays != null) txtLogRetentionDays.Text = "30";
                if (txtLogFrequency != null) txtLogFrequency.Text = "15";
                if (txtDefaultTimeout != null) txtDefaultTimeout.Text = "600";
                if (txtBackupVersions != null) txtBackupVersions.Text = "7";

                // 删除 appsettings.json（如果存在）
                try
                {
                    string settingsFile = Path.Combine(Path.GetDirectoryName(configFile) ?? ".", "appsettings.json");
                    if (File.Exists(settingsFile)) File.Delete(settingsFile);
                }
                catch { }

                LogMessage("🔄 系统设置已恢复默认");
                MessageBox.Show("设置已恢复为默认值", "恢复成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 恢复默认设置失败: {ex.Message}");
            }
        }

        private void DeleteCommand_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as Button;
                if (btn == null) return;

                // DataContext 通常是 Command 对象
                var cmdObj = btn.DataContext as Command;

                // 如果没有直接 DataContext，尝试使用 Tag 作为序号
                if (cmdObj == null && btn.Tag != null && int.TryParse(btn.Tag.ToString(), out int idx))
                {
                    if (lstTasks.SelectedItem is BackupTask selTask && idx - 1 >= 0 && idx - 1 < selTask.Commands.Count)
                    {
                        selTask.Commands.RemoveAt(idx - 1);
                        SaveOnlyCommands(selTask);
                        RefreshTaskListView();
                        LogMessage($"🗑️ 已删除命令 (索引 {idx}) 来自任务: {selTask.Name}");
                    }
                    return;
                }

                if (cmdObj != null)
                {
                    // 找到所属任务并移除
                    foreach (var task in taskList)
                    {
                        if (task.Commands != null && task.Commands.Contains(cmdObj))
                        {
                            task.Commands.Remove(cmdObj);
                            SaveOnlyCommands(task);
                            RefreshTaskListView();
                            LogMessage($"🗑️ 已删除命令 来自任务: {task.Name}");
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 删除命令失败: {ex.Message}");
            }
        }

        // 处理列表项选择变化
        private void LstTasks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (lstTasks.SelectedItem is BackupTask selectedTask)
                {
                    // 将选中任务的信息显示到右侧面板
                    txtTaskName.Text = selectedTask.Name ?? "";
                    txtTaskDesc.Text = selectedTask.Description ?? "";

                    // 绑定命令表格
                    dgCommands.ItemsSource = selectedTask.Commands;

                    // 标记当前查看的任务日志
                    currentViewedTaskId = selectedTask.Id;

                    // 加载该任务的今日日志（按任务ID和日期组织）
                    try
                    {
                        if (string.IsNullOrEmpty(logsRoot))
                        {
                            logsRoot = Path.Combine(Path.GetDirectoryName(configFile) ?? ".", "logs");
                        }

                        string taskDir = Path.Combine(logsRoot, selectedTask.Id);
                        string taskLogFile = Path.Combine(taskDir, DateTime.Now.ToString("yyyyMMdd") + ".log");

                        if (File.Exists(taskLogFile))
                        {
                            txtLog.Text = File.ReadAllText(taskLogFile, Encoding.UTF8);
                        }
                        else
                        {
                            txtLog.Text = $"[无日志] 任务 {selectedTask.Name} 暂无日志文件";
                        }

                        txtLog.ScrollToEnd();
                    }
                    catch (Exception ex)
                    {
                        LogMessage($"❌ 加载任务日志失败: {ex.Message}");
                    }
                }
                else
                {
                    // 恢复查看全局日志
                    currentViewedTaskId = null;
                    dgCommands.ItemsSource = null;

                    try
                    {
                        if (File.Exists(logFile))
                        {
                            txtLog.Text = File.ReadAllText(logFile, Encoding.UTF8);
                        }
                        else
                        {
                            txtLog.Clear();
                        }
                        txtLog.ScrollToEnd();
                    }
                    catch (Exception ex)
                    {
                        LogMessage($"❌ 加载全局日志失败: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 处理选择变化失败: {ex.Message}");
            }
        }

        // XAML 中使用的小写事件名可能与方法名大小写不一致，增加一个小写包装以确保事件正确绑定
        private void lstTasks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            LstTasks_SelectionChanged(sender, e);
        }

        // XAML 使用的小写事件处理器包装（转发到现有的大写方法）
        private void btnRefresh_Click(object sender, RoutedEventArgs e) => BtnRefresh_Click(sender, e);
        private void btnAddTask_Click(object sender, RoutedEventArgs e) => BtnAddTask_Click(sender, e);
        private void btnEditTask_Click(object sender, RoutedEventArgs e) => BtnEditTask_Click(sender, e);
        private void btnDeleteTask_Click(object sender, RoutedEventArgs e) => BtnDeleteTask_Click(sender, e);
        private void btnExport_Click(object sender, RoutedEventArgs e) => BtnExport_Click(sender, e);
        private void cbScheduleType_SelectionChanged(object sender, SelectionChangedEventArgs e) => CbScheduleType_SelectionChanged(sender, e);
        private void btnAddCommand_Click(object sender, RoutedEventArgs e) => BtnAddCommand_Click(sender, e);
        private void btnBrowseNetwork_Click(object sender, RoutedEventArgs e) => BtnBrowseNetwork_Click(sender, e);
        private void btnBrowseLocal_Click(object sender, RoutedEventArgs e) => BtnBrowseLocal_Click(sender, e);
        private void btnSaveTask_Click(object sender, RoutedEventArgs e) => BtnSaveTask_Click(sender, e);
        private void btnClearLog_Click(object sender, RoutedEventArgs e) => BtnClearLog_Click(sender, e);
        private void btnExportLog_Click(object sender, RoutedEventArgs e) => BtnExportLog_Click(sender, e);
        private void btnSaveSettings_Click(object sender, RoutedEventArgs e) => BtnSaveSettings_Click(sender, e);
        private void btnResetSettings_Click(object sender, RoutedEventArgs e) => BtnResetSettings_Click(sender, e);
        private void btnSchedulerToggle_Click(object sender, RoutedEventArgs e) => BtnSchedulerToggle_Click(sender, e);

        // 处理调度类型切换，显示或隐藏一次性执行的日期选择器
        private void CbScheduleType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                // 防御性空检查：控件未创建时直接返回
                if (datePickerPanel == null || txtDateLabel == null) return;

                if (cbScheduleType?.SelectedItem is ComboBoxItem item)
                {
                    string text = item.Content?.ToString() ?? "";
                    bool isOnce = text == "执行一次" || text.Equals("执行一次", StringComparison.Ordinal);
                    datePickerPanel.Visibility = isOnce ? Visibility.Visible : Visibility.Collapsed;
                    txtDateLabel.Visibility = isOnce ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 切换调度类型失败: {ex.Message}");
            }
        }

        // DatePicker 选择日期变化
        private void DatePickerOnce_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (datePickerOnce?.SelectedDate.HasValue == true)
                {
                    var sel = datePickerOnce.SelectedDate.Value;
                    if (sel.Date < DateTime.Today)
                    {
                        MessageBox.Show("请选择一个将来的日期", "无效日期", MessageBoxButton.OK, MessageBoxImage.Warning);
                        datePickerOnce.SelectedDate = DateTime.Today.AddDays(1);
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 处理日期选择失败: {ex.Message}");
            }
        }


        // 清理方法：停止定时器、保存任务、清理托盘等
        private void CleanupBeforeExit()
        {
            try
            {
                // 停止所有正在运行的任务标记
                foreach (var task in taskList.Where(t => t.IsRunning))
                {
                    LogMessage($"⏹️ 停止运行中的任务: {task.Name}");
                    task.IsRunning = false;
                }

                // 停止状态定时器
                if (statusTimer != null)
                {
                    try { statusTimer.Stop(); statusTimer.Dispose(); } catch { }
                    LogMessage("⏹️ 状态定时器已停止");
                }

                // 停止调度器
                if (isSchedulerRunning)
                {
                    try { StopTaskScheduler(); } catch { }
                }

                // 保存任务
                try
                {
                    SaveAllTasks();
                    LogMessage($"💾 已保存 {taskList.Count} 个任务到配置文件");
                }
                catch (Exception ex)
                {
                    LogMessage($"❌ 保存任务失败: {ex.Message}");
                }

                // 清理托盘图标
                if (notifyIcon != null)
                {
                    try { notifyIcon.Visible = false; notifyIcon.Dispose(); } catch { }
                }

                LogMessage("✅ 清理完成");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 清理过程中发生错误: {ex.Message}");
            }
        }

        // 从一个名为 appsettings.json 的文件读取额外设置（位于相同的 app folder）
        private AppSettings LoadAppSettings()
        {
            try
            {
                string dir = Path.GetDirectoryName(configFile) ?? ".";
                string settingsFile = Path.Combine(dir, "appsettings.json");
                if (!File.Exists(settingsFile)) return null;

                string json = File.ReadAllText(settingsFile);
                var settings = JsonConvert.DeserializeObject<AppSettings>(json);
                return settings;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadAppSettings 错误: {ex.Message}");
                return null;
            }
        }

        // 根据任务和原始命令生成实际执行命令，确保输出写入任务专用日志
        private string GetExecutionCommandText(BackupTask task, Command cmd)
        {
            try
            {
                if (cmd == null || string.IsNullOrWhiteSpace(cmd.CommandText)) return cmd?.CommandText ?? "";

                if (string.IsNullOrEmpty(logsRoot))
                {
                    logsRoot = Path.Combine(Path.GetDirectoryName(configFile) ?? ".", "logs");
                }

                string taskDir = Path.Combine(logsRoot, task.Id);
                try { if (!Directory.Exists(taskDir)) Directory.CreateDirectory(taskDir); } catch { }

                string taskLog = Path.Combine(taskDir, DateTime.Now.ToString("yyyyMMdd") + ".log");

                string original = cmd.CommandText.Trim();

                // 如果是 robocopy，使用 /LOG+ 指定任务日志（替换已有的 /LOG 或 /LOG+ 参数）
                if (Regex.IsMatch(original, "\\brobocopy\\b", RegexOptions.IgnoreCase))
                {
                    // 删除已有的 /LOG: 或 /LOG+: 参数
                    string cleaned = Regex.Replace(original, @"/LOG(?:\+)?:[^\s]+", "", RegexOptions.IgnoreCase).Trim();
                    return cleaned + " /LOG+:\"" + taskLog + "\"";
                }

                // 如果命令已经包含重定向（> 或 >>），不重复追加
                if (Regex.IsMatch(original, @">>?|2>\S+"))
                {
                    return original;
                }

                // 其他命令，通过 shell 重定向 stdout/stderr 到任务日志
                return original + " >> \"" + taskLog + "\" 2>&1";
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"GetExecutionCommandText 错误: {ex.Message}");
                return cmd?.CommandText ?? "";
            }
        }

        // 将消息追加到对应任务的日志文件（按任务ID和日期分目录）
        private void AppendTaskLog(BackupTask task, string message)
        {
            try
            {
                if (task == null) return;

                if (string.IsNullOrEmpty(logsRoot))
                {
                    // fallback to same folder as main log
                    logsRoot = Path.Combine(Path.GetDirectoryName(configFile) ?? ".", "logs");
                }

                string taskDir = Path.Combine(logsRoot, task.Id);
                if (!Directory.Exists(taskDir)) Directory.CreateDirectory(taskDir);

                string fileName = Path.Combine(taskDir, DateTime.Now.ToString("yyyyMMdd") + ".log");
                string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                string entry = $"[{timestamp}] {message}\r\n";

                try
                {
                    File.AppendAllText(fileName, entry, Encoding.UTF8);

                    // 如果当前正在查看该任务的日志，实时追加到 UI
                    if (!string.IsNullOrEmpty(currentViewedTaskId) && currentViewedTaskId == task.Id)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            try
                            {
                                txtLog.AppendText(entry);
                                txtLog.ScrollToEnd();
                            }
                            catch { }
                        });
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"无法写入任务日志 ({task.Id}): {ex.Message}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AppendTaskLog 错误: {ex.Message}");
            }
        }

        // 修改Window_StateChanged事件
        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (chkMinimizeToTray.IsChecked == true && this.WindowState == WindowState.Minimized)
            {
                this.Hide();
                notifyIcon.Visible = true;
                notifyIcon.ShowBalloonTip(1000, "海天备份大师", "程序已最小化到系统托盘", System.Windows.Forms.ToolTipIcon.Info);
            }
        }

        private void ShowMainWindow()
        {
            try
            {
                this.Show();
                this.WindowState = WindowState.Normal;
                this.Activate();

                // 不要立即隐藏托盘图标，而是在窗口关闭时处理
                // notifyIcon.Visible = false;

                // 确保窗口在前台
                this.Topmost = true;
                this.Topmost = false;

                LogMessage("📱 主窗口已显示");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 显示主窗口失败: {ex.Message}");
            }
        }

        private void ExitApplication()
        {
            try
            {
                isClosingByUser = true; // 确保设置为 true
                LogMessage("🔄 通过系统托盘退出程序...");
                this.Close(); // 这会触发 Window_Closing 事件
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 退出程序失败: {ex.Message}");
                // 如果正常关闭失败，强制退出
                Application.Current.Shutdown();
            }
        }

        public MainWindow()
        {
            InitializeComponent();

            // 修改：设置固定的配置文件路径
            string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string appFolder = Path.Combine(appDataPath, "海天备份大师");

            // 确保目录存在
            if (!Directory.Exists(appFolder))
            {
                Directory.CreateDirectory(appFolder);
            }

            // 设置配置文件和日志文件路径
            configFile = Path.Combine(appFolder, "backup_tasks.json");
            logFile = Path.Combine(appFolder, "backup_log.txt");
            // 日志按任务分目录存放
            logsRoot = Path.Combine(appFolder, "logs");
            if (!Directory.Exists(logsRoot)) Directory.CreateDirectory(logsRoot);

            // 设置数据绑定
            lstTasks.ItemsSource = taskList;

            // 加载任务
            LoadTasks();

            // 初始化UI
            InitializeUI();

            // 启动状态更新定时器
            StartStatusTimer();

            // 检查配置文件状态
            CheckConfigFileStatus();

            // 初始化调度器UI（设置为停止状态）
            isSchedulerRunning = false; // 确保初始状态为停止
            UpdateSchedulerUI(); // 更新UI显示

            // 初始化系统托盘
            InitializeTrayIcon();

            // 绑定窗口关闭事件
            this.Closing += Window_Closing;

            // 确保 isClosingByUser 初始化为 true
            isClosingByUser = true;

            // 设置小时和分钟下拉框的默认值
            cbHour.SelectedIndex = 2; // 默认02:00
            cbMinute.SelectedIndex = 0; // 默认00分

            // 添加日志记录，查看配置文件路径
            LogMessage($"📁 配置文件路径: {configFile}");
            LogMessage($"📁 日志文件路径: {logFile}");

            // 读取额外设置（如机构名称）并应用到UI
            try
            {
                var settings = LoadAppSettings();
                if (settings != null)
                {
                    if (!string.IsNullOrEmpty(settings.OrgName))
                    {
                        // 使用 FindName 获取控件，避免在设计时/编译时因字段缺失导致错误
                        var tb = this.FindName("txtOrgName") as TextBlock;
                        if (tb != null)
                        {
                            tb.Text = settings.OrgName;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 加载应用设置失败: {ex.Message}");
            }

            // 显示当前加载的任务数量
            LogMessage($"📊 已加载 {taskList.Count} 个任务");
        }

        private ConcurrentDictionary<string, System.Threading.Timer> scheduledTimers = new ConcurrentDictionary<string, System.Threading.Timer>();
        //重置所有任务的运行状态
        private void ResetAllTaskRunningStatus()
        {
            try
            {
                foreach (var task in taskList)
                {
                    if (task.IsRunning)
                    {
                        LogMessage($"🔄 重置任务运行状态: {task.Name}");
                        task.IsRunning = false;
                    }
                }

                // 刷新UI显示
                lstTasks.Items.Refresh();
                LogMessage($"✅ 已重置所有任务运行状态");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 重置任务运行状态失败: {ex.Message}");
            }
        }
        // 在 MainWindow 类中添加辅助方法
        private bool IsTaskExecutionImminent(BackupTask task, DateTime currentTime, out double secondsUntilExecution)
        {
            secondsUntilExecution = 0;

            try
            {
                if (task.NextRunTime == null)
                {
                    task.CalculateNextRunTime();
                    return false;
                }

                secondsUntilExecution = (task.NextRunTime.Value - currentTime).TotalSeconds;

                // 任务即将执行的条件：在10秒内（无论之前还是之后）
                return Math.Abs(secondsUntilExecution) <= 10;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private string GetTaskExecutionStatusText(BackupTask task, double secondsUntilExecution)
        {
            if (secondsUntilExecution >= 0)
            {
                return $"将在 {secondsUntilExecution:F1} 秒后执行";
            }
            else
            {
                return $"已经延迟了 {Math.Abs(secondsUntilExecution):F1} 秒";
            }
        }
        private void ValidateSchedulerStatus()
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    if (isSchedulerRunning)
                    {
                        // 调度器运行时，重置停止日志记录标记
                        schedulerStoppedLogged = false;

                        // 检查是否有启用的任务
                        int enabledTasks = taskList.Count(t => t.Enabled);

                        if (enabledTasks == 0)
                        {
                            // 如果没有启用任务，减少日志频率（每30分钟记录一次）
                            DateTime now = DateTime.Now;
                            TimeSpan timeSinceLastNoTasksLog = now - lastNoTasksLoggedTime;

                            if (timeSinceLastNoTasksLog.TotalMinutes >= 30)
                            {
                                LogMessage("⚠️ 调度器正在运行，但没有启用的任务");
                                lastNoTasksLoggedTime = now;
                            }
                        }
                        else
                        {
                            // 有启用任务时，只记录关键信息（每10分钟一次）
                            DateTime now = DateTime.Now;

                            if (now.Minute != lastEnabledTasksLogMinute && now.Minute % 10 == 0)
                            {
                                LogMessage($"✅ 调度器正常运行，{enabledTasks}个启用任务");
                                lastEnabledTasksLogMinute = now.Minute;

                                // 显示最近的任务执行时间
                                var nextTask = taskList
                                    .Where(t => t.Enabled && t.NextRunTime.HasValue)
                                    .OrderBy(t => t.NextRunTime)
                                    .FirstOrDefault();

                                if (nextTask != null)
                                {
                                    LogMessage($"   最近任务: {nextTask.Name} ({nextTask.NextRunTime:HH:mm})");
                                }
                            }
                        }
                    }
                    else
                    {
                        // 调度器停止状态，只记录状态变化，不重复记录
                        if (!schedulerStoppedLogged)
                        {
                            LogMessage("⏸️ 调度器已停止");
                            schedulerStoppedLogged = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogMessage($"❌ 验证调度器状态失败: {ex.Message}");
                }
            });
        }

        //清理日志功能
        private void CleanupOldLogs()
        {
            try
            {
                // 每10分钟检查一次日志文件大小
                DateTime now = DateTime.Now;

                // 将 lastLogCleanupTime 移到类级别
                if ((now - lastLogCleanupTime).TotalMinutes >= 10)
                {
                    lastLogCleanupTime = now;

                    // 检查日志文件是否存在且过大（大于10MB）
                    if (File.Exists(logFile))
                    {
                        FileInfo logFileInfo = new FileInfo(logFile);
                        if (logFileInfo.Length > 10 * 1024 * 1024) // 10MB
                        {
                            // 备份当前日志文件
                            string backupFile = $"backup_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
                            File.Copy(logFile, backupFile);

                            // 清空日志文件
                            File.WriteAllText(logFile, "");

                            // 清空日志文本框
                            txtLog.Clear();

                            LogMessage($"📋 日志文件过大，已备份到 {backupFile} 并清空");

                            // 删除过旧的备份文件（保留最近7天）
                            CleanupOldBackupLogs();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"清理日志文件失败: {ex.Message}");
            }
        }

        // 在类级别添加变量
        private DateTime lastLogCleanupTime = DateTime.MinValue;

        private void CleanupOldBackupLogs()
        {
            try
            {
                string logDirectory = Path.GetDirectoryName(logFile) ?? ".";
                var backupFiles = Directory.GetFiles(logDirectory, "backup_log_*.txt");

                foreach (var backupFile in backupFiles)
                {
                    FileInfo fileInfo = new FileInfo(backupFile);
                    if (fileInfo.LastWriteTime < DateTime.Now.AddDays(-7))
                    {
                        fileInfo.Delete();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"清理旧备份日志失败: {ex.Message}");
            }
        }
        private void InitializeUI()
        {
            // 设置当前时间显示
            UpdateCurrentTime();

            // 初始化任务计数
            UpdateTaskCount();

            // 添加示例任务（首次运行时且任务列表为空时）
            if (taskList.Count == 0 && !File.Exists(configFile))
            {
                AddSampleTasks();
                LogMessage("已创建示例任务（默认状态为禁用，请编辑后启用）");

                // 保存示例任务
                SaveAllTasks();
            }
        }


        // 调度器切换按钮点击事件


        // 修改调度器切换按钮点击事件，添加更多日志
        private void BtnSchedulerToggle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                LogMessage($"🔄 用户点击调度器切换按钮，当前状态: {(isSchedulerRunning ? "运行中" : "已停止")}");

                if (isSchedulerRunning)
                {
                    // 如果调度器正在运行，则停止它
                    StopTaskScheduler();
                }
                else
                {
                    // 如果调度器已停止，则启动前检查任务
                    if (!ValidateTasksBeforeStart())
                    {
                        return; // 验证失败，不启动调度器
                    }

                    // 验证通过，启动调度器
                    StartTaskScheduler();

                    // 验证调度器状态
                    Task.Delay(1000).ContinueWith(_ => ValidateSchedulerStatus());
                }

                LogMessage($"🔄 调度器切换完成，新状态: {(isSchedulerRunning ? "运行中" : "已停止")}");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 切换调度器状态失败: {ex.Message}");
                MessageBox.Show($"切换调度器状态失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // 新增方法：在启动调度器前验证任务
        private bool ValidateTasksBeforeStart()
        {
            try
            {
                List<string> invalidTasks = new List<string>();

                foreach (var task in taskList)
                {
                    // 只检查启用状态的任务
                    if (task.Enabled)
                    {
                        bool isValid = true;
                        string reason = "";

                        // 检查1: 任务名称是否为默认值
                        if (string.IsNullOrWhiteSpace(task.Name) || task.Name == "新备份任务")
                        {
                            isValid = false;
                            reason = "任务名称未设置";
                        }
                        // 检查2: 是否有命令
                        else if (task.Commands == null || task.Commands.Count == 0)
                        {
                            isValid = false;
                            reason = "没有配置命令";
                        }
                        // 检查3: 下次执行时间是否已计算
                        else if (task.NextRunTime == null || task.NextRunTime <= DateTime.Now)
                        {
                            isValid = false;
                            reason = "调度时间未设置或已过期";
                        }
                        // 检查4: 任务是否有有效调度配置
                        else if (task.Schedule == null)
                        {
                            isValid = false;
                            reason = "调度配置不完整";
                        }

                        if (!isValid)
                        {
                            invalidTasks.Add($"• {task.Name}: {reason}");
                        }
                    }
                }

                if (invalidTasks.Count > 0)
                {
                    string message = "以下启用状态的任务配置不完整，请先禁用或完善配置：\n\n";
                    message += string.Join("\n", invalidTasks);
                    message += "\n\n点击确定后，将禁用这些任务并启动调度器。\n点击取消则返回修改。";

                    var result = MessageBox.Show(message, "任务配置不完整",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning);

                    if (result == MessageBoxResult.OK)
                    {
                        // 自动禁用所有无效任务
                        foreach (var task in taskList)
                        {
                            if (task.Enabled)
                            {
                                // 重新检查任务是否有效
                                bool isTaskValid = true;
                                if (string.IsNullOrWhiteSpace(task.Name) || task.Name == "新备份任务")
                                    isTaskValid = false;
                                else if (task.Commands == null || task.Commands.Count == 0)
                                    isTaskValid = false;
                                else if (task.NextRunTime == null || task.NextRunTime <= DateTime.Now)
                                    isTaskValid = false;
                                else if (task.Schedule == null)
                                    isTaskValid = false;

                                if (!isTaskValid)
                                {
                                    task.Enabled = false;
                                    LogMessage($"⛔ 已自动禁用任务: {task.Name}");
                                }
                            }
                        }

                        // 保存更改
                        SaveAllTasks();
                        return true;
                    }
                    else
                    {
                        LogMessage("⏸️ 用户取消启动调度器");
                        return false;
                    }
                }

                return true; // 所有任务都有效
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 验证任务配置失败: {ex.Message}");
                MessageBox.Show($"验证任务配置失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        //示例任务
        private void AddSampleTasks()
        {
            // 修改示例任务，使用网络路径到本地路径的备份
            var sampleTask = new BackupTask
            {
                Id = Guid.NewGuid().ToString(),
                Name = "示例：网络共享备份到本地",
                Description = "这是一个示例任务，每天凌晨2点从网络共享备份文件到本地",
                Enabled = false,
                Schedule = new Schedule
                {
                    Type = ScheduleType.Daily,
                    Time = "02:00"
                },
                Commands = new ObservableCollection<Command>
        {
            new Command
            {
                Type = "Robocopy",
                CommandText = "robocopy \\\\文件服务器\\共享文件夹 D:\\本地备份 /R:3 /W:5 /LOG+:backup.log",
                Timeout = 600,
                Index = 1
            }
        }
            };

            taskList.Add(sampleTask);
            LogMessage($"已添加示例任务: {sampleTask.Name}");
        }

        private void TaskEnabled_Changed(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox checkBox && checkBox.DataContext is BackupTask task)
            {
                // 保存任务启用状态前的下次执行时间
                DateTime? originalNextRunTime = task.NextRunTime;

                // 如果是启用操作，先验证任务是否有效
                if (checkBox.IsChecked == true) // 启用操作
                {
                    if (!IsTaskValid(task, out string reason))
                    {
                        MessageBox.Show($"无法启用任务：{reason}\n请先完善任务配置。",
                            "任务配置不完整", MessageBoxButton.OK, MessageBoxImage.Warning);

                        // 恢复为未选中状态
                        checkBox.IsChecked = false;
                        task.Enabled = false;

                        // 恢复原来的下次执行时间
                        task.NextRunTime = originalNextRunTime;
                        return;
                    }

                    // 启用任务时重新计算下次执行时间
                    task.CalculateNextRunTime();
                }
                else
                {
                    // 禁用任务时，确保任务运行状态为false
                    task.IsRunning = false;

                    // 保留原来的下次执行时间，不重新计算
                    // 这样重新启用时还可以看到原来的计划时间
                    // 不需要调用 CalculateNextRunTime()
                }


                // 保存当前任务
                SaveSingleTask(task);

                // 如果调度器正在运行，重新调度任务
                if (isSchedulerRunning)
                {
                    if (task.Enabled)
                    {
                        ScheduleTask(task);
                    }
                    else if (scheduledTimers.TryRemove(task.Id, out var existingTimer))
                    {
                        try { existingTimer?.Dispose(); } catch { }
                    }
                }

                LogMessage($"{(task.Enabled ? "✅ 启用" : "⛔ 禁用")}任务: {task.Name}");

                // 刷新任务显示
                RefreshTaskDisplay(task);

                // 更新任务计数
                UpdateTaskCount();
            }
        }

        //单独验证一个任务是否有效
        private bool IsTaskValid(BackupTask task, out string reason)
        {
            reason = "";

            if (string.IsNullOrWhiteSpace(task.Name) || task.Name == "新备份任务")
            {
                reason = "任务名称未设置";
                return false;
            }

            if (task.Commands == null || task.Commands.Count == 0)
            {
                reason = "没有配置命令";
                return false;
            }

            if (task.Schedule == null)
            {
                reason = "调度配置不完整";
                return false;
            }

            return true;
        }

        private void LoadTasks()
        {
            try
            {
                LogMessage($"📂 正在从 {configFile} 加载任务...");

                if (File.Exists(configFile))
                {
                    string json = File.ReadAllText(configFile);
                    var loadedTasks = JsonConvert.DeserializeObject<List<BackupTask>>(json);

                    if (loadedTasks != null && loadedTasks.Count > 0)
                    {
                        // 先清空当前任务列表
                        taskList.Clear();

                        foreach (var task in loadedTasks)
                        {
                            // 确保关键属性不为空
                            if (task.Commands == null)
                            {
                                task.Commands = new ObservableCollection<Command>();
                            }

                            if (task.Schedule == null)
                            {
                                task.Schedule = new Schedule
                                {
                                    Type = ScheduleType.Daily,
                                    Time = "02:00"
                                };
                            }

                            else if (string.IsNullOrEmpty(task.Schedule.Time))
                            {
                                // 如果调度时间为空，设置为默认值
                                task.Schedule.Time = "02:00";
                            }

                            // 只有启用的任务才计算下次执行时间
                            if (task.Enabled)
                            {
                                task.CalculateNextRunTime();
                            }
                            taskList.Add(task);
                        }

                        LogMessage($"✅ 已加载 {taskList.Count} 个任务");

                        // 显示加载的任务信息
                        foreach (var task in taskList)
                        {
                            LogMessage($"   - {task.Name}: {(task.Enabled ? "启用" : "禁用")}, 下次执行: {task.NextRunTimeDisplay}");
                        }
                    }
                    else
                    {
                        LogMessage("⚠️ 配置文件为空或没有任务");
                    }
                }
                else
                {
                    LogMessage("ℹ️ 配置文件不存在，将创建新的任务列表");
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 加载任务失败: {ex.Message}");

                // 尝试从备份文件恢复
                TryRecoverFromBackup();

                // 如果恢复失败，清空任务列表
                //taskList.Clear();
            }

            UpdateTaskCount();
        }

        //添加备份恢复方法
        private void TryRecoverFromBackup()
        {
            try
            {
                string backupFile = configFile + ".backup";
                if (File.Exists(backupFile))
                {
                    LogMessage("🔄 尝试从备份文件恢复任务...");

                    string json = File.ReadAllText(backupFile);
                    var loadedTasks = JsonConvert.DeserializeObject<List<BackupTask>>(json);

                    if (loadedTasks != null && loadedTasks.Count > 0)
                    {
                        taskList.Clear();
                        foreach (var task in loadedTasks)
                        {
                            if (task.Commands == null)
                                task.Commands = new ObservableCollection<Command>();

                            if (task.Enabled)
                            {
                                task.CalculateNextRunTime();
                            }
                            taskList.Add(task);
                        }

                        // 保存到主文件
                        SaveAllTasks();

                        LogMessage($"✅ 已从备份恢复 {taskList.Count} 个任务");
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 从备份恢复失败: {ex.Message}");
            }
        }

        private void UpdateTaskCount()
        {
            Dispatcher.Invoke(() =>
            {
                // 计算启用任务的数量（不统计禁用的任务）
                int enabledTaskCount = taskList.Count(t => t.Enabled);

                // 更新右下角的任务总数显示（只显示启用任务数）
                txtTaskCount.Text = enabledTaskCount.ToString();

                // 计算今日执行次数（只统计启用的任务）
                int todayRuns = taskList.Count(t =>
                    t.Enabled && // 只统计启用的任务
                    t.LastRunTime.HasValue &&
                    t.LastRunTime.Value.Date == DateTime.Today);
                txtTodayRuns.Text = todayRuns.ToString();

                // 更新状态栏的任务统计
                int totalTasks = taskList.Count; // 总任务数（包括禁用和启用）
                int activeTasks = enabledTaskCount; // 启用任务数

                statusTaskTotal.Text = totalTasks.ToString();
                statusTaskActive.Text = activeTasks.ToString();

                // 刷新任务列表显示
                lstTasks.Items.Refresh();
            });
        }

        // 刷新任务列表中的显示
        private void RefreshTaskDisplay(BackupTask task)
        {
            try
            {
                // 触发属性更改通知，更新UI
                task.OnPropertyChanged(nameof(task.Name));
                task.OnPropertyChanged(nameof(task.NextRunTimeDisplay));
                task.OnPropertyChanged(nameof(task.StatusDisplay));
                task.OnPropertyChanged(nameof(task.Enabled));

                // 刷新ListView
                lstTasks.Items.Refresh();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"刷新任务显示失败: {ex.Message}");
            }
        }

        // 启动任务调度器
        // 修改调度器启动方法
        private void StartTaskScheduler()
        {
            try
            {
                isSchedulerRunning = true;

                // 重置相关日志记录变量
                schedulerStoppedLogged = false;
                lastLoggedNextTasks = "";

                UpdateSchedulerUI();

                // 清理旧的定时器
                if (taskSchedulerTimer != null)
                {
                    taskSchedulerTimer.Stop();
                    taskSchedulerTimer.Dispose();
                }

                // 主调度器定时器，每10秒检查一次任务
                taskSchedulerTimer = new System.Timers.Timer(10000); // 每10秒检查一次
                taskSchedulerTimer.Elapsed += TaskSchedulerTimer_Elapsed;
                taskSchedulerTimer.AutoReset = true;
                taskSchedulerTimer.Start();

                LogMessage("✅ 定时任务调度器已启动，每10秒检查一次任务");

                // 启动高精度定时器
                StartHighPrecisionTimer();

                // 立即检查一次是否有任务需要执行
                Dispatcher.Invoke(async () =>
                {
                    await CheckAndExecuteTasks();
                });
            }
            catch (Exception ex)
            {
                isSchedulerRunning = false;
                UpdateSchedulerUI();
                LogMessage($"❌ 启动调度器失败: {ex.Message}");
            }
        }


        // 检查并执行任务的单独方法
        private async Task CheckAndExecuteTasks()
        {
            try
            {
                DateTime now = DateTime.Now;
                int tasksToRun = 0;
                var tasks = new List<Task>();

                // 获取所有启用且不在运行中的任务
                var tasksToCheck = taskList.Where(t => t.Enabled && !t.IsRunning).ToList();

                // 记录检查时间，用于精度计算
                DateTime checkTime = DateTime.Now;

                foreach (var task in tasksToCheck)
                {
                    // 使用新的辅助方法检查任务是否即将执行
                    if (IsTaskExecutionImminent(task, now, out double secondsUntilExecution))
                    {
                        tasksToRun++;

                        // 根据时间差判断状态并记录日志
                        string statusText = GetTaskExecutionStatusText(task, secondsUntilExecution);
                        LogMessage($"⏰ 检测到任务 [{task.Name}] {statusText} (计划: {task.NextRunTime:HH:mm:ss})");

                        // 标记任务为运行中
                        task.IsRunning = true;

                        // 立即更新UI
                        lstTasks.Items.Refresh();

                        // 异步执行任务并添加到任务列表
                        var taskExecution = ExecuteTaskWithTimeout(task);
                        tasks.Add(taskExecution);
                    }
                }

                // 等待所有任务完成（如果有的话）
                if (tasks.Any())
                {
                    await Task.WhenAll(tasks);
                }

                // 如果没有任务需要执行，显示下一个任务的信息
                if (tasksToRun == 0)
                {
                    var nextTasks = taskList
                        .Where(t => t.Enabled && !t.IsRunning && t.NextRunTime.HasValue && t.NextRunTime > now)
                        .OrderBy(t => t.NextRunTime)
                        .Take(3)
                        .ToList();

                    if (nextTasks.Any())
                    {
                        // 修改这里：添加年月日信息
                        string nextTasksInfo = string.Join(", ", nextTasks.Select(t =>
                            $"{t.Name}({t.NextRunTime.Value:yyyy-MM-dd HH:mm:ss})"));

                        // 只有当最近任务发生变化时，或者每5分钟输出一次，才记录日志
                        bool shouldLog = ShouldLogNextTasksInfo(nextTasksInfo);

                        if (shouldLog)
                        {
                            // 更新最近记录的任务信息和时间
                            lastLoggedNextTasks = nextTasksInfo;
                            lastLoggedNextTasksTime = now;

                            LogMessage($"📅 等待任务执行，最近的任务: {nextTasksInfo}");
                        }
                    }
                    else
                    {
                        // 没有启用任务时，减少日志频率
                        bool shouldLog = (now - lastNoTasksLoggedTime).TotalMinutes >= 30;

                        if (shouldLog)
                        {
                            lastNoTasksLoggedTime = now;
                            LogMessage("📅 没有启用的任务等待执行");
                        }
                    }
                }
                else
                {
                    // 有任务执行时，重置最近任务记录
                    lastLoggedNextTasks = "";
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 检查任务时发生错误: {ex.Message}");
            }
        }
        // 添加高精度检查方法
        private void StartHighPrecisionTimer()
        {
            try
            {
                if (highPrecisionTimer != null)
                {
                    highPrecisionTimer.Stop();
                    highPrecisionTimer.Dispose();
                }

                // 每1秒检查一次即将执行的任务
                highPrecisionTimer = new System.Timers.Timer(1000); // 1秒
                highPrecisionTimer.Elapsed += HighPrecisionTimer_Elapsed;
                highPrecisionTimer.AutoReset = true;
                highPrecisionTimer.Start();

                LogMessage("⚡ 高精度定时器已启动，每秒检查即将执行的任务");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 启动高精度定时器失败: {ex.Message}");
            }
        }

        private void HighPrecisionTimer_Elapsed(object sender, System.Timers.ElapsedEventArgs e)
        {
            try
            {
                if (!isSchedulerRunning) return;

                Task.Run(async () =>
                {
                    await Application.Current.Dispatcher.InvokeAsync(async () =>
                    {
                        try
                        {
                            DateTime now = DateTime.Now;

                            // 检查所有启用且不在运行中的任务
                            foreach (var task in taskList.Where(t => t.Enabled && !t.IsRunning))
                            {
                                if (task.NextRunTime == null) continue;

                                // 计算距离执行的时间
                                TimeSpan timeUntilExecution = task.NextRunTime.Value - now;

                                // 如果任务在30秒内执行，使用高精度调度
                                if (timeUntilExecution.TotalSeconds > 0 && timeUntilExecution.TotalSeconds <= 30)
                                {
                                    string taskKey = $"{task.Id}_{task.NextRunTime.Value:HHmmss}";

                                    // 尝试添加到即将执行列表，已存在则跳过
                                    if (!imminentTasks.TryAdd(taskKey, task.NextRunTime.Value)) continue;

                                    // 如果任务在3秒内执行，立即执行
                                    if (timeUntilExecution.TotalSeconds <= 3)
                                    {
                                        LogMessage($"⚡ 高精度检测到任务 [{task.Name}] 即将在 {timeUntilExecution.TotalSeconds:F2} 秒后执行");

                                        // 检查是否真的应该执行
                                        if (task.ShouldExecuteNow() || timeUntilExecution.TotalSeconds <= 0.5)
                                        {
                                            await ExecuteTaskImmediately(task);
                                        }
                                    }
                                }
                            }

                            // 清理过期的任务记录
                            var expiredTasks = imminentTasks
                                .Where(kvp => (now - kvp.Value).TotalMinutes > 5)
                                .Select(kvp => kvp.Key)
                                .ToList();

                            foreach (var key in expiredTasks)
                            {
                                imminentTasks.TryRemove(key, out _);
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"高精度定时器错误: {ex.Message}");
                        }
                    });
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"高精度定时器错误: {ex.Message}");
            }
        }

        private async Task ExecuteTaskImmediately(BackupTask task)
        {
            try
            {
                if (task.IsRunning) return;

                LogMessage($"⚡ 立即执行任务 [{task.Name}] (计划时间: {task.NextRunTime:HH:mm:ss})");

                task.IsRunning = true;
                lstTasks.Items.Refresh();

                // 直接执行任务
                await ExecuteScheduledTask(task);
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 立即执行任务失败: {ex.Message}");
            }
        }

        // 带超时控制的任务执行方法
        private async Task ExecuteTaskWithTimeout(BackupTask task)
        {
            try
            {
                // 创建一个超时任务
                var timeoutTask = Task.Delay(TimeSpan.FromHours(2)); // 2小时超时
                var executionTask = ExecuteScheduledTask(task);

                // 等待任务完成或超时
                var completedTask = await Task.WhenAny(executionTask, timeoutTask);

                if (completedTask == timeoutTask)
                {
                    // 任务超时
                    LogMessage($"⏱️ 任务 [{task.Name}] 执行超时（2小时）");

                    // 注意：这里不需要手动设置 task.IsRunning = false，
                    // 因为 ExecuteScheduledTask 的 finally 块会处理

                    task.LastRunResult = "超时";
                    SaveSingleTask(task);
                }
                else
                {
                    // 任务正常完成，检查是否有异常
                    try
                    {
                        await executionTask; // 确保异常被传播
                    }
                    catch (Exception ex)
                    {
                        LogMessage($"❌ 任务 [{task.Name}] 执行异常: {ex.Message}");
                        throw;
                    }
                }
            }
            catch (Exception ex)
            {
                // 这里只是为了记录，真正的状态重置在 ExecuteScheduledTask 的 finally 块中
                LogMessage($"❌ 任务 [{task.Name}] 执行异常: {ex.Message}");
            }
        }

        // 判断是否需要记录下一个任务的信息
        private bool ShouldLogNextTasksInfo(string nextTasksInfo)
        {
            // 如果当前时间小于上次记录时间，说明系统时间可能被重置，直接记录
            if (DateTime.Now < lastLoggedNextTasksTime)
            {
                return true;
            }

            // 如果最近任务信息发生了变化，记录日志
            if (nextTasksInfo != lastLoggedNextTasks)
            {
                return true;
            }

            // 如果最近任务信息相同，检查时间间隔（15分钟记录一次）
            TimeSpan timeSinceLastLog = DateTime.Now - lastLoggedNextTasksTime;
            if (timeSinceLastLog.TotalMinutes >= 15)
            {
                return true;
            }

            // 如果最近任务即将在30分钟内执行，提高日志频率（5分钟记录一次）
            if (IsAnyTaskWithin30Minutes())
            {
                if (timeSinceLastLog.TotalMinutes >= 5)
                {
                    return true;
                }
            }

            return false;
        }

        // 检查是否有任务在30分钟内执行
        private bool IsAnyTaskWithin30Minutes()
        {
            DateTime now = DateTime.Now;

            foreach (var task in taskList.Where(t => t.Enabled && t.NextRunTime.HasValue))
            {
                TimeSpan timeUntilRun = task.NextRunTime.Value - now;
                if (timeUntilRun.TotalMinutes <= 30 && timeUntilRun.TotalMinutes > 0)
                {
                    return true;
                }
            }

            return false;
        }


        private void ScheduleTask(BackupTask task)
        {
            try
            {
                if (!task.Enabled || task.NextRunTime == null || task.NextRunTime.Value <= DateTime.Now)
                {
                    // 如果任务应该立即执行或时间已过，立即执行
                    if (task.Enabled && task.NextRunTime != null)
                    {
                        LogMessage($"⚠️ 任务 [{task.Name}] 执行时间已过，将立即执行");
                        Task.Run(() => ExecuteScheduledTask(task));
                    }
                    return;
                }

                // 计算时间间隔
                TimeSpan timeUntilNextRun = task.NextRunTime.Value - DateTime.Now;

                // 如果时间在30秒内，使用高精度调度
                if (timeUntilNextRun.TotalSeconds <= 30)
                {
                    LogMessage($"⚡ 任务 [{task.Name}] 将在 {timeUntilNextRun.TotalSeconds:F1} 秒后执行，使用高精度调度");
                    return; // 由高精度定时器处理
                }

                // 如果时间间隔太大，限制最大间隔（防止溢出）
                if (timeUntilNextRun.TotalMilliseconds > int.MaxValue)
                {
                    timeUntilNextRun = TimeSpan.FromMilliseconds(int.MaxValue - 1);
                }

                // 创建定时器
                var timer = new System.Threading.Timer(_ =>
                {
                    Dispatcher.Invoke(async () =>
                    {
                        await ExecuteScheduledTask(task);

                        // 执行完成后重新计算下次执行时间并重新调度
                        task.CalculateNextRunTime();
                        ScheduleTask(task);

                        // 更新UI
                        lstTasks.Items.Refresh();
                    });
                }, null, timeUntilNextRun, TimeSpan.FromMilliseconds(-1)); // 只执行一次

                scheduledTimers.AddOrUpdate(task.Id, timer, (k, oldTimer) =>
                {
                    try { oldTimer?.Dispose(); } catch { }
                    return timer;
                });
                LogMessage($"📅 已调度任务 [{task.Name}]，下次执行: {task.NextRunTime:yyyy-MM-dd HH:mm:ss}");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 调度任务 [{task.Name}] 失败: {ex.Message}");
            }
        }
        // 添加一个方法来验证所有任务状态的一致性
        private void ValidateTaskRunningStatus()
        {
            try
            {
                var runningTasks = taskList.Where(t => t.IsRunning).ToList();

                if (runningTasks.Count > 0)
                {
                    LogMessage($"🔍 验证任务运行状态：发现 {runningTasks.Count} 个任务标记为运行中");

                    foreach (var task in runningTasks)
                    {
                        LogMessage($"   - {task.Name} (启用状态: {task.Enabled})");

                        // 如果任务被禁用但标记为运行中，自动修复
                        if (!task.Enabled)
                        {
                            LogMessage($"     ⚠️ 任务已禁用但标记为运行中，自动修复...");
                            task.IsRunning = false;
                            task.OnPropertyChanged(nameof(task.StatusDisplay));
                        }
                    }

                    // 刷新UI
                    lstTasks.Items.Refresh();
                }
                else
                {
                    LogMessage($"✅ 所有任务运行状态正常，没有运行中的任务");
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 验证任务运行状态失败: {ex.Message}");
            }
        }
        // 停止任务调度器
        private void StopTaskScheduler()
        {
            try
            {
                // 先更新状态
                isSchedulerRunning = false;

                // 停止所有定时器
                foreach (var timer in scheduledTimers.Values)
                {
                    try { timer?.Dispose(); } catch { }
                }
                try { scheduledTimers.Clear(); } catch { }

                // 停止高精度定时器
                if (highPrecisionTimer != null)
                {
                    highPrecisionTimer.Stop();
                    highPrecisionTimer.Dispose();
                    highPrecisionTimer = null;
                }

                if (quickCheckTimer != null)
                {
                    quickCheckTimer.Stop();
                    quickCheckTimer.Dispose();
                    quickCheckTimer = null;
                }

                LogMessage("⏸️ 定时任务调度器已停止");

                // 更新UI
                UpdateSchedulerUI();
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 停止调度器失败: {ex.Message}");
            }
        }

        // 调度器定时检查任务
        private void TaskSchedulerTimer_Elapsed(object sender, ElapsedEventArgs e)
        {
            if (!isSchedulerRunning) return;

            // 使用 Task.Run 在后台线程执行，避免阻塞定时器
            Task.Run(async () =>
            {
                try
                {
                    // 在UI线程上执行检查
                    await Application.Current.Dispatcher.InvokeAsync(async () =>
                    {
                        try
                        {
                            // 每10秒检查一次任务
                            await CheckAndExecuteTasks();

                            // 每10秒更新一次当前时间显示
                            UpdateCurrentTime();

                            // 检查是否需要清理日志（每10分钟一次）
                            DateTime now = DateTime.Now;
                            if (now.Minute % 10 == 0 && now.Second < 10)
                            {
                                CleanupOldLogs();
                            }

                            // 每15分钟记录一次调度器状态（仅在整15分钟时记录一次）
                            if (now.Minute % 15 == 0 && now.Second < 10)
                            {
                                ValidateSchedulerStatus();
                            }

                            // 重要：确保所有启用的任务都有下次执行时间
                            foreach (var task in taskList.Where(t => t.Enabled && t.NextRunTime == null))
                            {
                                task.CalculateNextRunTime();
                                if (task.NextRunTime != null)
                                {
                                    LogMessage($"🔄 为任务 [{task.Name}] 重新计算了下次执行时间: {task.NextRunTimeDisplay}");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            LogMessage($"❌ 执行任务检查失败: {ex.Message}");
                        }
                    });
                }
                catch (Exception ex)
                {
                    LogMessage($"❌ 调度器定时器错误: {ex.Message}");
                }
            });
        }

        // AppSettings 类
        public class AppSettings
        {
            public bool AutoStart { get; set; }
            public bool MinimizeToTray { get; set; }
            public bool AutoCheckUpdate { get; set; }
            public int LogRetentionDays { get; set; }
            public int DefaultTimeout { get; set; }
            public int BackupVersions { get; set; }
            public int LogFrequencyMinutes { get; set; } // 新增：日志频率（分钟）
            // 机构名称，用于界面显示
            public string OrgName { get; set; }
        }

        // 快速检查定时器，主要用于更新显示
        private void QuickCheckTimer_Elapsed(object sender, System.Timers.ElapsedEventArgs e)
        {
            try
            {
                if (Dispatcher.CheckAccess())
                {
                    // 更新任务列表显示
                    lstTasks.Items.Refresh();

                    // 更新调度器状态显示
                    UpdateSchedulerUI();
                }
                else
                {
                    Dispatcher.Invoke(() =>
                    {
                        // 更新任务列表显示
                        lstTasks.Items.Refresh();

                        // 更新调度器状态显示
                        UpdateSchedulerUI();
                    });
                }
            }
            catch (Exception ex)
            {
                // 静默处理，避免频繁报错
                Debug.WriteLine($"快速检查定时器错误: {ex.Message}");
            }
        }

        // 执行定时任务
        private async Task ExecuteScheduledTask(BackupTask task)
        {
            try
            {
                DateTime startTime = DateTime.Now;
                LogMessage($"▶️ 任务 [{task.Name}] 开始执行 (计划时间: {task.NextRunTime:yyyy-MM-dd HH:mm:ss})");

                // 记录到任务单独日志
                try { AppendTaskLog(task, $"任务开始: 计划时间 {task.NextRunTime:yyyy-MM-dd HH:mm:ss}"); } catch { }

                // 标记任务为运行中
                task.IsRunning = true;

                // 立即更新UI
                task.OnPropertyChanged(nameof(task.StatusDisplay));
                lstTasks.Items.Refresh();

                // 执行所有命令
                bool allSuccess = true;

                for (int i = 0; i < task.Commands.Count; i++)
                {
                    var cmd = task.Commands[i];
                    LogMessage($"   [{i + 1}/{task.Commands.Count}] 执行命令: {cmd.Type}");
                    LogMessage($"     命令内容: {cmd.CommandText}");
                    // 也写到该任务的独立日志文件
                    try { AppendTaskLog(task, $"命令: {cmd.Type} -> {cmd.CommandText}"); } catch { }

                    try
                    {
                        // 添加超时设置
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(cmd.Timeout)))
                        {
                            // 构建执行时的命令文本（针对 robocopy 等将日志重定向到任务专用日志）
                            string execCommandText = GetExecutionCommandText(task, cmd);
                            var execCmd = new Command
                            {
                                Type = cmd.Type,
                                CommandText = execCommandText,
                                Timeout = cmd.Timeout,
                                Index = cmd.Index,
                                NetworkUsername = cmd.NetworkUsername,
                                NetworkPassword = cmd.NetworkPassword
                            };

                            // 异步执行命令
                            var executeTask = ExecuteCommandAsync(execCmd);

                            // 等待命令完成或超时
                            if (await Task.WhenAny(executeTask, Task.Delay(cmd.Timeout * 1000)) == executeTask)
                            {
                                string result = await executeTask;
                                if (!string.IsNullOrEmpty(result))
                                {
                                    string shortResult = result.Length > 100 ? result.Substring(0, 100) + "..." : result;
                                    LogMessage($"     输出: {shortResult.Replace("\n", " ").Replace("\r", "")}");
                                    try { AppendTaskLog(task, $"输出: {shortResult}"); } catch { }
                                }
                                LogMessage($"     ✅ 命令执行成功");
                                try { AppendTaskLog(task, "命令执行成功"); } catch { }
                            }
                            else
                            {
                                // 超时处理：命令执行内部会在超时后抛出 TimeoutException 或设置任务异常
                                LogMessage($"     ⏱️ 命令超时 ({cmd.Timeout}秒)");
                                try { AppendTaskLog(task, $"命令超时 ({cmd.Timeout}秒)"); } catch { }
                                allSuccess = false;
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        LogMessage($"     ⏱️ 命令超时 ({cmd.Timeout}秒)");
                        allSuccess = false;
                    }
                    catch (Exception ex)
                    {
                        LogMessage($"     ❌ 命令执行失败: {ex.Message}");
                        allSuccess = false;
                    }
                }

                // 更新任务状态
                task.LastRunTime = startTime;
                task.LastRunResult = allSuccess ? "成功" : "部分失败";
                task.RunCount++;

                TimeSpan duration = DateTime.Now - startTime;
                LogMessage($"🏁 任务 [{task.Name}] 执行完成，耗时 {duration.TotalSeconds:F1}秒，状态: {task.LastRunResult}");

                // 任务执行后重新计算下次执行时间
                if (task.Enabled)
                {
                    task.CalculateNextRunTime();
                    LogMessage($"📅 任务 [{task.Name}] 下次执行时间更新为: {task.NextRunTimeDisplay}");
                }

                // 保存当前任务
                SaveSingleTask(task);

                // 刷新任务显示
                task.OnPropertyChanged(nameof(task.NextRunTimeDisplay));
                lstTasks.Items.Refresh();

                // 更新任务计数
                UpdateTaskCount();
            }
            catch (Exception ex)
            {
                task.LastRunResult = $"失败 - {ex.Message}";
                LogMessage($"❌ 任务 [{task.Name}] 执行失败: {ex.Message}");

                // 即使失败也要保存状态
                try
                {
                    SaveSingleTask(task);
                }
                catch { }

                throw;
            }
            finally
            {
                // 确保任务运行状态被重置
                try
                {
                    if (task.IsRunning)
                    {
                        task.IsRunning = false;
                        LogMessage($"🔄 任务 [{task.Name}] 运行状态已重置");

                        // 更新UI
                        task.OnPropertyChanged(nameof(task.StatusDisplay));
                        lstTasks.Items.Refresh();
                    }
                }
                catch (Exception ex)
                {
                    LogMessage($"⚠️ 重置任务运行状态失败: {ex.Message}");
                }
            }
        }

        // 修改UpdateSchedulerUI方法，确保UI元素存在
        private void UpdateSchedulerUI()
        {
            // 确保在UI线程上执行
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => UpdateSchedulerUI());
                return;
            }

            try
            {
                // 确保UI元素不为null
                if (statusIndicatorLight == null || btnSchedulerToggle == null || txtSchedulerStatus == null)
                {
                    LogMessage("⚠️ 调度器UI元素未初始化");
                    return;
                }

                if (isSchedulerRunning)
                {
                    // 调度器运行中
                    statusIndicatorLight.Background = Brushes.LimeGreen;
                    btnSchedulerToggle.Content = "停止";
                    btnSchedulerToggle.ToolTip = "停止调度器";

                    // 设置按钮颜色
                    var style = btnSchedulerToggle.Style;
                    btnSchedulerToggle.Background = Brushes.OrangeRed;
                    btnSchedulerToggle.Foreground = Brushes.White;

                    txtSchedulerStatus.Text = "运行中";
                    txtSchedulerStatus.Foreground = Brushes.LimeGreen;

                    // 添加一个简单的动画效果
                    var glowEffect = new DropShadowEffect
                    {
                        Color = Colors.LimeGreen,
                        BlurRadius = 10,
                        ShadowDepth = 0
                    };
                    statusIndicatorLight.Effect = glowEffect;
                }
                else
                {
                    // 调度器已停止
                    statusIndicatorLight.Background = Brushes.Gray;
                    btnSchedulerToggle.Content = "启动";
                    btnSchedulerToggle.ToolTip = "启动调度器";

                    // 设置按钮颜色
                    btnSchedulerToggle.ClearValue(Button.BackgroundProperty);
                    btnSchedulerToggle.ClearValue(Button.ForegroundProperty);
                    btnSchedulerToggle.Background = Brushes.Transparent;
                    btnSchedulerToggle.Foreground = Brushes.Black;

                    txtSchedulerStatus.Text = "已停止";
                    txtSchedulerStatus.Foreground = Brushes.Gray;

                    // 移除动画效果
                    statusIndicatorLight.Effect = null;
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 更新调度器UI失败: {ex.Message}");
            }
        }

        private void StartStatusTimer()
        {
            statusTimer = new System.Timers.Timer(1000); // 每秒更新一次
            statusTimer.Elapsed += (s, e) => UpdateCurrentTime();
            statusTimer.Start();
        }

        private void UpdateCurrentTime()
        {
            Dispatcher.Invoke(() =>
            {
                statusCurrentTime.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            });
        }

        private void LogMessage(string message)
        {
            try
            {
                // 确保在UI线程上执行
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.Invoke(() => LogMessage(message));
                    return;
                }

                // 添加时间戳
                string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                string logEntry = $"[{timestamp}] {message}\n";

                // 添加到日志文本框
                // 只有在未查看单个任务日志时，才在主日志视图中追加全局日志
                if (string.IsNullOrEmpty(currentViewedTaskId))
                {
                    txtLog.AppendText(logEntry);
                    txtLog.ScrollToEnd();
                }

                // 写入日志文件
                try
                {
                    File.AppendAllText(logFile, logEntry);
                }
                catch (Exception ex)
                {
                    // 如果写入文件失败，只在UI显示
                    Debug.WriteLine($"无法写入日志文件: {ex.Message}");
                }

                // 更新状态栏状态
                txtStatus.Text = message.Length > 50 ? message.Substring(0, 50) + "..." : message;
            }
            catch (Exception ex)
            {
                // 如果UI操作失败，输出到调试窗口
                Debug.WriteLine($"记录日志失败: {ex.Message}");
                Debug.WriteLine($"原始消息: {message}");
            }
        }

        // ============== 按钮点击事件 ==============

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                LogMessage("🔄 正在刷新任务列表...");

                // 先保存当前所有更改
                SaveAllTasks();

                // 然后从文件重新加载
                LoadTasks();

                LogMessage($"✅ 任务列表已刷新，当前有 {taskList.Count} 个任务");

                // 刷新UI显示
                lstTasks.Items.Refresh();

                // 更新状态显示
                txtStatus.Text = $"已刷新，{taskList.Count}个任务";
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 刷新失败: {ex.Message}");
            }
        }

        private void BtnAddTask_Click(object sender, RoutedEventArgs e)
        {
            // 创建新任务
            var newTask = new BackupTask
            {
                Id = Guid.NewGuid().ToString(),
                Name = "新备份任务",
                Description = "请填写任务描述",
                Enabled = false,
                Schedule = new Schedule
                {
                    Type = ScheduleType.Daily,
                    Time = "02:00"
                },
                Commands = new ObservableCollection<Command>()
            };

            taskList.Add(newTask);

            // 立即保存到文件
            SaveSingleTask(newTask);


            // 验证任务确实是禁用状态
            if (newTask.Enabled)
            {
                LogMessage("⚠️ 警告：新任务创建时启用状态异常，已强制设为禁用");
                newTask.Enabled = false;
            }

            // 选中新任务
            lstTasks.SelectedItem = newTask;

            LogMessage("已创建新任务并保存到配置文件");

            // 保存新任务
            //SaveSingleTask(newTask);

            // 更新任务计数
            UpdateTaskCount();
        }

        private void BtnEditTask_Click(object sender, RoutedEventArgs e)
        {
            if (lstTasks.SelectedItem is BackupTask selectedTask)
            {
                // 在UI中显示任务详情（已经通过绑定显示）
                LogMessage($"正在编辑任务: {selectedTask.Name}");
            }
            else
            {
                MessageBox.Show("请先选择一个任务", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }


        private void SaveAllTasks()
        {
            try
            {
                // 确保目录存在
                string directory = Path.GetDirectoryName(configFile);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                // 序列化任务列表
                string json = JsonConvert.SerializeObject(taskList, Formatting.Indented);

                // 写入文件
                File.WriteAllText(configFile, json);

                LogMessage($"💾 已保存 {taskList.Count} 个任务到配置文件: {configFile}");

                // 同时创建备份
                string backupFile = configFile + ".backup";
                File.WriteAllText(backupFile, json);

                // 更新UI
                UpdateTaskCount();

                // 刷新列表显示
                lstTasks.Items.Refresh();
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 保存所有任务失败: {ex.Message}");
                MessageBox.Show($"保存所有任务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnDeleteTask_Click(object sender, RoutedEventArgs e)
        {
            if (lstTasks.SelectedItem is BackupTask selectedTask)
            {
                var result = MessageBox.Show($"确定要删除任务 '{selectedTask.Name}' 吗？",
                    "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    taskList.Remove(selectedTask);

                    // 立即保存到文件
                    SaveAllTasks();

                    LogMessage($"已删除任务: {selectedTask.Name}");

                    // 更新任务计数
                    UpdateTaskCount();
                }
            }
            else
            {
                MessageBox.Show("请先选择一个任务", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async void BtnRunNow_Click(object sender, RoutedEventArgs e)
        {
            if (lstTasks.SelectedItem is BackupTask selectedTask)
            {
                txtStatus.Text = $"正在执行: {selectedTask.Name}";

                try
                {
                    await ExecuteTaskAsync(selectedTask);
                    LogMessage($"任务执行完成: {selectedTask.Name}");

                    // 更新最后执行时间
                    selectedTask.LastRunTime = DateTime.Now;
                    SaveSingleTask(selectedTask); // 保存当前任务
                }
                catch (Exception ex)
                {
                    LogMessage($"执行失败: {ex.Message}");
                }

                txtStatus.Text = "就绪";
            }
            else
            {
                MessageBox.Show("请先选择一个任务", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async Task ExecuteTaskAsync(BackupTask task)
        {
            try
            {
                // 标记任务为运行中
                task.IsRunning = true;

                // 立即更新UI
                task.OnPropertyChanged(nameof(task.StatusDisplay));
                lstTasks.Items.Refresh();

                LogMessage($"▶️ 开始手动执行任务: {task.Name}");
                try { AppendTaskLog(task, $"手动执行: 开始"); } catch { }

                // 执行所有命令
                foreach (var cmd in task.Commands)
                {
                    LogMessage($"执行命令 [{cmd.Type}]: {cmd.CommandText}");
                    try
                    {
                        string result = await ExecuteCommandAsync(cmd);
                        LogMessage($"命令执行成功: {result}");
                        try { AppendTaskLog(task, $"命令输出: {(result?.Length > 200 ? result.Substring(0, 200) + "..." : result)}"); } catch { }
                    }
                    catch (TimeoutException)
                    {
                        LogMessage($"命令执行超时 ({cmd.Timeout}秒)");
                        try { AppendTaskLog(task, $"命令超时 ({cmd.Timeout}秒)"); } catch { }
                    }
                    catch (Exception ex)
                    {
                        LogMessage($"命令执行失败: {ex.Message}");
                        try { AppendTaskLog(task, $"命令执行失败: {ex.Message}"); } catch { }
                    }
                }

                // 更新最后执行时间
                task.LastRunTime = DateTime.Now;
                task.LastRunResult = "手动执行完成";

                // 保存当前任务
                SaveSingleTask(task);

                LogMessage($"✅ 手动执行任务完成: {task.Name}");
                try { AppendTaskLog(task, $"手动执行: 完成"); } catch { }
            }
            catch (Exception ex)
            {
                task.LastRunResult = $"手动执行失败 - {ex.Message}";
                LogMessage($"❌ 手动执行任务失败: {ex.Message}");

                // 即使失败也要保存状态
                try
                {
                    SaveSingleTask(task);
                }
                catch { }

                throw;
            }
            finally
            {
                // 确保任务运行状态被重置
                try
                {
                    if (task.IsRunning)
                    {
                        task.IsRunning = false;
                        LogMessage($"🔄 任务 [{task.Name}] 运行状态已重置");

                        // 更新UI
                        task.OnPropertyChanged(nameof(task.StatusDisplay));
                        lstTasks.Items.Refresh();
                    }
                }
                catch (Exception ex)
                {
                    LogMessage($"⚠️ 重置任务运行状态失败: {ex.Message}");
                }
            }
        }

        private Task<string> ExecuteCommandAsync(Command cmd)
        {
            var tcs = new TaskCompletionSource<string>();
            var process = new Process();

            try
            {
                process.StartInfo.FileName = "cmd.exe";
                // 如果命令包含特殊字符（如 & ^ >），确保安全包装
                string safeArgs = cmd.CommandText;
                // 简单去除可能的控制字符
                safeArgs = Regex.Replace(safeArgs, "[\r\n]+", " ");
                process.StartInfo.Arguments = $"/C {safeArgs}";
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.CreateNoWindow = true;
                process.EnableRaisingEvents = true;

                var output = new StringBuilder();
                var error = new StringBuilder();

                process.OutputDataReceived += (s, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) error.AppendLine(e.Data); };

                process.Exited += (s, e) =>
                {
                    try
                    {
                        string outStr = output.ToString();
                        string errStr = error.ToString();
                        string result = string.IsNullOrEmpty(errStr) ? outStr : $"输出: {outStr}\n错误: {errStr}";
                        tcs.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                    finally
                    {
                        try { process.Dispose(); } catch { }
                    }
                };

                if (!process.Start())
                {
                    process.Dispose();
                    throw new InvalidOperationException("无法启动命令进程");
                }

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                // 使用后台任务等待退出并处理超时
                Task.Run(() =>
                {
                    try
                    {
                        bool exited = process.WaitForExit(cmd.Timeout * 1000);
                        if (!exited)
                        {
                            try { process.Kill(); } catch { }
                            tcs.TrySetException(new TimeoutException($"命令执行超时 ({cmd.Timeout}秒)"));
                            try { process.Dispose(); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                        try { process.Dispose(); } catch { }
                    }
                });

                return tcs.Task;
            }
            catch
            {
                try { process.Dispose(); } catch { }
                throw;
            }
        }

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog saveDialog = new SaveFileDialog
            {
                FileName = "backup_tasks_export.json",
                Filter = "JSON文件 (*.json)|*.json|所有文件 (*.*)|*.*"
            };

            if (saveDialog.ShowDialog() == true)
            {
                try
                {
                    string json = JsonConvert.SerializeObject(taskList, Formatting.Indented);
                    File.WriteAllText(saveDialog.FileName, json);
                    LogMessage($"配置已导出到: {saveDialog.FileName}");
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        // 修改浏览按钮的点击事件方法名
        private void BtnBrowseNetwork_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 方法1: 使用NetworkBrowser（需要引用System.DirectoryServices）
                // 方法2: 使用简单的输入框（已实现）
                // 方法3: 使用Windows Shell API打开网络浏览对话框

                // 这里使用简单的输入框实现
                var inputDialog = new InputDialog("网络路径", "请输入网络共享路径 (如 \\\\服务器\\共享文件夹):", txtNetworkPath.Text);

                if (inputDialog.ShowDialog() == true)
                {
                    string networkPath = inputDialog.ResponseText;

                    // 验证网络路径格式
                    if (networkPath.StartsWith(@"\\"))
                    {
                        txtNetworkPath.Text = networkPath;
                        LogMessage($"已设置网络路径: {networkPath}");
                    }
                    else
                    {
                        MessageBox.Show("网络路径应该以 \\\\ 开头，例如 \\\\服务器\\共享文件夹",
                            "格式错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 设置网络路径失败: {ex.Message}");
                MessageBox.Show($"设置网络路径失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnBrowseLocal_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 选择本地文件夹
                var dialog = new System.Windows.Forms.FolderBrowserDialog();
                dialog.Description = "选择本地备份目录";

                // 设置初始目录（如果已经设置了本地路径）
                if (!string.IsNullOrEmpty(txtLocalPath.Text) && Directory.Exists(txtLocalPath.Text))
                {
                    dialog.SelectedPath = txtLocalPath.Text;
                }
                else
                {
                    dialog.RootFolder = Environment.SpecialFolder.MyComputer;
                }

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    txtLocalPath.Text = dialog.SelectedPath;
                    LogMessage($"已设置本地路径: {dialog.SelectedPath}");
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 选择本地路径失败: {ex.Message}");
                MessageBox.Show($"选择本地路径失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnAddCommand_Click(object sender, RoutedEventArgs e)
        {
            if (lstTasks.SelectedItem is BackupTask selectedTask)
            {
                string commandType = ((ComboBoxItem)cbCommandType.SelectedItem).Content.ToString();
                string networkPath = txtNetworkPath.Text;
                string localPath = txtLocalPath.Text;

                // 验证路径
                if (string.IsNullOrEmpty(networkPath))
                {
                    MessageBox.Show("请输入共享文件路径", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (string.IsNullOrEmpty(localPath))
                {
                    MessageBox.Show("请输入本地文件路径", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // 使用新的方法添加命令
                AddCommandToTask(commandType, networkPath, localPath, selectedTask);
            }
            else
            {
                MessageBox.Show("请先选择一个任务", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void AddCommandToTask(string commandType, string networkPath, string localPath, BackupTask selectedTask)
        {
            try
            {
                // 创建命令
                string commandText = GenerateCommandText(commandType, networkPath, localPath);

                var newCommand = new Command
                {
                    Type = commandType.Split(' ')[0],
                    CommandText = commandText,
                    Timeout = 600,
                    Index = selectedTask.Commands.Count + 1
                };

                // 添加命令到任务
                selectedTask.Commands.Add(newCommand);

                // 只保存命令部分，不影响调度信息
                SaveOnlyCommands(selectedTask);

                // 刷新UI显示
                dgCommands.ItemsSource = null;
                dgCommands.ItemsSource = selectedTask.Commands;

                LogMessage($"✅ 已添加命令: {commandType}");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 添加命令失败: {ex.Message}");
                MessageBox.Show($"添加命令失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string GenerateCommandText(string commandType, string networkPath, string localPath)
        {
            switch (commandType)
            {
                case "文件复制 (Robocopy)":
                    return $"robocopy \"{networkPath}\" \"{localPath}\" /J /R:0 /W:0 /NP /NDL /NJS /LOG+:backup.log";
                case "压缩备份 (7-Zip)":
                    string zipName = $"backup_{DateTime.Now:yyyyMMdd}.7z";
                    return $"\"C:\\Program Files\\7-Zip\\7z.exe\" a -t7z \"{localPath}\\{zipName}\" \"{networkPath}\\*\" -mx5";
                case "数据库备份":
                    return $"sqlcmd -S 数据库服务器 -U 用户名 -P 密码 -Q \"BACKUP DATABASE MyDB TO DISK='{localPath}\\MyDB.bak'\"";
                case "自定义命令":
                    return $"echo 请编辑此命令";
                default:
                    return $"echo 未知命令类型";
            }
        }

        private void SaveOnlyCommands(BackupTask taskToSave)
        {
            try
            {
                // 确保目录存在
                string directory = Path.GetDirectoryName(configFile);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // 1. 先加载现有的所有任务
                List<BackupTask> allTasks = new List<BackupTask>();
                if (File.Exists(configFile))
                {
                    string json = File.ReadAllText(configFile);
                    allTasks = JsonConvert.DeserializeObject<List<BackupTask>>(json) ?? new List<BackupTask>();
                }

                // 2. 查找并更新对应的任务
                bool found = false;
                for (int i = 0; i < allTasks.Count; i++)
                {
                    if (allTasks[i].Id == taskToSave.Id)
                    {
                        // 保存原有的调度时间，避免丢失
                        string originalTime = allTasks[i].Schedule?.Time;

                        // 更新整个任务
                        allTasks[i] = taskToSave;

                        // 如果新任务的调度时间为空，使用原有的调度时间
                        if (taskToSave.Schedule != null && string.IsNullOrEmpty(taskToSave.Schedule.Time) && !string.IsNullOrEmpty(originalTime))
                        {
                            allTasks[i].Schedule.Time = originalTime;
                        }

                        found = true;
                        break;
                    }
                }

                // 3. 如果没找到，添加到列表
                if (!found)
                {
                    allTasks.Add(taskToSave);
                }

                // 4. 保存更新后的任务列表
                string updatedJson = JsonConvert.SerializeObject(allTasks, Formatting.Indented);
                File.WriteAllText(configFile, updatedJson);

                // 5. 更新内存中的任务列表
                for (int i = 0; i < taskList.Count; i++)
                {
                    if (taskList[i].Id == taskToSave.Id)
                    {
                        taskList[i] = allTasks.FirstOrDefault(t => t.Id == taskToSave.Id) ?? taskToSave;
                        break;
                    }
                }

                LogMessage($"💾 已保存任务: {taskToSave.Name}");

                // 6. 更新UI显示
                taskToSave.OnPropertyChanged(nameof(taskToSave.Name));
                taskToSave.OnPropertyChanged(nameof(taskToSave.NextRunTimeDisplay));
                taskToSave.OnPropertyChanged(nameof(taskToSave.StatusDisplay));

                lstTasks.Items.Refresh();
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 保存命令失败: {ex.Message}");
                throw;
            }
        }

        private void ReSelectTask(string taskId)
        {
            try
            {
                // 使用更高优先级确保立即执行
                Dispatcher.Invoke(() =>
                {
                    try
                    {
                        bool found = false;

                        // 方法1：通过ID查找
                        foreach (BackupTask task in lstTasks.Items)
                        {
                            if (task.Id == taskId)
                            {
                                lstTasks.SelectedItem = task;
                                lstTasks.ScrollIntoView(task);
                                found = true;
                                break;
                            }
                        }

                        // 方法2：如果没找到，使用索引
                        if (!found && lstTasks.Items.Count > 0)
                        {
                            lstTasks.SelectedIndex = Math.Min(lstTasks.Items.Count - 1, Math.Max(0, lstTasks.SelectedIndex));
                        }

                        // 方法3：强制刷新焦点
                        if (lstTasks.SelectedItem != null)
                        {
                            // 延迟一点时间，确保UI完全更新
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                lstTasks.Focus();
                                var listViewItem = (ListViewItem)lstTasks.ItemContainerGenerator.ContainerFromItem(lstTasks.SelectedItem);
                                if (listViewItem != null)
                                {
                                    listViewItem.Focus();
                                }
                            }), System.Windows.Threading.DispatcherPriority.Background);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"重新选中任务失败: {ex.Message}");
                    }
                }, System.Windows.Threading.DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"重新选中任务异常: {ex.Message}");
            }
        }

        public class InputDialog : Window
        {
            public string ResponseText { get; set; }

            public InputDialog(string title, string prompt, string defaultValue = "")
            {
                this.Title = title;
                this.Width = 400;
                this.Height = 150;
                this.WindowStartupLocation = WindowStartupLocation.CenterScreen;

                var stackPanel = new StackPanel { Margin = new Thickness(10) };

                var textBlock = new TextBlock
                {
                    Text = prompt,
                    Margin = new Thickness(0, 0, 0, 10)
                };

                var textBox = new TextBox
                {
                    Text = defaultValue,
                    Margin = new Thickness(0, 0, 0, 10)
                };

                var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

                var okButton = new Button
                {
                    Content = "确定",
                    Width = 80,
                    Margin = new Thickness(0, 0, 10, 0),
                    IsDefault = true
                };

                var cancelButton = new Button
                {
                    Content = "取消",
                    Width = 80,
                    IsCancel = true
                };

                okButton.Click += (s, e) =>
                {
                    ResponseText = textBox.Text;
                    DialogResult = true;
                    Close();
                };

                cancelButton.Click += (s, e) =>
                {
                    DialogResult = false;
                    Close();
                };

                buttonPanel.Children.Add(okButton);
                buttonPanel.Children.Add(cancelButton);

                stackPanel.Children.Add(textBlock);
                stackPanel.Children.Add(textBox);
                stackPanel.Children.Add(buttonPanel);

                this.Content = stackPanel;
            }
        }
        private void BtnTestCommand_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show("测试命令功能需要先保存任务，然后使用'立即执行'按钮进行测试。",
                "测试说明", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnSaveTask_Click(object sender, RoutedEventArgs e)
        {
            if (lstTasks.SelectedItem is BackupTask selectedTask)
            {
                try
                {
                    // 第一步：确保从UI获取最新的任务名称和描述
                    string newName = txtTaskName.Text.Trim();
                    string newDescription = txtTaskDesc.Text.Trim();

                    // 验证名称不能为空
                    if (string.IsNullOrEmpty(newName))
                    {
                        MessageBox.Show("任务名称不能为空", "警告", MessageBoxButton.OK, MessageBoxImage.Warning);
                        txtTaskName.Focus();
                        return;
                    }

                    // 直接设置任务属性
                    selectedTask.Name = newName;
                    selectedTask.Description = newDescription;

                    // 强制触发相关属性的更新
                    selectedTask.OnPropertyChanged(nameof(selectedTask.Name));
                    selectedTask.OnPropertyChanged(nameof(selectedTask.Description));

                    // 第二步：备份当前选择状态
                    var selectedTaskId = selectedTask.Id;

                    // 1. 更新调度时间
                    if (selectedTask.Schedule == null)
                    {
                        selectedTask.Schedule = new Schedule();
                    }

                    // 获取UI中选择的小时和分钟（统一在这里获取）
                    string hour = ((ComboBoxItem)cbHour.SelectedItem)?.Content?.ToString() ?? "00";
                    string minute = ((ComboBoxItem)cbMinute.SelectedItem)?.Content?.ToString() ?? "00";

                    // 构建时间字符串，格式为 HH:mm
                    string newTime = $"{hour.PadLeft(2, '0')}:{minute.PadLeft(2, '0')}";

                    // 定义时间字符串变量（只在这里声明一次）
                    string scheduleTime = "";

                    // 2. 更新调度类型
                    if (cbScheduleType.SelectedItem is ComboBoxItem scheduleTypeItem)
                    {
                        string scheduleTypeText = scheduleTypeItem.Content.ToString();

                        // 使用传统的 switch 语句代替 switch 表达式
                        switch (scheduleTypeText)
                        {
                            case "每天执行":
                                selectedTask.Schedule.Type = ScheduleType.Daily;
                                selectedTask.Schedule.Time = newTime;
                                selectedTask.Schedule.OnceDateTime = null; // 清除一次性日期
                                break;
                            case "每周执行":
                                selectedTask.Schedule.Type = ScheduleType.Weekly;
                                selectedTask.Schedule.Time = newTime;
                                selectedTask.Schedule.OnceDateTime = null; // 清除一次性日期
                                break;
                            case "每月执行":
                                selectedTask.Schedule.Type = ScheduleType.Monthly;
                                selectedTask.Schedule.Time = newTime;
                                selectedTask.Schedule.OnceDateTime = null; // 清除一次性日期
                                break;
                            case "间隔执行":
                                selectedTask.Schedule.Type = ScheduleType.Interval;
                                selectedTask.Schedule.Time = newTime;
                                selectedTask.Schedule.OnceDateTime = null; // 清除一次性日期
                                break;
                            case "执行一次":  // 新增
                                selectedTask.Schedule.Type = ScheduleType.Once;

                                // 一次性任务：获取日期和时间组合
                                DateTime onceDateTime;

                                if (datePickerOnce.SelectedDate.HasValue)
                                {
                                    DateTime selectedDate = datePickerOnce.SelectedDate.Value;

                                    // 构建完整的日期时间
                                    onceDateTime = new DateTime(
                                        selectedDate.Year,
                                        selectedDate.Month,
                                        selectedDate.Day,
                                        int.Parse(hour),
                                        int.Parse(minute),
                                        0
                                    );
                                }
                                else
                                {
                                    // 如果没有选择日期，默认为明天
                                    DateTime tomorrow = DateTime.Today.AddDays(1);
                                    onceDateTime = new DateTime(
                                        tomorrow.Year,
                                        tomorrow.Month,
                                        tomorrow.Day,
                                        int.Parse(hour),
                                        int.Parse(minute),
                                        0
                                    );
                                }

                                // 验证日期时间不能是过去
                                if (onceDateTime <= DateTime.Now)
                                {
                                    MessageBox.Show("执行时间不能是过去的时间，请选择未来的时间。",
                                                  "时间错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                                    return;
                                }

                                selectedTask.Schedule.OnceDateTime = onceDateTime;
                                scheduleTime = onceDateTime.ToString("HH:mm");
                                selectedTask.Schedule.Time = scheduleTime;
                                break;

                            default:
                                selectedTask.Schedule.Type = ScheduleType.Daily;
                                scheduleTime = $"{hour.PadLeft(2, '0')}:{minute.PadLeft(2, '0')}";
                                selectedTask.Schedule.Time = scheduleTime;
                                selectedTask.Schedule.OnceDateTime = null;
                                break;
                        }
                    }


                    // 3. 更新每周执行的天数（如果调度类型是每周执行）
                    if (selectedTask.Schedule.Type == ScheduleType.Weekly)
                    {
                        List<int> daysOfWeek = new List<int>();

                        if (chkMonday?.IsChecked == true) daysOfWeek.Add(1); // 周一
                        if (chkTuesday?.IsChecked == true) daysOfWeek.Add(2); // 周二
                        if (chkWednesday?.IsChecked == true) daysOfWeek.Add(3); // 周三
                        if (chkThursday?.IsChecked == true) daysOfWeek.Add(4); // 周四
                        if (chkFriday?.IsChecked == true) daysOfWeek.Add(5); // 周五
                        if (chkSaturday?.IsChecked == true) daysOfWeek.Add(6); // 周六
                        if (chkSunday?.IsChecked == true) daysOfWeek.Add(0); // 周日，0表示周日

                        selectedTask.Schedule.DaysOfWeek = daysOfWeek;
                    }
                    else if (selectedTask.Schedule.Type != ScheduleType.Once)
                    {
                        // 对于非一次性任务，清空一次性日期
                        selectedTask.Schedule.OnceDateTime = null;
                    }

                    // 4. 重新计算下次执行时间
                    selectedTask.CalculateNextRunTime();

                    // 5. 只保存当前任务
                    SaveSingleTask(selectedTask);

                    // 6. 刷新ListView显示
                    RefreshTaskListView();

                    // 7. 重新选择原来的任务
                    ReSelectTask(selectedTaskId);

                    // 8. 更新任务计数
                    UpdateTaskCount();

                    // 9. 如果调度器正在运行，重新调度任务
                    if (isSchedulerRunning && selectedTask.Enabled)
                    {
                        ScheduleTask(selectedTask);
                    }

                    MessageBox.Show("任务已保存！", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    LogMessage($"✅ 任务已保存: {selectedTask.Name} (下次执行: {selectedTask.NextRunTimeDisplay})");
                }
                catch (Exception ex)
                {
                    LogMessage($"❌ 保存任务失败: {ex.Message}");
                    MessageBox.Show($"保存任务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            else
            {
                MessageBox.Show("请先选择一个任务", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        // 保存单个任务的方法
        private void SaveSingleTask(BackupTask taskToSave)
        {
            try
            {
                // 确保目录存在
                string directory = Path.GetDirectoryName(configFile);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // 1. 先加载现有的所有任务
                List<BackupTask> allTasks = new List<BackupTask>();
                if (File.Exists(configFile))
                {
                    string json = File.ReadAllText(configFile);
                    allTasks = JsonConvert.DeserializeObject<List<BackupTask>>(json) ?? new List<BackupTask>();
                }

                // 2. 查找并更新对应的任务
                bool found = false;
                for (int i = 0; i < allTasks.Count; i++)
                {
                    if (allTasks[i].Id == taskToSave.Id)
                    {
                        // 保存原有的调度时间，避免丢失
                        string originalTime = allTasks[i].Schedule?.Time;

                        // 更新整个任务
                        allTasks[i] = taskToSave;

                        // 如果新任务的调度时间为空，使用原有的调度时间
                        if (taskToSave.Schedule != null && string.IsNullOrEmpty(taskToSave.Schedule.Time) && !string.IsNullOrEmpty(originalTime))
                        {
                            allTasks[i].Schedule.Time = originalTime;
                        }

                        found = true;
                        break;
                    }
                }

                // 3. 如果没找到，添加到列表
                if (!found)
                {
                    allTasks.Add(taskToSave);
                }

                // 4. 保存更新后的任务列表
                string updatedJson = JsonConvert.SerializeObject(allTasks, Formatting.Indented);
                File.WriteAllText(configFile, updatedJson);

                // 5. 更新内存中的任务列表
                for (int i = 0; i < taskList.Count; i++)
                {
                    if (taskList[i].Id == taskToSave.Id)
                    {
                        taskList[i] = allTasks.FirstOrDefault(t => t.Id == taskToSave.Id) ?? taskToSave;
                        break;
                    }
                }

                LogMessage($"💾 已保存任务: {taskToSave.Name}");

                // 6. 更新UI显示
                taskToSave.OnPropertyChanged(nameof(taskToSave.Name));
                taskToSave.OnPropertyChanged(nameof(taskToSave.NextRunTimeDisplay));
                taskToSave.OnPropertyChanged(nameof(taskToSave.StatusDisplay));

                lstTasks.Items.Refresh();
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 保存单个任务失败: {ex.Message}");
                throw;
            }
        }

        // 兼容性补充：在某些修改中这些辅助方法可能被移动或删除，补充最小实现以消除编译错误
        private void CheckConfigFileStatus()
        {
            try
            {
                if (File.Exists(configFile))
                {
                    FileInfo fi = new FileInfo(configFile);
                    LogMessage($"📄 配置文件: {configFile} 大小 {fi.Length} 字节 修改时间 {fi.LastWriteTime}");
                }
                else
                {
                    LogMessage($"📄 配置文件不存在: {configFile}");
                }
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 检查配置文件状态失败: {ex.Message}");
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            try
            {
                // 默认行为：执行清理并允许关闭
                CleanupBeforeExit();
            }
            catch (Exception ex)
            {
                LogMessage($"❌ 关闭窗口时发生错误: {ex.Message}");
            }
        }

        private void RefreshTaskListView()
        {
            try
            {
                // 刷新ListView及其项的显示
                Dispatcher.Invoke(() =>
                {
                    lstTasks.Items.Refresh();
                    foreach (var item in lstTasks.Items)
                    {
                        if (item is BackupTask t)
                        {
                            t.OnPropertyChanged(nameof(t.Name));
                            t.OnPropertyChanged(nameof(t.NextRunTimeDisplay));
                            t.OnPropertyChanged(nameof(t.StatusDisplay));
                        }
                    }

                    var view = CollectionViewSource.GetDefaultView(lstTasks.ItemsSource);
                    view?.Refresh();
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"刷新任务列表失败: {ex.Message}");
            }
        }
    }

    // ============== 数据模型类 ==============

    // 在BackupTask类中添加以下属性
    public class BackupTask : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public void OnPropertyChanged(string propertyName)
        {
            try
            {
                // 确保在UI线程上调用
                if (Application.Current?.Dispatcher != null &&
                    !Application.Current.Dispatcher.CheckAccess())
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
                    });
                }
                else
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"触发属性更改事件失败: {ex.Message}");
            }
        }

        private string _id;
        private string _name;
        private string _description;
        private bool _enabled;
        private Schedule _schedule;
        private ObservableCollection<Command> _commands;
        private DateTime? _lastRunTime;
        private DateTime? _nextRunTime;
        private bool _isRunning;
        private string _lastRunResult;
        private int _runCount;

        public string Id
        {
            get => _id;
            set { _id = value; OnPropertyChanged(nameof(Id)); }
        }

        public string Name
        {
            get => _name;
            set
            {
                if (_name != value)
                {
                    _name = value;
                    OnPropertyChanged(nameof(Name));
                    // 同时触发相关属性的更新
                    OnPropertyChanged(nameof(NextRunTimeDisplay));
                    OnPropertyChanged(nameof(StatusDisplay));
                }
            }
        }

        public string Description
        {
            get => _description;
            set { _description = value; OnPropertyChanged(nameof(Description)); }
        }

        public bool Enabled
        {
            get => _enabled;
            set { _enabled = value; OnPropertyChanged(nameof(Enabled)); OnPropertyChanged(nameof(StatusDisplay)); }
        }

        public Schedule Schedule
        {
            get => _schedule;
            set { _schedule = value; OnPropertyChanged(nameof(Schedule)); }
        }

        public ObservableCollection<Command> Commands
        {
            get => _commands;
            set { _commands = value; OnPropertyChanged(nameof(Commands)); }
        }

        public DateTime? LastRunTime
        {
            get => _lastRunTime;
            set { _lastRunTime = value; OnPropertyChanged(nameof(LastRunTime)); }
        }

        public DateTime? NextRunTime
        {
            get => _nextRunTime;
            set { _nextRunTime = value; OnPropertyChanged(nameof(NextRunTime)); OnPropertyChanged(nameof(NextRunTimeDisplay)); }
        }

        // 添加显示属性，处理null值
        public string NextRunTimeDisplay
        {
            get
            {
                if (!Enabled)
                {
                    return "已禁用"; // 禁用任务显示"已禁用"
                }
                else if (NextRunTime == null)
                {
                    return "未设置"; // 启用但未设置时间的任务
                }
                else
                {
                    return NextRunTime?.ToString("yyyy-MM-dd HH:mm") ?? "未设置";
                }
            }
        }

        public string StatusDisplay
        {
            get => Enabled ? "启用" : "禁用";
        }

        public bool IsRunning
        {
            get => _isRunning;
            set { _isRunning = value; OnPropertyChanged(nameof(IsRunning)); }
        }

        public string LastRunResult
        {
            get => _lastRunResult;
            set { _lastRunResult = value; OnPropertyChanged(nameof(LastRunResult)); }
        }

        public int RunCount
        {
            get => _runCount;
            set { _runCount = value; OnPropertyChanged(nameof(RunCount)); }
        }

        // 添加CalculateNextRunTime方法（从原代码中复制）
        public void CalculateNextRunTime()
        {
            try
            {
                // 如果任务被禁用，不计算下次执行时间
                if (!Enabled || Schedule == null)
                {
                    // 注意：这里我们不清空NextRunTime，这样重新启用时可以恢复
                    return;
                }

                DateTime now = DateTime.Now;
                DateTime nextRun = now;

                switch (Schedule.Type)
                {
                    case ScheduleType.Once:
                        // 一次性任务
                        if (Schedule.OnceDateTime.HasValue)
                        {
                            DateTime onceTime = Schedule.OnceDateTime.Value;

                            // 如果一次性执行时间已过，且任务已执行过，则不再执行
                            if (onceTime <= now && LastRunTime.HasValue)
                            {
                                NextRunTime = null;
                                return;
                            }

                            // 如果时间已过但未执行，立即执行
                            if (onceTime <= now)
                            {
                                nextRun = now;
                            }
                            else
                            {
                                nextRun = onceTime;
                            }
                        }
                        break;

                    case ScheduleType.Daily:
                        // 每天的固定时间
                        if (DateTime.TryParse(Schedule.Time, out DateTime scheduledTime))
                        {
                            nextRun = now.Date.Add(scheduledTime.TimeOfDay);

                            // 如果今天的时间已过，安排到明天
                            if (nextRun <= now)
                            {
                                nextRun = nextRun.AddDays(1);
                            }
                        }
                        break;

                    case ScheduleType.Weekly:
                        // 每周的特定几天
                        if (DateTime.TryParse(Schedule.Time, out scheduledTime))
                        {
                            // 默认每天（如果未指定星期几）
                            var daysOfWeek = Schedule.DaysOfWeek ?? new List<int> { 1, 2, 3, 4, 5, 6, 0 };

                            // 获取今天星期几 (0=周日, 1=周一, ... 6=周六)
                            int today = (int)now.DayOfWeek;

                            // 查找下一个符合条件的星期几
                            for (int i = 1; i <= 7; i++)
                            {
                                int checkDay = (today + i) % 7;
                                if (daysOfWeek.Contains(checkDay))
                                {
                                    nextRun = now.Date.AddDays(i).Add(scheduledTime.TimeOfDay);
                                    break;
                                }
                            }
                        }
                        break;

                    case ScheduleType.Monthly:
                        // 每月的特定日期
                        if (DateTime.TryParse(Schedule.Time, out scheduledTime))
                        {
                            int dayOfMonth = Schedule.DayOfMonth;
                            if (dayOfMonth < 1) dayOfMonth = 1;

                            // 构建这个月的执行时间
                            DateTime thisMonth = new DateTime(now.Year, now.Month,
                                Math.Min(dayOfMonth, DateTime.DaysInMonth(now.Year, now.Month)));
                            thisMonth = thisMonth.Add(scheduledTime.TimeOfDay);

                            // 如果这个月的时间已过，安排到下个月
                            nextRun = thisMonth;
                            if (nextRun <= now)
                            {
                                DateTime nextMonth = now.AddMonths(1);
                                nextRun = new DateTime(nextMonth.Year, nextMonth.Month,
                                    Math.Min(dayOfMonth, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month)))
                                    .Add(scheduledTime.TimeOfDay);
                            }
                        }
                        break;

                    case ScheduleType.Interval:
                        // 间隔执行（分钟）
                        if (Schedule.IntervalMinutes > 0)
                        {
                            // 如果从未执行过，从现在开始
                            if (!LastRunTime.HasValue)
                            {
                                nextRun = now.AddMinutes(Schedule.IntervalMinutes);
                            }
                            else
                            {
                                // 基于上次执行时间计算下次执行时间
                                nextRun = LastRunTime.Value.AddMinutes(Schedule.IntervalMinutes);

                                // 如果下次执行时间已过，重新计算
                                while (nextRun <= now)
                                {
                                    nextRun = nextRun.AddMinutes(Schedule.IntervalMinutes);
                                }
                            }
                        }
                        break;
                }

                NextRunTime = nextRun;
            }
            catch (Exception)
            {
                //LogMessage($"❌ 计算下次执行时间失败: {ex.Message}");
                NextRunTime = null;
            }
        }

        // 判断任务是否应该执行
        // 在 BackupTask 类中简化 ShouldExecuteNow 方法
        public bool ShouldExecuteNow()
        {
            try
            {
                // 首先检查任务是否启用，禁用任务直接返回false
                if (!Enabled || IsRunning || Commands.Count == 0)
                    return false;

                // 如果任务已启用但没有下次执行时间，也不执行
                if (NextRunTime == null)
                    return false;

                DateTime now = DateTime.Now;
                DateTime scheduledTime = NextRunTime.Value;

                // 对于一次性任务，如果已执行过，则不再执行
                if (Schedule != null && Schedule.Type == ScheduleType.Once && LastRunTime.HasValue)
                {
                    return false;
                }

                // 允许10秒的误差范围（考虑到定时器每10秒检查一次）
                TimeSpan timeDifference = now - scheduledTime;

                // 如果当前时间大于等于计划时间，且在过去10秒内，则执行
                if (timeDifference >= TimeSpan.Zero && timeDifference.TotalSeconds <= 10)
                {
                    return true;
                }

                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public class Schedule
    {
        public ScheduleType Type { get; set; } = ScheduleType.Daily;
        public string Time { get; set; } = "02:00";
        public List<int> DaysOfWeek { get; set; } = new List<int> { 1, 2, 3, 4, 5, 6, 0 }; // 0=周日
        public int DayOfMonth { get; set; } = 1; // 每月1号
        public int IntervalMinutes { get; set; } = 60;

        // 新增：一次性执行的具体日期时间
        public DateTime? OnceDateTime { get; set; }

        // 为了兼容旧数据
        public Schedule()
        {
            DaysOfWeek = new List<int> { 1, 2, 3, 4, 5, 6, 0 };
        }
    }

    public enum ScheduleType
    {
        Daily,
        Weekly,
        Monthly,
        Interval,
        Once  // 新增：执行一次
    }

    public class Command
    {
        public string Type { get; set; }
        public string CommandText { get; set; }
        public int Timeout { get; set; }
        public int Index { get; set; }

        // 添加网络凭据相关属性（可选）
        public string NetworkUsername { get; set; }
        public string NetworkPassword { get; set; } // 注意：密码应该加密存储

        public Command()
        {
            Type = "CMD";
            CommandText = "";
            Timeout = 300;
            Index = 0;
        }
    }
}

// 辅助方法放在 MainWindow 类外部不合适，这里添加为 MainWindow 的私有方法