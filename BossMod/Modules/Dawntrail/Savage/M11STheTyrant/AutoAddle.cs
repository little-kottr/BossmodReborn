namespace BossMod.Dawntrail.Savage.M11STheTyrant;

// Caster Addle. 24 Japanese Summoner kills on FF Logs (118 Addles, 5 a kill): Crown of Arcadia #1 20, the comets and Crown of
// Arcadia #2 at 1:50-2:10 21, Immortal Reign / One and Only 19, Massive Meteor 16, Fearsome Fireball 9, the last minute 9
// (Crown of Arcadia at 9:36 or the first Heartbreak Kick). The first four and the first Heartbreak Kick fit the 90 s cooldown.
// The second comet cast (stack or spread, the order varies) starts 101 s after the end of Crown of Arcadia #1 and Crown of Arcadia #2
// ends 112 s after it, on a fixed timeline: Addle (15 s) from the start of that comet cast covers both.
// Rows: (cast, occurrence (0 = every time), 0 Addle, usable from, usable to) in seconds relative to the end of the cast.
sealed class M11SMitigation(BossModule module) : Components.AutoMitigation(module,
[
    ((uint)AID.CrownOfArcadia, 1, 0, -4.5f, 0f),
    ((uint)AID.CrownOfArcadia, 1, 0, 101.5f, 112f),
    ((uint)AID.OneAndOnly, 0, 0, -5.5f, 2f),
    ((uint)AID.MassiveMeteor, 0, 0, -4.5f, 1f),
    ((uint)AID.HeartbreakKickTower, 1, 0, -4.5f, 0.5f)
]);
