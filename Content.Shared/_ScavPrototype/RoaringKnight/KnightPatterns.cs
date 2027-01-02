// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;

namespace Content.Shared._ScavPrototype.RoaringKnight;

public enum KnightEffect : byte
{
    Cut,
    Star,
    Shard,
    Sword,
    Tooth,
    Blade,
    Nova,
}

/// <summary>
/// A capsule in local map units. Negative age is a harmless preview.
/// The renderer and server use the same positions and timing.
/// </summary>
public readonly record struct KnightHazard(
    KnightEffect Effect, Vector2 Center, Vector2 Direction, float HalfLength, float Radius, float Age)
{
    public bool Hits(Vector2 position)
    {
        if (Age < 0)
            return false;

        var delta = position - Center;
        var along = Math.Clamp(Vector2.Dot(delta, Direction), -HalfLength, HalfLength);
        return (delta - Direction * along).LengthSquared() <= Radius * Radius;
    }
}

public static class KnightPatterns
{
    public const float CutTime = 0.87f;
    public const float FinalCutTime = 0.81f;
    public const float StarBurstTime = 4.65f;
    public const float VortexRoarTime = 11.7f;
    public const float FreezeTime = 17.9f;
    public const float NovaBurstTime = 19.25f;
    public const float SwordTime = 0.85f;
    public const float SlashInterval = 1.12f;
    public const float SplitAgainTime = 4.65f;

    public static float Duration(KnightMove move) => move switch
    {
        KnightMove.Awaken => 4.2f,
        KnightMove.Enrage => 2.15f,
        KnightMove.Stars => 6.35f,
        KnightMove.Swords => 4.25f,
        KnightMove.Split => 5.35f,
        KnightMove.Corridor => 7.3f,
        KnightMove.Cross => 2.55f,
        KnightMove.Flurry => 3.7f,
        KnightMove.Blink => 1.05f,
        KnightMove.Vortex => 20.65f,
        KnightMove.Finish => 2.25f,
        KnightMove.Recover => 3.1f,
        KnightMove.Defeated => 1.35f,
        _ => float.PositiveInfinity,
    };

    private static Vector2 Unit(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));

    public static void Sample(RoaringKnightComponent boss, float time, List<KnightHazard> output)
    {
        output.Clear();
        var aim = boss.Aim;
        var angle = MathF.Atan2(aim.Y, aim.X);
        var hard = boss.Phase > 1;

        switch (boss.Move)
        {
            case KnightMove.Stars:
                var spin = boss.Sequence * 0.73f;
                // Fan out from the gauntlet, hang in the air, flash in unison, then shatter.
                for (var i = 0; i < (hard ? 10 : 7); i++)
                {
                    var flight = Math.Clamp((time - 0.35f - 0.18f * i) / 1.55f, 0, 1);
                    if (flight <= 0)
                        continue;
                    var end = i == 0 ? aim : aim + Unit(spin + i * 2.4f) * (i % 2 == 0 ? 2.8f : 4.5f);
                    var center = Vector2.Lerp(Unit(angle) * 0.9f, end, flight * (2 - flight));
                    var age = time - StarBurstTime;
                    if (age < 0.16f)
                        output.Add(new(KnightEffect.Star, center, Vector2.UnitX, 0, 0.78f * flight, age));
                    if (age < 0 || age > 1.65f)
                        continue;

                    for (var j = 0; j < 8; j++)
                    {
                        var dir = Unit(spin + i * 0.45f + j * MathF.Tau / 8);
                        output.Add(new(KnightEffect.Shard, center + dir * (0.4f + age * 4.3f), dir, 0, 0.21f, age));
                    }
                }
                break;

            case KnightMove.Swords:
                // Blades alternate between opposite sides of the target.
                for (var i = 0; i < (hard ? 8 : 6); i++)
                {
                    var age = time - SwordTime - i * (hard ? 0.32f : 0.42f);
                    if (age is < -0.85f or > 1.15f)
                        continue;
                    var dir = Unit(i * MathF.PI / 2);
                    var center = aim + dir * (Math.Max(age, 0) * 10 - 5.5f);
                    output.Add(new(KnightEffect.Sword, center, dir, 0.64f, 0.35f, age));
                }
                break;

            case KnightMove.Split:
                var axis = Unit(SplitAngle(time));
                var normal = new Vector2(-axis.Y, axis.X);
                var slash = time >= SplitAgainTime - CutTime ? SplitAgainTime : CutTime;
                Cut(output, aim, axis, time - slash, 0.55f);
                if (time >= SplitAgainTime)
                    break;
                // Two counter-moving rows of teeth with staggered gaps.
                for (var side = -1; side <= 1; side += 2)
                for (var i = -4; i <= 4; i++)
                {
                    var age = time - 1.1f;
                    var along = (i * 1.95f + (side + 1) * 0.45f + 8 + Math.Max(0, age) * (8 + side * 3f)) % 16 - 8;
                    if (MathF.Abs(along) > 7 || age < -0.6f)
                        continue;
                    var offset = axis * along + normal * (side * (2.1f + 0.65f * MathF.Sin(time * 4 + i)));
                    output.Add(new(KnightEffect.Tooth, aim + offset, axis * side, 0.15f, 0.32f, age));
                }
                break;

            case KnightMove.Corridor:
                // Opposing banks of swords leave a moving passage.
                // The two banks enter from the right and scroll past the player as one lane.
                for (var i = 0; i < 32; i++)
                {
                    var x = 7.5f + i * 0.87f - time * 5.8f;
                    if (MathF.Abs(x) > 8.5f)
                        continue;
                    var gap = MathF.Cos(i * 0.44f) * 1.35f;
                    for (var side = -1; side <= 1; side += 2)
                    {
                        var pos = aim + new Vector2(x, gap + side * 3.25f);
                        output.Add(new(KnightEffect.Blade, pos, -side * Vector2.UnitY, 1.58f, 0.45f, time - 0.85f));
                    }
                }
                break;

            case KnightMove.Cross:
            case KnightMove.Flurry:
                // Pairs of red blades rotate together, lock, strike and reappear at a different angle.
                var swing = Swing(time, boss.Move);
                var elapsed = time - swing * SlashInterval;
                var rays = swing == 2 ? 3 : 2;
                for (var i = 0; i < rays; i++)
                {
                    var line = SwingAngle(boss, time) + i * MathF.PI / rays;
                    Cut(output, aim, Unit(line), elapsed - CutTime, 0.4f);
                }
                break;

            case KnightMove.Vortex:
                Vortex(output, time, angle);
                break;

            case KnightMove.Finish:
                Cut(output, aim, Unit(angle), time - FinalCutTime, 0.92f);
                break;
        }
    }

    public static float SplitAngle(float time) =>
        MathF.PI / 2 + Math.Max(0, CutTime - time) * 0.42f - Math.Clamp(time - 3.65f, 0, 1) * 0.16f;

    public static int Swing(float time, KnightMove move) =>
        Math.Min((int) (time / SlashInterval), move == KnightMove.Cross ? 1 : 2);

    public static float SwingAngle(RoaringKnightComponent boss, float time)
    {
        var swing = Swing(time, boss.Move);
        var remaining = Math.Max(0, CutTime - (time - swing * SlashInterval));
        return boss.Sequence * 0.73f + swing * 0.92f + remaining * remaining * (swing % 2 == 0 ? 1 : -1);
    }

    private static void Vortex(List<KnightHazard> output, float time, float angle)
    {
        // The slow opening spokes become two intertwining streams. The Knight draws
        // its arms in, roars, then fires groups of eight with a rotating gap.
        for (var wave = 0; wave < 6; wave++)
        {
            var age = time - 2.2f - wave * 0.68f;
            if (age is < -0.5f or > 2.7f)
                continue;
            for (var i = 0; i < 6; i++)
                Spoke(output, age, angle + i * MathF.Tau / 6 + wave * 0.24f, 3.6f);
        }

        for (var wave = 0; wave < 34; wave++)
        {
            var age = time - 5.8f - wave * 0.136f;
            if (age is < -0.25f or > 2.42f || time > VortexRoarTime - 0.36f)
                continue;
            var arm = angle + wave * 0.185f + age * 0.28f;
            Spoke(output, age, arm, 4.1f);
            Spoke(output, age, arm + MathF.PI, 4.1f);
        }

        for (var wave = 0; wave < 15; wave++)
        {
            var age = time - VortexRoarTime - 0.15f - wave * 0.345f;
            if (age is < -0.32f or > 2.45f || time >= FreezeTime)
                continue;
            for (var i = 0; i < 8; i++)
            {
                var arm = angle + i * MathF.Tau / 8 - wave * 0.095f;
                Spoke(output, age, arm, 4.2f);
            }
        }

        // The last formation comes to a stop, turns red, then breaks into eight shards per star.
        if (time < FreezeTime - 1.25f)
            return;

        var burst = time - NovaBurstTime;
        for (var i = 0; i < 10; i++)
        {
            var dir = Unit(angle + i * MathF.Tau / 10);
            var radius = (i % 2 == 0 ? 4.6f : 6.1f) * Math.Clamp((time - FreezeTime + 1.25f) / 1.25f, 0, 1);
            var center = dir * radius;
            if (burst < 0.16f)
                output.Add(new(KnightEffect.Nova, center, Vector2.UnitX, 0, 0.72f, burst));
            if (burst < 0)
                continue;
            for (var j = 0; j < 8; j++)
            {
                var ray = Unit(i * 0.3f + j * MathF.Tau / 8);
                output.Add(new(KnightEffect.Shard, center + ray * (0.4f + burst * 4), ray, 0, 0.2f, burst));
            }
        }
    }

    private static void Spoke(List<KnightHazard> output, float age, float angle, float speed)
    {
        var dir = Unit(angle);
        var radius = 1.02f + Math.Max(0, age) * speed;
        output.Add(new(KnightEffect.Star, dir * radius, dir, 0, 0.25f + radius * 0.032f, age));
    }

    private static void Cut(List<KnightHazard> output, Vector2 aim, Vector2 dir, float age, float width)
    {
        if (age < 0.2f)
            output.Add(new(KnightEffect.Cut, aim, dir, 9f, width, age));
    }
}
