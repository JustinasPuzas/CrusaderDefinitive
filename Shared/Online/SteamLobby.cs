using System;
using System.Collections.Generic;
using System.Linq;
using Steamworks;

namespace Crusader.Online
{
    // Capture on the lobby/UI thread before the game leaves the lobby during start.
    public sealed class SteamLobby
    {
        public sealed class Member
        {
            public readonly int Seat, Team;
            public readonly string Name, CustomLord, EncodedCustomLord;
            public readonly bool IsComputer, IsSteamPeer, Ready;
            public readonly CSteamID Id;

            internal Member(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member)
            {
                Id = member.id;
                Seat = lobby.getThisPlayerFromSteamID(Id.m_SteamID);
                Team = lobby.getTeam(member);
                Name = member.Name;
                Ready = member.ready;
                IsSteamPeer = !member.SkirmishMember;
                IsComputer = member.SkirmishMember && !member.SkirmishHumanMember;
                CustomLord = member.customLordName;
                if (member.SkirmishMember && Seat >= 2 && Seat <= 8)
                {
                    string[] encoded = { lobby.AIVDataPlayer2, lobby.AIVDataPlayer3, lobby.AIVDataPlayer4,
                        lobby.AIVDataPlayer5, lobby.AIVDataPlayer6, lobby.AIVDataPlayer7, lobby.AIVDataPlayer8 };
                    string[] fields = (encoded[Seat - 2] ?? "").Split(':');
                    if (fields.Length >= 5) EncodedCustomLord = fields[4];
                    if (String.IsNullOrEmpty(CustomLord)) CustomLord = EncodedCustomLord;
                }
            }
        }

        public readonly CSteamID Id;
        public readonly string Map;
        public readonly int LocalSeat, HostSeat;
        public readonly IList<Member> Members;

        private SteamLobby(Platform_Multiplayer.MPLobby lobby)
        {
            Id = lobby.id;
            Map = lobby.mapName;
            LocalSeat = lobby.getThisPlayerFromSteamID(SteamUser.GetSteamID().m_SteamID);
            HostSeat = lobby.getThisPlayerFromSteamID(SteamMatchmaking.GetLobbyOwner(Id).m_SteamID);
            Members = Array.AsReadOnly(lobby.members.Select(m => new Member(lobby, m)).ToArray());
        }

        public static SteamLobby Capture(Platform_Multiplayer.MPLobby lobby)
        {
            if (lobby == null) throw new ArgumentNullException("lobby");
            return new SteamLobby(lobby);
        }

        public static SteamLobby Current()
        {
            if (!SteamManager.Initialized || Platform_Multiplayer.Instance == null) return null;
            var lobby = Platform_Multiplayer.Instance.GetActiveLobby();
            return lobby == null || !lobby.id.IsValid() ? null : new SteamLobby(lobby);
        }
    }
}
