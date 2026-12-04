using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NetSpeed.GameBoost.Desktop.Networking;

public sealed record MihomoProfile(string Name, string FilePath);

/// <summary>
/// Manages the official MetaCubeX Mihomo Alpha Windows runtime and local Clash profiles.
/// Subscription URLs are never persisted or written to logs.
/// </summary>
public sealed class MihomoAlphaManager : IDisposable
{
    private const int MaximumProfileBytes = 5 * 1024 * 1024;
    private static readonly HttpClient SubscriptionClient = CreateSubscriptionClient();
    private readonly string _profileRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetSpeed", "GameBoost", "Mihomo", "profiles");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;

    public bool IsRunning => _process is { HasExited: false };
    public string CorePath => Path.Combine(AppContext.BaseDirectory, "Mihomo", "mihomo.exe");

    public IReadOnlyList<MihomoProfile> GetProfiles()
    {
        Directory.CreateDirectory(_profileRoot);
        return Directory.EnumerateFiles(_profileRoot, "*.yaml", SearchOption.TopDirectoryOnly)
            .Select(path => new MihomoProfile(Path.GetFileNameWithoutExtension(path), path))
            .OrderByDescending(profile => File.GetLastWriteTimeUtc(profile.FilePath))
            .ToArray();
    }

    public async Task<MihomoProfile> ImportSubscriptionAsync(string subscriptionUrl, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(subscriptionUrl?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(uri.Host) ||
            IPAddress.TryParse(uri.Host, out var address) && (IPAddress.IsLoopback(address) || IsPrivateAddress(address)))
            throw new InvalidOperationException("订阅地址必须是有效的公网 HTTPS URL。");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("NetSpeed-GameBoost/1.0 Mihomo-Alpha");
        using var response = await SubscriptionClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest)
            throw new InvalidOperationException("订阅服务器返回重定向。为避免订阅地址被转发到非预期主机，本次导入已停止。");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaximumProfileBytes)
            throw new InvalidOperationException("订阅文件超过 5 MB，已拒绝导入。");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > MaximumProfileBytes)
                throw new InvalidOperationException("订阅文件超过 5 MB，已拒绝导入。");
            memory.Write(buffer, 0, read);
        }

        var profileText = Encoding.UTF8.GetString(memory.ToArray()).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (!LooksLikeYamlProfile(profileText))
        {
            try
            {
                var compact = new string(profileText.Where(c => !char.IsWhiteSpace(c)).ToArray());
                profileText = Encoding.UTF8.GetString(Convert.FromBase64String(compact)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("返回内容不是可识别的 Clash/Mihomo YAML 配置或 Base64 YAML 订阅。");
            }
        }

        if (!LooksLikeYamlProfile(profileText))
            throw new InvalidOperationException("订阅内容不包含有效的 Clash/Mihomo 配置字段。");

        Directory.CreateDirectory(_profileRoot);
        var name = "clash-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(_profileRoot, name + ".yaml");
        await File.WriteAllTextAsync(path, profileText, new UTF8Encoding(false), cancellationToken);
        return new MihomoProfile(name, path);
    }

    public async Task ValidateProfileAsync(MihomoProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureCoreAvailable();
        if (!File.Exists(profile.FilePath) || !Path.GetFullPath(profile.FilePath).StartsWith(
                Path.GetFullPath(_profileRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("所选配置文件不在本应用的 Clash 配置目录中。");

        using var process = new Process { StartInfo = CreateCoreStartInfo(profile, testOnly: true), EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException("无法启动 Mihomo Alpha 配置检查进程。");

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new InvalidOperationException("Mihomo 配置检查超时（25 秒）。");
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException("Mihomo Alpha 拒绝此配置。请检查订阅格式、协议字段和内核兼容性；原始配置内容不会写入错误日志。");
    }

    public async Task StartAsync(MihomoProfile profile, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (IsRunning)
                throw new InvalidOperationException("Mihomo 已在运行，请先停止当前配置。");

            await ValidateProfileAsync(profile, cancellationToken);
            var process = new Process { StartInfo = CreateCoreStartInfo(profile, testOnly: false), EnableRaisingEvents = true };
            process.Exited += (_, _) =>
            {
                if (ReferenceEquals(_process, process))
                    _process = null;
            };
            if (!process.Start())
                throw new InvalidOperationException("Mihomo Alpha 启动失败。");

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await Task.Delay(900, cancellationToken);
            if (process.HasExited)
            {
                var exitCode = process.ExitCode;
                process.Dispose();
                throw new InvalidOperationException($"Mihomo Alpha 启动后立即退出（代码 {exitCode}）。配置可能需要 TUN 权限或缺少必要的资源文件。");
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
            if (process is null)
                return;
            _process = null;
            if (process.HasExited)
            {
                process.Dispose();
                return;
            }

            // Give the console process a chance to close cleanly before the bounded fallback.
            try { process.CloseMainWindow(); } catch { }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    await process.WaitForExitAsync(cancellationToken);
                }
                else throw;
            }
            process.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }

    private ProcessStartInfo CreateCoreStartInfo(MihomoProfile profile, bool testOnly)
    {
        var info = new ProcessStartInfo
        {
            FileName = CorePath,
            WorkingDirectory = Path.GetDirectoryName(profile.FilePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("-d");
        info.ArgumentList.Add(Path.GetDirectoryName(profile.FilePath)!);
        if (testOnly) info.ArgumentList.Add("-t");
        info.ArgumentList.Add("-f");
        info.ArgumentList.Add(profile.FilePath);
        return info;
    }

    private void EnsureCoreAvailable()
    {
        if (!File.Exists(CorePath))
            throw new FileNotFoundException("未找到 Mihomo Alpha 内核。请重新安装包含官方 Mihomo Alpha 运行时的 NetSpeed GameBoost 安装包。", CorePath);
    }

    private static bool LooksLikeYamlProfile(string text) =>
        text.Contains("proxies:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("proxy-providers:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("proxy-groups:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("mixed-port:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("socks-port:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("tun:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("rules:", StringComparison.OrdinalIgnoreCase);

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
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
    }

    private static HttpClient CreateSubscriptionClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    public void Dispose()
    {
        _gate.Dispose();
        _process?.Dispose();
    }
}
