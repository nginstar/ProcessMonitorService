using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ProcessMonitorService
{
    public class ProcessMonitor
    {
        // 配置相关
        private MonitorSettings _settings;
        private readonly string _settingsFilePath;
        private string _settingsHash;
        // 邮件发送器
        private readonly EmailSender _emailSender;

        // 记录高CPU/内存占用的进程（用于持续监控）
        private readonly Dictionary<int, DateTime> _highCpuProcesses = new Dictionary<int, DateTime>();
        private readonly Dictionary<int, DateTime> _highMemoryProcesses = new Dictionary<int, DateTime>();

        // 构造函数：初始化配置路径和邮件发送器
        public ProcessMonitor(string settingsFilePath)
        {
            _settingsFilePath = settingsFilePath ?? throw new ArgumentNullException(nameof(settingsFilePath));
            LoadSettings();
            _emailSender = new EmailSender(_settings.EmailSettings);
        }

        #region 配置加载与保存
        /// <summary>
        /// 加载配置文件（不存在则创建默认配置）
        /// </summary>
        public void LoadSettings()
        {
            try
            {
                // 确保配置目录存在
                var configDir = Path.GetDirectoryName(_settingsFilePath);
                if (!Directory.Exists(configDir))
                {
                    Directory.CreateDirectory(configDir);
                    EventLog.WriteEntry("ProcessMonitorService", $"创建配置目录: {configDir}", EventLogEntryType.Information);
                }

                if (File.Exists(_settingsFilePath))
                {
                    string json = File.ReadAllText(_settingsFilePath);
                    string _settingsHashTemp = ComputeHash(json);
                     _settings = JsonConvert.DeserializeObject<MonitorSettings>(json);
                    if(_settingsHash!= _settingsHashTemp)
                    {
                        _settingsHash = _settingsHashTemp;
                        EventLog.WriteEntry("ProcessMonitorService", "检测到配置变更，配置文件重载成功", EventLogEntryType.Information);
                    }
                    //EventLog.WriteEntry("ProcessMonitorService", "配置文件加载成功", EventLogEntryType.Information);
                }
                else
                {
                    // 生成默认配置并保存
                    _settings = new MonitorSettings();
                    SaveSettings();
                    EventLog.WriteEntry("ProcessMonitorService", $"配置文件不存在，创建默认配置: {_settingsFilePath}", EventLogEntryType.Warning);
                }
            }
            catch (JsonException ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"配置文件格式错误: {ex.Message}", EventLogEntryType.Error);
                _settings = new MonitorSettings(); // 加载失败用默认配置
            }
            catch (IOException ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"配置文件读写错误: {ex.Message}", EventLogEntryType.Error);
                _settings = new MonitorSettings();
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"加载配置失败: {ex.Message}", EventLogEntryType.Error);
                _settings = new MonitorSettings();
            }
        }

        /// <summary>
        /// 计算字符串的哈希值（用于检测配置变更）
        /// </summary>
        /// <param name="json">输入的JSON字符串</param>
        /// <returns>返回计算后的哈希值</returns>
        private string ComputeHash(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                throw new ArgumentNullException(nameof(json), "输入的JSON字符串不能为空");
            }

            using (var sha256 = System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
                byte[] hash = sha256.ComputeHash(bytes);
                return Convert.ToBase64String(hash);
            }
        }

        /// <summary>
        /// 保存配置到文件
        /// </summary>
        public void SaveSettings()
        {
            try
            {
                string json = JsonConvert.SerializeObject(_settings, Formatting.Indented);
                File.WriteAllText(_settingsFilePath, json);
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"保存配置失败: {ex.Message}", EventLogEntryType.Error);
            }
        }
        #endregion

        #region 核心监控逻辑
        /// <summary>
        /// 检查所有监控进程的状态，异常时处理（通知+重启）
        /// </summary>
        public async Task CheckAndRestartProcesses()
        {
            if (_settings == null || _settings.Processes == null || !_settings.Processes.Any())
            {
                EventLog.WriteEntry("ProcessMonitorService", "无监控进程配置，跳过检查", EventLogEntryType.Information);
                return;
            }

            foreach (var procConfig in _settings.Processes)
            {
                try
                {
                    // 校验进程配置合法性
                    if (string.IsNullOrEmpty(procConfig.ProcessName))
                    {
                        EventLog.WriteEntry("ProcessMonitorService", "进程名不能为空，跳过该配置", EventLogEntryType.Warning);
                        continue;
                    }
                    if (string.IsNullOrEmpty(procConfig.ExePath) || !File.Exists(procConfig.ExePath))
                    {
                        EventLog.WriteEntry("ProcessMonitorService", $"进程 '{procConfig.ProcessName}' 路径无效或不存在，跳过监控", EventLogEntryType.Warning);
                        continue;
                    }

                    // 获取正在运行的进程
                    Process[] runningProcesses = Process.GetProcessesByName(procConfig.ProcessName);

                    // 进程未运行：触发异常处理
                    if (runningProcesses.Length == 0)
                    {
                        string message = $"进程 '{procConfig.ProcessName}' 未在运行（路径: {procConfig.ExePath}）";
                        EventLog.WriteEntry("ProcessMonitorService", message, EventLogEntryType.Warning);
                        await HandleProcessException(procConfig, "进程未运行");
                        continue;
                    }

                    // 检查每个运行实例的健康状态
                    foreach (var process in runningProcesses)
                    {
                        await CheckProcessHealth(process, procConfig);
                    }
                }
                catch (Exception ex)
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"监控进程 '{procConfig.ProcessName}' 时发生错误: {ex.Message}", EventLogEntryType.Error);
                }
            }
        }

        /// <summary>
        /// 检查单个进程的健康状态（CPU/内存/无响应）
        /// </summary>
        /// <param name="process">进程实例</param>
        /// <param name="procConfig">进程配置</param>
        private async Task CheckProcessHealth(Process process, MonitoredProcess procConfig)
        {
            try
            {
                if (process.HasExited) return; // 进程已退出，跳过检查

                process.Refresh(); // 刷新进程状态数据

                // 1. CPU占用率检查（持续30秒超过阈值触发）
                float cpuUsage = GetCpuUsage(process);
                if (cpuUsage > _settings.CpuUsageThreshold)
                {
                    if (!_highCpuProcesses.ContainsKey(process.Id))
                    {
                        _highCpuProcesses[process.Id] = DateTime.Now;
                        EventLog.WriteEntry("ProcessMonitorService", $"进程 '{process.ProcessName}' (ID: {process.Id}) CPU占用率过高: {cpuUsage:F2}%，开始监控持续时间", EventLogEntryType.Warning);
                    }
                    else
                    {
                        TimeSpan duration = DateTime.Now - _highCpuProcesses[process.Id];
                        if (duration.TotalSeconds > 30)
                        {
                            string message = $"进程 '{process.ProcessName}' (ID: {process.Id}) CPU占用率过高: {cpuUsage:F2}%，持续{duration.TotalSeconds:F0}秒（阈值: {_settings.CpuUsageThreshold}%）";
                            EventLog.WriteEntry("ProcessMonitorService", message, EventLogEntryType.Error);
                            await HandleProcessException(procConfig, "CPU占用率过高", process);
                            _highCpuProcesses.Remove(process.Id); // 处理后移除记录
                        }
                    }
                }
                else if (_highCpuProcesses.ContainsKey(process.Id))
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"进程 '{process.ProcessName}' (ID: {process.Id}) CPU占用率恢复正常: {cpuUsage:F2}%", EventLogEntryType.Information);
                    _highCpuProcesses.Remove(process.Id); // 恢复正常，移除记录
                }

                // 2. 内存占用检查（持续60秒超过阈值触发）
                long memoryUsage = process.WorkingSet64;
                if (memoryUsage > _settings.MemoryUsageThreshold)
                {
                    if (!_highMemoryProcesses.ContainsKey(process.Id))
                    {
                        _highMemoryProcesses[process.Id] = DateTime.Now;
                        EventLog.WriteEntry("ProcessMonitorService", $"进程 '{process.ProcessName}' (ID: {process.Id}) 内存占用过高: {FormatBytes(memoryUsage)}，开始监控持续时间", EventLogEntryType.Warning);
                    }
                    else
                    {
                        TimeSpan duration = DateTime.Now - _highMemoryProcesses[process.Id];
                        if (duration.TotalSeconds > 60)
                        {
                            string message = $"进程 '{process.ProcessName}' (ID: {process.Id}) 内存占用过高: {FormatBytes(memoryUsage)}，持续{duration.TotalSeconds:F0}秒（阈值: {FormatBytes(_settings.MemoryUsageThreshold)}）";
                            EventLog.WriteEntry("ProcessMonitorService", message, EventLogEntryType.Error);
                            await HandleProcessException(procConfig, "内存占用过高", process);
                            _highMemoryProcesses.Remove(process.Id); // 处理后移除记录
                        }
                    }
                }
                else if (_highMemoryProcesses.ContainsKey(process.Id))
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"进程 '{process.ProcessName}' (ID: {process.Id}) 内存占用恢复正常: {FormatBytes(memoryUsage)}", EventLogEntryType.Information);
                    _highMemoryProcesses.Remove(process.Id); // 恢复正常，移除记录
                }

                // 3. 进程无响应检查（仅带界面程序有效）
                if (!process.Responding)
                {
                    string message = $"进程 '{process.ProcessName}' (ID: {process.Id}) 无响应";
                    EventLog.WriteEntry("ProcessMonitorService", message, EventLogEntryType.Error);
                    await HandleProcessException(procConfig, "进程无响应", process);
                }
            }
            catch (InvalidOperationException ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"进程 '{process.ProcessName}' (ID: {process.Id}) 已退出，无法检查健康状态: {ex.Message}", EventLogEntryType.Warning);
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"检查进程 '{process.ProcessName}' (ID: {process.Id}) 健康状态时发生错误: {ex.Message}", EventLogEntryType.Error);
            }
        }
        #endregion

        #region 异常处理（通知+重启）
        /// <summary>
        /// 处理进程异常：发送邮件通知 + 自动重启（如果配置开启）
        /// </summary>
        /// <param name="procConfig">进程配置</param>
        /// <param name="errorType">异常类型</param>
        /// <param name="process">异常进程（可选）</param>
        private async Task HandleProcessException(MonitoredProcess procConfig, string errorType, Process process = null)
        {
            try
            {
                // 1. 发送邮件通知（如果启用）
                await SendExceptionEmail(procConfig, errorType, process);

                // 2. 自动重启进程（如果配置开启）
                if (_settings.AutoRestart)
                {
                    await RestartProcess(process, procConfig);
                }
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"处理进程 '{procConfig.ProcessName}' 异常时发生错误: {ex.Message}", EventLogEntryType.Error);
            }
        }

        /// <summary>
        /// 发送进程异常邮件通知
        /// </summary>
        private async Task SendExceptionEmail(MonitoredProcess procConfig, string errorType, Process process = null)
        {
            if (!_settings.EmailSettings.Enable)
            {
                EventLog.WriteEntry("ProcessMonitorService", "邮件通知已禁用，跳过发送", EventLogEntryType.Information);
                return;
            }

            try
            {
                string subject = $"【进程监控告警】{procConfig.ProcessName} - {errorType}";
                string body = $@"
                    <!DOCTYPE html>
                    <html>
                    <head><meta charset='UTF-8'><title>进程监控告警</title></head>
                    <body>
                        <h3 style='color:#d9534f;'>进程监控告警</h3>
                        <table border='1' bordercolor='#ddd' cellpadding='8' cellspacing='0' style='border-collapse:collapse;'>
                            <tr><td style='background:#f5f5f5; font-weight:bold;'>进程名</td><td>{procConfig.ProcessName}</td></tr>
                            <tr><td style='background:#f5f5f5; font-weight:bold;'>异常类型</td><td>{errorType}</td></tr>
                            <tr><td style='background:#f5f5f5; font-weight:bold;'>发生时间</td><td>{DateTime.Now:yyyy-MM-dd HH:mm:ss}</td></tr>
                            <tr><td style='background:#f5f5f5; font-weight:bold;'>服务器</td><td>{Environment.MachineName}</td></tr>
                            <tr><td style='background:#f5f5f5; font-weight:bold;'>程序路径</td><td>{procConfig.ExePath}</td></tr>
                            <tr><td style='background:#f5f5f5; font-weight:bold;'>启动参数</td><td>{procConfig.Arguments ?? "无"}</td></tr>
                            {(process != null ? $"<tr><td style='background:#f5f5f5; font-weight:bold;'>进程ID</td><td>{process.Id}</td></tr>" : "")}
                            {(process != null ? $"<tr><td style='background:#f5f5f5; font-weight:bold;'>CPU占用率</td><td>{GetCpuUsage(process):F2}%</td></tr>" : "")}
                            {(process != null ? $"<tr><td style='background:#f5f5f5; font-weight:bold;'>内存占用</td><td>{FormatBytes(process.WorkingSet64)}</td></tr>" : "")}
                        </table>
                    </body>
                    </html>";

                await _emailSender.SendEmailAsync(subject, body);
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"发送进程 '{procConfig.ProcessName}' 异常邮件失败: {ex.Message}", EventLogEntryType.Error);
            }
        }

        /// <summary>
        /// 重启进程（支持带界面程序在用户会话启动）
        /// </summary>
        private async Task RestartProcess(Process process, MonitoredProcess procConfig)
        {
            try
            {
                // 1. 停止当前异常进程（如果仍在运行）
                if (process != null && !process.HasExited)
                {
                    process.Kill();
                    await Task.Delay(2000); // 等待2秒确保进程退出
                    process.Dispose();
                    EventLog.WriteEntry("ProcessMonitorService", $"已终止异常进程 '{procConfig.ProcessName}' (ID: {process.Id})", EventLogEntryType.Information);
                }

                // 2. 验证程序路径有效性
                if (!File.Exists(procConfig.ExePath))
                {
                    string message = $"重启失败：程序路径不存在 - {procConfig.ExePath}";
                    EventLog.WriteEntry("ProcessMonitorService", message, EventLogEntryType.Error);
                    return;
                }

                // 3. 在当前用户会话中启动程序（支持界面显示）
                bool startSuccess = StartProcessInUserSession(procConfig.ExePath, procConfig.Arguments);
                if (startSuccess)
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"已成功重启进程 '{procConfig.ProcessName}'（路径: {procConfig.ExePath}）", EventLogEntryType.Information);
                }
                else
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"重启进程 '{procConfig.ProcessName}' 失败：无法在用户会话中启动", EventLogEntryType.Error);
                }
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"重启进程 '{procConfig.ProcessName}' 失败: {ex.Message}", EventLogEntryType.Error);
            }
        }
        #endregion

        #region 辅助方法
        /// <summary>
        /// 计算进程CPU占用率（精确版）
        /// </summary>
        private float GetCpuUsage(Process process)
        {
            try
            {
                DateTime startTime = DateTime.Now;
                TimeSpan startCpuTime = process.TotalProcessorTime;
                Task.Delay(100).Wait(); // 100ms采样间隔（平衡精度和性能）

                process.Refresh();
                DateTime endTime = DateTime.Now;
                TimeSpan endCpuTime = process.TotalProcessorTime;

                // 计算CPU占用率：(CPU使用时间 / 总时间) * CPU核心数 * 100%
                double cpuUsedMs = (endCpuTime - startCpuTime).TotalMilliseconds;
                double totalMsPassed = (endTime - startTime).TotalMilliseconds;
                float cpuUsage = (float)(cpuUsedMs / (totalMsPassed * Environment.ProcessorCount) * 100);

                return Math.Min(cpuUsage, 100.0f); // 防止计算误差导致超过100%
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"计算CPU占用率失败: {ex.Message}", EventLogEntryType.Warning);
                return 0.0f;
            }
        }

        /// <summary>
        /// 格式化字节数（B/KB/MB/GB/TB）
        /// </summary>
        private string FormatBytes(long bytes)
        {
            if (bytes < 0) return "0 B";

            string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
            int suffixIndex = 0;
            double size = bytes;

            while (size >= 1024 && suffixIndex < suffixes.Length - 1)
            {
                size /= 1024;
                suffixIndex++;
            }

            return $"{size:F2} {suffixes[suffixIndex]}";
        }
        #endregion

        #region Windows API（用户会话启动进程）
        // 进程启动信息结构体
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        // 进程信息结构体
        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        // 安全属性结构体
        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public bool bInheritHandle;
        }

        // API：获取活跃控制台会话ID
        [DllImport("kernel32.dll")]
        private static extern int WTSGetActiveConsoleSessionId();

        // API：打开用户令牌
        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQueryUserToken(int sessionId, out IntPtr hToken);

        // API：复制令牌
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken,
            uint dwDesiredAccess,
            ref SECURITY_ATTRIBUTES lpTokenAttributes,
            int ImpersonationLevel,
            int TokenType,
            out IntPtr phNewToken);

        // API：在指定用户上下文启动进程
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUser(
            IntPtr hToken,
            string lpApplicationName,
            string lpCommandLine,
            ref SECURITY_ATTRIBUTES lpProcessAttributes,
            ref SECURITY_ATTRIBUTES lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        // API：关闭句柄
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        // 常量定义
        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_DUPLICATE = 0x0002;
        private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
        private const int IMPERSONATION_LEVEL_IMPERSONATE = 2;
        private const int TOKEN_TYPE_PRIMARY = 1;
        private const uint CREATE_NEW_CONSOLE = 0x00000010;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        /// <summary>
        /// 在当前活跃用户会话中启动程序（支持带界面显示）
        /// </summary>
        /// <param name="exePath">程序路径</param>
        /// <param name="arguments">启动参数</param>
        /// <returns>是否启动成功</returns>
        private bool StartProcessInUserSession(string exePath, string arguments)
        {
            IntPtr hUserToken = IntPtr.Zero;
            IntPtr hDuplicateToken = IntPtr.Zero;
            PROCESS_INFORMATION pi = new PROCESS_INFORMATION();
            STARTUPINFO si = new STARTUPINFO();
            SECURITY_ATTRIBUTES saProcess = new SECURITY_ATTRIBUTES();
            SECURITY_ATTRIBUTES saThread = new SECURITY_ATTRIBUTES();

            try
            {
                // 1. 获取活跃用户会话ID
                int sessionId = WTSGetActiveConsoleSessionId();
                if (sessionId == -1)
                {
                    EventLog.WriteEntry("ProcessMonitorService", "无法获取活跃用户会话ID（无用户登录）", EventLogEntryType.Error);
                    return false;
                }

                // 2. 打开用户令牌
                if (!WTSQueryUserToken(sessionId, out hUserToken))
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"打开用户令牌失败，错误码: {Marshal.GetLastWin32Error()}", EventLogEntryType.Error);
                    return false;
                }

                // 3. 复制令牌（用于创建进程）
                saProcess.nLength = Marshal.SizeOf(saProcess);
                saThread.nLength = Marshal.SizeOf(saThread);
                if (!DuplicateTokenEx(
                    hUserToken,
                    TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_ASSIGN_PRIMARY,
                    ref saProcess,
                    IMPERSONATION_LEVEL_IMPERSONATE,
                    TOKEN_TYPE_PRIMARY,
                    out hDuplicateToken))
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"复制用户令牌失败，错误码: {Marshal.GetLastWin32Error()}", EventLogEntryType.Error);
                    return false;
                }

                // 4. 配置进程启动信息（指定用户桌面）
                si.cb = Marshal.SizeOf(si);
                si.lpDesktop = @"winsta0\default"; // 默认用户桌面（可见）
                si.wShowWindow = 1; // 显示窗口（0=隐藏，1=正常）

                // 5. 拼接命令行（处理带空格的路径）
                string commandLine = $"\"{exePath}\" {arguments}".Trim();

                // 6. 在用户会话中启动进程
                if (!CreateProcessAsUser(
                    hDuplicateToken,
                    null,
                    commandLine,
                    ref saProcess,
                    ref saThread,
                    false,
                    CREATE_NEW_CONSOLE | CREATE_UNICODE_ENVIRONMENT,
                    IntPtr.Zero,
                    Path.GetDirectoryName(exePath),
                    ref si,
                    out pi))
                {
                    EventLog.WriteEntry("ProcessMonitorService", $"创建进程失败，错误码: {Marshal.GetLastWin32Error()}", EventLogEntryType.Error);
                    return false;
                }

                return true;
            }
            finally
            {
                // 释放资源（避免句柄泄露）
                if (hUserToken != IntPtr.Zero) CloseHandle(hUserToken);
                if (hDuplicateToken != IntPtr.Zero) CloseHandle(hDuplicateToken);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            }
        }
        #endregion

        // 对外提供配置访问
        public MonitorSettings Settings => _settings;
    }
}