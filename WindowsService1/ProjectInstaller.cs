using System.ComponentModel;
using System.Configuration.Install;
using System.ServiceProcess;

namespace ProcessMonitorService
{
    [RunInstaller(true)]
    public partial class ProjectInstaller : Installer
    {
        public ProjectInstaller()
        {
            InitializeComponent();

            // 服务进程配置（本地系统账户，拥有足够权限）
            var serviceProcessInstaller = new ServiceProcessInstaller
            {
                Account = ServiceAccount.LocalSystem
            };

            // 服务配置
            var serviceInstaller = new ServiceInstaller
            {
                ServiceName = "ProcessMonitorService", // 必须与 Service1 中的 ServiceName 一致
                DisplayName = "Process Monitor Service", // 服务列表中显示的名称
                Description = "监控指定进程的运行状态，支持CPU/内存阈值检查、自动重启和邮件通知", // 服务描述
                StartType = ServiceStartMode.Automatic, // 自动启动
                DelayedAutoStart = true // 延迟启动（减少系统启动压力）
            };

            // 添加安装组件
            Installers.Add(serviceProcessInstaller);
            Installers.Add(serviceInstaller);
        }

        private void serviceProcessInstaller1_AfterInstall(object sender, InstallEventArgs e)
        {

        }
    }
}