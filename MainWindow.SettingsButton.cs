using System;
using System.Windows;

namespace BackupMaster
{
    public partial class MainWindow
    {
        private void btnOpenSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var win = new SettingsWindow
                {
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };
                win.ShowDialog();
            }
            catch (Exception ex)
            {
                // 使用 MainWindow 的日志方法（存在于 MainWindow 类）记录错误
                try { LogMessage($"❌ 打开设置窗口失败: {ex.Message}"); } catch { }
                MessageBox.Show($"打开设置失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}