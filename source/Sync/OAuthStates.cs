using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>Who started a connection. AniList's redirect carries no Shoko key, so the state proves it.</summary>
public sealed record PendingConnection(int ShokoUserId, string RedirectUri, DateTime ExpiresAt);

public class OAuthStates
{
    private readonly ConcurrentDictionary<string, PendingConnection> _pending = new();

    public string Create(int shokoUserId, string redirectUri)
    {
        foreach (var (key, value) in _pending)
            if (value.ExpiresAt < DateTime.UtcNow)
                _pending.TryRemove(key, out _);

        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _pending[state] = new(shokoUserId, redirectUri, DateTime.UtcNow.AddMinutes(10));
        return state;
    }

    /// <summary>Each state works once.</summary>
    public PendingConnection? Take(string? state)
        => state is not null && _pending.TryRemove(state, out var pending) && pending.ExpiresAt >= DateTime.UtcNow ? pending : null;
}
