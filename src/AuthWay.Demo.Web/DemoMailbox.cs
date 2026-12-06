using System.Collections.Concurrent;
using Microsoft.AspNetCore.Identity.UI.Services;

namespace Kododo.AuthWay.Demo.Web;

/// <summary>Keeps the emails instead of sending them.</summary>
public sealed class DemoMailbox : IEmailSender
{
    private readonly ConcurrentQueue<DemoMail> _mails = new();

    public IReadOnlyList<DemoMail> All => [.. _mails];

    public Task SendEmailAsync(string email, string subject, string htmlMessage)
    {
        _mails.Enqueue(new DemoMail(email, subject, htmlMessage));
        return Task.CompletedTask;
    }
}

public sealed record DemoMail(string To, string Subject, string Html);
