namespace Kortexio.CodeForge.Harness;

public sealed class SessionContext
{
    public required string Home { get; init; }
    public string? Workspace { get; init; }
    public string? SessionId { get; set; }
}

public static class SessionScope
{
    private static readonly AsyncLocal<SessionContext?> Slot = new();

    public static SessionContext? Current => Slot.Value;

    public static IDisposable Enter(string home, string? workspace = null, string? sessionId = null)
    {
        var previous = Slot.Value;
        Slot.Value = new SessionContext
        {
            Home = home,
            Workspace = workspace,
            SessionId = sessionId,
        };
        return new Pop(previous);
    }

    private sealed class Pop : IDisposable
    {
        private readonly SessionContext? _previous;
        private bool _done;

        public Pop(SessionContext? previous) => _previous = previous;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            Slot.Value = _previous;
        }
    }
}
