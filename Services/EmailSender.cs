using System.Net;
using System.Net.Mail;

namespace RajuTentHouse.API.Services;

public interface IEmailSender { Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default); }

public sealed class SmtpEmailSender(IConfiguration configuration, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
    {
        var host = configuration["Smtp:Host"];
        var from = configuration["Smtp:From"];
        var username = configuration["Smtp:Username"];
        var password = configuration["Smtp:Password"];
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
            throw new InvalidOperationException("SMTP is not configured. Configure Smtp:Host and Smtp:From before enabling email flows.");
        using var message = new MailMessage(from, to, subject, htmlBody) { IsBodyHtml = true };
        using var client = new SmtpClient(host, configuration.GetValue<int?>("Smtp:Port") ?? 587)
        {
            EnableSsl = configuration.GetValue<bool?>("Smtp:EnableSsl") ?? true,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = 15000
        };
        if (!string.IsNullOrWhiteSpace(username)) client.Credentials = new NetworkCredential(username, password);
        cancellationToken.ThrowIfCancellationRequested();
        await client.SendMailAsync(message);
        logger.LogInformation("Transactional email sent to {RecipientDomain}", to.Split('@').LastOrDefault());
    }
}
