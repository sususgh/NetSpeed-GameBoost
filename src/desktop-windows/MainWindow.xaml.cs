using System.Collections.ObjectModel;
using System.IO;
using Path = System.IO.Path;
using System.Diagnostics;
using NetSpeed.GameBoost.Desktop.Profiles;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Text;
using Microsoft.Win32;
using NetSpeed.GameBoost.Desktop.Diagnostics;
using NetSpeed.GameBoost.Desktop.Networking;

namespace NetSpeed.GameBoost.Desktop;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private long _lastReceived;
    private long _lastSent;
    private DateTime _lastSampleUtc;
    private bool _hasSample;
    private CancellationTokenSource? _diagnosticsCts;
    private readonly GameProfileService _profileService = new();
    private readonly ObservableCollection<GameProfile> _profiles = [];
    private readonly DispatcherTimer _profileTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _profilesReady;
    private CancellationTokenSource? _routeAnalysisCts;
    private readonly RouteHistoryService _routeHistoryService = new();
    private readonly ConnectionChangeTracker _connectionChangeTracker = new();
    private readonly DispatcherTimer _connectionMonitorTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _connectionPollRunning;
    private bool _connectionMonitoring;
    private string? _monitoredProcessName;
    private string? _monitoredGameName;
    private readonly NetworkHealthMonitor _networkHealthMonitor = new();
    private readonly DispatcherTimer _networkHealthTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private CancellationTokenSource? _networkHealthCts;
    private bool _networkHealthPollRunning;
    private bool _allowCloseAfterVpnStop;
    private IReadOnlyList<DnsServerResult> _lastDnsResolverResults = Array.Empty<DnsServerResult>();
    private readonly PhoneHotspotRelayManager _phoneHotspotRelayManager = new();
    private PhoneRelayMode _selectedPhoneRelayMode = PhoneRelayMode.AllPhoneTraffic;
    private readonly LanNodeHost _lanNodeHost = new();
    private readonly OpenRungClientManager _openRung = new();
    private readonly MihomoAlphaManager _mihomo = new();
    private readonly Queue<(double Down, double Up)> _trafficHistory = new();
    private const int TrafficHistoryCapacity = 60;
    private long _totalReceivedBytes;
    private long _totalSentBytes;
    private readonly DispatcherTimer _openRungVisualTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private double _openRungVisualPhase;
    private int _openRungRelayCount;

    public MainWindow()
    {
        InitializeComponent();
        _openRung.LogReceived += line => Dispatcher.InvokeAsync(() =>
        {
            if (line.StartsWith("status:", StringComparison.OrdinalIgnoreCase))
                VpnStatusText.Text = line;
        });
        Closing += async (_, args) =>
        {
            if (_allowCloseAfterVpnStop || (!_openRung.IsRunning && !_mihomo.IsRunning)) return;
            args.Cancel = true;
            try
            {
                VpnStatusText.Text = "正在安全关闭网络隧道…";
                if (_openRung.IsRunning) await _openRung.StopAsync();
                if (_mihomo.IsRunning) await _mihomo.StopAsync();
                _allowCloseAfterVpnStop = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "网络内核尚未确认完成清理，窗口暂不关闭，以免遗留进程或系统路由。\\n" + ex.Message,
                    "网络组件清理未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        _timer.Tick += (_, _) => UpdateNetworkStats();
        _openRungVisualTimer.Tick += (_, _) =>
        {
            _openRungVisualPhase = (_openRungVisualPhase + 0.045) % 1.0;
            DrawOpenRungGlobe();
        };
        _connectionMonitorTimer.Tick += async (_, _) => await PollGameConnectionsAsync();
        _networkHealthTimer.Tick += async (_, _) => await PollNetworkHealthAsync();
        Loaded += async (_, _) =>
        {
            UpdateNetworkStats();
            RefreshLanNodeAddresses();
            DrawOpenRungGlobe();
            _openRungVisualTimer.Start();
            _timer.Start();
            await InitializeProfilesAsync();
            var launchArgs = Environment.GetCommandLineArgs();
            var connectArg = Array.IndexOf(launchArgs, "--openrung-connect");
            if (connectArg >= 0)
            {
                string? relayId = null;
                var relayArg = Array.IndexOf(launchArgs, "--relay-id");
                if (relayArg >= 0 && relayArg + 1 < launchArgs.Length)
                    relayId = launchArgs[relayArg + 1];
                await StartOpenRungVpnAsync(relayId);
            }
            _networkHealthTimer.Start();
            await PollNetworkHealthAsync();
            _profileTimer.Tick += (_, _) => RefreshSelectedGameStatus();
            _profileTimer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _openRungVisualTimer.Stop();
            _profileTimer.Stop();
            _connectionMonitorTimer.Stop();
            _networkHealthTimer.Stop();
            _networkHealthCts?.Cancel();
            _lanNodeHost.Dispose();
            _openRung.Dispose();
            _mihomo.Dispose();
            _networkHealthCts?.Dispose();
            _routeAnalysisCts?.Cancel();
            _routeAnalysisCts?.Dispose();
            _diagnosticsCts?.Cancel();
            _diagnosticsCts?.Dispose();
        };
    }

    private async void RunDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        RunDiagnosticsButton.IsEnabled = false;
        RunDiagnosticsButton.Content = "检测中…";
        _diagnosticsCts?.Cancel();
        _diagnosticsCts?.Dispose();
        _diagnosticsCts = new CancellationTokenSource();

        try
        {
            var token = _diagnosticsCts.Token;
            // DNS benchmarks use DoH only. No plaintext DNS query is sent for the test hostname.
            // ICMP is independent of DNS and may be filtered by the network.
            var pingTask = NetworkDiagnostics.MeasurePingAsync("1.1.1.1", 10, 1200, token);
            var resolverTask = DnsResolverComparison.CompareAsync("example.com", timeoutMs: 4000, cancellationToken: token);
            await Task.WhenAll(pingTask, resolverTask);

            var ping = await pingTask;
            var resolverResults = await resolverTask;
            _lastDnsResolverResults = resolverResults;

            PingText.Text = double.IsNaN(ping.AverageLatencyMs)
                ? "延迟    超时 / 无响应"
                : $"延迟    {ping.AverageLatencyMs:0.0} ms";
            JitterText.Text = double.IsNaN(ping.JitterMs)
                ? "抖动    -- ms"
                : $"抖动    {ping.JitterMs:0.0} ms";
            LossText.Text = $"丢包    {ping.PacketLossPercent:0.0}%";
            PingDetailText.Text = $"目标 {ping.Host} · {ping.Received}/{ping.Sent} 成功 · DNS 测速使用 DoH/TLS";

            DnsComparisonList.Items.Clear();
            foreach (var result in resolverResults)
                DnsComparisonList.Items.Add(result.ToDisplayString());
            var fastest = resolverResults.FirstOrDefault(result => result.Succeeded);
            if (fastest is not null)
                DnsComparisonList.Items.Insert(0, $"最快加密 DNS：{fastest.Provider} · {fastest.DurationMs:0.0} ms");
            else
                DnsComparisonList.Items.Insert(0, "没有可用的加密 DNS 响应；未降级到明文 DNS。");

            if (GameProfileCombo.SelectedItem is GameProfile selectedProfile)
            {
                GameProfileService.AddSample(selectedProfile, new GameQualitySample
                {
                    AverageLatencyMs = double.IsNaN(ping.AverageLatencyMs) ? null : ping.AverageLatencyMs,
                    JitterMs = double.IsNaN(ping.JitterMs) ? null : ping.JitterMs,
                    PacketLossPercent = ping.PacketLossPercent,
                    DnsResolutionMs = fastest?.DurationMs ?? double.NaN
                });
                await SaveProfilesAsync();
            }
        }
        catch (OperationCanceledException)
        {
            PingDetailText.Text = "检测已取消";
        }
        catch (Exception ex)
        {
            PingDetailText.Text = $"检测失败：{ex.Message}";
            Debug.WriteLine(ex);
        }
        finally
        {
            RunDiagnosticsButton.IsEnabled = true;
            RunDiagnosticsButton.Content = "重新检测网络质量";
        }
    }

    private async Task PollNetworkHealthAsync()
    {
        if (_networkHealthPollRunning)
            return;

        _networkHealthPollRunning = true;
        _networkHealthCts?.Cancel();
        _networkHealthCts?.Dispose();
        _networkHealthCts = new CancellationTokenSource();
        var token = _networkHealthCts.Token;

        try
        {
            var sample = await _networkHealthMonitor.SampleAsync(token);
            NetworkHealthStatus.Text = $"{sample.Status} · {sample.Detail}";
            NetworkHealthStatus.Foreground = sample.Status switch
            {
                "网络探测正常" => new SolidColorBrush(Color.FromRgb(101, 230, 194)),
                "网络质量波动" => new SolidColorBrush(Color.FromRgb(255, 196, 92)),
                _ => new SolidColorBrush(Color.FromRgb(255, 128, 128))
            };

            if (_networkHealthMonitor.HasStatusChanged(sample))
            {
                NetworkHealthEventsList.Items.Insert(0,
                    $"{sample.TimestampUtc.ToLocalTime():HH:mm:ss}  状态变化 → {sample.Status}");
                while (NetworkHealthEventsList.Items.Count > 30)
                    NetworkHealthEventsList.Items.RemoveAt(NetworkHealthEventsList.Items.Count - 1);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            NetworkHealthStatus.Text = $"网络监测错误：{ex.Message}";
            Debug.WriteLine(ex);
        }
        finally
        {
            _networkHealthPollRunning = false;
        }
    }

    private async Task InitializeProfilesAsync()
    {
        try
        {
            var loaded = await _profileService.LoadAsync();
            _profiles.Clear();
            foreach (var profile in loaded)
                _profiles.Add(profile);

            GameProfileCombo.ItemsSource = _profiles;
            if (_profiles.Count > 0)
                GameProfileCombo.SelectedIndex = 0;
            _profilesReady = true;
            RefreshSelectedGameStatus();
        }
        catch (Exception ex)
        {
            GameProcessStatus.Text = $"档案加载失败：{ex.Message}";
            Debug.WriteLine(ex);
        }
    }

    private async void AddGameProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var name = ProfileNameInput.Text.Trim();
        var processName = ProcessNameInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || !GameProfileService.IsValidProcessName(processName))
        {
            MessageBox.Show("请填写游戏名称和有效的 EXE 进程名，例如：game.exe。", "无法添加档案",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_profiles.Any(p => string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show("这个进程名已经存在于游戏档案中。", "重复档案",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var profile = new GameProfile { Name = name, ProcessName = processName };
        _profiles.Add(profile);
        GameProfileCombo.SelectedItem = profile;
        ProfileNameInput.Clear();
        ProcessNameInput.Clear();
        await SaveProfilesAsync();
        RefreshSelectedGameStatus();
    }

    private async void DeleteGameProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (GameProfileCombo.SelectedItem is not GameProfile profile)
            return;

        var answer = MessageBox.Show($"确定删除“{profile.Name}”档案及其本地质量历史吗？",
            "删除游戏档案", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
            return;

        _profiles.Remove(profile);
        if (_profiles.Count > 0)
            GameProfileCombo.SelectedIndex = 0;
        await SaveProfilesAsync();
        RefreshSelectedGameStatus();
    }

    private void GameProfileCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_profilesReady)
        {
            if (GameProfileCombo.SelectedItem is GameProfile selected &&
                !string.Equals(_monitoredGameName, selected.Name, StringComparison.OrdinalIgnoreCase))
            {
                _connectionChangeTracker.Reset();
                _monitoredGameName = selected.Name;
                _monitoredProcessName = selected.ProcessName;
                ConnectionChangesList.Items.Clear();
                ConnectionChangeStatus.Text = "已切换游戏档案；连接变化记录已重置";
            }
            RefreshSelectedGameStatus();
        }
    }

    private void RefreshSelectedGameStatus()
    {
        if (GameProfileCombo.SelectedItem is not GameProfile profile)
        {
            GameProcessStatus.Text = "尚未选择游戏档案";
            GameProcessStatus.Foreground = System.Windows.Media.Brushes.LightGray;
            return;
        }

        var running = GameProfileService.IsRunning(profile.ProcessName);
        GameProcessStatus.Text = running
            ? $"● {profile.Name} 正在运行 · 已记录 {profile.History.Count} 条样本"
            : $"○ {profile.Name} 未运行 · 已记录 {profile.History.Count} 条样本";
        GameProcessStatus.Foreground = running
            ? new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(101, 230, 194))
            : new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(243, 201, 105));
    }

    private async Task SaveProfilesAsync()
    {
        try
        {
            await _profileService.SaveAsync(_profiles.ToList());
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法保存游戏档案：{ex.Message}", "本地保存失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }


    private async void MonitorGameConnectionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_connectionMonitoring)
        {
            if (GameProfileCombo.SelectedItem is not GameProfile profile)
            {
                ConnectionChangeStatus.Text = "请先选择游戏档案";
                return;
            }

            _connectionChangeTracker.Reset();
            _monitoredProcessName = profile.ProcessName;
            _monitoredGameName = profile.Name;
            _connectionMonitoring = true;
            MonitorGameConnectionsButton.Content = "停止监控";
            ConnectionChangeStatus.Text = "正在建立基线快照（每 3 秒检查一次）…";
            _connectionMonitorTimer.Start();
            await PollGameConnectionsAsync();
            return;
        }

        _connectionMonitoring = false;
        _connectionMonitorTimer.Stop();
        MonitorGameConnectionsButton.Content = "监控变化";
        ConnectionChangeStatus.Text = "连接变化监控已停止；已记录的变化仍可导出。";
    }

    private async Task PollGameConnectionsAsync()
    {
        if (!_connectionMonitoring || _connectionPollRunning)
            return;

        if (GameProfileCombo.SelectedItem is not GameProfile profile)
        {
            _connectionMonitoring = false;
            _connectionMonitorTimer.Stop();
            MonitorGameConnectionsButton.Content = "监控变化";
            ConnectionChangeStatus.Text = "已停止：没有选中的游戏档案";
            return;
        }

        _connectionPollRunning = true;
        try
        {
            if (!string.Equals(_monitoredProcessName, profile.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(_monitoredGameName, profile.Name, StringComparison.OrdinalIgnoreCase))
            {
                _connectionChangeTracker.Reset();
                _monitoredProcessName = profile.ProcessName;
                _monitoredGameName = profile.Name;
                ConnectionChangesList.Items.Clear();
            }

            var snapshot = await GameConnectionMonitor.GetConnectionsForProcessAsync(profile.ProcessName);
            var changes = _connectionChangeTracker.Update(snapshot);
            foreach (var change in changes)
                ConnectionChangesList.Items.Insert(0, change.ToDisplayString());

            while (ConnectionChangesList.Items.Count > 100)
                ConnectionChangesList.Items.RemoveAt(ConnectionChangesList.Items.Count - 1);

            var total = _connectionChangeTracker.GetRecentChanges(1000).Count;
            ConnectionChangeStatus.Text = $"监控中 · {snapshot.Count} 个当前端点 · 已记录 {total} 次变化 · 3 秒采样";
        }
        catch (Exception ex)
        {
            ConnectionChangeStatus.Text = $"连接监控错误：{ex.Message}";
            Debug.WriteLine(ex);
        }
        finally
        {
            _connectionPollRunning = false;
        }
    }

    private async void ExportDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        if (GameProfileCombo.SelectedItem is not GameProfile profile)
        {
            ConnectionChangeStatus.Text = "请先选择游戏档案，再导出诊断";
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出游戏网络诊断",
            FileName = $"NetSpeed-{SanitizeFileName(profile.Name)}-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            Filter = "CSV 文件 (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("RecordType,TimestampLocal,Game,Protocol,LocalEndpoint,RemoteEndpoint,State,Metric,Value,Details");

            foreach (var change in _connectionChangeTracker.GetRecentChanges(1000).Reverse())
            {
                builder.AppendLine(string.Join(",", new[]
                {
                    Csv("ConnectionChange"), Csv(change.TimestampUtc.ToLocalTime().ToString("O")),
                    Csv(profile.Name), Csv(change.Endpoint.Protocol), Csv(change.Endpoint.LocalAddress),
                    Csv(change.Endpoint.RemoteAddress), Csv(change.Endpoint.State), Csv(change.ChangeType),
                    Csv(change.Endpoint.ProcessId.ToString()), Csv("Observed from Windows netstat snapshot")
                }));
            }

            var routeHistory = await _routeHistoryService.LoadRecentAsync(profile.Name, 50);
            foreach (var entry in routeHistory.OrderBy(entry => entry.TimestampUtc))
            {
                builder.AppendLine(string.Join(",", new[]
                {
                    Csv("RouteQuality"), Csv(entry.TimestampUtc.ToLocalTime().ToString("O")),
                    Csv(entry.GameName), Csv(""), Csv(""), Csv(entry.RemoteAddress), Csv(""),
                    Csv("ICMP latency ms"), Csv(entry.IcmpLatencyMs?.ToString("0.0") ?? ""),
                    Csv($"Jitter={entry.JitterMs:0.0}; Loss={entry.PacketLossPercent:0.0}%; Score={entry.QualityScore:0.0}; TCP={entry.TcpConnectLatencyMs?.ToString("0.0") ?? "n/a"}")
                }));
            }

            foreach (var result in _lastDnsResolverResults)
            {
                builder.AppendLine(string.Join(",", new[]
                {
                    Csv("DnsResolver"), Csv(DateTime.Now.ToString("O")), Csv(profile.Name),
                    Csv(result.Region), Csv(result.Provider), Csv("DoH/HTTPS TLS"), Csv(result.Succeeded ? "Success" : "Failed"),
                    Csv("ResolutionMs"), Csv(result.DurationMs.ToString("0.0")),
                    Csv($"Host={result.Hostname}; Addresses={string.Join(";", result.Addresses)}; Error={result.Error ?? ""}")
                }));
            }

            foreach (var sample in _networkHealthMonitor.History)
            {
                builder.AppendLine(string.Join(",", new[]
                {
                    Csv("NetworkHealth"), Csv(sample.TimestampUtc.ToLocalTime().ToString("O")),
                    Csv(profile.Name), Csv("ICMP"), Csv(""), Csv("1.1.1.1"), Csv(sample.Status),
                    Csv("AverageLatencyMs"), Csv(sample.AverageLatencyMs?.ToString("0.0") ?? ""),
                    Csv($"PacketLoss={sample.PacketLossPercent:0.0}%; {sample.Detail}")
                }));
            }

            await File.WriteAllTextAsync(dialog.FileName, builder.ToString(), new UTF8Encoding(true));
            ConnectionChangeStatus.Text = $"诊断 CSV 已导出：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            ConnectionChangeStatus.Text = $"导出失败：{ex.Message}";
            Debug.WriteLine(ex);
        }
    }

    private static string Csv(string? value)
    {
        var text = value ?? "";
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "Game" : safe;
    }

    private async void RefreshGameConnectionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (GameProfileCombo.SelectedItem is not GameProfile profile)
        {
            GameConnectionStatus.Text = "请先选择游戏档案";
            return;
        }

        RefreshGameConnectionsButton.IsEnabled = false;
        RefreshGameConnectionsButton.Content = "扫描中…";
        GameConnectionStatus.Text = $"正在读取 {profile.Name} 的 TCP / UDP 端点…";
        GameConnectionsList.Items.Clear();

        try
        {
            var endpoints = await GameConnectionMonitor.GetConnectionsForProcessAsync(profile.ProcessName);
            foreach (var endpoint in endpoints.Take(100))
                GameConnectionsList.Items.Add($"PID {endpoint.ProcessId}  {endpoint.ToDisplayString()}");

            GameConnectionStatus.Text = endpoints.Count == 0
                ? "未发现连接。游戏可能尚未联网，或系统未提供该进程的端点信息。"
                : $"发现 {endpoints.Count} 个端点，显示最多 100 条。仅为系统连接表快照。";
        }
        catch (Exception ex)
        {
            GameConnectionStatus.Text = $"扫描失败：{ex.Message}";
            Debug.WriteLine(ex);
        }
        finally
        {
            RefreshGameConnectionsButton.IsEnabled = true;
            RefreshGameConnectionsButton.Content = "扫描游戏连接";
        }
    }


    private async void AnalyzeGameRoutesButton_Click(object sender, RoutedEventArgs e)
    {
        if (GameProfileCombo.SelectedItem is not GameProfile profile)
        {
            GameRouteStatus.Text = "请先选择游戏档案";
            return;
        }

        _routeAnalysisCts?.Cancel();
        _routeAnalysisCts?.Dispose();
        _routeAnalysisCts = new CancellationTokenSource();
        var token = _routeAnalysisCts.Token;

        AnalyzeGameRoutesButton.IsEnabled = false;
        AnalyzeGameRoutesButton.Content = "分析中…";
        GameRouteStatus.Text = "读取游戏端点，执行 ICMP 测量与有限 TCP connect 检查…";
        GameRouteList.Items.Clear();
        TcpProbeList.Items.Clear();

        try
        {
            var endpoints = await GameConnectionMonitor.GetConnectionsForProcessAsync(profile.ProcessName, token);
            var routeTask = GameRouteAnalyzer.AnalyzeAsync(endpoints, maxTargets: 5, cancellationToken: token);
            var tcpTask = TcpEndpointProbe.ProbeObservedAsync(endpoints, maxTargets: 5, timeoutMs: 1500, cancellationToken: token);
            await Task.WhenAll(routeTask, tcpTask);
            var routes = await routeTask;
            var tcpResults = await tcpTask;

            foreach (var result in routes)
                GameRouteList.Items.Add(result.ToDisplayString());
            foreach (var result in tcpResults)
                TcpProbeList.Items.Add(result.ToDisplayString());

            var timestamp = DateTime.UtcNow;
            var historyEntries = new List<RouteHistoryEntry>();
            foreach (var route in routes)
            {
                var tcp = tcpResults.FirstOrDefault(item =>
                    item.RemoteEndpoint.StartsWith(route.RemoteAddress + ":", StringComparison.OrdinalIgnoreCase) ||
                    item.RemoteEndpoint.StartsWith("[" + route.RemoteAddress + "]", StringComparison.OrdinalIgnoreCase));
                historyEntries.Add(new RouteHistoryEntry(
                    timestamp, profile.Name, route.RemoteAddress,
                    double.IsFinite(route.AverageLatencyMs) ? route.AverageLatencyMs : null,
                    double.IsFinite(route.JitterMs) ? route.JitterMs : null,
                    route.PacketLossPercent, route.QualityScore,
                    tcp?.ConnectLatencyMs, tcp?.Connected));
            }

            if (historyEntries.Count > 0)
                await _routeHistoryService.SaveAsync(historyEntries, token);
            await RefreshRouteHistoryAsync(profile.Name, token);

            GameRouteStatus.Text = routes.Count == 0
                ? $"未发现可测量的单播 IP；TCP 检查 {tcpResults.Count} 项。游戏可能未联网或端点不可见。"
                : $"ICMP 测量 {routes.Count} 个 IP；TCP connect 检查 {tcpResults.Count} 个已观察 TCP 端点。仅为诊断，不会修改路由。";
        }
        catch (OperationCanceledException)
        {
            GameRouteStatus.Text = "线路分析已取消";
        }
        catch (Exception ex)
        {
            GameRouteStatus.Text = $"线路分析失败：{ex.Message}";
            Debug.WriteLine(ex);
        }
        finally
        {
            AnalyzeGameRoutesButton.IsEnabled = true;
            AnalyzeGameRoutesButton.Content = "分析游戏线路";
        }
    }

    private async Task RefreshRouteHistoryAsync(string gameName, CancellationToken cancellationToken = default)
    {
        var history = await _routeHistoryService.LoadRecentAsync(gameName, 12, cancellationToken);
        RouteHistoryList.Items.Clear();
        foreach (var entry in history.Take(8))
        {
            var latency = entry.IcmpLatencyMs.HasValue ? $"{entry.IcmpLatencyMs:0.0} ms" : "ICMP --";
            var tcp = entry.TcpConnectLatencyMs.HasValue ? $"TCP {entry.TcpConnectLatencyMs:0.0} ms" :
                entry.TcpConnected == false ? "TCP 不通" : "TCP --";
            RouteHistoryList.Items.Add(
                $"{entry.TimestampUtc.ToLocalTime():HH:mm:ss}  {entry.RemoteAddress}  {latency}  {tcp}  评分 {entry.QualityScore:0.0}");
        }

        RouteHistoryChart.Children.Clear();
        // A trend line must compare repeated samples for one remote IP, not mix unrelated servers.
        var chartSeries = history
            .Where(entry => double.IsFinite(entry.QualityScore))
            .GroupBy(entry => entry.RemoteAddress, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenByDescending(group => group.Max(entry => entry.TimestampUtc))
            .FirstOrDefault();
        var scores = chartSeries?
            .OrderBy(entry => entry.TimestampUtc)
            .Select(entry => entry.QualityScore)
            .ToArray() ?? [];
        if (scores.Length < 2)
            return;

        var width = Math.Max(RouteHistoryChart.ActualWidth, 280);
        const double height = 58;
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromRgb(39, 215, 242)),
            StrokeThickness = 2,
            Opacity = 0.95
        };
        for (var index = 0; index < scores.Length; index++)
        {
            var x = 6 + (width - 12) * index / (scores.Length - 1);
            var y = height - 6 - Math.Clamp(scores[index], 0, 100) / 100d * (height - 12);
            line.Points.Add(new Point(x, y));
        }
        RouteHistoryChart.Children.Add(line);
    }

    private void UpdateNetworkStats()
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => new
                {
                    Name = n.Name,
                    Stats = n.GetIPv4Statistics()
                })
                .ToArray();

            var received = interfaces.Sum(x => x.Stats.BytesReceived);
            var sent = interfaces.Sum(x => x.Stats.BytesSent);
            var now = DateTime.UtcNow;

            if (_hasSample)
            {
                var seconds = Math.Max((now - _lastSampleUtc).TotalSeconds, 0.001);
                var downBps = Math.Max(0, received - _lastReceived) / seconds;
                var upBps = Math.Max(0, sent - _lastSent) / seconds;
                DownloadText.Text = FormatRate(downBps);
                UploadText.Text = FormatRate(upBps);
                TrafficDownloadRate.Text = FormatRate(downBps);
                TrafficUploadRate.Text = FormatRate(upBps);
                _totalReceivedBytes = Math.Max(0, _totalReceivedBytes + Math.Max(0, received - _lastReceived));
                _totalSentBytes = Math.Max(0, _totalSentBytes + Math.Max(0, sent - _lastSent));
                TrafficDownloadTotal.Text = "累计下载：" + FormatBytes(_totalReceivedBytes);
                TrafficUploadTotal.Text = "累计上传：" + FormatBytes(_totalSentBytes);
                _trafficHistory.Enqueue((downBps, upBps));
                while (_trafficHistory.Count > TrafficHistoryCapacity)
                    _trafficHistory.Dequeue();
                DrawTrafficChart();
            }
            else
            {
                DownloadText.Text = "采样中…";
                UploadText.Text = "采样中…";
                TrafficDownloadRate.Text = "采样中…";
                TrafficUploadRate.Text = "采样中…";
                TrafficDownloadTotal.Text = "累计下载：0 B";
                TrafficUploadTotal.Text = "累计上传：0 B";
                TrafficScopeStatus.Text = "统计范围：本机活动网络接口汇总，尚非 VPN 专属流量。";
                _hasSample = true;
            }

            _lastReceived = received;
            _lastSent = sent;
            _lastSampleUtc = now;
            AdapterText.Text = interfaces.Length == 0
                ? "未发现活动接口"
                : string.Join(", ", interfaces.Select(x => x.Name).Take(2));
        }
        catch (Exception ex)
        {
            DownloadText.Text = "不可用";
            UploadText.Text = "不可用";
            AdapterText.Text = ex.GetType().Name;
            Debug.WriteLine(ex);
        }
    }

    private static string FormatRate(double bytesPerSecond)
    {
        const double mb = 1024d * 1024d;
        const double kb = 1024d;
        return bytesPerSecond >= mb
            ? $"{bytesPerSecond / mb:0.00} MB/s"
            : $"{bytesPerSecond / kb:0.0} KB/s";
    }


    private void DrawTrafficChart()
    {
        if (DownloadWaveChart is null || UploadWaveChart is null) return;
        var samples = _trafficHistory.ToArray();
        DrawTrafficWave(DownloadWaveChart, samples.Select(x => x.Down).ToArray(),
            Color.FromRgb(111, 230, 168));
        DrawTrafficWave(UploadWaveChart, samples.Select(x => x.Up).ToArray(),
            Color.FromRgb(85, 201, 255));
    }

    private static void DrawTrafficWave(Canvas canvas, IReadOnlyList<double> values, Color color)
    {
        canvas.Children.Clear();
        if (values.Count < 2 || canvas.ActualWidth < 2 || canvas.ActualHeight < 2) return;

        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        var peak = Math.Max(1024d, values.Max());
        var points = new Point[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            var x = 3 + (width - 6) * i / Math.Max(1, values.Count - 1);
            var normalized = Math.Clamp(values[i] / peak, 0, 1);
            var y = height - 4 - normalized * (height - 10);
            points[i] = new Point(x, y);
        }

        var area = new Polygon
        {
            Points = new PointCollection(points.Concat(new[] { new Point(width - 3, height - 2), new Point(3, height - 2) })),
            Fill = new SolidColorBrush(Color.FromArgb(34, color.R, color.G, color.B)),
            StrokeThickness = 0
        };
        var line = new Polyline
        {
            Points = new PointCollection(points),
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        };
        canvas.Children.Add(area);
        canvas.Children.Add(line);
        var latest = points[^1];
        var latestDot = new Ellipse
        {
            Width = 6, Height = 6,
            Fill = new SolidColorBrush(color),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = color, BlurRadius = 9, ShadowDepth = 0, Opacity = 0.8
            }
        };
        Canvas.SetLeft(latestDot, latest.X - 3);
        Canvas.SetTop(latestDot, latest.Y - 3);
        canvas.Children.Add(latestDot);
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    private void RefreshLanNodeAddressesButton_Click(object sender, RoutedEventArgs e) => RefreshLanNodeAddresses();

    private void RefreshLanNodeAddresses()
    {
        var addresses = LanNodeHost.GetLanIpv4Addresses();
        LanNodeAddressesText.Text = addresses.Count == 0
            ? "未检测到活动 IPv4 地址。请先连接 Wi-Fi / 网线，或开启 Windows 移动热点。"
            : string.Join(Environment.NewLine, addresses);
        if (_lanNodeHost.IsRunning)
            LanNodeStatus.Text = $"节点运行中：0.0.0.0:{_lanNodeHost.Port} 正在监听；手机请访问上方任一 IP 的对应端口。请求数：{_lanNodeHost.Requests}";
    }

    private void StartLanNodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(LanNodePortInput.Text.Trim(), out var port) || port is < 1024 or > 65535)
        {
            MessageBox.Show("请输入 1024–65535 之间的有效端口。", "端口无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            LanNodePortInput.Focus();
            return;
        }

        try
        {
            _lanNodeHost.Start(port);
            StartLanNodeButton.IsEnabled = false;
            StopLanNodeButton.IsEnabled = true;
            LanNodePortInput.IsEnabled = false;
            RefreshLanNodeAddresses();
            LanNodeStatus.Text += Environment.NewLine + "手机浏览器可访问 http://本机局域网IP:" + port + "/；/health 可查看 JSON 健康状态。";
        }
        catch (SocketException ex)
        {
            LanNodeStatus.Text = $"启动失败：端口 {port} 可能已被占用，或被系统策略阻止。{ex.Message}";
        }
        catch (Exception ex)
        {
            LanNodeStatus.Text = $"启动失败：{ex.Message}";
        }
    }

    private async void StopLanNodeButton_Click(object sender, RoutedEventArgs e)
    {
        await _lanNodeHost.StopAsync();
        StartLanNodeButton.IsEnabled = true;
        StopLanNodeButton.IsEnabled = false;
        LanNodePortInput.IsEnabled = true;
        LanNodeStatus.Text = "局域网节点已停止。";
    }

    private void CopyLanNodeAddressButton_Click(object sender, RoutedEventArgs e)
    {
        var address = LanNodeHost.GetLanIpv4Addresses().FirstOrDefault();
        if (address is null)
        {
            LanNodeStatus.Text = "没有可复制的局域网 IPv4 地址。";
            return;
        }

        var port = _lanNodeHost.IsRunning && _lanNodeHost.Port > 0
            ? _lanNodeHost.Port
            : (int.TryParse(LanNodePortInput.Text, out var configuredPort) ? configuredPort : 8765);
        var url = $"http://{address}:{port}/";
        Clipboard.SetText(url);
        LanNodeStatus.Text = $"已复制：{url}";
    }

    private void PhoneRelayModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PhoneRelayModeCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<PhoneRelayMode>(item.Tag?.ToString(), out var mode))
        {
            _selectedPhoneRelayMode = mode;
            if (PhoneRelayStatus is not null)
                RefreshPhoneRelayStatus();
        }
    }

    private void OpenPhoneHotspotSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            PhoneHotspotRelayManager.OpenMobileHotspotSettings();
            PhoneRelayStatus.Text = "已打开 Windows 移动热点设置。请在系统页面手动开启热点；本程序不会擅自修改系统共享或防火墙。";
        }
        catch (Exception ex)
        {
            PhoneRelayStatus.Text = $"无法打开移动热点设置：{ex.Message}";
        }
    }

    private void RefreshPhoneRelayStatusButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshPhoneRelayStatus();
    }

    private void RefreshPhoneRelayStatus()
    {
        try
        {
            var snapshot = _phoneHotspotRelayManager.GetSnapshot();
            var upstream = snapshot.CandidateUpstreamAdapters.Count == 0
                ? "未发现带 IPv4 默认网关的活动上行网卡"
                : string.Join("；", snapshot.CandidateUpstreamAdapters.Take(3).Select(adapter => adapter.Name));
            var hotspot = snapshot.HotspotAdapters.Count == 0
                ? "尚未发现活动的 Wi-Fi Direct 热点虚拟网卡（请先在 Windows 设置中开启热点）"
                : string.Join("；", snapshot.HotspotAdapters.Select(adapter => $"{adapter.Name} ({adapter.Ipv4Addresses})"));
            var service = snapshot.SharedAccessServiceRunning ? "SharedAccess 服务正在运行" : "SharedAccess 服务未运行";
            PhoneRelayStatus.Text =
                $"检测时间：{snapshot.CheckedAtLocal:HH:mm:ss}\n" +
                $"上行网卡：{upstream}\n" +
                $"热点网卡：{hotspot}\n" +
                $"共享服务：{service}（服务运行不代表 ICS 已正确绑定）\n\n" +
                PhoneHotspotRelayManager.DescribeMode(_selectedPhoneRelayMode);
        }
        catch (Exception ex)
        {
            PhoneRelayStatus.Text = $"热点检测失败：{ex.Message}";
        }
    }


    private async void ClashAlphaNavButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowMihomoAlphaManagerAsync();
    }

    private async Task ShowMihomoAlphaManagerAsync()
    {
        if (IsFlClashRunning())
        {
            MessageBox.Show(this,
                "检测到 FlClash 正在运行。FlClash 和本模块都使用 Mihomo 内核，请先退出 FlClash，避免代理端口、系统代理和 TUN 路由冲突。",
                "Mihomo 内核冲突保护", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new Window
        {
            Title = "Clash 订阅 · Mihomo Alpha",
            Width = 700,
            Height = 390,
            MinWidth = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(11, 19, 34)),
            Foreground = Brushes.White
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = "官方 MetaCubeX Mihomo Alpha 内核 · 独立于 VPN / V2Ray / 游戏加速",
            Foreground = Brushes.LightSteelBlue,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        root.Children.Add(new TextBlock { Text = "Clash / Mihomo HTTPS 订阅地址", Foreground = Brushes.LightGray });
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
            Height = 34,
            DisplayMemberPath = nameof(MihomoProfile.Name),
            Background = new SolidColorBrush(Color.FromRgb(20, 40, 58)),
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(profiles);
        var status = new TextBlock
        {
            Text = "订阅仅保存在本机；导入后会先调用 Mihomo Alpha 自身进行配置检查。",
            Foreground = Brushes.LightSteelBlue,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 48
        };
        root.Children.Add(status);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var import = new Button { Content = "导入 / 更新订阅", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 0) };
        var refresh = new Button { Content = "刷新列表", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 0) };
        var connect = new Button { Content = "启动所选配置", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 0) };
        var stop = new Button { Content = "停止内核", Padding = new Thickness(12, 8, 12, 8) };
        buttons.Children.Add(import);
        buttons.Children.Add(refresh);
        buttons.Children.Add(connect);
        buttons.Children.Add(stop);
        root.Children.Add(buttons);
        root.Children.Add(new TextBlock
        {
            Text = "说明：当前接入的是 Mihomo Alpha 核心进程与订阅配置校验。系统代理、TUN 接管和局域网共享不会被静默开启；需要在后续专门的权限与路由流程中明确授权。",
            Foreground = Brushes.Khaki,
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 0)
        });
        dialog.Content = root;

        void RefreshProfiles()
        {
            var selected = profiles.SelectedItem as MihomoProfile;
            var items = _mihomo.GetProfiles();
            profiles.ItemsSource = items;
            profiles.SelectedItem = items.FirstOrDefault(p => p.FilePath == selected?.FilePath) ?? items.FirstOrDefault();
            status.Text = _mihomo.IsRunning
                ? "Mihomo Alpha 内核正在运行。"
                : $"本机已有 {items.Count} 个 Clash 配置。";
        }

        import.Click += async (_, _) =>
        {
            import.IsEnabled = false;
            try
            {
                status.Text = "正在通过 HTTPS 下载订阅…";
                var profile = await _mihomo.ImportSubscriptionAsync(urlInput.Text);
                status.Text = "订阅已导入，正在执行 Mihomo Alpha 配置校验…";
                await _mihomo.ValidateProfileAsync(profile);
                RefreshProfiles();
                profiles.SelectedItem = _mihomo.GetProfiles().FirstOrDefault(p => p.FilePath == profile.FilePath);
                status.Text = "订阅导入成功，Mihomo Alpha 配置检查通过。";
            }
            catch (Exception ex)
            {
                status.Text = "导入失败：" + ex.Message;
            }
            finally { import.IsEnabled = true; }
        };
        refresh.Click += (_, _) => RefreshProfiles();
        connect.Click += async (_, _) =>
        {
            if (profiles.SelectedItem is not MihomoProfile selected)
            {
                status.Text = "请先导入并选择一个 Clash 配置。";
                return;
            }
            connect.IsEnabled = false;
            try
            {
                status.Text = "正在校验并启动 Mihomo Alpha…";
                await _mihomo.StartAsync(selected);
                status.Text = "Mihomo Alpha 已启动。代理端口与规则由当前配置文件决定；本程序尚未自动修改 Windows 系统代理。";
            }
            catch (Exception ex) { status.Text = "启动失败：" + ex.Message; }
            finally { connect.IsEnabled = true; }
        };
        stop.Click += async (_, _) =>
        {
            stop.IsEnabled = false;
            try
            {
                await _mihomo.StopAsync();
                status.Text = "Mihomo Alpha 已停止。";
            }
            catch (Exception ex) { status.Text = "停止失败：" + ex.Message; }
            finally { stop.IsEnabled = true; }
        };

        RefreshProfiles();
        dialog.ShowDialog();
    }

    private void ControlCenterNavButton_Click(object sender, RoutedEventArgs e)
    {
        PingText.BringIntoView();
        PingDetailText.Text = "控制中心：本机流量、网络质量与游戏连接监测";
    }

    private void GameNavButton_Click(object sender, RoutedEventArgs e)
    {
        GameProfileCombo.BringIntoView();
        GameProfileCombo.Focus();
        if (GameProfileCombo.SelectedItem is GameProfile)
            AnalyzeGameRoutesButton_Click(sender, e);
        else
            GameConnectionStatus.Text = "先添加游戏档案：填写游戏名称和 EXE 进程名，再扫描连接与分析线路。";
    }

    private async void NodesNavButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowOpenRungNodesAsync();
    }

    private void DnsNavButton_Click(object sender, RoutedEventArgs e)
    {
        DnsComparisonList.BringIntoView();
        RunDiagnosticsButton_Click(sender, e);
    }

    private void SecurityNavButton_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "NetSpeed 当前提供网络连接观测和 DoH/TLS 诊断，不是杀毒软件，也没有启用 VPN Kill Switch。\n\n是否打开 Windows 安全中心，查看 Defender 与防火墙的系统状态？",
            "安全防护", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes)
        {
            try { Process.Start(new ProcessStartInfo("windowsdefender:") { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show($"无法打开 Windows 安全中心：{ex.Message}"); }
        }
    }

    private void SettingsNavButton_Click(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "实时采样间隔（秒）", Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8) });
        var intervalInput = new TextBox { Text = Math.Clamp((int)_timer.Interval.TotalSeconds, 1, 10).ToString(), Width = 100, Padding = new Thickness(8), Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(20,40,58)), Foreground = Brushes.White };
        panel.Children.Add(intervalInput);
        panel.Children.Add(new TextBlock { Text = "设置范围：1–10 秒。修改后立即生效。", Foreground = Brushes.LightGray, Margin = new Thickness(0, 8, 0, 0) });
        var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var save = new Button { Content = "应用", Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Padding = new Thickness(16, 7, 16, 7), IsCancel = true };
        buttons.Children.Add(save); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        var dialog = new Window { Title = "NetSpeed 设置", Content = panel, Width = 360, Height = 210, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(11,19,34)) };
        save.Click += (_, _) =>
        {
            if (!int.TryParse(intervalInput.Text, out var seconds) || seconds is < 1 or > 10)
            {
                MessageBox.Show(dialog, "请输入 1 到 10 之间的整数。", "设置无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _timer.Interval = TimeSpan.FromSeconds(seconds);
            dialog.DialogResult = true;
            dialog.Close();
        };
        dialog.ShowDialog();
    }

    private void ShowNodeProbeWindow()
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "输入你自己的节点地址（主机名或 IP:端口），进行 TCP 可达性测试。此测试不建立 VPN 隧道。", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, Margin = new Thickness(0,0,0,10) });
        var endpointInput = new TextBox { Text = "host.example.com:443", Padding = new Thickness(8), Margin = new Thickness(0,0,0,10) };
        panel.Children.Add(endpointInput);
        var output = new ListBox { Height = 170, Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(7,11,22)), Foreground = Brushes.White };
        panel.Children.Add(output);
        var probe = new Button { Content = "测试节点 TCP 延迟", Padding = new Thickness(12,8,12,8), HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(probe);
        var dialog = new Window { Title = "节点网络检测", Content = panel, Width = 520, Height = 330, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(11,19,34)) };
        probe.Click += async (_, _) =>
        {
            var raw = endpointInput.Text.Trim();
            string host; int port;
            if (raw.StartsWith("[", StringComparison.Ordinal) && raw.Contains("]:"))
            {
                var split = raw.IndexOf("]:", StringComparison.Ordinal);
                host = raw[1..split];
                if (!int.TryParse(raw[(split+2)..], out port)) port = -1;
            }
            else
            {
                var split = raw.LastIndexOf(':');
                if (split <= 0 || !int.TryParse(raw[(split+1)..], out port)) { output.Items.Insert(0, "格式错误，请使用 host:port 或 [IPv6]:port"); return; }
                host = raw[..split];
            }
            if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535) { output.Items.Insert(0, "主机名或端口无效。"); return; }
            probe.IsEnabled = false; probe.Content = "测试中…";
            var watch = Stopwatch.StartNew();
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(host, port).WaitAsync(TimeSpan.FromSeconds(4));
                watch.Stop();
                output.Items.Insert(0, $"可连接 · {host}:{port} · TCP {watch.Elapsed.TotalMilliseconds:0.0} ms");
            }
            catch (Exception ex) { output.Items.Insert(0, $"不可连接 · {host}:{port} · {ex.GetType().Name}: {ex.Message}"); }
            finally { probe.IsEnabled = true; probe.Content = "测试节点 TCP 延迟"; }
        };
        dialog.ShowDialog();
    }

    // WireGuard uses the official Windows CLI and signed driver; no custom tunnel crypto is implemented.
    private async void VpnFeatureButton_Click(object sender, RoutedEventArgs e)
    {
        if (_openRung.IsRunning)
        {
            VpnStatusText.Text = "正在安全断开…";
            try
            {
                await _openRung.StopAsync();
                UpdateOpenRungGlobeStatus();
                VpnStatusText.Text = "已断开 · 系统路由已恢复";
                MessageBox.Show("OpenRung VPN 已安全断开。", "VPN", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                VpnStatusText.Text = "断开需要检查";
                MessageBox.Show(ex.Message, "VPN 断开未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        await RequestOpenRungVpnAsync(null);
    }

    private async Task RequestOpenRungVpnAsync(string? relayId)
    {
        if (!OpenRungClientManager.IsAdministrator())
        {
            try
            {
                OpenRungClientManager.RelaunchElevatedForVpn(relayId);
                Close();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                MessageBox.Show("你取消了管理员授权，VPN 没有启动。", "需要管理员权限",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return;
        }

        await StartOpenRungVpnAsync(relayId);
    }

    private async Task StartOpenRungVpnAsync(string? relayId)
    {
        VpnFeatureButton.IsEnabled = false;
        VpnStatusText.Text = "正在连接 OpenRung 节点…";
        try
        {
            await _openRung.ConnectAsync(relayId);
            UpdateOpenRungGlobeStatus();
            VpnStatusText.Text = "已连接 · OpenRung 全局 TUN";
            MessageBox.Show("OpenRung VPN 已连接。全设备流量正在通过所选中继隧道。", "VPN 已连接",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            VpnStatusText.Text = "连接失败 · " + ex.Message;
            MessageBox.Show("OpenRung VPN 连接失败：\n" + ex.Message, "VPN 连接失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            VpnFeatureButton.IsEnabled = true;
        }
    }

    private async Task ShowOpenRungNodesAsync()
    {
        var dialog = new Window
        {
            Title = "OpenRung · 实时中继节点",
            Width = 900,
            Height = 520,
            MinWidth = 720,
            MinHeight = 420,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(11, 19, 34)),
            Foreground = Brushes.White
        };

        var root = new DockPanel { Margin = new Thickness(16) };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(new TextBlock
        {
            Text = "节点由 OpenRung Broker 实时发现和签名验证；延迟为客户端探测值。",
            Foreground = Brushes.LightSteelBlue,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        });
        var refreshStatus = new TextBlock
        {
            Text = "正在初始化节点目录…",
            Foreground = Brushes.LightGray,
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(refreshStatus);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var refresh = new Button { Content = "刷新节点", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0) };
        var connect = new Button { Content = "连接选中节点", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0) };
        var close = new Button { Content = "关闭", Padding = new Thickness(16, 8, 16, 8) };
        footer.Children.Add(refresh);
        footer.Children.Add(connect);
        footer.Children.Add(close);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var listHost = new Grid();
        var list = new ListView { Background = new SolidColorBrush(Color.FromRgb(16, 26, 43)), Foreground = Brushes.White };
        var emptyState = new TextBlock
        {
            Text = "正在读取 OpenRung 签名节点目录…",
            Foreground = Brushes.LightSteelBlue,
            FontSize = 16,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(36),
            IsHitTestVisible = false
        };
        listHost.Children.Add(list);
        listHost.Children.Add(emptyState);
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "节点", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(OpenRungRelay.Name)), Width = 150 });
        view.Columns.Add(new GridViewColumn { Header = "地区", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(OpenRungRelay.Location)), Width = 130 });
        view.Columns.Add(new GridViewColumn { Header = "运营方", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(OpenRungRelay.OperatorClass)), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "探测延迟", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(OpenRungRelay.ProbeLatencyMs)) { StringFormat = "{0} ms" }, Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "中继地址", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(OpenRungRelay.Host)), Width = 190 });
        view.Columns.Add(new GridViewColumn { Header = "UDP 打洞", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(OpenRungRelay.PunchCapable)), Width = 80 });
        list.View = view;
        root.Children.Add(listHost);
        dialog.Content = root;

        var refreshInProgress = false;
        async Task RefreshNodesAsync(bool showErrorDialog = false)
        {
            if (refreshInProgress) return;
            refreshInProgress = true;
            var selectedId = (list.SelectedItem as OpenRungRelay)?.Id;
            refresh.IsEnabled = false;
            refresh.Content = "正在获取…";
            refreshStatus.Text = "正在连接签名节点目录并检测延迟…";
            emptyState.Visibility = Visibility.Visible;
            emptyState.Text = "正在从 OpenRung 获取并验证实时节点…";
            try
            {
                var relays = await _openRung.DiscoverAsync();
                _openRungRelayCount = relays.Count;
                UpdateOpenRungGlobeStatus();
                list.ItemsSource = relays;
                if (!string.IsNullOrWhiteSpace(selectedId))
                    list.SelectedItem = relays.FirstOrDefault(x => x.Id == selectedId);
                emptyState.Visibility = relays.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (relays.Count == 0)
                {
                    emptyState.Text =
                        "当前没有可用的 OpenRung 中继节点\\n\\n" +
                        "目录请求已完成，但客户端没有得到可连接的候选节点。可能原因：公开目录暂时没有在线中继，" +
                        "或候选节点未通过延迟/可用性探测。\\n\\n" +
                        "这不是本地 TCP 测试节点；程序不会伪造节点。请稍后重试，或检查网络是否能访问 OpenRung。";
                }
                refreshStatus.Text = relays.Count == 0
                    ? $"目录已刷新 · {DateTime.Now:HH:mm:ss} · 0 个可用节点"
                    : $"目录已刷新 · {DateTime.Now:HH:mm:ss} · {relays.Count} 个可用节点";
                if (showErrorDialog && relays.Count == 0)
                    MessageBox.Show(dialog, emptyState.Text, "暂无可用节点", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                emptyState.Visibility = Visibility.Visible;
                emptyState.Text = "节点目录读取失败\\n\\n" + ex.Message +
                    "\\n\\n请检查 DNS、HTTPS/TLS 网络访问后重试。";
                refreshStatus.Text = $"更新失败 · {DateTime.Now:HH:mm:ss} · {ex.Message}";
                if (showErrorDialog)
                    MessageBox.Show(dialog, "获取 OpenRung 节点失败：\\n" + ex.Message,
                        "节点发现失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                refresh.IsEnabled = true;
                refresh.Content = "刷新节点";
                refreshInProgress = false;
            }
        }

        var refreshTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(5)
        };
        refreshTimer.Tick += async (_, _) => await RefreshNodesAsync();
        dialog.Closed += (_, _) => refreshTimer.Stop();

        refresh.Click += async (_, _) => await RefreshNodesAsync(showErrorDialog: true);
        connect.Click += async (_, _) =>
        {
            if (list.SelectedItem is not OpenRungRelay selected)
            {
                MessageBox.Show(dialog, "请先选择一个节点。", "未选择节点",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            dialog.Close();
            await RequestOpenRungVpnAsync(selected.Id);
        };
        close.Click += (_, _) => dialog.Close();

        await RefreshNodesAsync(showErrorDialog: true);
        refreshTimer.Start();
        dialog.ShowDialog();
    }

    private string? SelectTunnelForRemoval(IReadOnlyList<string> tunnelNames)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = "选择要卸载的 WireGuard 隧道。此操作不会删除原始 .conf 文件。",
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var selector = new ComboBox
        {
            ItemsSource = tunnelNames,
            SelectedIndex = tunnelNames.Count > 0 ? 0 : -1,
            MinWidth = 300,
            Padding = new Thickness(8)
        };
        panel.Children.Add(selector);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var remove = new Button { Content = "继续卸载", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Padding = new Thickness(14, 7, 14, 7), IsCancel = true };
        buttons.Children.Add(remove);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "选择 VPN 隧道",
            Content = panel,
            Width = 430,
            Height = 190,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(11, 19, 34))
        };
        remove.Click += (_, _) =>
        {
            if (selector.SelectedItem is null)
            {
                MessageBox.Show(dialog, "请先选择一个隧道。", "未选择隧道",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true ? selector.SelectedItem as string : null;
    }

    private void OpenRungGlobeCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawOpenRungGlobe();
    }

    private void UpdateOpenRungGlobeStatus()
    {
        if (_openRung.IsRunning)
        {
            OpenRungGlobeStatus.Text = "共享中继已连接";
            OpenRungGlobeStatus.Foreground = new SolidColorBrush(Color.FromRgb(101, 230, 194));
            OpenRungGlobeDetail.Text = _openRungRelayCount > 0
                ? $"目录中发现 {_openRungRelayCount} 个候选中继 · 隧道运行中"
                : "OpenRung 全局隧道运行中";
        }
        else
        {
            OpenRungGlobeStatus.Text = _openRungRelayCount > 0 ? "发现可用中继" : "等待中继发现";
            OpenRungGlobeStatus.Foreground = new SolidColorBrush(Color.FromRgb(88, 221, 245));
            OpenRungGlobeDetail.Text = _openRungRelayCount > 0
                ? $"实时目录返回 {_openRungRelayCount} 个候选中继"
                : "点击 RELAY 刷新 OpenRung 实时目录";
        }
    }

    private void DrawOpenRungGlobe()
    {
        if (OpenRungGlobeCanvas is null) return;
        var canvas = OpenRungGlobeCanvas;
        var width = Math.Max(360, canvas.ActualWidth);
        var height = Math.Max(280, canvas.ActualHeight);
        canvas.Children.Clear();

        var cx = width * 0.54;
        var cy = height * 0.53;
        var radius = Math.Min(height * 0.39, width * 0.25);
        radius = Math.Max(78, radius);

        var glow = new Ellipse
        {
            Width = radius * 2.45,
            Height = radius * 2.45,
            Fill = new RadialGradientBrush(
                Color.FromArgb(48, 39, 215, 242),
                Color.FromArgb(0, 39, 215, 242)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(glow, cx - glow.Width / 2);
        Canvas.SetTop(glow, cy - glow.Height / 2);
        canvas.Children.Add(glow);

        var globe = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Fill = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.34, 0.28),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.72,
                RadiusY = 0.72,
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(31, 91, 126), 0),
                    new GradientStop(Color.FromRgb(12, 42, 72), 0.62),
                    new GradientStop(Color.FromRgb(5, 19, 38), 1)
                }
            },
            Stroke = new SolidColorBrush(Color.FromRgb(55, 188, 220)),
            StrokeThickness = 1.5,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(globe, cx - radius);
        Canvas.SetTop(globe, cy - radius);
        canvas.Children.Add(globe);

        void AddEllipse(double w, double h, double opacity, double thickness = 1)
        {
            var shape = new Ellipse
            {
                Width = w, Height = h,
                Stroke = new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), 91, 205, 230)),
                StrokeThickness = thickness,
                Fill = Brushes.Transparent,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(shape, cx - w / 2);
            Canvas.SetTop(shape, cy - h / 2);
            canvas.Children.Add(shape);
        }
        AddEllipse(radius * 1.98, radius * 0.72, 0.34);
        AddEllipse(radius * 1.98, radius * 1.35, 0.28);
        AddEllipse(radius * 0.78, radius * 1.98, 0.36);
        AddEllipse(radius * 1.42, radius * 1.98, 0.28);

        var equator = new Line
        {
            X1 = cx - radius * 0.94, X2 = cx + radius * 0.94,
            Y1 = cy, Y2 = cy,
            Stroke = new SolidColorBrush(Color.FromArgb(70, 91, 205, 230)),
            StrokeThickness = 1
        };
        canvas.Children.Add(equator);

        var source = new Point(cx - radius * 1.95, cy + radius * 0.42);
        var broker = new Point(cx - radius * 0.95, cy - radius * 1.28);
        var relay = new Point(cx + radius * 1.55, cy - radius * 0.12);

        void AddRoute(Point start, Point end, byte alpha, double thickness)
        {
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var geometry = new PathGeometry();
            var figure = new PathFigure { StartPoint = start };
            figure.Segments.Add(new BezierSegment(
                new Point(start.X + dx * 0.32, start.Y + dy * 0.05 - radius * 0.42),
                new Point(start.X + dx * 0.72, start.Y + dy * 0.95 - radius * 0.42),
                end, true));
            geometry.Figures.Add(figure);
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = geometry,
                Stroke = new SolidColorBrush(Color.FromArgb(alpha, 55, 210, 242)),
                StrokeThickness = thickness,
                StrokeDashArray = new DoubleCollection { 3, 5 },
                IsHitTestVisible = false
            });
        }
        AddRoute(source, broker, 180, 1.6);
        AddRoute(broker, relay, 190, 1.8);

        void AddNode(Point point, string label, Color color, double size)
        {
            var halo = new Ellipse
            {
                Width = size * 3.2, Height = size * 3.2,
                Fill = new SolidColorBrush(Color.FromArgb(34, color.R, color.G, color.B)),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(halo, point.X - halo.Width / 2);
            Canvas.SetTop(halo, point.Y - halo.Height / 2);
            canvas.Children.Add(halo);
            var dot = new Ellipse
            {
                Width = size, Height = size,
                Fill = new SolidColorBrush(color),
                Stroke = Brushes.White,
                StrokeThickness = 0.8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, point.X - size / 2);
            Canvas.SetTop(dot, point.Y - size / 2);
            canvas.Children.Add(dot);
            var caption = new TextBlock
            {
                Text = label,
                Foreground = new SolidColorBrush(color),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = color, BlurRadius = 9, ShadowDepth = 0, Opacity = 0.65 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(caption, point.X - 30);
            Canvas.SetTop(caption, point.Y + size + 6);
            canvas.Children.Add(caption);
        }

        AddNode(source, "DEVICE", Color.FromRgb(100, 220, 255), 9);
        AddNode(broker, "BROKER", Color.FromRgb(171, 153, 255), 8);
        AddNode(relay, "RELAY", _openRung.IsRunning
            ? Color.FromRgb(101, 230, 194)
            : Color.FromRgb(255, 195, 106), 10);

        var sequence = _openRungVisualPhase * 2.0;
        var activeLeg = Math.Min(1, (int)sequence);
        var localPhase = sequence - activeLeg;
        var points = new[] { source, broker, relay };
        var pulseStart = points[activeLeg];
        var pulseEnd = points[activeLeg + 1];
        var pulse = new Ellipse
        {
            Width = 13, Height = 13,
            Fill = Brushes.White,
            Stroke = new SolidColorBrush(Color.FromRgb(76, 228, 255)),
            StrokeThickness = 2,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromRgb(48, 218, 255), BlurRadius = 18, ShadowDepth = 0, Opacity = 0.95
            },
            IsHitTestVisible = false
        };
        var pulseX = pulseStart.X + (pulseEnd.X - pulseStart.X) * localPhase;
        var pulseY = pulseStart.Y + (pulseEnd.Y - pulseStart.Y) * localPhase
            - Math.Sin(localPhase * Math.PI) * radius * 0.55;
        Canvas.SetLeft(pulse, pulseX - pulse.Width / 2);
        Canvas.SetTop(pulse, pulseY - pulse.Height / 2);
        canvas.Children.Add(pulse);

        var rings = new Ellipse
        {
            Width = radius * 2.35,
            Height = radius * 2.35,
            Stroke = new SolidColorBrush(Color.FromArgb(26, 73, 208, 245)),
            StrokeThickness = 1,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(rings, cx - rings.Width / 2);
        Canvas.SetTop(rings, cy - rings.Height / 2);
        canvas.Children.Add(rings);
        UpdateOpenRungGlobeStatus();
    }

    private async void CdnFeatureButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowOpenRungNodesAsync();
    }

    private void DnsFeatureButton_Click(object sender, RoutedEventArgs e)
    {
        RunDiagnosticsButton_Click(sender, e);
    }

    private void GameFeatureButton_Click(object sender, RoutedEventArgs e)
    {
        if (GameProfileCombo.SelectedItem is not GameProfile)
        {
            MessageBox.Show("请先在游戏档案栏添加或选择游戏，再进行线路分析。",
                "游戏加速诊断", MessageBoxButton.OK, MessageBoxImage.Information);
            GameProfileCombo.Focus();
            return;
        }

        AnalyzeGameRoutesButton_Click(sender, e);
    }

    private void SecurityFeatureButton_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "当前提供的是网络诊断与连接观测，不是杀毒软件。\n\n本程序不会擅自修改 Windows 防火墙、DNS 或路由，也尚未启用 VPN Kill Switch。相关保护功能必须在真实隧道后端接入并完成回滚测试后才能启用。",
            "安全防护 · 当前能力说明", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
