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
    OrbitSword,
    ClosingBlade,
    Skewer,
    ScarletShard,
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

public static partial class KnightPatterns
{
    public const float CutTime = 0.87f;
    public const float FinalCutTime = 0.81f;
    public const float StarBurstTime = 4.65f;
    public const float VortexRoarTime = 11.7f;
    public const float FreezeTime = 17.9f;
    public const float NovaBurstTime = 19.25f;
    public const float SwordTime = 0.85f;
    public const float SlashInterval = 1.12f;
    public const int BarrageSwings = 6;
    public const float SpinStart = BarrageSwings * SlashInterval;
    public const float SpinHit = SpinStart + CutTime;
    public const float SpinEnd = SpinHit + 2.8f;
    public const float BlackoutHit = 1.05f;

    public static float Duration(KnightMove move) => move switch
    {
        KnightMove.Awaken => 4.2f,
        KnightMove.Enrage => 2.15f,
        KnightMove.Stars => 6.35f,
        KnightMove.Starfall => 7.2f,
        KnightMove.RedStars => 9.65f,
        KnightMove.Swords or KnightMove.Encircle or KnightMove.Volley =>
            (DashCount(move) - 1) * DashInterval(move) + SwordTime + 0.8f,
        KnightMove.Split or KnightMove.Fault or KnightMove.Shatter =>
            (TearCount(move) - 1) * TearInterval(move) + CutTime + 1.55f,
        KnightMove.Corridor or KnightMove.Wheel => SkewerTime + 1.12f,
        KnightMove.Cross or KnightMove.Flurry => BarrageSwings * SlashInterval + 0.2f,
        KnightMove.Barrage => SpinEnd + 0.35f,
        KnightMove.Blink => 1.05f,
        KnightMove.Vortex => 20.65f,
        KnightMove.Finish => 2.25f,
        KnightMove.Blackout => BlackoutHit + 1.1f,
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

            case KnightMove.Starfall or KnightMove.RedStars:
                StarWaves(boss, output, time, angle);
                break;
            case KnightMove.Swords or KnightMove.Encircle or KnightMove.Volley:
                SwordWaves(boss, output, time);
                break;
            case KnightMove.Split or KnightMove.Fault or KnightMove.Shatter:
                Tears(boss, output, time);
                break;
            case KnightMove.Corridor or KnightMove.Wheel:
                SwordCorridor(boss, output, time);
                break;

            case KnightMove.Cross:
            case KnightMove.Flurry:
                var swing = Swing(time);
                var elapsed = time - swing * SlashInterval;
                var rays = boss.Move == KnightMove.Cross
                    ? 1 + (swing + 1) / 2
                    : swing == 0 ? 3 : 4;
                for (var i = 0; i < rays; i++)
                {
                    var line = SwingAngle(boss, time) + i * MathF.PI / rays;
                    Cut(output, aim, Unit(line), elapsed - CutTime, 0.4f);
                }
                break;

            case KnightMove.Barrage:
                // Six separately aimed fans, then a single sustained rotating blade.
                if (time >= SpinStart)
                {
                    if (time < SpinEnd)
                        output.Add(new(KnightEffect.Cut, aim, Unit(BarrageAngle(boss, time)), 9f, 0.35f, time - SpinHit));
                    break;
                }

                var count = time < SlashInterval ? 3 : 4;
                var ageInSwing = time % SlashInterval - CutTime;
                for (var i = 0; i < count; i++)
                    Cut(output, aim, Unit(BarrageAngle(boss, time) + i * MathF.PI / count), ageInSwing, 0.32f);
                break;

            case KnightMove.Vortex:
                Vortex(output, time, angle);
                break;

            case KnightMove.Finish:
                Cut(output, aim, Unit(angle), time - FinalCutTime, 0.92f);
                break;
            case KnightMove.Blackout:
                Cut(output, aim, Vector2.UnitX, time - BlackoutHit, 0.68f);
                break;
        }
    }

    public static float BarrageAngle(RoaringKnightComponent boss, float time)
    {
        if (time >= SpinStart)
            return MathF.PI / 2 + (time - SpinHit) * MathF.Tau / 1.72f;

        var index = (int) (time / SlashInterval);
        var remaining = Math.Max(0, CutTime - time % SlashInterval);
        return boss.Sequence * 0.73f + index * 0.39f + remaining * remaining * (index % 2 == 0 ? 1 : -1);
    }

    public static int Swing(float time) => Math.Min((int) (time / SlashInterval), BarrageSwings - 1);

    public static float SwingAngle(RoaringKnightComponent boss, float time)
    {
        var swing = Swing(time);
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
