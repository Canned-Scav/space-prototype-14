// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.IntegrationTests.Tests.Movement;
using Content.Shared._ScavPrototype.RoaringKnight;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Doors.Systems;
using Robust.Shared.GameObjects;
using KnightVisuals = Content.Client._ScavPrototype.RoaringKnight.RoaringKnightSystem;

namespace Content.IntegrationTests.Tests._ScavPrototype;

[TestFixture]
public sealed class RoaringKnightTest : InteractionTest
{
    [TestPrototypes]
    private const string Dummy = @"
- type: entity
  id: KnightTestPlayer
  parent: InteractionTestMob
  components:
  - type: MobState
  - type: MobThresholds
    thresholds:
      0: Alive
      1000: Dead
  - type: Damageable
    damageContainer: Inorganic
";

    protected override string PlayerPrototype => "KnightTestPlayer";

    [Test]
    public async Task Encounter()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        for (var i = 1; i <= 5; i++)
            await SetTile(Plating, SEntMan.GetNetCoordinates(start.Offset(new Vector2(i, 0))), MapData.Grid);

        var wall = await SpawnEntity("WallSolid", start.Offset(new Vector2(2, 0)));
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(4, 0)));
        var boss = SEntMan.GetComponent<RoaringKnightComponent>(uid);
        var player = SEntMan.GetComponent<DamageableComponent>(SPlayer);
        var damage = Server.System<DamageableSystem>();

        Task Strike(int amount) => Server.WaitPost(() => damage.TryChangeDamage(uid,
            new DamageSpecifier { DamageDict = { ["Slash"] = amount } }, ignoreResistances: true, origin: SPlayer));

        await RunSeconds(0.5f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Dormant), "Woke through a wall");
        Assert.That(SEntMan.GetComponent<DamageableComponent>(wall).TotalDamage.Float(), Is.Zero);
        await Server.WaitPost(() => SEntMan.DeleteEntity(wall));
        await RunSeconds(0.6f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Awaken));
        await Strike(100);
        Assert.That(boss.Health, Is.EqualTo(1));
        Assert.That(boss.LastBlock, Is.GreaterThan(boss.Started));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken));
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Stars));
        var clientBoss = CEntMan.GetComponent<RoaringKnightComponent>(Pair.ToClientUid(uid));
        Assert.That(clientBoss.Move, Is.EqualTo(boss.Move));
        Assert.That(clientBoss.Aim, Is.EqualTo(boss.Aim));
        var visuals = Client.System<KnightVisuals>();
        await Client.WaitAssertion(() =>
        {
            visuals.FrameUpdate(0.016f);
            Assert.That(visuals.ActiveKnight, Is.EqualTo(Pair.ToClientUid(uid)));
        });
        Assert.That(player.TotalDamage.Float(), Is.Zero, "A preview dealt damage");
        await RunSeconds(KnightPatterns.StarBurstTime - (float) (STiming.CurTime - boss.Started).TotalSeconds - 0.1f);
        Assert.That(player.TotalDamage.Float(), Is.Zero);
        await RunSeconds(0.25f);
        Assert.That(player.TotalDamage.Float(), Is.EqualTo(14), "Overlapping shards must hit just once");

        await Strike(800);
        Assert.That(boss.LastHit, Is.GreaterThan(boss.LastBlock));
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Enrage));
        Assert.That(boss.Guarded, Is.True);
        await RunSeconds(KnightPatterns.Duration(KnightMove.Enrage) + 0.15f);
        Assert.That(boss.Phase, Is.EqualTo(2));
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Blink));
        await RunSeconds(1.3f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Flurry));
        await Strike(800);
        Assert.That(boss.Phase, Is.EqualTo(3));
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Vortex));
        var health = boss.Health;
        await Strike(500);
        Assert.That(boss.Health, Is.EqualTo(health));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Vortex) + 0.15f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Finish));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Finish));
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Recover));
        await Strike(600);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Defeated));
        await RunSeconds(1.6f);
        Assert.That(SEntMan.EntityExists(uid), Is.False);
        await Client.WaitAssertion(() =>
        {
            visuals.FrameUpdate(0.016f);
            Assert.That(visuals.ActiveKnight, Is.Null);
        });
        Assert.That(SEntMan.EntityQuery<MetaDataComponent>().Count(m =>
            m.EntityPrototype?.ID == "RoaringKnightShadowCrystal"), Is.EqualTo(1));
    }

    [Test]
    public async Task Disengage()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        await SetTile(Plating, SEntMan.GetNetCoordinates(start.Offset(new Vector2(4, 0))), MapData.Grid);
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(4, 0)));
        var boss = SEntMan.GetComponent<RoaringKnightComponent>(uid);
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Stars));
        await Server.WaitPost(() =>
        {
            Server.System<DamageableSystem>().TryChangeDamage(uid,
                new DamageSpecifier { DamageDict = { ["Piercing"] = 100 } }, origin: SPlayer);
            Transform.SetCoordinates(SPlayer, start.Offset(new Vector2(20, 0)));
        });
        Assert.That(boss.Health, Is.LessThan(1));
        await RunSeconds(6.5f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Dormant));
        Assert.That(boss.Health, Is.EqualTo(1));
        await Server.WaitPost(() => Transform.SetCoordinates(SPlayer, start));
        await RunSeconds(0.5f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Awaken));
    }
}

[TestFixture]
public sealed class RoaringKnightHumanTest : MovementTest
{
    protected override bool AddWalls => false;
    protected override int Tiles => 12;

    [Test]
    public async Task PursuesBeyondInitialRange()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(4, 0)));
        var boss = SEntMan.GetComponent<RoaringKnightComponent>(uid);
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Stars));
        // Stay on the same station, but leave both line of sight and attack range.
        var wall = await SpawnEntity("WallSolid", start.Offset(new Vector2(-4, 0)));
        var distant = await SpawnEntity("WallSolid", start.Offset(new Vector2(-8, 0)));
        await Server.WaitPost(() => Transform.SetCoordinates(SPlayer,
            Transform.WithEntityId(start.Offset(new Vector2(-9, 0)), MapData.Grid)));
        await RunSeconds(0.8f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Blink));
        Assert.That(SEntMan.EntityExists(wall), Is.False);
        Assert.That(SEntMan.GetComponent<DamageableComponent>(distant).TotalDamage.Float(), Is.Zero);
        var distance = Vector2.Distance(Transform.GetWorldPosition(uid), Transform.GetWorldPosition(SPlayer));
        Assert.That(distance, Is.InRange(1.3f, 3f));
        await RunSeconds(0.6f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Swords));
    }

    [TestCase("WallSolid")]
    [TestCase("WallReinforced")]
    [TestCase("Window")]
    [TestCase("Barricade")]
    [TestCase("Airlock")]
    public async Task BreachesOnlyThePursuitPath(string prototype)
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(4, 0)));
        var boss = SEntMan.GetComponent<RoaringKnightComponent>(uid);
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        var behind = await SpawnEntity("WallSolid", start.Offset(new Vector2(-2, 0)));
        var obstacle = await SpawnEntity(prototype, start.Offset(new Vector2(2, 0)));
        await RunSeconds(0.2f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Blink));
        Assert.That(SEntMan.EntityExists(obstacle), Is.True, "Broke cover before the blink");
        await RunSeconds(0.6f);
        Assert.That(SEntMan.EntityExists(obstacle), Is.False);
        Assert.That(SEntMan.GetComponent<DamageableComponent>(behind).TotalDamage.Float(), Is.Zero);
    }

    [Test]
    public async Task BreachStopsAtIndestructibleWall()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(5, 0)));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        var first = await SpawnEntity("WallSolid", start.Offset(new Vector2(4, 0)));
        var barrier = await SpawnEntity("WallPlastitaniumIndestructible", start.Offset(new Vector2(3, 0)));
        var last = await SpawnEntity("WallSolid", start.Offset(new Vector2(2, 0)));
        await RunSeconds(0.8f);
        Assert.That(SEntMan.EntityExists(first), Is.False);
        Assert.That(SEntMan.GetComponent<DamageableComponent>(barrier).TotalDamage.Float(), Is.Zero);
        Assert.That(SEntMan.GetComponent<DamageableComponent>(last).TotalDamage.Float(), Is.Zero);
    }

    [Test]
    public async Task RechecksCoverAtImpact()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(5, 0)));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        var wall = await SpawnEntity("WallSolid", start.Offset(new Vector2(2, 0)));
        await RunSeconds(0.2f);
        Assert.That(SEntMan.GetComponent<RoaringKnightComponent>(uid).Move, Is.EqualTo(KnightMove.Blink));
        await Server.WaitPost(() => Transform.SetCoordinates(SPlayer, start.Offset(new Vector2(3, 0))));
        await RunSeconds(0.6f);
        Assert.That(SEntMan.GetComponent<DamageableComponent>(wall).TotalDamage.Float(), Is.Zero);
    }

    [Test]
    public async Task SparesOpeningAirlockOncePassable()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(4, 0)));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        var door = await SpawnEntity("Airlock", start.Offset(new Vector2(2, 0)));
        await Server.WaitPost(() => Server.System<SharedDoorSystem>().StartOpening(door));
        await RunSeconds(0.8f);
        Assert.That(SEntMan.GetComponent<RoaringKnightComponent>(uid).Move, Is.EqualTo(KnightMove.Blink));
        Assert.That(SEntMan.GetComponent<DamageableComponent>(door).TotalDamage.Float(), Is.Zero);
    }

    [Test]
    public async Task ClearsLowObstaclesBetweenAttacks()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(4, 0)));
        var table = await SpawnEntity("Table", start.Offset(new Vector2(2, 0)));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        var boss = SEntMan.GetComponent<RoaringKnightComponent>(uid);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Stars));
        Assert.That(SEntMan.EntityExists(table), Is.True);
        await RunSeconds(KnightPatterns.Duration(KnightMove.Stars) + 0.25f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Blink));
        Assert.That(SEntMan.EntityExists(table), Is.False);
    }

    [Test]
    public async Task BreachLimitsLayers()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(6, 0)));
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        var walls = new EntityUid[4];
        for (var i = 0; i < walls.Length; i++)
            walls[i] = await SpawnEntity("WallSolid", start.Offset(new Vector2(5 - i, 0)));
        await RunSeconds(0.8f);
        foreach (var wall in walls.Take(3))
            Assert.That(SEntMan.EntityExists(wall), Is.False);
        Assert.That(SEntMan.GetComponent<DamageableComponent>(walls[3]).TotalDamage.Float(), Is.Zero);
    }

    [Test]
    public async Task HumanCanDodgeLockedStar()
    {
        var start = SEntMan.GetCoordinates(PlayerCoords);
        var uid = await SpawnEntity("MobRoaringKnight", start.Offset(new Vector2(4, 0)));
        var player = SEntMan.GetComponent<DamageableComponent>(SPlayer);
        await RunSeconds(KnightPatterns.Duration(KnightMove.Awaken) + 0.6f);
        var boss = SEntMan.GetComponent<RoaringKnightComponent>(uid);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Stars));
        var aim = boss.Aim;
        // The second star appears to the left. Dodge towards the boss before the first burst.
        await Server.WaitPost(() => Transform.SetCoordinates(SPlayer, start.Offset(new Vector2(2.6f, 0))));
        await RunSeconds(KnightPatterns.StarBurstTime - (float) (STiming.CurTime - boss.Started).TotalSeconds + 0.08f);
        Assert.That(boss.Aim, Is.EqualTo(aim));
        Assert.That(player.Damage.DamageDict["Piercing"].Float(), Is.Zero);
        await RunSeconds(KnightPatterns.Duration(KnightMove.Stars) - KnightPatterns.StarBurstTime + 0.15f);
        Assert.That(boss.Move, Is.EqualTo(KnightMove.Swords));
        var beforeSwords = player.Damage.DamageDict["Piercing"];
        await RunSeconds(1.9f);
        Assert.That(player.Damage.DamageDict["Piercing"], Is.GreaterThan(beforeSwords));
    }
}
