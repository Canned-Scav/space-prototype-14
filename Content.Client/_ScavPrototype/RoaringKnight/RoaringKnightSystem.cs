// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Client._Lavaland.Audio;
using Content.Shared._ScavPrototype.RoaringKnight;
using Content.Shared.Mobs.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using static Content.Shared._ScavPrototype.RoaringKnight.KnightMove;

namespace Content.Client._ScavPrototype.RoaringKnight;

public sealed class RoaringKnightSystem : EntitySystem
{
    [Dependency] private readonly IOverlayManager _overlays = default!;
    [Dependency] private readonly SpriteSystem _sprite = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IEyeManager _eye = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly MobStateSystem _mobs = default!;
    [Dependency] private readonly BossMusicSystem _music = default!;

    private const string MusicId = "RoaringKnight";
    public EntityUid? ActiveKnight { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        var distortion = new RoaringKnightDistortion(this, _player, EntityManager, _sprite, _transform, _timing, _prototypes);
        _overlays.AddOverlay(distortion);
        SubscribeNetworkEvent<KnightImpactEvent>(distortion.OnImpact);
        _overlays.AddOverlay(new RoaringKnightOverlay(EntityManager, _sprite, _transform, _timing, _prototypes));
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<RoaringKnightDistortion>();
        _overlays.RemoveOverlay<RoaringKnightOverlay>();
        base.Shutdown();
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        var closest = RoaringKnightComponent.FightRange;
        ActiveKnight = null;
        var query = EntityQueryEnumerator<RoaringKnightComponent, SpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var boss, out var sprite, out var xform))
        {
            Animate((uid, sprite), boss);
            if (boss.Move is Dormant or Defeated ||
                _player.LocalEntity is not { } player || !_mobs.IsAlive(player))
                continue;

            var position = _transform.GetMapCoordinates(player);
            if (position.MapId != xform.MapID)
                continue;

            var distance = Vector2.Distance(position.Position, _transform.GetWorldPosition(xform));
            if (distance > closest)
                continue;

            closest = distance;
            ActiveKnight = uid;
        }

        if (ActiveKnight != null && _music.ActiveMusicId == null)
            _music.StartBossMusic(MusicId);
        else if (ActiveKnight == null && _music.ActiveMusicId == MusicId)
            _music.EndAllMusic();
    }

    private void Animate(Entity<SpriteComponent?> sprite, RoaringKnightComponent boss)
    {
        var time = Math.Max(0, (float) (_timing.CurTime - boss.Started).TotalSeconds);
        var state = boss.Move switch
        {
            Dormant => "dormant",
            Awaken => "awaken",
            Enrage => "rage",
            Stars or Swords or Corridor => "point",
            Split or Cross => "slash",
            Flurry => "flurry",
            Blink => "blink",
            Vortex when time < 1.3f => "glow",
            Vortex when time < KnightPatterns.VortexRoarTime - 0.62f => "finish",
            Vortex when time < KnightPatterns.VortexRoarTime => "front",
            Vortex when time >= KnightPatterns.FreezeTime => "finish",
            Recover => "recoil",
            Vortex => "pulse",
            Finish => "finish",
            Defeated => "defeat",
            _ => "idle",
        };

        var cycle = boss.Move switch
        {
            Vortex when state == "finish" => 0.1f, // Front-facing pose with arms open.
            Vortex when state == "front" => time - (KnightPatterns.VortexRoarTime - 0.62f),
            Finish => time + 1.18f - KnightPatterns.FinalCutTime,
            Cross or Flurry => time - KnightPatterns.Swing(time, boss.Move) * KnightPatterns.SlashInterval,
            Split when time >= KnightPatterns.SplitAgainTime - KnightPatterns.CutTime =>
                time - KnightPatterns.SplitAgainTime + KnightPatterns.CutTime,
            Split => Math.Min(time, 1.5f),
            _ => time,
        };

        // Delay two translucent copies of the same hand-drawn pose to leave a short trail.
        var hit = (float) (_timing.CurTime - boss.LastHit).TotalSeconds;
        var block = (float) (_timing.CurTime - boss.LastBlock).TotalSeconds;
        if (boss.Move == Vortex && block is >= 0 and < 0.18f && time < 1.3f)
            state = "block";
        else if (!boss.Guarded && hit < 0.095f)
            state = "recoil";

        var wave = (float) _timing.CurTime.TotalSeconds * 3f;
        var aura = boss.Phase switch
        {
            2 => Color.Red,
            3 => Color.DeepSkyBlue,
            _ => Color.MediumPurple,
        };
        var spread = boss.Move is Blink or Flurry or Vortex ? 0.32f : 0.14f + 0.045f * (boss.Phase - 1);
        var rotation = _transform.GetWorldRotation(sprite.Owner) + _eye.CurrentEye.Rotation;
        var facing = rotation.RotateVec(boss.Aim).X > 0 ? -1f : 1f;
        for (var layer = 0; layer < 3; layer++)
        {
            var lag = 2 - layer;
            var t = Math.Max(0, cycle - lag * 0.055f);
            _sprite.LayerSetRsiState(sprite, layer, state);
            _sprite.LayerSetScale(sprite, layer, new Vector2(facing, 1));
            _sprite.LayerSetAutoAnimated(sprite, layer, false);
            if (layer < 2)
                _sprite.LayerSetColor(sprite, layer, aura.WithAlpha(layer == 0 ? 0.24f : 0.55f));

            if (state is not ("idle" or "block" or "recoil"))
                _sprite.LayerSetAnimationTime(sprite, layer, state switch
                {
                    "glow" => t % 0.525f,
                    "front" => Math.Min(t, 0.56f),
                    "pulse" => t % 0.26f,
                    "dormant" => t % 1.72f,
                    _ => t,
                });

            var offset = new Vector2(facing * lag * spread * (1.3f + 0.35f * MathF.Sin(wave)),
                0.12f + MathF.Sin(wave - lag * 0.45f) * 0.085f);
            if (boss.Move == Finish && time > 1.38f)
            {
                var lift = Math.Clamp((time - 1.38f - lag * 0.055f) * 2, 0, 1);
                offset.Y += lift * lift * 9;
            }
            if (hit is >= 0 and < 0.18f && !boss.Guarded)
                offset.X += facing * 0.25f * MathF.Sin(hit * MathF.PI / 0.18f);

            _sprite.LayerSetOffset(sprite, layer, offset);
        }
    }
}
