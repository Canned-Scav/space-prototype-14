// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using static Content.Shared._ScavPrototype.RoaringKnight.KnightMove;

namespace Content.Shared._ScavPrototype.RoaringKnight;

public static partial class KnightPatterns
{
    public const float SkewerTime = 7.64f;
    public const float SkewerSpeed = 19f;
    public const float SkewerWarning = 0.78f;
    public const float RecallTime = StarBurstTime + 1.25f;
    public const float RecallInterval = 0.57f;
    public const int RecallWaves = 4;
    private static readonly int[] SwordAngles = [5, 4, 1, 0, 6, 7, 2, 4, 0, 3, 5, 1];

    public static int DashCount(KnightMove move) => move == Volley ? 12 : 8;
    public static float DashInterval(KnightMove move) => move == Volley ? 0.46f : 0.81f;
    public static int TearCount(KnightMove move) => move == Shatter ? 5 : 4;
    public static float TearInterval(KnightMove move) => move == Shatter ? 2.04f : 2.72f;

    // The server takes one sample of the target at the start of each warning.
    // Previously launched rows and projectiles must not turn with the new one.
    public static float NextLockTime(KnightMove move, int captured) => move switch
    {
        Swords or Encircle or Volley when captured + 1 < DashCount(move) => (captured + 1) * DashInterval(move),
        Split or Fault or Shatter when captured + 1 < TearCount(move) => (captured + 1) * TearInterval(move),
        RedStars when captured < RecallWaves => RecallTime + captured * RecallInterval,
        _ => float.PositiveInfinity,
    };

    private static Vector2 Locked(RoaringKnightComponent boss, int wave) =>
        wave > 0 && wave <= boss.FollowupAims.Length ? boss.FollowupAims[wave - 1] : boss.Aim;

    private static void SwordWaves(RoaringKnightComponent boss, List<KnightHazard> output, float time)
    {
        // The small knights first hover outside the lane, flash, then shoot straight through it.
        for (var i = 0; i < DashCount(boss.Move); i++)
        {
            var age = time - i * DashInterval(boss.Move) - SwordTime;
            if (age < -SwordTime || age > 0.55f)
                continue;

            var dir = Unit((SwordAngles[i] + boss.Sequence) * MathF.PI / 4);
            var center = Locked(boss, i) + dir * (Math.Max(age, 0) * 23f - 5.65f);
            output.Add(new(KnightEffect.Sword, center, dir, 0.94f, 0.33f, age));
        }

        if (boss.Move != Encircle)
            return;

        // Six tangible escorts circle the first position and close in while the dashes continue.
        var end = Duration(Encircle) - time;
        var radius = 3.75f + MathF.Cos(time * 0.96f) * 1.1f
            + Math.Max(0, 1 - time) * 4 + Math.Max(0, 0.85f - end) * 7;
        for (var i = 0; i < 6; i++)
        {
            var radial = Unit(i * MathF.Tau / 6 + time * 1.52f);
            var tangent = new Vector2(-radial.Y, radial.X);
            output.Add(new(KnightEffect.OrbitSword, boss.Aim + radial * radius, tangent, 0.82f, 0.3f, time - 0.95f));
        }
    }

    public static int TearIndex(KnightMove move, float time) =>
        Math.Min((int) (time / TearInterval(move)), TearCount(move) - 1);

    public static Vector2 TearCenter(RoaringKnightComponent boss, float time) =>
        Locked(boss, TearIndex(boss.Move, time));

    private static float TearAxis(KnightMove move, int index) => move switch
    {
        Fault when index == 2 => 0,
        Shatter when index % 2 == 0 => 0,
        _ => MathF.PI / 2,
    };

    public static float TearAngle(KnightMove move, float time)
    {
        var index = TearIndex(move, time);
        var remaining = Math.Max(0, CutTime - (time - index * TearInterval(move)));
        return TearAxis(move, index) + remaining * (index % 2 == 0 ? 0.42f : -0.42f);
    }

    private static void Tears(RoaringKnightComponent boss, List<KnightHazard> output, float time)
    {
        var current = TearIndex(boss.Move, time);
        var interval = TearInterval(boss.Move);
        Cut(output, Locked(boss, current), Unit(TearAngle(boss.Move, time)), time - current * interval - CutTime, 0.5f);

        // Each split releases staggered walls of diamonds perpendicular to the seam.
        // Leave the previous wave in flight as the next seam opens on the other axis.
        for (var wave = Math.Max(0, current - 1); wave <= current; wave++)
        {
            var age = time - wave * interval - CutTime - 0.34f;
            if (age < -0.34f || age > 2.25f)
                continue;
            var axis = Unit(TearAxis(boss.Move, wave));
            var normal = new Vector2(-axis.Y, axis.X);
            var center = Locked(boss, wave);
            for (var side = -1; side <= 1; side += 2)
            for (var row = 0; row < 2; row++)
            {
                var advance = 0.65f + Math.Max(0, age) * 4.1f - row * 1.25f;
                if (advance < 0 || advance > 8.5f)
                    continue;
                var gap = ((wave + row + (side + 1) / 2) % 3 - 1) * 2;
                for (var j = -5; j <= 5; j++)
                {
                    if (Math.Abs(j - gap) <= 1)
                        continue;
                    var point = center + normal * (side * advance) + axis * (j * 0.92f + row * 0.3f);
                    output.Add(new(KnightEffect.Tooth, point, normal * side, 0.12f, 0.33f, age));
                }
            }
        }
    }

    private static void SwordCorridor(RoaringKnightComponent boss, List<KnightHazard> output, float time)
    {
        var rotating = boss.Move == Wheel;
        var preview = SkewerTime - SkewerWarning;
        if (time < preview)
        {
            var angle = rotating ? Math.Max(0, time - 0.95f) * 1.07f : 0f;
            var axis = Unit(angle);
            var normal = new Vector2(-axis.Y, axis.X);
            for (var i = 0; i < 42; i++)
            {
                var x = 9 + i * 0.88f - time * 6.35f;
                if (MathF.Abs(x) > 9)
                    continue;
                var gap = MathF.Cos(i * 0.39f) * 1.1f;
                var closing = i % 9 is 3 or 4;
                var squeeze = closing ? Math.Clamp(1 - MathF.Abs(x) / 3, 0, 1) : 0;
                for (var side = -1; side <= 1; side += 2)
                {
                    var y = gap + side * (3.4f - squeeze * 0.78f);
                    var center = boss.Aim + axis * x + normal * y;
                    var effect = closing && MathF.Abs(x) < 4 ? KnightEffect.ClosingBlade : KnightEffect.Blade;
                    output.Add(new(effect, center, -side * normal, 1.58f, 0.43f, time - 0.92f));
                }
            }
            return;
        }

        // Blades scatter along the red diagonals after the passage collapses.
        for (var i = 0; i < 10; i++)
        {
            var age = time - SkewerTime - i % 3 * 0.09f;
            if (age > 0.82f)
                continue;
            var dir = Unit(rotating ? i * 2.4f : (i % 2 == 0 ? 0.57f : -0.57f) + (i % 4 < 2 ? MathF.PI : 0));
            var lane = boss.Aim + new Vector2(-dir.Y, dir.X) * ((i / 2 - 2) * 1.95f);
            var point = lane + dir * (Math.Max(0, age) * SkewerSpeed - 7.5f);
            output.Add(new(KnightEffect.Skewer, point, dir, 1.52f, 0.32f, age));
        }
    }

    private static void StarWaves(RoaringKnightComponent boss, List<KnightHazard> output, float time, float angle)
    {
        // Three fans leave the gauntlet. The nearest stars break first.
        var forward = Unit(angle);
        var across = new Vector2(-forward.Y, forward.X);
        var recall = boss.Move == RedStars;
        for (var i = 0; i < 15; i++)
        {
            var fan = i / 5;
            var slot = i % 5 - 2;
            var flight = Math.Clamp((time - 0.48f - fan * 0.76f - Math.Abs(slot) * 0.15f) / 1.83f, 0, 1);
            if (flight <= 0)
                continue;
            var end = boss.Aim + forward * ((1 - fan) * 2.45f + Math.Abs(slot) * 0.43f)
                + across * (slot * (2.5f - fan * 0.37f) + (fan == 1 ? 0.8f : -0.3f));
            var center = Vector2.Lerp(forward, end, flight * (2 - flight));
            var age = time - StarBurstTime - (2 - fan) * 0.25f;
            if (age < 0.16f)
                output.Add(new(KnightEffect.Star, center, Vector2.UnitX, 0, 0.7f * flight, age));
            if (age < 0)
                continue;

            for (var j = 0; j < 8; j++)
            {
                var ray = Unit(angle + i * 0.41f + j * MathF.Tau / 8);
                var group = (i + j / 2) % RecallWaves;
                var turn = RecallTime + group * RecallInterval;
                var returns = recall && j % 4 == 0;
                if (!returns || time < turn)
                {
                    if (!returns && age > 1.8f)
                        continue;
                    var travel = returns ? Math.Min(age, 0.75f) : age;
                    output.Add(new(KnightEffect.Shard, center + ray * (0.4f + travel * 4.2f), ray, 0, 0.2f, age));
                    continue;
                }

                // Select the player's position once as this group turns red, not on every tick.
                var launch = time - turn - 0.65f;
                if (launch > 1.7f)
                    continue;
                var origin = center + ray * 3.55f;
                var delta = Locked(boss, group + 1) - origin;
                var direction = delta.LengthSquared() < 0.001f ? -ray : Vector2.Normalize(delta);
                var pos = origin + direction * (Math.Max(0, launch) * 7.6f);
                output.Add(new(KnightEffect.ScarletShard, pos, direction, 0.1f, 0.21f, launch));
            }
        }
    }
}
