// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Shared._ScavPrototype.RoaringKnight;
using NUnit.Framework;

namespace Content.Tests._ScavPrototype;

[TestFixture]
public sealed class RoaringKnightPatternsTest
{
    [TestCase(KnightMove.Stars)]
    [TestCase(KnightMove.Starfall)]
    [TestCase(KnightMove.RedStars)]
    [TestCase(KnightMove.Swords)]
    [TestCase(KnightMove.Encircle)]
    [TestCase(KnightMove.Volley)]
    [TestCase(KnightMove.Split)]
    [TestCase(KnightMove.Fault)]
    [TestCase(KnightMove.Shatter)]
    [TestCase(KnightMove.Corridor)]
    [TestCase(KnightMove.Wheel)]
    [TestCase(KnightMove.Cross)]
    [TestCase(KnightMove.Flurry)]
    [TestCase(KnightMove.Barrage)]
    [TestCase(KnightMove.Blackout)]
    [TestCase(KnightMove.Vortex)]
    [TestCase(KnightMove.Finish)]
    public void TelegraphAndDodge(KnightMove move)
    {
        var boss = new RoaringKnightComponent { Move = move, Phase = 3, Aim = new Vector2(4, 0), Sequence = 2 };
        var hazards = new List<KnightHazard>();
        var sawPreview = false;
        var sawHit = false;
        for (var tick = 0; tick < KnightPatterns.Duration(move) * 30; tick++)
        {
            KnightPatterns.Sample(boss, tick / 30f, hazards);
            foreach (var shape in hazards)
            {
                if (shape.Age < 0)
                {
                    sawPreview = true;
                    Assert.That(shape.Hits(shape.Center), Is.False);
                }
                else
                {
                    Assert.That(sawPreview, Is.True, "An attack started without warning");
                    Assert.That(shape.Hits(shape.Center), Is.True);
                    sawHit = true;
                }
            }

            // Even on the strongest phase there should be room to evade within a short sprint.
            var safe = false;
            for (var x = -3; x <= 3 && !safe; x++)
            for (var y = -3; y <= 3 && !safe; y++)
            {
                var point = boss.Aim + new Vector2(x, y);
                safe = !hazards.Any(h => h.Hits(point));
            }
            Assert.That(safe, Is.True, $"No safe position during {move} at tick {tick}");
        }

        Assert.That(sawHit, Is.True);
    }

    [Test]
    public void BarrageHasSixFansThenOneRotatingBlade()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.Barrage, Aim = new Vector2(3, -1) };
        var hazards = new List<KnightHazard>();
        for (var i = 0; i < 6; i++)
        {
            var t = i * KnightPatterns.SlashInterval + KnightPatterns.CutTime;
            KnightPatterns.Sample(boss, t - 0.1f, hazards);
            Assert.That(hazards.All(h => !h.Hits(boss.Aim)), Is.True);
            KnightPatterns.Sample(boss, t + 0.04f, hazards);
            Assert.That(hazards.Count(h => h.Hits(boss.Aim)), Is.EqualTo(i == 0 ? 3 : 4));
        }
        KnightPatterns.Sample(boss, KnightPatterns.SpinHit, hazards);
        Assert.That(hazards.Single().Hits(boss.Aim + Vector2.UnitY * 3), Is.True);
        KnightPatterns.Sample(boss, KnightPatterns.SpinHit + 0.43f, hazards);
        Assert.That(hazards.Single().Hits(boss.Aim + Vector2.UnitY * 3), Is.False);
        Assert.That(hazards.Single().Hits(boss.Aim + Vector2.UnitX * 3), Is.True);
        KnightPatterns.Sample(boss, KnightPatterns.SpinEnd + 0.05f, hazards);
        Assert.That(hazards, Is.Empty);
    }

    [Test]
    public void CrossBuildsFromOneToFourBlades()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.Cross, Aim = new Vector2(1, -3) };
        var hazards = new List<KnightHazard>();
        KnightPatterns.Sample(boss, KnightPatterns.CutTime, hazards);
        Assert.That(hazards.Count, Is.EqualTo(1));
        Assert.That(hazards.All(h => h.Hits(boss.Aim)), Is.True);
        Assert.That(hazards.Any(h => h.Hits(boss.Aim + Vector2.One)), Is.False);
        KnightPatterns.Sample(boss, KnightPatterns.CutTime + 0.25f, hazards);
        Assert.That(hazards.All(h => !h.Hits(boss.Aim)), Is.True);
        KnightPatterns.Sample(boss, KnightPatterns.SlashInterval + KnightPatterns.CutTime + 0.02f, hazards);
        Assert.That(hazards.Count(h => h.Hits(boss.Aim)), Is.EqualTo(2));
        KnightPatterns.Sample(boss, 5 * KnightPatterns.SlashInterval + KnightPatterns.CutTime + 0.02f, hazards);
        Assert.That(hazards.Count(h => h.Hits(boss.Aim)), Is.EqualTo(4));
    }

    [Test]
    public void KnightsOrbitWhileAnotherCharges()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.Encircle, Aim = new Vector2(3, -1) };
        var hazards = new List<KnightHazard>();
        KnightPatterns.Sample(boss, 1.1f, hazards);
        var escorts = hazards.Where(h => h.Effect == KnightEffect.OrbitSword).ToArray();
        Assert.That(escorts, Has.Length.EqualTo(6));
        Assert.That(hazards.Any(h => h.Effect == KnightEffect.Sword && h.Hits(boss.Aim)), Is.True);
        Assert.That(escorts.All(h => !h.Hits(boss.Aim)), Is.True);
        KnightPatterns.Sample(boss, 3.2f, hazards);
        var inner = hazards.First(h => h.Effect == KnightEffect.OrbitSword);
        Assert.That(Vector2.Distance(inner.Center, boss.Aim), Is.LessThan(Vector2.Distance(escorts[0].Center, boss.Aim)));
        Assert.That(Vector2.Dot(inner.Direction, escorts[0].Direction), Is.LessThan(0));
    }

    [Test]
    public void VolleyKeepsEachAnnouncedLine()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.Volley, Aim = new Vector2(3, 0) };
        var hazards = new List<KnightHazard>();
        KnightPatterns.Sample(boss, 0.24f, hazards);
        var first = hazards.Single();
        boss.FollowupAims = [new Vector2(1, 2)];
        KnightPatterns.Sample(boss, 0.65f, hazards);
        Assert.That(hazards, Has.Count.EqualTo(2));
        Assert.That(hazards[0].Center, Is.EqualTo(first.Center));
        Assert.That(Vector2.Distance(hazards[1].Center, boss.FollowupAims[0]), Is.EqualTo(5.65f).Within(0.01f));
    }

    [TestCase(KnightMove.Fault, 2)]
    [TestCase(KnightMove.Shatter, 0)]
    public void HorizontalRiftSendsDiamondsUpAndDown(KnightMove move, int index)
    {
        var boss = new RoaringKnightComponent { Move = move };
        var hazards = new List<KnightHazard>();
        var hit = index * KnightPatterns.TearInterval(move) + KnightPatterns.CutTime;
        KnightPatterns.Sample(boss, hit + 0.04f, hazards);
        Assert.That(hazards.Single(h => h.Effect == KnightEffect.Cut).Direction, Is.EqualTo(Vector2.UnitX));
        KnightPatterns.Sample(boss, hit + 0.7f, hazards);
        Assert.That(hazards.Any(h => h.Direction.Y > 0.99f && h.Hits(h.Center)), Is.True);
        Assert.That(hazards.Any(h => h.Direction.Y < -0.99f && h.Hits(h.Center)), Is.True);
    }

    [Test]
    public void WheelRotatesAndThrowsTheBlades()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.Wheel };
        var hazards = new List<KnightHazard>();
        KnightPatterns.Sample(boss, 2.45f, hazards);
        Assert.That(hazards.Any(h => h.Effect == KnightEffect.ClosingBlade), Is.True);
        Assert.That(hazards.All(h => MathF.Abs(h.Direction.X) > 0.99f), Is.True);
        KnightPatterns.Sample(boss, KnightPatterns.SkewerTime - 0.2f, hazards);
        Assert.That(hazards.Count(h => h.Effect == KnightEffect.Skewer && h.Age < 0), Is.EqualTo(10));
        KnightPatterns.Sample(boss, KnightPatterns.SkewerTime + 0.3f, hazards);
        Assert.That(hazards.All(h => h.Hits(h.Center)), Is.True);
    }

    [Test]
    public void RedShardsLockBeforeFlyingBack()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.RedStars, Aim = new Vector2(3, 0) };
        var hazards = new List<KnightHazard>();
        var target = new Vector2(4, 2);
        boss.FollowupAims = [target];
        KnightPatterns.Sample(boss, KnightPatterns.RecallTime + 0.1f, hazards);
        var preview = hazards.First(h => h.Effect == KnightEffect.ScarletShard);
        Assert.That(preview.Age, Is.LessThan(0));
        Assert.That(Vector2.Dot(preview.Direction, Vector2.Normalize(target - preview.Center)), Is.GreaterThan(0.99f));
        KnightPatterns.Sample(boss, KnightPatterns.RecallTime + 0.75f, hazards);
        Assert.That(hazards.Any(h => h.Effect == KnightEffect.ScarletShard && h.Age > 0), Is.True);
        Assert.That(hazards.Any(h => h.Effect == KnightEffect.ScarletShard && h.Age < 0), Is.True);
    }

    [Test]
    public void FinaleFreezesAndBursts()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.Vortex, Phase = 3, Aim = new Vector2(4, 0) };
        var hazards = new List<KnightHazard>();
        KnightPatterns.Sample(boss, KnightPatterns.FreezeTime + 0.1f, hazards);
        var frozen = hazards.Select(h => h.Center).ToArray();
        Assert.That(frozen, Has.Length.EqualTo(10));
        KnightPatterns.Sample(boss, KnightPatterns.NovaBurstTime - 0.1f, hazards);
        Assert.That(hazards.Select(h => h.Center), Is.EqualTo(frozen));
        Assert.That(hazards.All(h => !h.Hits(h.Center)), Is.True);
        KnightPatterns.Sample(boss, KnightPatterns.NovaBurstTime + 0.1f, hazards);
        Assert.That(hazards.Count(h => h.Effect == KnightEffect.Shard), Is.EqualTo(80));
        Assert.That(hazards.Count(h => h.Effect == KnightEffect.Nova), Is.EqualTo(10));
    }
}
