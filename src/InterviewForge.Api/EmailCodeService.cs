using System.Net;
using System.Net.Mail;

public sealed class EmailCodeService(IConfiguration configuration, ILogger<EmailCodeService> logger)
{
    public async Task SendAsync(string recipient, string subject, string code, CancellationToken ct)
    {
        var host = configuration["Email:SmtpHost"];
        var from = configuration["Email:From"];
        var username = configuration["Email:SmtpUsername"];
        var password = configuration["Email:SmtpPassword"];
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from) ||
            string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) ||
            password.Contains("REPLACE_WITH", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("SMTP не настроен. Укажите Email:SmtpHost, Email:From, Email:SmtpUsername и Email:SmtpPassword через User Secrets или переменные окружения.");

        var port = configuration.GetValue("Email:SmtpPort", 587);
        using var message = new MailMessage(from, recipient)
        {
            Subject = subject,
            Body = $"Код: {code}\n\nСрок действия кода — 10 минут. Если вы не запрашивали код, проигнорируйте это письмо.",
            IsBodyHtml = false
        };
        using var client = new SmtpClient(host, port)
        {
            EnableSsl = true,
            Credentials = new NetworkCredential(username, password),
            Timeout = 15000
        };
        try { await client.SendMailAsync(message, ct); }
        catch (Exception ex) when (ex is SmtpException or OperationCanceledException)
        {
            logger.LogError("Email delivery failed: {ExceptionType}", ex.GetType().Name);
            throw new InvalidOperationException("Не удалось отправить письмо. Проверьте SMTP-настройки.", ex);
        }
    }
}
