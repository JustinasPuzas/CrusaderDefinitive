// Legacy Captain LAN adapter. The shipped Captain mode uses SteamCaptain.
internal sealed class PrivateLobby : AuthenticatedLobby
{
    internal PrivateLobby(bool host,string address,string code,byte[] map)
        : this(host,address,code,map,TeamMatch.Port,DefaultMaxFailedHandshakes,
               DefaultBaseBackoffMs,DefaultPeerBlockMs,DefaultHandshakeDeadlineMs,
               DefaultGlobalBurstLimit,DefaultGlobalBurstWindowMs)
    {
    }

    internal PrivateLobby(bool host,string address,string code,byte[] map,
        int port,int maxFailedHandshakes,int baseBackoffMs,
        int peerBlockMs=DefaultPeerBlockMs,int handshakeDeadlineMs=DefaultHandshakeDeadlineMs,
        int globalBurstLimit=DefaultGlobalBurstLimit,int globalBurstWindowMs=DefaultGlobalBurstWindowMs)
        : base(host,address,host ? GenerateInviteCode() : (code ?? "").Trim().ToLowerInvariant(),
               map,TeamMatch.Protocol,port,maxFailedHandshakes,baseBackoffMs,
               peerBlockMs,handshakeDeadlineMs,globalBurstLimit,globalBurstWindowMs)
    {
    }
}
