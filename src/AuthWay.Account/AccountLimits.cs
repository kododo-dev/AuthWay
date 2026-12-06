using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace Kododo.AuthWay.Account;

/// <summary>
/// Limits the emails that pages send to addresses anybody may type in: to one address, and asked for from one IP
/// address or by one user. Over the limit nothing is sent and the page says the same as always, so that it tells
/// nobody whether an account exists. Also limits the emails being sent at the same time, as they are sent in the
/// background.
/// </summary>
internal sealed class AccountLimits(AccountOptions options) : IDisposable
{
    private const int AtOnce = 4;

    /// <summary>Waiting and being sent; more are dropped.</summary>
    private const int Waiting = 200;

    private readonly PartitionedRateLimiter<string> _addresses = Limiter(options.EmailsPerAddress, options.LimitWindow);
    private readonly PartitionedRateLimiter<string> _clients = Limiter(options.RequestsPerClient, options.LimitWindow);
    private readonly SemaphoreSlim _sending = new(AtOnce);
    private int _waiting;

    /// <summary>Counts an email to the address, asked for in the request; <c>false</c> when it is one too many.</summary>
    public bool TryTake(HttpContext? context, string email) => TryTake(Client(context), email);

    /// <summary>Counts an email to the address, asked for by a signed-in user; <c>false</c> when it is one too many.</summary>
    public bool TryTakeForUser(string userId, string email) => TryTake("user\0" + userId, email);

    /// <summary>Whether the client of the request may still ask for one, without counting it.</summary>
    public bool HasRoom(HttpContext? context) => _clients.GetStatistics(Client(context))?.CurrentAvailablePermits is not 0;

    private bool TryTake(string client, string email)
    {
        // Both count, so that one address cannot be asked for from many places, nor many from one. The address only
        // after the client: a client over its limit must not use up the address of someone else.
        using var fromClient = _clients.AttemptAcquire(client);
        if (!fromClient.IsAcquired)
            return false;
        using var toAddress = _addresses.AttemptAcquire(email.Trim().ToUpperInvariant());
        return toAddress.IsAcquired;
    }

    /// <summary>
    /// The IP address of the request. IPv6 by its /64 network, which one connection usually gets whole; an IPv4
    /// address written as IPv6 as IPv4.
    /// </summary>
    internal static string Client(HttpContext? context) => Client(context?.Connection.RemoteIpAddress);

    internal static string Client(IPAddress? address)
    {
        if (address is null)
            return "";
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>Runs the work in the background, a few at a time; <c>false</c> when too many wait already.</summary>
    public bool TryRun(Func<Task> work)
    {
        if (Interlocked.Increment(ref _waiting) > Waiting)
        {
            Interlocked.Decrement(ref _waiting);
            return false;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await _sending.WaitAsync();
                try
                {
                    await work();
                }
                finally
                {
                    _sending.Release();
                }
            }
            finally
            {
                Interlocked.Decrement(ref _waiting);
            }
        });
        return true;
    }

    public void Dispose()
    {
        _addresses.Dispose();
        _clients.Dispose();
    }

    private static PartitionedRateLimiter<string> Limiter(int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = window,
                QueueLimit = 0,
            }));
}
