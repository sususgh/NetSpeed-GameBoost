using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetSpeed.GameBoost.Desktop.Networking;

namespace NetSpeed.GameBoost.Desktop;

public partial class MainWindow
{
    private readonly SingBoxManager _singBox = new();
    private bool _singBoxCleanupAttached;

    private async void SingBoxNavButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowSingBoxManagerAsync();
    }

    private async Task ShowSingBoxManagerAsync()
    {
        if (!_singBoxCleanupAttached)
        {
            _singBoxCleanupAttached = true;
            Closed += async (_, _) =>
            {
                try
                {
                    if (_singBox.IsRunning) await _singBox.StopAsync();
                }
                catch { /* Do not hide application shutdown behind a secondary core cleanup error. */ }
                _singBox.Dispose();
            };
        }

        var dialog = new Window
        {
            Title = "sing-box · Windows 独立网络内核",
            Width = 760,
            Height = 510,
            MinWidth = 680,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(11, 19, 34)),
            Foreground = Brushes.White
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = "SagerNet sing-box 官方核心 · Windows x64 · 独立于 Mihomo / OpenRung / 游戏加速",
            Foreground = Brushes.LightSteelBlue,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        root.Children.Add(new TextBlock { Text = "sing-box HTTPS JSON 订阅地址", Foreground = Brushes.LightGray });
        var urlInput = new TextBox
        {
            Height = 34,
            Margin = new Thickness(0, 6, 0, 10),
            Padding = new Thickness(8, 5, 8, 5),
            Background = new SolidColorBrush(Color.FromRgb(20, 40, 58)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(49, 81, 107))
        };
        root.Children.Add(urlInput);

        var profiles = new ComboBox
        {
            Height = 36,
            DisplayMemberPath = nameof(SingBoxProfile.Name),
            Background = new SolidColorBrush(Color.FromRgb(20, 40, 58)),
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(profiles);

        var status = new TextBlock
        {
            Text = "支持本地 JSON 配置和 HTTPS JSON 订阅；导入后会调用 sing-box 核心执行 check。",
            Foreground = Brushes.LightSteelBlue,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 58
        };
        root.Children.Add(status);

        var buttons = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var importFile = new Button { Content = "导入本地 JSON", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8) };
        var importUrl = new Button { Content = "导入 HTTPS 订阅", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8) };
        var refresh = new Button { Content = "刷新列表", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8) };
        var validate = new Button { Content = "检查配置", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8) };
        var connect = new Button { Content = "启动 sing-box", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8) };
        var stop = new Button { Content = "停止内核", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8) };
        buttons.Children.Add(importFile);
        buttons.Children.Add(importUrl);
        buttons.Children.Add(refresh);
        buttons.Children.Add(validate);
        buttons.Children.Add(connect);
        buttons.Children.Add(stop);
        root.Children.Add(buttons);

        root.Children.Add(new TextBlock
        {
            Text = "注意：sing-box 使用 JSON 配置，Clash/Mihomo YAML 不能直接导入。启用 TUN 时 Windows 会弹出 UAC 管理员授权；未授权就不会接管系统流量。此模块目前不自动修改系统代理、DNS 或 ICS。",
            Foreground = Brushes.Khaki,
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0)
        });

        dialog.Content = root;

        void RefreshProfiles()
        {
            var selected = profiles.SelectedItem as SingBoxProfile;
            var items = _singBox.GetProfiles();
            profiles.ItemsSource = items;
            profiles.SelectedItem = items.FirstOrDefault(p => p.FilePath == selected?.FilePath) ?? items.FirstOrDefault();
            status.Text = _singBox.IsRunning
                ? "sing-box 核心正在运行。"
                : $"本机已有 {items.Count} 个 sing-box JSON 配置。";
        }

        importFile.Click += async (_, _) =>
        {
            var picker = new OpenFileDialog
            {
                Title = "选择 sing-box JSON 配置",
                Filter = "JSON 配置 (*.json)|*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (picker.ShowDialog(dialog) != true) return;
            importFile.IsEnabled = false;
            try
            {
                status.Text = "正在导入并检查 JSON 结构…";
                var profile = await _singBox.ImportFileAsync(picker.FileName);
                await _singBox.ValidateProfileAsync(profile);
                RefreshProfiles();
                profiles.SelectedItem = _singBox.GetProfiles().FirstOrDefault(p => p.FilePath == profile.FilePath);
                status.Text = "本地配置导入成功，sing-box 核心检查通过。";
            }
            catch (Exception ex) { status.Text = "导入失败：" + ex.Message; }
            finally { importFile.IsEnabled = true; }
        };

        importUrl.Click += async (_, _) =>
        {
            importUrl.IsEnabled = false;
            try
            {
                status.Text = "正在通过 HTTPS 下载 sing-box JSON 订阅…";
                var profile = await _singBox.ImportSubscriptionAsync(urlInput.Text);
                await _singBox.ValidateProfileAsync(profile);
                RefreshProfiles();
                profiles.SelectedItem = _singBox.GetProfiles().FirstOrDefault(p => p.FilePath == profile.FilePath);
                status.Text = "HTTPS 订阅导入成功，sing-box 核心检查通过。";
            }
            catch (Exception ex) { status.Text = "订阅导入失败：" + ex.Message; }
            finally { importUrl.IsEnabled = true; }
        };

        refresh.Click += (_, _) => RefreshProfiles();
        validate.Click += async (_, _) =>
        {
            if (profiles.SelectedItem is not SingBoxProfile selected)
            {
                status.Text = "请先导入并选择一个 sing-box JSON 配置。";
                return;
            }
            validate.IsEnabled = false;
            try
            {
                status.Text = "正在调用 sing-box check…";
                await _singBox.ValidateProfileAsync(selected);
                status.Text = "配置检查通过。";
            }
            catch (Exception ex) { status.Text = "配置检查失败：" + ex.Message; }
            finally { validate.IsEnabled = true; }
        };

        connect.Click += async (_, _) =>
        {
            if (profiles.SelectedItem is not SingBoxProfile selected)
            {
                status.Text = "请先导入并选择一个 sing-box JSON 配置。";
                return;
            }
            connect.IsEnabled = false;
            try
            {
                status.Text = "正在校验并启动 sing-box…如配置启用了 TUN，系统会请求管理员授权。";
                await _singBox.StartAsync(selected);
                status.Text = "sing-box 核心进程已启动。是否能访问外网取决于配置中的真实节点和凭据。";
            }
            catch (Exception ex) { status.Text = "启动失败：" + ex.Message; }
            finally { connect.IsEnabled = true; }
        };

        stop.Click += async (_, _) =>
        {
            stop.IsEnabled = false;
            try
            {
                await _singBox.StopAsync();
                status.Text = "sing-box 已停止。";
            }
            catch (Exception ex) { status.Text = "停止失败：" + ex.Message; }
            finally { stop.IsEnabled = true; }
        };

        RefreshProfiles();
        dialog.ShowDialog();
    }
}
