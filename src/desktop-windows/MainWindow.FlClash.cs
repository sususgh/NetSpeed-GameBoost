using System.Diagnostics;
using System.Windows;

namespace NetSpeed.GameBoost.Desktop;

public partial class MainWindow
{
    private static readonly string FlClashExecutablePath =
        Path.Combine(AppContext.BaseDirectory, "FlClash", "FlClash.exe");

    private bool IsFlClashRunning()
    {
        try
        {
            return Process.GetProcessesByName("FlClash")
                .Any(process => process.Id != Environment.ProcessId);
        }
        catch
        {
            return false;
        }
    }

    private void FlClashNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(FlClashExecutablePath))
        {
            MessageBox.Show(this,
                "没有找到 FlClash 桌面运行文件。请重新安装包含 FlClash 模块的 NetSpeed GameBoost 安装包。",
                "FlClash 组件缺失", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_mihomo.IsRunning)
        {
            MessageBox.Show(this,
                "当前 NetSpeed GameBoost 的 Mihomo Alpha 内核正在运行。为避免端口冲突，请先停止 Clash Alpha，再启动 FlClash。",
                "Mihomo 内核冲突保护", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (IsFlClashRunning())
        {
            MessageBox.Show(this,
                "FlClash 已经在运行。请从任务栏托盘打开现有窗口，不要重复启动。",
                "FlClash 已运行", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = FlClashExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(FlClashExecutablePath)!,
                UseShellExecute = true
            };
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Windows 未能创建 FlClash 进程。");

            MessageBox.Show(this,
                "FlClash 桌面客户端已启动。它拥有独立窗口、配置、代理组、节点测速、系统代理和 TUN 管理。\\n\\n注意：FlClash 使用 Mihomo 内核；请勿同时运行本软件的 Clash Alpha 内核。",
                "FlClash 已启动", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "启动 FlClash 失败：\\n" + ex.Message,
                "FlClash 启动错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
