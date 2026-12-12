using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Ashgate.Backend.Auth;

// Lets GameServerAuthenticationHandler log a bad GameServers config once per options change instead of on every request.
// It counts change tokens itself: IOptionsMonitor.OnChange never fires for options that fail validation.
public sealed class GameServerKeyErrorLog : IDisposable
{
    private readonly IDisposable[] _registrations;
    private long _generation;
    private long _loggedGeneration = -1;

    public GameServerKeyErrorLog(IEnumerable<IOptionsChangeTokenSource<GameServerOptions>> sources) =>
        _registrations = sources
            .Select(s => ChangeToken.OnChange(s.GetChangeToken, () => Interlocked.Increment(ref _generation)))
            .ToArray();

    // True for the first caller after each options change, false for the rest.
    public bool ShouldLog()
    {
        var current = Interlocked.Read(ref _generation);
        return Interlocked.Exchange(ref _loggedGeneration, current) != current;
    }

    public void Dispose()
    {
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }
    }
}
