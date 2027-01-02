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
    private readonly RoaringKnightSystem _system;
    private readonly IPlayerManager _player;
    private readonly IEntityManager _entities;
    private readonly SharedTransformSystem _transform;
    private readonly IGameTiming _timing;
    private readonly ShaderInstance _shader;
    private readonly Texture _smoke;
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
               (_timing.CurTime < _impactUntil || boss.Move is Split or Cross or Flurry or Enrage or Vortex or Finish);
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
        var tint = Color.MediumPurple;
        switch (boss.Move)
        {
            case Cross or Flurry:
                var swing = KnightPatterns.Swing(time, boss.Move);
                var elapsed = time - swing * KnightPatterns.SlashInterval;
                angle = KnightPatterns.SwingAngle(boss, time);
                strength = Pulse(elapsed - KnightPatterns.CutTime, 0.24f);
                width = strength * 0.19f;
                break;
            case Split:
                angle = KnightPatterns.SplitAngle(time);
                var age = time - KnightPatterns.CutTime;
                strength = Math.Max(Pulse(age, 0.42f), Pulse(time - KnightPatterns.SplitAgainTime, 0.5f));
                if (age >= 0 && time < KnightPatterns.SplitAgainTime)
                    strength = Math.Max(strength, 0.32f);
                width = strength * 0.29f;
                break;
            case Enrage:
                tint = Color.Red;
                veil = MathF.Sin(Math.Clamp(time / KnightPatterns.Duration(Enrage), 0, 1) * MathF.PI);
                break;
            case Vortex:
                veil = Math.Clamp(time - 0.3f, 0, 1);
                var cycle = time < KnightPatterns.VortexRoarTime ? time - 2 : time - KnightPatterns.VortexRoarTime;
                tint = Color.InterpolateBetween(Color.Red, Color.DodgerBlue, (1 - MathF.Cos(cycle * 0.65f)) / 2);
                break;
            case Finish:
                angle = MathF.Atan2(boss.Aim.Y, boss.Aim.X);
                var cut = time - KnightPatterns.FinalCutTime;
                veil = Math.Clamp(1 - cut, 0, 1);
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
        _shader.SetParameter("tint", new Vector3(tint.R, tint.G, tint.B));
        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawTextureRect(_smoke, args.WorldBounds, Color.White);
        handle.UseShader(null);
    }

    private static float Pulse(float time, float duration) => time < 0 ? 0 : Math.Max(0, 1 - time / duration);
}
