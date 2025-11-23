using System;
using System.Net;
using System.Net.Mail;
using System.Diagnostics;
using System.Threading.Tasks;

namespace ProcessMonitorService
{
    public class EmailSender
    {
        private readonly EmailSettings _settings;

        public EmailSender(EmailSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public async Task SendEmailAsync(string subject, string body)
        {
            if (!_settings.Enable)
            {
                EventLog.WriteEntry("ProcessMonitorService", "邮件通知已禁用，跳过发送。", EventLogEntryType.Information);
                return;
            }

            try
            {
                using (var smtpClient = new SmtpClient(_settings.SmtpServer, _settings.SmtpPort))
                {
                    smtpClient.Credentials = new NetworkCredential(_settings.SmtpUsername, _settings.SmtpPassword);
                    smtpClient.EnableSsl = _settings.EnableSsl;
                    smtpClient.Timeout = 10000; // 10秒超时

                    using (var mailMessage = new MailMessage(_settings.FromAddress, _settings.ToAddress))
                    {
                        mailMessage.Subject = subject;
                        mailMessage.Body = body;
                        mailMessage.IsBodyHtml = true;
                        mailMessage.BodyEncoding = System.Text.Encoding.UTF8;
                        mailMessage.SubjectEncoding = System.Text.Encoding.UTF8;

                        await smtpClient.SendMailAsync(mailMessage);
                        EventLog.WriteEntry("ProcessMonitorService", $"邮件已成功发送至: {_settings.ToAddress}", EventLogEntryType.Information);
                    }
                }
            }
            catch (Exception ex)
            {
                EventLog.WriteEntry("ProcessMonitorService", $"发送邮件失败: {ex.Message} (内部异常: {ex.InnerException?.Message})", EventLogEntryType.Error);
            }
        }
    }
}