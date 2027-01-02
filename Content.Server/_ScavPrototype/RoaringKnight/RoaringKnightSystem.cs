// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Server.Destructible;
using Content.Shared._ScavPrototype.RoaringKnight;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Camera;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Effects;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using static Content.Shared._ScavPrototype.RoaringKnight.KnightMove;

namespace Content.Server._ScavPrototype.RoaringKnight;

public sealed class RoaringKnightSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedPhysicsSystem _physics = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly MobStateSystem _mobs = default!;
    [Dependency] private readonly MobThresholdSystem _thresholds = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly DamageableSystem _damage = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;

    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedCameraRecoilSystem _camera = default!;
    [Dependency] private readonly SharedColorFlashEffectSystem _flash = default!;

    private const int MaxObstaclesPerBlink = 3;
    private static readonly KnightMove[] Opening = [Stars, Swords, Split, Corridor, Cross, Blink, Cross];
    private static readonly KnightMove[] Assault = [Blink, Flurry, Corridor, Stars, Cross, Split, Swords, Flurry];
    private readonly HashSet<Entity<ActorComponent>> _nearby = new();
    private readonly List<KnightHazard> _hazards = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoaringKnightComponent, BeforeDamageChangedEvent>(BeforeDamage);
        SubscribeLocalEvent<RoaringKnightComponent, DamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<RoaringKnightComponent, MobStateChangedEvent>(OnStateChanged);
    }

    private void BeforeDamage(Entity<RoaringKnightComponent> ent, ref BeforeDamageChangedEvent args)
    {
        if (!ent.Comp.Guarded || args.Damage.GetTotal() <= 0)
            return;

        args.Cancelled = true;
        if (ent.Comp.Move is Dormant or Defeated ||
            _timing.CurTime - ent.Comp.LastBlock < TimeSpan.FromSeconds(0.26))
            return;

        ent.Comp.LastBlock = _timing.CurTime;
        Dirty(ent);
        Play(ent, "metal_hit_guard", -6);
    }

    private void OnDamage(Entity<RoaringKnightComponent> ent, ref DamageChangedEvent args)
    {
        if (!_thresholds.TryGetPercentageForState(ent, MobState.Dead, args.Damageable.TotalDamage, out var fraction))
            return;

        ent.Comp.Health = Math.Clamp(1f - fraction.Value.Float(), 0f, 1f);
        Dirty(ent);
        if (!args.DamageIncreased || ent.Comp.Move == Defeated ||
            !TryComp<RoaringKnightBrainComponent>(ent, out var brain))
            return;

        if (ent.Comp.Health <= 0)
            return;

        if (_timing.CurTime - ent.Comp.LastHit >= TimeSpan.FromSeconds(0.16))
        {
            ent.Comp.LastHit = _timing.CurTime;
            Play(ent, "hurtb", -1);
        }

        if (ent.Comp.Health <= 0.3f && ent.Comp.Phase < 3)
        {
            ent.Comp.Phase = 3;
            Start((ent, ent.Comp, brain), Vortex, ent.Comp.Aim);
        }
        else if (ent.Comp.Health <= 0.65f && ent.Comp.Phase == 1)
        {
            ent.Comp.Phase = 2;
            ent.Comp.Sequence = 0;
            Start((ent, ent.Comp, brain), Enrage, ent.Comp.Aim);
        }
    }

    private void OnStateChanged(Entity<RoaringKnightComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState == MobState.Dead && ent.Comp.Move != Defeated &&
            TryComp<RoaringKnightBrainComponent>(ent, out var brain))
            Start((ent, ent.Comp, brain), Defeated, Vector2.Zero);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<RoaringKnightComponent, RoaringKnightBrainComponent>();
        while (query.MoveNext(out var uid, out var boss, out var brain))
        {
            if (_timing.CurTime < brain.NextUpdate)
                continue;

            brain.NextUpdate = _timing.CurTime + TimeSpan.FromSeconds(boss.Move == Dormant ? 0.25 : 0.035);
            UpdateKnight((uid, boss, brain));
        }
    }

    private void UpdateKnight(Entity<RoaringKnightComponent, RoaringKnightBrainComponent> ent)
    {
        var (uid, boss, brain) = ent;
        var now = _timing.CurTime;
        var time = (float) (now - boss.Started).TotalSeconds;
        if (boss.Move == Defeated)
        {
            Trigger(ent, time, Vector2.Zero);
            if (time >= KnightPatterns.Duration(Defeated))
            {
                SpawnAtPosition(brain.Reward, Transform(uid).Coordinates);
                QueueDel(uid);
            }
            return;
        }

        var origin = _transform.GetMapCoordinates(uid);
        var inverse = _transform.GetInvWorldMatrix(uid);
        var range = boss.Move == Dormant ? RoaringKnightComponent.WakeRange : RoaringKnightComponent.FightRange;
        _nearby.Clear();
        _lookup.GetEntitiesInRange(origin, range, _nearby, LookupFlags.Uncontained);
        KnightPatterns.Sample(boss, time, _hazards);

        // Keep the original opponent even when a door closes or they outrun the local attack radius.
        Vector2? target = null;
        if (brain.Target is { } locked && HasComp<ActorComponent>(locked) && _mobs.IsAlive(locked)
            && Transform(locked).MapID == origin.MapId && Transform(locked).GridUid == Transform(uid).GridUid)
            target = Vector2.Transform(_transform.GetWorldPosition(locked), inverse);
        else
            brain.Target = null;

        var visible = false;
        EntityUid? candidate = null;
        Vector2? nearest = null;
        foreach (var (player, _) in _nearby)
        {
            if (!_mobs.IsAlive(player))
                continue;

            var position = _transform.GetMapCoordinates(player);
            if (!_interaction.InRangeUnobstructed(origin, position, range))
                continue;

            var local = Vector2.Transform(position.Position, inverse);
            if (nearest == null || local.LengthSquared() < nearest.Value.LengthSquared())
            {
                nearest = local;
                candidate = player;
            }
            if (player == brain.Target)
                visible = true;

            if (brain.HitCooldown.TryGetValue(player, out var until) && now < until)
                continue;

            foreach (var hazard in _hazards)
            {
                if (!hazard.Hits(local))
                    continue;

                var damage = hazard.Effect is KnightEffect.Cut or KnightEffect.Blade
                    ? brain.CutDamage : brain.ProjectileDamage;
                brain.HitCooldown[player] = now + TimeSpan.FromSeconds(0.75);
                if (_damage.TryChangeDamage(player, damage, origin: uid, targetPart: TargetBodyPart.All, canMiss: false))
                {
                    RaiseNetworkEvent(new KnightImpactEvent(), player);
                    _flash.RaiseEffect(Color.Red, [player], Filter.Pvs(player), 0.18f);
                    var kick = _transform.GetWorldRotation(uid).RotateVec(hazard.Direction);
                    _camera.KickCamera(player, kick * (hazard.Effect == KnightEffect.Cut ? 0.32f : 0.16f));
                    SpawnAtPosition("RoaringKnightGash", Transform(player).Coordinates);
                    Play(player, "board_playerhurt", -1);
                }
                break;
            }
        }

        if (target == null)
        {
            brain.Target = candidate;
            target = nearest;
            visible = candidate != null;
        }

        if (target == null)
        {
            if (boss.Move != Dormant && now - brain.LastContact > TimeSpan.FromSeconds(6))
            {
                boss.Phase = 1;
                boss.Sequence = 0;
                brain.HitCooldown.Clear();
                brain.ResumeVortex = false;
                _damage.SetAllDamage(uid, FixedPoint2.Zero);
                Start(ent, Dormant, Vector2.Zero);
            }
            return;
        }

        brain.LastContact = now;
        if (boss.Move == Dormant)
        {
            Start(ent, Awaken, target.Value);
            return;
        }

        Trigger(ent, time, target.Value);
        var finished = time >= KnightPatterns.Duration(boss.Move);
        if (boss.Move == Vortex && (!visible || target.Value.LengthSquared() > 81) && now >= brain.NextPursuit)
        {
            // If the player flees the finale, catch up and telegraph the next salvo again.
            brain.ResumeVortex = true;
            Start(ent, Blink, target.Value);
            return;
        }

        // Low obstacles such as tables block the knight's body but not line of sight.
        if (boss.Move is not (Awaken or Enrage or Blink or Vortex or Finish or Recover)
            && now >= brain.NextPursuit
            && (!visible || target.Value.LengthSquared() > (finished ? 36 : 64)
                || finished && BreachableObstacles(uid, brain.Target).Any()))
        {
            Start(ent, Blink, target.Value);
            return;
        }

        if (!finished)
            return;

        var moves = boss.Phase == 1 ? Opening : Assault;
        var next = boss.Move switch
        {
            Blink when brain.ResumeVortex => Vortex,
            Vortex => Finish,
            Finish => Recover,
            _ => moves[boss.Sequence++ % moves.Length],
        };

        Start(ent, next, target.Value);
    }

    private void Start(Entity<RoaringKnightComponent, RoaringKnightBrainComponent> ent, KnightMove move, Vector2 aim)
    {
        var (uid, boss, brain) = ent;
        boss.Move = move;
        boss.Started = _timing.CurTime;
        boss.Aim = aim;
        brain.Cue = 0;
        Dirty(uid, boss);

        switch (move)
        {
            case Awaken:
                Play(uid, "stretch", -4, 0.75f);
                break;
            case Enrage:
                _popup.PopupEntity(Loc.GetString("roaring-knight-enrage"), uid, PopupType.LargeCaution);
                Play(uid, "drawpower");
                break;
            case Stars:
                Play(uid, "beam");
                break;
            case Swords:
                Play(uid, "pulse");
                break;
            case Corridor:
                Play(uid, "jump_quick");
                break;
            case Blink:
                brain.NextPursuit = _timing.CurTime + TimeSpan.FromSeconds(2);
                Play(uid, "teleport", -5, 0.5f);
                break;
            case Split or Cross or Flurry:
                Play(uid, "rotatingslash_line");
                break;
            case Vortex:
                brain.ResumeVortex = false;
                _popup.PopupEntity(Loc.GetString("roaring-knight-vortex"), uid, PopupType.LargeCaution);
                Play(uid, "powerup_white");
                break;
            case Finish:
                Play(uid, "wideslash_low");
                break;
            case Recover:
                _popup.PopupEntity(Loc.GetString("roaring-knight-open"), uid, PopupType.Large);
                Play(uid, "puff");
                break;
            case Defeated:
                Play(uid, "hurt");
                break;
        }
    }

    private void Trigger(Entity<RoaringKnightComponent, RoaringKnightBrainComponent> ent, float time, Vector2 target)
    {
        var (uid, boss, brain) = ent;
        switch (boss.Move)
        {
            case Blink when brain.Cue == 0 && time >= 0.45f:
                BreachPath(uid, brain);
                BlinkToTarget(uid, target, boss.Sequence);
                Play(uid, "puff");
                break;
            case Awaken when brain.Cue == 0 && time >= 2.75f:
            case Enrage when brain.Cue == 0 && time >= 0.68f:
                Play(uid, "roar");
                break;
            case Finish when brain.Cue == 0 && time >= KnightPatterns.FinalCutTime:
                Play(uid, "cut");
                break;
            case Stars when brain.Cue == 0 && time >= 3.25f:
                Play(uid, "pulse2", -7);
                break;
            case Stars when brain.Cue == 1 && time >= KnightPatterns.StarBurstTime:
                Play(uid, "star_explosion_close");
                break;
            case Swords when brain.Cue < (boss.Phase == 1 ? 6 : 8) &&
                time >= KnightPatterns.SwordTime + brain.Cue * (boss.Phase == 1 ? 0.42f : 0.32f):
                Play(uid, "laser", -10);
                break;
            case Corridor when brain.Cue == 0 && time >= 1.1f:
                Play(uid, "fallingsword_big");
                break;
            case Corridor when brain.Cue == 1 && time >= 6.55f:
                Play(uid, "jump", -5, 0.8f);
                break;
            case Split or Cross or Flurry when brain.Cue == 0 && time >= KnightPatterns.CutTime:
                Play(uid, "cut");
                break;
            case Split when brain.Cue == 1 && time >= KnightPatterns.SplitAgainTime - KnightPatterns.CutTime:
                Play(uid, "rotatingslash_line");
                break;
            case Split when brain.Cue == 2 && time >= KnightPatterns.SplitAgainTime:
                Play(uid, "cut2");
                break;
            case Cross or Flurry when brain.Cue > 0 && brain.Cue < (boss.Move == Cross ? 3 : 5):
                var warning = brain.Cue % 2 == 1;
                var swing = (brain.Cue + 1) / 2;
                if (time < swing * KnightPatterns.SlashInterval + (warning ? 0 : KnightPatterns.CutTime))
                    return;
                Play(uid, warning ? "rotatingslash_line" : "cut");
                break;
            case Vortex when brain.Cue == 0 && time >= 1.25f:
                Play(uid, "pulse2");
                break;
            case Vortex when brain.Cue == 1 && time >= KnightPatterns.VortexRoarTime:
                Play(uid, "roar");
                break;
            case Vortex when brain.Cue == 2 && time >= KnightPatterns.FreezeTime:
                Play(uid, "pulse", -6);
                break;
            case Vortex when brain.Cue == 3 && time >= KnightPatterns.NovaBurstTime:
                Play(uid, "star_explosion_close");
                break;
            case Defeated when brain.Cue == 0 && time >= 0.6f:
                Play(uid, "boxbreak");
                break;
            default:
                return;
        }
        brain.Cue++;
    }

    private IEnumerable<EntityUid> BreachableObstacles(EntityUid uid, EntityUid? target)
    {
        if (target is not { } player || Transform(uid).GridUid is not { } grid || Transform(player).GridUid != grid)
            yield break;

        var origin = _transform.GetMapCoordinates(uid);
        var delta = _transform.GetWorldPosition(player) - origin.Position;
        var distance = delta.Length();
        if (distance < 0.01f)
            yield break;

        var ray = new CollisionRay(origin.Position, delta / distance, (int) CollisionGroup.MobMask);
        var length = MathF.Min(distance, RoaringKnightComponent.FightRange);
        foreach (var hit in _physics.IntersectRay(origin.MapId, ray, length, uid, returnOnFirstHit: false))
        {
            var obstacle = hit.HitEntity;
            if (obstacle == player || Deleted(obstacle) || EntityManager.IsQueuedForDeletion(obstacle)
                || !Transform(obstacle).Anchored || HasComp<MobStateComponent>(obstacle))
                continue;

            // Hits arrive nearest first. Never cut through another grid or an indestructible barrier.
            if (Transform(obstacle).GridUid != grid || !HasComp<DestructibleComponent>(obstacle)
                || !HasComp<DamageableComponent>(obstacle))
                yield break;

            yield return obstacle;
        }
    }

    private void BreachPath(EntityUid uid, RoaringKnightBrainComponent brain)
    {
        // Recast on impact so an opened door or a change of direction can avert a breach.
        var count = 0;
        foreach (var obstacle in BreachableObstacles(uid, brain.Target))
        {
            var position = Transform(obstacle).Coordinates;
            if (!_damage.TryChangeDamage(obstacle, brain.BreachDamage, origin: uid))
                break;

            SpawnAtPosition("RoaringKnightGash", position);
            if (count == 0)
                Play(uid, "cut");

            count++;
            if (count >= MaxObstaclesPerBlink || (!Deleted(obstacle) && !EntityManager.IsQueuedForDeletion(obstacle)))
                break;
        }
    }

    private void BlinkToTarget(EntityUid uid, Vector2 target, int sequence)
    {
        var origin = _transform.GetMapCoordinates(uid);
        var matrix = _transform.GetWorldMatrix(uid);
        var targetMap = new MapCoordinates(Vector2.Transform(target, matrix), origin.MapId);
        var grid = Transform(uid).GridUid;
        for (var i = 0; i < 16; i++)
        {
            var angle = sequence + i * MathF.Tau / 8;
            var offset = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (i < 8 ? 2.8f : 1.45f);
            var position = Vector2.Transform(target + offset, matrix);
            var destination = new MapCoordinates(position, origin.MapId);
            if (grid != null && (!_map.TryFindGridAt(destination, out var landing, out _) || grid != landing))
                continue;

            if (!_interaction.InRangeUnobstructed(targetMap, destination, 3f)
                || _lookup.AnyEntitiesIntersecting(origin.MapId,
                    Box2.CenteredAround(position, new Vector2(0.9f)), LookupFlags.Static | LookupFlags.Dynamic))
                continue;

            _transform.SetWorldPosition(uid, position);
            return;
        }
    }

    private void Play(EntityUid uid, string clip, float volume = -4f, float pitch = 1f)
    {
        _audio.PlayPvs(new SoundPathSpecifier($"/Audio/_ScavPrototype/RoaringKnight/{clip}.ogg"), uid,
            AudioParams.Default.WithVolume(volume).WithPitchScale(pitch));
    }
}
