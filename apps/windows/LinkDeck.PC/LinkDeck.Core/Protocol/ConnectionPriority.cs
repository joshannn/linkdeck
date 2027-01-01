namespace LinkDeck.Core.Protocol;

// Both peers rank the same socket using the dialer's identity and source port.
// Only compare timestamps from the same dialer. No clock sync or wire change.
internal readonly record struct ConnectionPriority(bool PhoneInitiated, long ClientTime, int ClientPort)
{
    internal bool WinsOver(ConnectionPriority other) =>
        (PhoneInitiated, ClientTime, ClientPort).CompareTo(
            (other.PhoneInitiated, other.ClientTime, other.ClientPort)) > 0;
}
