using System.Collections.Generic;

namespace ProcessMonitorService
{
    public class MonitorSettings
    {
        // 监控配置
        public int CheckIntervalSeconds { get; set; } = 10;
        public bool AutoRestart { get; set; } = true;
        public List<MonitoredProcess> Processes { get; set; } = new List<MonitoredProcess>();

        // 健康检查阈值
        public float CpuUsageThreshold { get; set; } = 90.0f; // CPU 占用率阈值（百分比）
        public long MemoryUsageThreshold { get; set; } = 1024 * 1024 * 1024; // 内存占用阈值（1GB）

        // 邮件通知配置
        public EmailSettings EmailSettings { get; set; } = new EmailSettings();
    }

    public class MonitoredProcess
    {
        public string ProcessName { get; set; }
        public string ExePath { get; set; }
        public string Arguments { get; set; } = ""; // 进程启动参数
    }

    public class EmailSettings
    {
        public bool Enable { get; set; } = false;
        public string SmtpServer { get; set; }
        public int SmtpPort { get; set; } = 587;
        public string SmtpUsername { get; set; }
        public string SmtpPassword { get; set; }
        public string FromAddress { get; set; }
        public string ToAddress { get; set; }
        public bool EnableSsl { get; set; } = true;
    }
}