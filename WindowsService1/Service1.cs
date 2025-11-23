using System;
using System.ServiceProcess;
using System.Timers;
using System.IO;
using System.Diagnostics;

namespace ProcessMonitorService
{
    public partial class Service1 : ServiceBase
    {
        private Timer _timer;
        private ProcessMonitor _processMonitor;
        // 配置文件路径（公共目录，服务和配置工具都能访问）
        private readonly string _settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ProcessMonitor",
            "Settings.json"
        );

        public Service1()
        {
            InitializeComponent();

            // 服务基础配置
            this.ServiceName = "ProcessMonitorService";
            this.CanHandlePowerEvent = true;
            this.CanHandleSessionChangeEvent = true;
            this.CanPauseAndContinue = true;
            this.CanShutdown = true;
            this.CanStop = true;

            // 初始化事件日志（如果不存在则创建）
            if (!EventLog.SourceExists("ProcessMonitorService"))
            {
                EventLog.CreateEventSource("ProcessMonitorService", "Application");
            }
            this.EventLog.Source = "ProcessMonitorService";
            this.EventLog.Log = "Application";
        }

        protected override void OnStart(string[] args)
        {
            try
            {
                EventLog.WriteEntry("服务正在启动...", EventLogEntryType.Information);

                // 初始化监控器
                _processMonitor = new ProcessMonitor(_settingsPath);

                // 初始化定时器
                _timer = new Timer
                {
                    Interval = _processMonitor.Settings.CheckIntervalSeconds * 1000,
                    AutoReset = true,
                    Enabled = true
                };
                _timer.Elapsed += async (sender, e) => await Timer_Elapsed(sender, e);
                _timer.Start();

                EventLog.WriteEntry($"服务已启动，监控周期: {_processMonitor.Settings.CheckIntervalSeconds} 秒，监控进程数: {_processMonitor.Settings.Processes.Count}", EventLogEntryType.Information);
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry($"服务启动失败: {ex.Message} (内部异常: {ex.InnerException?.Message})", EventLogEntryType.Error);
                this.Stop(); // 启动失败则停止服务
            }
        }

        private async System.Threading.Tasks.Task Timer_Elapsed(object sender, ElapsedEventArgs e)
        {
            try
            {
                // 暂停定时器，避免并发执行
                _timer.Stop();

                // 重新加载配置（支持动态更新）
                _processMonitor.LoadSettings();
                // 更新定时器间隔（如果配置变更）
                _timer.Interval = _processMonitor.Settings.CheckIntervalSeconds * 1000;

                // 执行监控检查
                await _processMonitor.CheckAndRestartProcesses();
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry($"定时器执行任务时发生错误: {ex.Message}", EventLogEntryType.Error);
            }
            finally
            {
                // 恢复定时器
                if (!_timer.Enabled)
                {
                    _timer.Start();
                }
            }
        }

        protected override void OnStop()
        {
            try
            {
                _timer?.Stop();
                _timer?.Dispose();
                _processMonitor = null;
                EventLog.WriteEntry("服务已停止", EventLogEntryType.Information);
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry($"服务停止时发生错误: {ex.Message}", EventLogEntryType.Error);
            }
        }

        protected override void OnPause()
        {
            _timer?.Stop();
            EventLog.WriteEntry("服务已暂停", EventLogEntryType.Information);
            base.OnPause();
        }

        protected override void OnContinue()
        {
            _timer?.Start();
            EventLog.WriteEntry("服务已恢复运行", EventLogEntryType.Information);
            base.OnContinue();
        }

        protected override void OnShutdown()
        {
            _timer?.Stop();
            _timer?.Dispose();
            EventLog.WriteEntry("服务器正在关机，服务已停止", EventLogEntryType.Information);
            base.OnShutdown();
        }
    }
}