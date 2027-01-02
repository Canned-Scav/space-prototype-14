// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared._ScavPrototype.RoaringKnight;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using static Content.Shared._ScavPrototype.RoaringKnight.KnightMove;

namespace Content.Client._ScavPrototype.RoaringKnight;

/// <summary>
/// Refract the rendered world including the local character. Draw before the attack
/// sprites, field of view and interface so warnings and the player's HUD stay legible.
/// </summary>
public sealed class RoaringKnightDistortion : Overlay
{
    private static readonly ProtoId<ShaderPrototype> Rift = "RoaringKnightRift";
    private static readonly ProtoId<ShaderPrototype> Unshaded = "unshaded";
    private static readonly Color Indigo = Color.FromHex("#1800ff");
    private static readonly Color Magenta = Color.FromHex("#ee0078");
    private readonly RoaringKnightSystem _system;
    private readonly IPlayerManager _player;
    private readonly IEntityManager _entities;
    private readonly SharedTransformSystem _transform;
    private readonly IGameTiming _timing;
    private readonly ShaderInstance _shader;
    private readonly Texture _smoke;
    private readonly ShaderInstance _unshaded;
    private readonly Texture _sweep;
    private TimeSpan _impactUntil;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
    public override bool RequestScreenTexture => true;

    public RoaringKnightDistortion(RoaringKnightSystem system, IPlayerManager player, IEntityManager entities,
        SpriteSystem sprites, SharedTransformSystem transform, IGameTiming timing, IPrototypeManager prototypes)
    {
        ZIndex = -10;
        _system = system;
        _player = player;
        _entities = entities;
        _transform = transform;
        _timing = timing;
        _shader = prototypes.Index(Rift).InstanceUnique();
        _unshaded = prototypes.Index(Unshaded).Instance();
        _sweep = sprites.Frame0(new SpriteSpecifier.Rsi(
            new ResPath("/Textures/_ScavPrototype/Mobs/RoaringKnight/sweep.rsi"), "sweep"));
        _smoke = sprites.Frame0(new SpriteSpecifier.Rsi(
            new ResPath("/Textures/_ScavPrototype/Mobs/RoaringKnight/flow.rsi"), "smoke"));
    }

    public void OnImpact(KnightImpactEvent ev)
    {
        _impactUntil = _timing.CurTime + TimeSpan.FromSeconds(0.27);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _system.ActiveKnight is { } uid &&
               _entities.TryGetComponent<RoaringKnightComponent>(uid, out var boss) &&
               _entities.TryGetComponent<EyeComponent>(_player.LocalEntity, out var eye) &&
               args.Viewport.Eye == eye.Eye && _transform.GetMapCoordinates(uid).MapId == args.MapId &&
               (_timing.CurTime < _impactUntil || boss.Move is Split or Fault or Shatter or Cross or Flurry or Barrage
                   or Enrage or Vortex or Finish or Blackout);
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null || _system.ActiveKnight is not { } uid || _player.LocalEntity is not { } player ||
            !_entities.TryGetComponent<RoaringKnightComponent>(uid, out var boss))
            return;

        var viewport = args.Viewport;
        var world = _transform.GetWorldMatrix(uid);
        Vector2 Project(Vector2 point)
        {
            var pixel = viewport.WorldToLocal(point);
            return new Vector2(pixel.X, viewport.Size.Y - pixel.Y);
        }

        var time = Math.Max(0, (float) (_timing.CurTime - boss.Started).TotalSeconds);
        var center = Project(world.Translation);
        var target = Project(Vector2.Transform(boss.Aim, world));
        var playerPos = Project(_transform.GetWorldPosition(player));
        var scale = Vector2.Distance(center, Project(world.Translation + Vector2.UnitX));
        var impact = Math.Clamp((float) (_impactUntil - _timing.CurTime).TotalSeconds / 0.27f, 0, 1);
        var strength = 0f;
        var angle = 0f;
        var width = 0f;
        var veil = 0f;
        var darkness = 0f;
        var tint = Color.MediumPurple;
        switch (boss.Move)
        {
            case Cross or Flurry:
                var swing = KnightPatterns.Swing(time);
                var elapsed = time - swing * KnightPatterns.SlashInterval;
                angle = KnightPatterns.SwingAngle(boss, time);
                strength = Pulse(elapsed - KnightPatterns.CutTime, 0.24f);
                width = strength * 0.19f;
                break;
            case Barrage:
                angle = KnightPatterns.BarrageAngle(boss, time);
                strength = time < KnightPatterns.SpinStart
                    ? Pulse(time % KnightPatterns.SlashInterval - KnightPatterns.CutTime, 0.23f)
                    : time < KnightPatterns.SpinHit ? 0f : Math.Clamp((KnightPatterns.SpinEnd - time) * 5, 0, 0.66f);
                width = strength * 0.16f;
                break;
            case Blackout:
                // Leave the warning readable up to contact, then hold the white silhouette.
                var ageOfStrike = time - KnightPatterns.BlackoutHit;
                darkness = ageOfStrike < 0
                    ? Math.Clamp(time * 0.62f, 0, 0.62f)
                    : Math.Clamp((0.94f - ageOfStrike) / 0.4f, 0, 1);
                strength = Pulse(ageOfStrike, 0.92f);
                width = strength * 0.22f;
                break;
            case Split or Fault or Shatter:
                target = Project(Vector2.Transform(KnightPatterns.TearCenter(boss, time), world));
                angle = KnightPatterns.TearAngle(boss.Move, time);
                var age = time - KnightPatterns.TearIndex(boss.Move, time) * KnightPatterns.TearInterval(boss.Move)
                    - KnightPatterns.CutTime;
                strength = Math.Max(Pulse(age, 0.48f), age < 0 ? 0f : Math.Clamp((1.52f - age) * 1.2f, 0, 0.52f));
                width = strength * 0.6f;
                break;
            case Enrage:
                tint = Color.Red;
                veil = MathF.Sin(Math.Clamp(time / KnightPatterns.Duration(Enrage), 0, 1) * MathF.PI);
                break;
            case Vortex:
                veil = Math.Clamp(time - 0.3f, 0, 1);
                // The second blue interval lasts through the freeze, then turns purple as the stars break.
                tint = time switch
                {
                    < 8f => Color.InterpolateBetween(Color.Red, Indigo, Math.Clamp((time - 3) / 5, 0, 1)),
                    < KnightPatterns.VortexRoarTime => Color.InterpolateBetween(Indigo, Color.Red,
                        (time - 8) / (KnightPatterns.VortexRoarTime - 8)),
                    < 15f => Color.InterpolateBetween(Color.Red, Magenta,
                        (time - KnightPatterns.VortexRoarTime) / (15 - KnightPatterns.VortexRoarTime)),
                    < KnightPatterns.FreezeTime => Color.InterpolateBetween(Magenta, Indigo,
                        (time - 15) / (KnightPatterns.FreezeTime - 15)),
                    _ => Color.InterpolateBetween(Indigo, Magenta, Math.Clamp((time - KnightPatterns.NovaBurstTime)
                        / (KnightPatterns.Duration(Vortex) - KnightPatterns.NovaBurstTime), 0, 1)),
                };
                break;
            case Finish:
                tint = Magenta;
                angle = MathF.Atan2(boss.Aim.Y, boss.Aim.X);
                var cut = time - KnightPatterns.FinalCutTime;
                veil = Math.Clamp(1.38f - cut, 0, 1);
                strength = Math.Clamp(1.38f - cut, 0, 1);
                // The two edges separate after the strike, revealing the undistorted station.
                width = cut < 0 ? 0.045f : 0.12f + cut * (2.1f + cut * 7f);
                break;
        }

        var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        var axis = Project(Vector2.Transform(dir, world)) - center;
        if (scale <= 0 || axis.LengthSquared() < 0.001f)
            return;

        _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _shader.SetParameter("knight", center);
        _shader.SetParameter("victim", playerPos);
        _shader.SetParameter("seam", target);
        _shader.SetParameter("axis", Vector2.Normalize(axis));
        _shader.SetParameter("pixels", scale);
        _shader.SetParameter("elapsed", time);
        _shader.SetParameter("impact", impact);
        _shader.SetParameter("shear", strength);
        _shader.SetParameter("opening", width);
        _shader.SetParameter("veil", veil);
        _shader.SetParameter("darkness", darkness);
        _shader.SetParameter("tint", new Vector3(tint.R, tint.G, tint.B));
        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawTextureRect(_smoke, args.WorldBounds, Color.White);
        if (boss.Move == Blackout && time >= KnightPatterns.BlackoutHit && darkness > 0)
        {
            var elapsed = time - KnightPatterns.BlackoutHit;
            var sweep = args.WorldBounds;
            var span = sweep.Box.Width * 0.8f;
            var scaleX = Math.Clamp(elapsed * 16, 0.05f, 1);
            var middle = sweep.Box.Center + Vector2.UnitX * ((scaleX - 1) * span * 0.5f);
            var size = new Vector2(span * scaleX, span * _sweep.Height / _sweep.Width);
            sweep.Box = Box2.CenteredAround(middle, size);
            handle.UseShader(_unshaded);
            handle.DrawTextureRect(_sweep, sweep, Color.White.WithAlpha(darkness));
        }
        handle.UseShader(null);
    }

    private static float Pulse(float time, float duration) => time < 0 ? 0 : Math.Max(0, 1 - time / duration);
}
