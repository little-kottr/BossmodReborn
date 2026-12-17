namespace BossMod.Dawntrail.Savage.M11STheTyrant;

// Caster Addle (15 s, 90 s cooldown), timed so that one use covers two attacks wherever the fixed timeline allows it.
// 24 Japanese Summoner kills on FF Logs (118 Addles, 5 a kill): Crown of Arcadia #1 20, the comets and Crown of Arcadia #2 at
// 1:50-2:10 21, Immortal Reign / One and Only 19, Massive Meteor 16, Fearsome Fireball 9, the last minute 9 (half at the
// Two-/Four-way Fireball and Crown of Arcadia at 9:26-9:41, half at the first Heartbreak Kick).
// Hit times from his kills of 12-09 and 12-17 (seconds into the pull, the same in both):
//   Crown #1 10.1 (next party-wide hit 24.7: out of reach, one attack)
//   second comet cast 111.5-116.3, hit 116.3; Crown #2 hit 122.3                            -> both
//   One and Only 241.1 (Powerful Gust 227.0 is 14.1 s earlier: too tight, one attack)
//   Fearsome Fireball hits 300.9 / 310.9 / 320.9 / 330.9; Addle is back at about 323 after One and Only -> the fourth;
//     if it was not used on One and Only, the third cast gets it late enough to cover the fourth as well
//   Massive Meteor cast ends 446.1, five hits 447.5-453.5, tower Explosion 460.1          -> pressed at the end of the cast: both
//   Two-/Four-way Fireball cast 566.5-572.2, Majestic Meteowrath 569.1, fireball 573.3, Crown 581.6 -> pressed early in the cast: all
//   first Heartbreak Kick (five hits 596-604): only if Addle is still unused by then
// Rows: (cast, occurrence (0 = every time), 0 Addle, usable from, usable to) in seconds relative to the end of the cast.
sealed class M11SMitigation(BossModule module) : Components.AutoMitigation(module,
[
    ((uint)AID.CrownOfArcadia, 1, 0, -4.5f, 0f),
    ((uint)AID.CrownOfArcadia, 1, 0, 101.5f, 112f),
    ((uint)AID.OneAndOnly, 0, 0, -5.5f, 2f),
    ((uint)AID.FearsomeFireball, 3, 0, -3.5f, 0.3f),
    ((uint)AID.FearsomeFireball, 4, 0, -4.5f, 0.5f),
    ((uint)AID.MassiveMeteor, 0, 0, -1f, 3f),
    ((uint)AID.FourWayFireballStart, 0, 0, -5.3f, 0.5f),
    ((uint)AID.TwoWayFireballStart, 0, 0, -5.3f, 0.5f),
    ((uint)AID.HeartbreakKickTower, 1, 0, -4.5f, 0.5f)
]);
