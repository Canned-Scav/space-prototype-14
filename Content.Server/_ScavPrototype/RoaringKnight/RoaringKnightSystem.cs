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
    private static readonly KnightMove[] Opening =
        [Stars, Swords, Split, Corridor, Cross, Starfall, Fault, Wheel, Encircle, Flurry, RedStars, Shatter, Volley, Barrage];
    private static readonly KnightMove[] Assault =
        [Blink, Barrage, Wheel, Encircle, RedStars, Shatter, Volley, Fault, Starfall, Flurry, Corridor, Split, Cross, Swords, Stars];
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
        // The lock follows the living actor, including transfers to another shuttle or map.
        Vector2? target = null;
        if (brain.Target is { } locked && HasComp<ActorComponent>(locked) && _mobs.IsAlive(locked)
            && Transform(locked).MapID != MapId.Nullspace)
            target = Vector2.Transform(_transform.GetWorldPosition(locked), inverse);
        else
            brain.Target = null;

        if (target is { } sample && time >= KnightPatterns.NextLockTime(boss.Move, boss.FollowupAims.Length))
        {
            boss.FollowupAims = [.. boss.FollowupAims, sample];
            Dirty(uid, boss);
        }

        KnightPatterns.Sample(boss, time, _hazards);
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

                var damage = boss.Move switch
                {
                    Vortex => brain.VortexDamage,
                    Finish or Blackout => brain.FinisherDamage,
                    _ when hazard.Effect is KnightEffect.Cut or KnightEffect.Blade
                        or KnightEffect.ClosingBlade or KnightEffect.Skewer => brain.CutDamage,
                    _ => brain.ProjectileDamage,
                };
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
                brain.UsedMoves.Clear();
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

        if (brain.Target is { } opponent && HandlePursuit(ent, opponent, target.Value, visible))
            return;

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
        if (boss.Move is not (Awaken or Enrage or Blink or Vortex or Finish or Blackout or Recover)
            && now >= brain.NextPursuit
            && (!visible || target.Value.LengthSquared() > (finished ? 36 : 64)
                || finished && BreachableObstacles(uid, brain.Target).Any()))
        {
            Start(ent, Blink, target.Value);
            return;
        }

        if (!finished)
            return;

        var next = boss.Move switch
        {
            Blink when brain.ResumeVortex => Vortex,
            Vortex => Finish,
            Finish => Blackout,
            Blackout => Recover,
            _ => NextAttack(boss, brain),
        };

        Start(ent, next, target.Value);
    }

    private static KnightMove NextAttack(RoaringKnightComponent boss, RoaringKnightBrainComponent brain)
    {
        var moves = boss.Phase == 1 ? Opening : Assault;
        // A fast damage burst can skip most of the opening. Use the vulnerable
        // phase after the finale to show missing attacks before repeating any.
        if (boss.Phase == 3)
        {
            foreach (var move in moves)
            {
                if (move != Blink && brain.UsedMoves.Add(move))
                {
                    boss.Sequence++;
                    return move;
                }
            }
        }

        var next = moves[boss.Sequence++ % moves.Length];
        brain.UsedMoves.Add(next);
        return next;
    }

    private bool HandlePursuit(Entity<RoaringKnightComponent, RoaringKnightBrainComponent> ent,
        EntityUid player, Vector2 target, bool visible)
    {
        var (uid, boss, brain) = ent;
        var now = _timing.CurTime;
        var distance = target.Length();
        var switchedMap = Transform(player).MapID != Transform(uid).MapID;
        var switchedGrid = Transform(player).GridUid != Transform(uid).GridUid;
        if (boss.Move == Pursuit)
        {
            if (visible && distance <= RoaringKnightComponent.WakeRange || now >= brain.PursuitAt)
            {
                Start(ent, Blink, target);
                return true;
            }

            if (brain.Cue == 0 && brain.PursuitAt - now <= TimeSpan.FromSeconds(1.25))
            {
                Play(player, "stretch", -6, 0.75f);
                _popup.PopupEntity(Loc.GetString("roaring-knight-pursuit"), player, player, PopupType.MediumCaution);
                brain.Cue++;
            }
            return true;
        }

        // A fast escape during a short blink's wind-up can still earn a head start.
        if (boss.Move == Blink && (brain.DistantBlink || brain.Cue != 0))
            return false;
        if (!switchedMap && !(switchedGrid && !visible) && distance < 9.5f)
            return false;

        brain.ResumeVortex |= boss.Move == Vortex;
        var delay = switchedMap ? 12f : switchedGrid ? 10f : Math.Clamp(6f + (distance - 10) * 0.2f, 6f, 12f);
        brain.PursuitAt = now + TimeSpan.FromSeconds(delay);
        Start(ent, Pursuit, Vector2.Zero);
        return true;
    }

    private void Start(Entity<RoaringKnightComponent, RoaringKnightBrainComponent> ent, KnightMove move, Vector2 aim)
    {
        var (uid, boss, brain) = ent;
        brain.DistantBlink = move == Blink && boss.Move == Pursuit;
        boss.Move = move;
        boss.Started = _timing.CurTime;
        boss.Aim = aim;
        boss.FollowupAims = [];
        brain.Cue = 0;
        Dirty(uid, boss);

        switch (move)
        {
            case Awaken:
                boss.Encounter++;
                Play(uid, "stretch", -4, 0.75f);
                break;
            case Enrage:
                _popup.PopupEntity(Loc.GetString("roaring-knight-enrage"), uid, PopupType.LargeCaution);
                Play(uid, "drawpower");
                break;
            case Stars or Starfall or RedStars:
                Play(uid, "beam");
                break;
            case Swords or Encircle or Volley:
                Play(uid, "pulse");
                break;
            case Corridor or Wheel:
                Play(uid, "jump_quick");
                break;
            case Blink:
                brain.NextPursuit = _timing.CurTime + TimeSpan.FromSeconds(2);
                Play(uid, "teleport", -5, 0.5f);
                break;
            case Split or Fault or Shatter or Cross or Flurry or Barrage or Blackout:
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
                if (brain.Target is { } opponent)
                    BlinkToTarget(uid, opponent, boss.Sequence);
                Play(uid, "puff");
                break;
            case Awaken when brain.Cue == 0 && time >= 2.75f:
            case Enrage when brain.Cue == 0 && time >= 0.68f:
                Play(uid, "roar");
                break;
            case Finish when brain.Cue == 0 && time >= KnightPatterns.FinalCutTime:
                Play(uid, "cut");
                break;
            case Blackout when brain.Cue == 0 && time >= KnightPatterns.BlackoutHit:
                Play(uid, "sweep", -1);
                break;
            case Cross or Flurry or Barrage:
                var cues = KnightPatterns.BarrageSwings * 2 - (boss.Move == Barrage ? 0 : 2);
                if (brain.Cue > cues)
                    return;
                var strike = brain.Cue % 2 == 0;
                var beat = (brain.Cue + 1) / 2;
                if (time < beat * KnightPatterns.SlashInterval + (strike ? KnightPatterns.CutTime : 0))
                    return;
                if (!strike)
                {
                    // Track only between swings. Once the red fan appears the player can dodge it.
                    boss.Aim = target;
                    Dirty(uid, boss);
                }
                Play(uid, !strike ? "rotatingslash_line" : beat == KnightPatterns.BarrageSwings ? "cut2" : "cut");
                break;
            case Stars or Starfall or RedStars when brain.Cue == 0 && time >= 3.25f:
                Play(uid, "pulse2", -7);
                break;
            case Stars or Starfall or RedStars when brain.Cue == 1 && time >= KnightPatterns.StarBurstTime:
                Play(uid, "star_explosion_close");
                break;
            case RedStars when brain.Cue >= 2 && brain.Cue < 2 + KnightPatterns.RecallWaves
                && time >= KnightPatterns.RecallTime + (brain.Cue - 2) * KnightPatterns.RecallInterval:
                Play(uid, "pulse2", -9);
                break;
            case Swords or Encircle or Volley when brain.Cue < KnightPatterns.DashCount(boss.Move) &&
                time >= KnightPatterns.SwordTime + brain.Cue * KnightPatterns.DashInterval(boss.Move):
                Play(uid, "laser", -9);
                break;
            case Corridor or Wheel when brain.Cue == 0 && time >= 1.1f:
                Play(uid, "fallingsword_big");
                break;
            case Corridor or Wheel when brain.Cue == 1 && time >= KnightPatterns.SkewerTime - KnightPatterns.SkewerWarning:
                Play(uid, "rotatingslash_line");
                break;
            case Corridor or Wheel when brain.Cue == 2 && time >= KnightPatterns.SkewerTime:
                Play(uid, "fallingsword");
                break;
            case Corridor or Wheel when brain.Cue == 3 && time >= KnightPatterns.SkewerTime + 0.72f:
                Play(uid, "jump", -5, 0.8f);
                break;
            case Split or Fault or Shatter when brain.Cue < KnightPatterns.TearCount(boss.Move) * 2 - 1:
                var warning = brain.Cue % 2 == 1;
                var swing = (brain.Cue + 1) / 2;
                if (time < swing * KnightPatterns.TearInterval(boss.Move) + (warning ? 0 : KnightPatterns.CutTime))
                    return;
                Play(uid, warning ? "rotatingslash_line" : swing % 2 == 0 ? "cut" : "cut2");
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

    private void BlinkToTarget(EntityUid uid, EntityUid player, int sequence)
    {
        var targetMap = _transform.GetMapCoordinates(player);
        var grid = Transform(player).GridUid;
        var rotation = grid is { } parent ? _transform.GetWorldRotation(parent) : Angle.Zero;
        for (var i = 0; i < 16; i++)
        {
            var angle = sequence + i * MathF.Tau / 8;
            var offset = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (i < 8 ? 2.8f : 1.45f);
            var position = targetMap.Position + rotation.RotateVec(offset);
            var destination = new MapCoordinates(position, targetMap.MapId);
            if (grid != null && (!_map.TryFindGridAt(destination, out var landing, out _) || grid != landing))
                continue;

            if (!_interaction.InRangeUnobstructed(targetMap, destination, 3f)
                || _lookup.AnyEntitiesIntersecting(targetMap.MapId,
                    Box2.CenteredAround(position, new Vector2(0.9f)), LookupFlags.Static | LookupFlags.Dynamic))
                continue;

            _transform.SetMapCoordinates(uid, destination);
            return;
        }
    }

    private void Play(EntityUid uid, string clip, float volume = -4f, float pitch = 1f)
    {
        _audio.PlayPvs(new SoundPathSpecifier($"/Audio/_ScavPrototype/RoaringKnight/{clip}.ogg"), uid,
            AudioParams.Default.WithVolume(volume).WithPitchScale(pitch));
    }
}
