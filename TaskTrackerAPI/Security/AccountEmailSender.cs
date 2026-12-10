using System.Net;
using System.Net.Mail;

namespace TaskTrackerAPI.Security;

public class AccountEmailSender(IConfiguration configuration)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(configuration["Smtp:Host"]) &&
        !string.IsNullOrWhiteSpace(configuration["Smtp:From"]) &&
        !string.IsNullOrWhiteSpace(configuration["Frontend:BaseUrl"]);

    public async Task SendAsync(string address, string subject, string body, string? button = null, string? link = null)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("SMTP and frontend URL must be configured.");

        using var message = new MailMessage(configuration["Smtp:From"]!, address, subject, body);
        if (button is not null && link is not null)
        {
            message.Body += $"\n\n{button}: {link}";
            var html = $"<p>{WebUtility.HtmlEncode(body)}</p><p><a style=\"display:inline-block;padding:12px 18px;background:#0052cc;color:#fff;border-radius:6px;text-decoration:none\" href=\"{WebUtility.HtmlEncode(link)}\">{WebUtility.HtmlEncode(button)}</a></p>";
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, System.Text.Encoding.UTF8, "text/html"));
        }
        using var client = new SmtpClient(configuration["Smtp:Host"]!, configuration.GetValue("Smtp:Port", 587))
        {
            EnableSsl = true
        };
        var username = configuration["Smtp:Username"];
        if (!string.IsNullOrWhiteSpace(username))
            client.Credentials = new NetworkCredential(username, configuration["Smtp:Password"]);

        await client.SendMailAsync(message);
    }

    public string Link(string action, string token) =>
        $"{configuration["Frontend:BaseUrl"]!.TrimEnd('/')}/tasks?{action}={Uri.EscapeDataString(token)}";
}
