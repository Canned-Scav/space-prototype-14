// SPDX-License-Identifier: AGPL-3.0-or-later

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
    [TestCase(KnightMove.Swords)]
    [TestCase(KnightMove.Split)]
    [TestCase(KnightMove.Corridor)]
    [TestCase(KnightMove.Cross)]
    [TestCase(KnightMove.Flurry)]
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
    public void CrossHasSafeDiagonals()
    {
        var boss = new RoaringKnightComponent { Move = KnightMove.Cross, Aim = new Vector2(1, -3) };
        var hazards = new List<KnightHazard>();
        KnightPatterns.Sample(boss, KnightPatterns.CutTime, hazards);
        Assert.That(hazards.Count, Is.EqualTo(2));
        Assert.That(hazards.All(h => h.Hits(boss.Aim)), Is.True);
        Assert.That(hazards.Any(h => h.Hits(boss.Aim + Vector2.One)), Is.False);
        KnightPatterns.Sample(boss, KnightPatterns.CutTime + 0.25f, hazards);
        Assert.That(hazards.All(h => !h.Hits(boss.Aim)), Is.True);
        KnightPatterns.Sample(boss, KnightPatterns.SlashInterval + KnightPatterns.CutTime + 0.02f, hazards);
        Assert.That(hazards.Count(h => h.Hits(boss.Aim)), Is.EqualTo(2));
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
