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
                EncodedCustomLord = EncodedLord(lobby, member, Seat);
                if (String.IsNullOrEmpty(CustomLord)) CustomLord = EncodedCustomLord;
            }

            private static string EncodedSeatData(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member, int seat)
            {
                if (!member.SkirmishMember || seat < 2 || seat > 8) return null;
                string[] encoded = { lobby.AIVDataPlayer2, lobby.AIVDataPlayer3, lobby.AIVDataPlayer4,
                    lobby.AIVDataPlayer5, lobby.AIVDataPlayer6, lobby.AIVDataPlayer7, lobby.AIVDataPlayer8 };
                return encoded[seat - 2];
            }

            // Skip the first three small fields. The profile, portrait and castle payloads
            // can be large, so the lobby checks only copy the name when they need it.
            private static int ProfileStart(string data)
            {
                if (String.IsNullOrEmpty(data)) return -1;
                int start = 0;
                for (int field = 0; field < 3; field++) {
                    int end = data.IndexOf(':', start);
                    if (end < 0) return -1;
                    start = end + 1;
                }
                return start;
            }

            internal static bool HasCustomProfile(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member, int seat)
            {
                string data = EncodedSeatData(lobby, member, seat);
                int start = ProfileStart(data);
                // The game encodes a built-in lord with "X" even if its castle is custom.
                return start >= 0 && data.IndexOf(':', start) - start > 1;
            }

            internal static string EncodedLord(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member, int seat)
            {
                string data = EncodedSeatData(lobby, member, seat);
                int start = ProfileStart(data);
                if (start < 0) return null;
                int profileEnd = data.IndexOf(':', start);
                if (profileEnd < 0) return null;
                int nameStart = profileEnd + 1;
                int nameEnd = data.IndexOf(':', nameStart);
                return nameEnd < 0 ? data.Substring(nameStart) : data.Substring(nameStart, nameEnd-nameStart);
            }

            internal static bool MatchesCustomLord(Platform_Multiplayer.MPLobby lobby, Platform_Multiplayer.MPLobbyMember member, int seat, string name)
            {
                return String.Equals(member.customLordName, name, StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(EncodedLord(lobby, member, seat), name, StringComparison.OrdinalIgnoreCase);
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
