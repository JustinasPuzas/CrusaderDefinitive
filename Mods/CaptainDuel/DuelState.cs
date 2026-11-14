internal static class DuelState
{
    // Compare shared engine state in native slot order, omitting each player's UI.
    internal static uint Fingerprint(Battlefield board)
    {
        uint hash=2166136261;
        foreach(var b in board.Buildings()) {
            hash=Mix(hash,b.Id); hash=Mix(hash,b.Owner); hash=Mix(hash,b.Type);
            hash=Mix(hash,b.X); hash=Mix(hash,b.Y); hash=Mix(hash,b.Health);
        }
        foreach(var u in board.Army()) {
            hash=Mix(hash,u.Id); hash=Mix(hash,u.Owner); hash=Mix(hash,u.Type);
            hash=Mix(hash,u.X); hash=Mix(hash,u.Y);
        }
        return hash;
    }
    private static uint Mix(uint hash,int value) { return unchecked((hash^(uint)value)*16777619); }
}
