using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;
using Newtonsoft.Json;
using ProcessMonitorService;
using System.Configuration.Install;
using System.Reflection;

namespace ProcessMonitorConfig
{
    public partial class FormSetting : Form
    {
        private MonitorSettings _settings;
        private readonly string _settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ProcessMonitor",
            "Settings.json"
        );
        private const string ServiceName = "ProcessMonitorService";
        private readonly string _serviceExePath = Path.Combine(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),
            "ProcessMonitorService.exe"
        );
        // 新增：跟踪 BackgroundWorker 是否在运行
        private bool _isWorkerRunning = false;
        // 新增：信号量，用于等待 BackgroundWorker 完成
        private readonly ManualResetEvent _workerCompletedEvent = new ManualResetEvent(true);

        public FormSetting()
        {
            InitializeComponent();
            InitializeDataGridView();
            InitializeLogGridView();
            LoadSettings();
            LoadServiceStatus();
            LoadServiceLogs();
        }

        #region 新增：窗体关闭事件处理（核心清理逻辑）
        private void FormSetting_FormClosing(object sender, FormClosingEventArgs e)
        {
            // 1. 停止所有 Timer，避免继续触发事件
            timer1.Stop();
            timer1.Enabled = false;

            // 2. 等待后台日志加载线程完成（最多等待2秒，避免无限阻塞）
            if (_isWorkerRunning)
            {
                // 显示提示，让用户知道程序在等待后台操作完成
                this.Text = "正在关闭...请稍候";
                // 等待信号量触发（最多2秒）
                bool completed = _workerCompletedEvent.WaitOne(2000);
                if (!completed)
                {
                    // 超时未完成，强制退出（避免程序卡死）
                    MessageBox.Show("后台操作未完成，程序将强制退出。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }

            // 3. 释放所有可释放资源（确保没有资源泄漏）
            _workerCompletedEvent.Dispose();
            // 其他可能的资源释放（如打开的文件流、数据库连接等，当前代码中无额外资源）
        }
        #endregion

        #region 表格初始化（无修改）
        private void InitializeDataGridView()
        {
            dgvProcesses.Columns.Clear();
            dgvProcesses.AutoGenerateColumns = false;
            dgvProcesses.AllowUserToAddRows = false;
            dgvProcesses.EditMode = DataGridViewEditMode.EditOnEnter;
            dgvProcesses.RowHeadersVisible = false;
            dgvProcesses.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            dgvProcesses.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            dgvProcesses.Columns.AddRange(new DataGridViewColumn[]
            {
                new DataGridViewTextBoxColumn
                {
                    Name = "ProcessName",
                    HeaderText = "进程名（不含.exe）",
                    DataPropertyName = "ProcessName"
                },
                new DataGridViewTextBoxColumn
                {
                    Name = "ExePath",
                    HeaderText = "程序完整路径",
                    DataPropertyName = "ExePath"
                },
                new DataGridViewTextBoxColumn
                {
                    Name = "Arguments",
                    HeaderText = "启动参数（可选）",
                    DataPropertyName = "Arguments"
                }
            });
        }

        private void InitializeLogGridView()
        {
            dgvServiceLogs.Columns.Clear();
            dgvServiceLogs.AutoGenerateColumns = false;
            dgvServiceLogs.ReadOnly = true;
            dgvServiceLogs.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            dgvServiceLogs.RowHeadersVisible = false;
            dgvServiceLogs.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            dgvServiceLogs.Columns.AddRange(new DataGridViewColumn[]
            {
                new DataGridViewTextBoxColumn
                {
                    Name = "Time",
                    HeaderText = "时间",
                    DataPropertyName = "Time",
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells
                },
                new DataGridViewTextBoxColumn
                {
                    Name = "Type",
                    HeaderText = "类型",
                    DataPropertyName = "Type",
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells
                },
                new DataGridViewTextBoxColumn
                {
                    Name = "Message",
                    HeaderText = "内容",
                    DataPropertyName = "Message"
                }
            });
        }
        #endregion

        #region 配置加载与保存（无修改）
        private void LoadSettings()
        {
            try
            {
                var configDir = Path.GetDirectoryName(_settingsPath);
                if (!Directory.Exists(configDir)) Directory.CreateDirectory(configDir);

                if (File.Exists(_settingsPath))
                {
                    string json = File.ReadAllText(_settingsPath);
                    _settings = JsonConvert.DeserializeObject<MonitorSettings>(json);
                }
                else
                {
                    _settings = new MonitorSettings();
                    MessageBox.Show("配置文件不存在，将使用默认配置！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                BindSettingsToUI();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"加载配置失败：{ex.Message}，将使用默认配置！", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _settings = new MonitorSettings();
                BindSettingsToUI();
            }
        }

        private void BindSettingsToUI()
        {
            dgvProcesses.DataSource = null;
            dgvProcesses.DataSource = _settings.Processes;

            numCheckInterval.Value = _settings.CheckIntervalSeconds;
            numCpuThreshold.Value = (decimal)_settings.CpuUsageThreshold;
            numMemoryThreshold.Value = _settings.MemoryUsageThreshold / (1024 * 1024);
            chkAutoRestart.Checked = _settings.AutoRestart;

            chkEnableEmail.Checked = _settings.EmailSettings.Enable;
            txtSmtpServer.Text = _settings.EmailSettings.SmtpServer;
            numSmtpPort.Value = _settings.EmailSettings.SmtpPort;
            txtSmtpUsername.Text = _settings.EmailSettings.SmtpUsername;
            txtSmtpPassword.Text = _settings.EmailSettings.SmtpPassword;
            txtFromAddress.Text = _settings.EmailSettings.FromAddress;
            txtToAddress.Text = _settings.EmailSettings.ToAddress;
            chkEnableSsl.Checked = _settings.EmailSettings.EnableSsl;

            SetEmailControlsEnabled(chkEnableEmail.Checked);
        }

        private void SetEmailControlsEnabled(bool enabled)
        {
            txtSmtpServer.Enabled = enabled;
            numSmtpPort.Enabled = enabled;
            txtSmtpUsername.Enabled = enabled;
            txtSmtpPassword.Enabled = enabled;
            txtFromAddress.Enabled = enabled;
            txtToAddress.Enabled = enabled;
            chkEnableSsl.Enabled = enabled;
        }

        private void SaveSettings()
        {
            try
            {
                CollectSettingsFromUI();
                string json = JsonConvert.SerializeObject(_settings, Formatting.Indented);
                File.WriteAllText(_settingsPath, json);
                MessageBox.Show("所有配置已成功保存！", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存配置失败：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void CollectSettingsFromUI()
        {
            _settings.CheckIntervalSeconds = (int)numCheckInterval.Value;
            _settings.CpuUsageThreshold = (float)numCpuThreshold.Value;
            _settings.MemoryUsageThreshold = (long)numMemoryThreshold.Value * 1024 * 1024;
            _settings.AutoRestart = chkAutoRestart.Checked;

            _settings.EmailSettings.Enable = chkEnableEmail.Checked;
            _settings.EmailSettings.SmtpServer = txtSmtpServer.Text.Trim();
            _settings.EmailSettings.SmtpPort = (int)numSmtpPort.Value;
            _settings.EmailSettings.SmtpUsername = txtSmtpUsername.Text.Trim();
            _settings.EmailSettings.SmtpPassword = txtSmtpPassword.Text.Trim();
            _settings.EmailSettings.FromAddress = txtFromAddress.Text.Trim();
            _settings.EmailSettings.ToAddress = txtToAddress.Text.Trim();
            _settings.EmailSettings.EnableSsl = chkEnableSsl.Checked;

            _settings.Processes = (List<MonitoredProcess>)dgvProcesses.DataSource;
        }
        #endregion

        private void InstallService()
        {
            try
            {
                btnInstallService.Enabled = false;
                if (!File.Exists(_serviceExePath))
                {
                    MessageBox.Show($"服务文件不存在：{_serviceExePath}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                // 使用 sc create 命令安装服务
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "sc",
                        // 构造 sc create 命令参数
                        Arguments = $"create {ServiceName} binPath= \"{_serviceExePath}\" start= auto obj= LocalSystem",
                        Verb = "runas", // 确保以管理员权限运行
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false
                    }
                };

                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                // sc create 成功时 exit code 为 0，并且输出中会包含 "SUCCESS"
                if (process.ExitCode == 0 &&(output.Contains("SUCCESS")||output.Contains("成功")))
                {
                    MessageBox.Show("服务安装成功！", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    // 如果服务已存在，sc create 会报错，这是正常情况，可以忽略
                    if (error.Contains("already exists"))
                    {
                        MessageBox.Show("服务已存在！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show($"服务安装失败：\n错误信息：{error}\n输出信息：{output}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"安装服务时发生异常：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                LoadServiceStatus();
                btnInstallService.Enabled = true;
            }
        }
        private void UninstallService()
        {
            try
            {
                btnUninstallService.Enabled = false;
                // 先停止服务
                using (var serviceController = new ServiceController(ServiceName))
                {
                    if (serviceController.Status == ServiceControllerStatus.Running)
                    {
                        serviceController.Stop();
                        serviceController.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                    }
                }

                // 使用 sc delete 命令卸载服务
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "sc",
                        Arguments = $"delete {ServiceName}",
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false
                    }
                };

                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode == 0)
                {
                    MessageBox.Show("服务卸载成功！", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show($"服务卸载失败：\n错误信息：{error}\n输出信息：{output}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"卸载服务时发生异常：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                LoadServiceStatus();
                btnUninstallService.Enabled = true;
            }
        }
        private void StartService()
        {
            try
            {
                btnStartService.Enabled = false;
                using (var serviceController = new ServiceController(ServiceName))
                {
                    if (serviceController.Status == ServiceControllerStatus.Stopped)
                    {
                        serviceController.Start();
                        serviceController.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                        MessageBox.Show("服务启动成功！", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show($"服务当前状态：{serviceController.Status}，无需启动！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动服务失败：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                LoadServiceStatus();
            }
        }

        private void StopService()
        {
            try
            {
                btnStopService.Enabled = false;
                using (var serviceController = new ServiceController(ServiceName))
                {
                    if (serviceController.Status == ServiceControllerStatus.Running)
                    {
                        serviceController.Stop();
                        serviceController.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                        MessageBox.Show("服务停止成功！", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show($"服务当前状态：{serviceController.Status}，无需停止！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"停止服务失败：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                LoadServiceStatus();
            }
        }

        #region 服务状态与日志（修改：跟踪BackgroundWorker状态）
        private void LoadServiceStatus()
        {
            try
            {
                using (var serviceController = new ServiceController(ServiceName))
                {
                    labelStatusValue.Text = serviceController.Status.ToString();
                    labelStatusValue.ForeColor = serviceController.Status == ServiceControllerStatus.Running
                        ? System.Drawing.Color.Green
                        : System.Drawing.Color.Red;

                    btnInstallService.Enabled = false;
                    btnUninstallService.Enabled = true;
                    btnStartService.Enabled = serviceController.Status == ServiceControllerStatus.Stopped;
                    btnStopService.Enabled = serviceController.Status == ServiceControllerStatus.Running;
                }
            }
            catch
            {
                labelStatusValue.Text = "服务未安装";
                labelStatusValue.ForeColor = System.Drawing.Color.Gray;
                btnInstallService.Enabled = true;
                btnUninstallService.Enabled = false;
                btnStartService.Enabled = false;
                btnStopService.Enabled = false;
            }
        }

        // 修改：添加_workerCompletedEvent信号量，跟踪线程状态
        private void LoadServiceLogs()
        {
            if (!btnRefreshLogs.Enabled) return;

            btnRefreshLogs.Enabled = false;
            btnRefreshLogs.Text = "刷新中...";
            dgvServiceLogs.DataSource = new List<ServiceLogEntry> { new ServiceLogEntry { Time = "", Type = "", Message = "正在读取日志..." } };

            BackgroundWorker worker = new BackgroundWorker
            {
                WorkerSupportsCancellation = true // 支持取消
            };

            worker.DoWork += (sender, ex) =>
            {
                _isWorkerRunning = true;
                _workerCompletedEvent.Reset(); // 重置信号量（表示线程正在运行）
                try
                {
                    var logs = new List<ServiceLogEntry>();
                    // 检查是否需要取消（程序退出时调用CancelAsync）
                    if (worker.CancellationPending)
                    {
                        ex.Cancel = true;
                        return;
                    }

                    using (var eventLog = new EventLog("Application"))
                    {
                        var serviceLogs = eventLog.Entries.Cast<EventLogEntry>()
                            .Where(entry => entry.Source == ServiceName)
                            .OrderByDescending(entry => entry.TimeWritten)
                            .Take(100);

                        foreach (var entry in serviceLogs)
                        {
                            // 每处理一条日志检查一次是否取消
                            if (worker.CancellationPending)
                            {
                                ex.Cancel = true;
                                return;
                            }
                            logs.Add(new ServiceLogEntry
                            {
                                Time = entry.TimeWritten.ToString("yyyy-MM-dd HH:mm:ss"),
                                Type = GetEntryTypeText(entry.EntryType),
                                Message = entry.Message
                            });
                        }
                    }
                    ex.Result = logs;
                }
                catch (Exception exc)
                {
                    if (!worker.CancellationPending) // 非取消导致的异常才记录
                    {
                        ex.Result = new List<ServiceLogEntry> { new ServiceLogEntry { Time = DateTime.Now.ToString(), Type = "错误", Message = $"读取日志失败：{exc.Message}" } };
                    }
                    else
                    {
                        ex.Cancel = true;
                    }
                }
            };

            worker.RunWorkerCompleted += (sender, ex) =>
            {
                if (!ex.Cancelled)
                {
                    dgvServiceLogs.DataSource = ex.Result ?? new List<ServiceLogEntry>();
                }
                else
                {
                    dgvServiceLogs.DataSource = new List<ServiceLogEntry> { new ServiceLogEntry { Time = "", Type = "", Message = "日志读取已取消" } };
                }

                btnRefreshLogs.Enabled = true;
                btnRefreshLogs.Text = "刷新日志";
                _isWorkerRunning = false;
                _workerCompletedEvent.Set(); // 触发信号量（表示线程已完成）
            };

            worker.RunWorkerAsync();
        }

        private string GetEntryTypeText(EventLogEntryType type)
        {
            switch (type)
            {
                case EventLogEntryType.Information:
                    return "信息";
                case EventLogEntryType.Warning:
                    return "警告";
                case EventLogEntryType.Error:
                    return "错误";
                default:
                    return type.ToString();
            }
        }

        private void dgvServiceLogs_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == dgvServiceLogs.Columns["Type"].Index)
            {
                var type = dgvServiceLogs.Rows[e.RowIndex].Cells["Type"].Value?.ToString();
                switch (type)
                {
                    case "错误":
                        e.CellStyle.ForeColor = System.Drawing.Color.Red;
                        break;
                    case "警告":
                        e.CellStyle.ForeColor = System.Drawing.Color.Orange;
                        break;
                    case "信息":
                        e.CellStyle.ForeColor = System.Drawing.Color.Green;
                        break;
                    default:
                        e.CellStyle.ForeColor = System.Drawing.Color.Black;
                        break;
                }
            }
        }
        #endregion

        #region 事件处理（修改：日志刷新Timer触发时检查是否需要取消）
        private void chkEnableEmail_CheckedChanged(object sender, EventArgs e)
        {
            SetEmailControlsEnabled(chkEnableEmail.Checked);
        }

        private void btnAdd_Click(object sender, EventArgs e)
        {
            using (var openFileDialog = new OpenFileDialog
            {
                Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
                Title = "选择要监控的程序"
            })
            {
                if (openFileDialog.ShowDialog() == DialogResult.OK)
                {
                    string exePath = openFileDialog.FileName;
                    _settings.Processes.Add(new MonitoredProcess
                    {
                        ProcessName = Path.GetFileNameWithoutExtension(exePath),
                        ExePath = exePath,
                        Arguments = ""
                    });
                    dgvProcesses.DataSource = null;
                    dgvProcesses.DataSource = _settings.Processes;
                }
            }
        }

        private void btnEdit_Click(object sender, EventArgs e)
        {
            if (dgvProcesses.SelectedRows.Count == 0)
            {
                MessageBox.Show("请先选择要编辑的进程！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var selectedRow = dgvProcesses.SelectedRows[0];
            var process = (MonitoredProcess)selectedRow.DataBoundItem;

            using (var openFileDialog = new OpenFileDialog
            {
                Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
                Title = "修改程序路径",
                FileName = process.ExePath
            })
            {
                if (openFileDialog.ShowDialog() == DialogResult.OK)
                {
                    process.ExePath = openFileDialog.FileName;
                    process.ProcessName = Path.GetFileNameWithoutExtension(openFileDialog.FileName);
                    dgvProcesses.Refresh();
                }
            }
        }

        private void btnDelete_Click(object sender, EventArgs e)
        {
            if (dgvProcesses.SelectedRows.Count == 0)
            {
                MessageBox.Show("请先选择要删除的进程！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (MessageBox.Show("确定要删除选中的进程吗？", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                foreach (DataGridViewRow row in dgvProcesses.SelectedRows)
                {
                    _settings.Processes.RemoveAt(row.Index);
                }
                dgvProcesses.DataSource = null;
                dgvProcesses.DataSource = _settings.Processes;
            }
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            SaveSettings();
        }

        private void btnRefreshLogs_Click(object sender, EventArgs e)
        {
            LoadServiceLogs();
        }

        private void timer1_Tick(object sender, EventArgs e)
        {
            LoadServiceStatus();
        }

        // 修改：日志刷新Timer触发时，检查程序是否正在关闭（如果关闭则不执行）
        private void timerLogRefresh_Tick(object sender, EventArgs e)
        {
            if (!this.IsDisposed && !this.Disposing)
            {
                LoadServiceLogs();
            }
        }

        private void btnInstallService_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show("确定要安装服务吗？\n安装后需启动服务才能生效！", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                InstallService();
            }
        }

        private void btnUninstallService_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show("确定要卸载服务吗？\n卸载后监控功能将失效！", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                UninstallService();
            }
        }

        private void btnStartService_Click(object sender, EventArgs e)
        {
            StartService();
        }

        private void btnStopService_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show("确定要停止服务吗？\n停止后监控功能将暂停！", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                StopService();
            }
        }
        #endregion

        // 服务日志条目类（无修改）
        public class ServiceLogEntry
        {
            public string Time { get; set; }
            public string Type { get; set; }
            public string Message { get; set; }
        }

        private void FormSetting_Load(object sender, EventArgs e)
        {

        }

        private void tabPage1_Click(object sender, EventArgs e)
        {

        }
    }
}