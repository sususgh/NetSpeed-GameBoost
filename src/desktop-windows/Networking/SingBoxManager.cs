using System.Net.Http;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace NetSpeed.GameBoost.Desktop.Networking;

public sealed record SingBoxProfile(string Name, string FilePath);

/// <summary>
/// Runs the official SagerNet sing-box Windows CLI as an independent local core.
/// Profile contents and subscription credentials are never written to application logs.
/// </summary>
public sealed class SingBoxManager : IDisposable
{
    private const int MaximumConfigBytes = 10 * 1024 * 1024;
    private static readonly HttpClient SubscriptionClient = CreateSubscriptionClient();
    private readonly string _profileRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetSpeed", "GameBoost", "SingBox", "profiles");
    private readonly string _dataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetSpeed", "GameBoost", "SingBox", "data");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;

    public bool IsRunning => _process is { HasExited: false };
    public string CorePath => Path.Combine(AppContext.BaseDirectory, "SingBox", "sing-box.exe");

    public IReadOnlyList<SingBoxProfile> GetProfiles()
    {
        Directory.CreateDirectory(_profileRoot);
        return Directory.EnumerateFiles(_profileRoot, "*.json", SearchOption.TopDirectoryOnly)
            .Select(path => new SingBoxProfile(Path.GetFileNameWithoutExtension(path), path))
            .OrderByDescending(profile => File.GetLastWriteTimeUtc(profile.FilePath))
            .ToArray();
    }

    public async Task<SingBoxProfile> ImportFileAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("找不到所选 sing-box JSON 配置文件。", sourcePath);

        var info = new FileInfo(sourcePath);
        if (info.Length <= 0 || info.Length > MaximumConfigBytes)
            throw new InvalidOperationException("配置文件必须大于 0 字节且不超过 10 MB。");

        var bytes = await File.ReadAllBytesAsync(sourcePath, cancellationToken);
        ValidateJsonShape(bytes);
        Directory.CreateDirectory(_profileRoot);
        var name = MakeSafeName(Path.GetFileNameWithoutExtension(sourcePath));
        var destination = MakeUniquePath(name);
        await File.WriteAllBytesAsync(destination, bytes, cancellationToken);
        return new SingBoxProfile(Path.GetFileNameWithoutExtension(destination), destination);
    }

    public async Task<SingBoxProfile> ImportSubscriptionAsync(string subscriptionUrl, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(subscriptionUrl?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(uri.Host) ||
            IPAddress.TryParse(uri.Host, out var address) &&
            (IPAddress.IsLoopback(address) || IsPrivateAddress(address)))
            throw new InvalidOperationException("订阅地址必须是有效的公网 HTTPS URL。");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("NetSpeed-GameBoost/1.0 sing-box");
        using var response = await SubscriptionClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new InvalidOperationException("订阅服务器返回重定向。为避免订阅地址被转发到非预期主机，本次导入已停止。");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaximumConfigBytes)
            throw new InvalidOperationException("订阅文件超过 10 MB，已拒绝导入。");

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > MaximumConfigBytes)
                throw new InvalidOperationException("订阅文件超过 10 MB，已拒绝导入。");
            memory.Write(buffer, 0, read);
        }

        var bytes = memory.ToArray();
        ValidateJsonShape(bytes);
        Directory.CreateDirectory(_profileRoot);
        var destination = MakeUniquePath("sing-box-subscription");
        await File.WriteAllBytesAsync(destination, bytes, cancellationToken);
        return new SingBoxProfile(Path.GetFileNameWithoutExtension(destination), destination);
    }

    public async Task ValidateProfileAsync(SingBoxProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureCoreAvailable();
        EnsureManagedProfile(profile);
        var result = await RunOneShotAsync(
            ["check", "-D", _dataRoot, "-c", profile.FilePath],
            TimeSpan.FromSeconds(30), cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(
                "sing-box 配置检查未通过。请检查协议字段、节点参数和当前内核版本兼容性；为保护凭据，原始配置和命令输出不会显示。");
    }

    public async Task StartAsync(SingBoxProfile profile, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (IsRunning)
                throw new InvalidOperationException("sing-box 已在运行，请先停止当前配置。");

            await ValidateProfileAsync(profile, cancellationToken);
            Directory.CreateDirectory(_dataRoot);
            var requiresElevation = HasTunInbound(profile.FilePath);
            var info = new ProcessStartInfo
            {
                FileName = CorePath,
                WorkingDirectory = Path.GetDirectoryName(profile.FilePath)!,
                UseShellExecute = requiresElevation,
                Verb = requiresElevation ? "runas" : string.Empty,
                CreateNoWindow = true,
                RedirectStandardOutput = !requiresElevation,
                RedirectStandardError = !requiresElevation
            };
            info.ArgumentList.Add("run");
            info.ArgumentList.Add("-D");
            info.ArgumentList.Add(_dataRoot);
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(profile.FilePath);

            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            // Drain output to prevent a full pipe, but deliberately do not persist secrets from core logs.
            if (!requiresElevation)
            {
                process.OutputDataReceived += (_, _) => { };
                process.ErrorDataReceived += (_, _) => { };
            }
            process.Exited += (_, _) =>
            {
                if (ReferenceEquals(_process, process))
                {
                    _process = null;
                    process.Dispose();
                }
            };

            if (!process.Start())
                throw new InvalidOperationException("sing-box 内核启动失败。");

            if (!requiresElevation)
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            await Task.Delay(1000, cancellationToken);
            if (process.HasExited)
            {
                var exitCode = process.ExitCode;
                process.Dispose();
                throw new InvalidOperationException(
                    $"sing-box 启动后立即退出（代码 {exitCode}）。请检查 TUN 权限、驱动和配置。");
            }

            _process = process;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var process = _process;
            if (process is null) return;
            _process = null;

            if (!process.HasExited)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested) throw;
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        // A TUN profile is elevated. If the desktop process cannot terminate it,
                        // request an elevated taskkill and let Windows show the UAC consent prompt.
                        var killerInfo = new ProcessStartInfo
                        {
                            FileName = "taskkill.exe",
                            Arguments = $"/PID {process.Id} /T /F",
                            UseShellExecute = true,
                            Verb = "runas",
                            CreateNoWindow = true
                        };
                        using var killer = Process.Start(killerInfo)
                            ?? throw new InvalidOperationException("无法启动管理员权限的进程清理工具。");
                        await killer.WaitForExitAsync(cancellationToken);
                        if (killer.ExitCode != 0)
                            throw new InvalidOperationException("管理员权限的进程清理失败。");
                    }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    await process.WaitForExitAsync(cancellationToken);
                }
            }
            process.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(int ExitCode, string Output)> RunOneShotAsync(
        IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = CorePath,
            WorkingDirectory = _profileRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = info };
        if (!process.Start()) throw new InvalidOperationException("无法启动 sing-box 配置检查进程。");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(linked.Token);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new InvalidOperationException("sing-box 配置检查超时。");
        }
        // Output is intentionally discarded by callers; it can contain credentials.
        return (process.ExitCode, string.Empty);
    }

    private static bool HasTunInbound(string profilePath)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(profilePath));
        if (!document.RootElement.TryGetProperty("inbounds", out var inbounds) ||
            inbounds.ValueKind != JsonValueKind.Array)
            return false;
        return inbounds.EnumerateArray().Any(inbound =>
            inbound.ValueKind == JsonValueKind.Object &&
            inbound.TryGetProperty("type", out var type) &&
            type.ValueKind == JsonValueKind.String &&
            string.Equals(type.GetString(), "tun", StringComparison.OrdinalIgnoreCase));
    }

    private void EnsureManagedProfile(SingBoxProfile profile)
    {
        var root = Path.GetFullPath(_profileRoot) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(profile.FilePath);
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidOperationException("所选配置文件不在本应用的 sing-box 配置目录中。");
    }

    private void EnsureCoreAvailable()
    {
        if (!File.Exists(CorePath))
            throw new FileNotFoundException(
                "未找到 sing-box Windows 内核。请重新安装包含 sing-box 运行时的 NetSpeed GameBoost 安装包。",
                CorePath);
    }

    private string MakeUniquePath(string name)
    {
        var candidate = Path.Combine(_profileRoot, name + ".json");
        if (!File.Exists(candidate)) return candidate;
        return Path.Combine(_profileRoot, $"{name}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.json");
    }

    private static void ValidateJsonShape(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("outbounds", out var outbounds) ||
                outbounds.ValueKind != JsonValueKind.Array ||
                outbounds.GetArrayLength() == 0)
                throw new InvalidOperationException("这不是可用的 sing-box JSON 配置：必须包含非空 outbounds 数组。");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("配置文件不是有效 JSON。sing-box 使用 JSON 配置；Clash/Mihomo YAML 不能直接导入。");
        }
    }

    private static string MakeSafeName(string name)
    {
        var safe = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(48).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "sing-box-profile" : safe;
    }

    private static bool IsPrivateAddress(IPAddress address)
    {
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                   b[0] == 169 && b[1] == 254 ||
                   b[0] == 172 && b[1] is >= 16 and <= 31 ||
                   b[0] == 192 && b[1] == 168;
        }
        var ipv6 = address.GetAddressBytes();
        var uniqueLocal = ipv6.Length == 16 && (ipv6[0] & 0xfe) == 0xfc;
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || uniqueLocal;
    }

    private static HttpClient CreateSubscriptionClient()
    {
        return new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        }) { Timeout = TimeSpan.FromSeconds(25) };
    }

    public void Dispose()
    {
        _gate.Dispose();
        _process?.Dispose();
    }
}
