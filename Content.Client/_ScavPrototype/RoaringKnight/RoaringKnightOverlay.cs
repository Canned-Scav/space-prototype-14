// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared._ScavPrototype.RoaringKnight;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using static Content.Shared._ScavPrototype.RoaringKnight.KnightMove;

namespace Content.Client._ScavPrototype.RoaringKnight;

/// <summary>
/// All artwork, including the lines, flashes and afterimages, comes from the Knight sheet.
/// Only positions and the clock are shared with the server. No HUD or separate battle viewport.
/// </summary>
public sealed class RoaringKnightOverlay : Overlay
{
    private static readonly Color Scarlet = Color.FromHex("#ff243e");
    private static readonly Color Violet = Color.FromHex("#bb92ff");
    private static readonly ProtoId<ShaderPrototype> HazardShader = "RoaringKnightHazard";

    private readonly IEntityManager _entities;
    private readonly SharedTransformSystem _transform;
    private readonly IGameTiming _timing;
    private readonly IPlayerManager _player;
    private readonly ShaderInstance _shader;
    private readonly List<KnightHazard> _hazards = new();
    private readonly Dictionary<string, Texture[]> _frames = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public RoaringKnightOverlay(IEntityManager entities, SpriteSystem sprites,
        SharedTransformSystem transform, IGameTiming timing, IPrototypeManager prototypes, IPlayerManager player)
    {
        _entities = entities;
        _transform = transform;
        _timing = timing;
        _player = player;
        _shader = prototypes.Index(HazardShader).InstanceUnique();

        void Load(string file, string name, int count = 1)
        {
            var path = new ResPath($"/Textures/_ScavPrototype/Mobs/RoaringKnight/{file}.rsi");
            var state = sprites.RsiStateLike(new SpriteSpecifier.Rsi(path, name));
            var frames = new Texture[count];
            for (var i = 0; i < count; i++)
                frames[i] = state.GetFrame(RsiDirection.South, i);
            _frames.Add(name, frames);
        }

        foreach (var name in new[] { "star", "white", "bright", "red", "half", "other", "shard", "trail",
                     "tooth", "twin", "blade", "sword", "pierce", "hollow" })
            Load("bullets", name);
        foreach (var name in new[] { "line", "double", "mark", "shine", "cut0", "cut1", "cut2", "cut3" })
            Load("cuts", name);
        Load("flow", "smoke");
        Load("flow", "streaks");
        Load("impact", "flash");
        Load("impact", "spark", 4);
        Load("impact", "guard", 7);
        Load("rift", "split", 6);
        Load("rift", "hit", 6);
        Load("burst", "explode", 6);
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var viewport = args.Viewport;
        var victim = new Vector2(-10000, -10000);
        var pixels = 1f;
        if (_player.LocalEntity is { } player && _entities.TryGetComponent<EyeComponent>(player, out var eye)
            && viewport.Eye == eye.Eye && _transform.GetMapCoordinates(player).MapId == args.MapId)
        {
            var position = _transform.GetWorldPosition(player);
            var point = viewport.WorldToLocal(position);
            victim = new Vector2(point.X, viewport.Size.Y - point.Y);
            pixels = Math.Max(1f, Vector2.Distance(point, viewport.WorldToLocal(position + Vector2.UnitX)));
        }
        _shader.SetParameter("victim", victim);
        _shader.SetParameter("pixels", pixels);

        var query = _entities.EntityQueryEnumerator<RoaringKnightComponent, TransformComponent>();
        while (query.MoveNext(out _, out var boss, out var xform))
        {
            if (boss.Move == Dormant || xform.MapID != args.MapId)
                continue;

            var world = _transform.GetWorldMatrix(xform);
            var time = Math.Max(0, (float) (_timing.CurTime - boss.Started).TotalSeconds);
            KnightPatterns.Sample(boss, time, _hazards);
            handle.UseShader(_shader);
            handle.SetTransform(world);
            DrawMove(handle, boss, time, world);
            foreach (var shape in _hazards)
            {
                var dir = shape.Direction;
                var local = new Matrix3x2(dir.X, dir.Y, -dir.Y, dir.X, shape.Center.X, shape.Center.Y);
                handle.SetTransform(local * world);
                DrawHazard(handle, shape, time, boss.Move);
            }
            handle.SetTransform(Matrix3x2.Identity);
            handle.UseShader(null);
        }
    }

    private void Stamp(DrawingHandleWorld handle, string state, float scale, Color color,
        float x = 0, float y = 0, int frame = 0)
    {
        var texture = _frames[state][frame];
        handle.DrawTextureRect(texture, Box2.CenteredAround(new Vector2(x, y), texture.Size * scale), color);
    }

    private void Strip(DrawingHandleWorld handle, string state, float length, float height, Color color,
        float x = 0, float y = 0)
    {
        handle.DrawTextureRect(_frames[state][0], Box2.CenteredAround(new Vector2(x, y), new Vector2(length, height)), color);
    }

    private void DrawMove(DrawingHandleWorld handle, RoaringKnightComponent boss, float time, Matrix3x2 world)
    {
        var burst = boss.Move switch
        {
            Awaken => time - 2.75f,
            Defeated => time - 0.6f,
            _ => -1f,
        };
        if (burst is >= 0 and < 0.42f)
            Stamp(handle, "explode", 0.028f, Color.White, frame: Math.Min(5, (int) (burst / 0.07f)));

        var hit = (float) (_timing.CurTime - boss.LastHit).TotalSeconds;
        var block = (float) (_timing.CurTime - boss.LastBlock).TotalSeconds;
        if (hit is >= 0 and < 0.18f)
        {
            Stamp(handle, "spark", 0.135f, Scarlet, x: -0.16f, frame: Math.Min(3, (int) (hit / 0.045f)));
            Stamp(handle, "spark", 0.11f, Color.White, frame: Math.Min(3, (int) (hit / 0.045f)));
        }
        if (block is >= 0 and < 0.259f)
            Stamp(handle, "guard", 0.06f, Color.DeepSkyBlue, frame: Math.Min(6, (int) (block / 0.037f)));

        if (boss.Move is Stars or Starfall or RedStars && time < 3.65f)
        {
            // Map the original scrolling background onto a fan pointing down the aim vector.
            var length = (boss.Aim.Length() + 4.5f) * Math.Clamp(time / 0.75f, 0, 1);
            var tint = Color.White.WithAlpha(0.52f * Math.Clamp((3.65f - time) * 2, 0, 1));
            var angle = MathF.Atan2(boss.Aim.Y, boss.Aim.X);
            handle.SetTransform(Matrix3x2.CreateRotation(angle) * world);
            for (var i = 0; i < 32; i++)
            {
                var h = (i + 1) * 0.144f;
                var area = new Box2(0.8f + length * i / 32, -h, 0.8f + length * (i + 1) / 32, h);
                var u = (i + 32 - (int) (time * 20) % 32) % 32;
                var slice = UIBox2.FromDimensions(u * 10, 0, 10, 240);
                handle.DrawTextureRectRegion(_frames["smoke"][0], area, tint, slice);
                handle.DrawTextureRectRegion(_frames["streaks"][0], area, tint, slice);
            }
        }
        else if (boss.Move is Split or Fault or Shatter)
        {
            var age = time - KnightPatterns.TearIndex(boss.Move, time) * KnightPatterns.TearInterval(boss.Move)
                - KnightPatterns.CutTime;
            if (age < 0 || age > 1.52f)
                return;
            handle.SetTransform(Matrix3x2.CreateRotation(KnightPatterns.TearAngle(boss.Move, time))
                * Matrix3x2.CreateTranslation(KnightPatterns.TearCenter(boss, time)) * world);
            for (var i = -3; i <= 3; i++)
            {
                var frame = (int) (age * 20 + i + 3) % 6;
                Stamp(handle, age < 0.3f ? "split" : "hit", 0.032f,
                    age < 0.3f ? Color.White : Scarlet.WithAlpha(0.32f), i * 2.4f, frame: frame);
            }
        }
    }

    private void DrawHazard(DrawingHandleWorld handle, KnightHazard shape, float time, KnightMove move)
    {
        var age = shape.Age;
        var warning = age < 0;
        var pulse = 0.75f + 0.24f * MathF.Cos(16 * time);
        var tint = warning ? Scarlet.WithAlpha(pulse) : Color.White;
        switch (shape.Effect)
        {
            case KnightEffect.Cut:
                var length = shape.HalfLength * 2;
                var width = shape.Radius * 2;
                // The full-screen sweep replaces the line on impact.
                if (move == Blackout && !warning)
                    break;
                if (move == Barrage && time >= KnightPatterns.SpinHit)
                    age %= 0.2f;
                if (move == Finish)
                {
                    if (warning)
                    {
                        Strip(handle, "line", 32, 2.4f, Color.Black);
                        Strip(handle, "double", 32, 3.2f, Scarlet.WithAlpha(pulse));
                    }
                    else
                        Strip(handle, "cut0", 25, width * 2, Color.White.WithAlpha(1 - age * 5));
                    break;
                }

                if (warning)
                {
                    Strip(handle, "line", length, 2.4f, Color.Black);
                    Strip(handle, age < -0.22f ? "line" : "mark", length, 1.4f, tint);
                    if (move is Cross or Flurry or Barrage or Blackout)
                        Strip(handle, "double", length, 2, Scarlet.WithAlpha(0.6f));
                }
                else
                {
                    var state = age switch { < 0.05f => "cut0", < 0.1f => "cut1", < 0.15f => "cut2", _ => "cut3" };
                    var slash = move is Cross or Flurry or Barrage;
                    Strip(handle, state, length, width * 2.3f, slash ? Scarlet : Color.White);
                    Strip(handle, "line", length, width * 2, move is Split or Fault or Shatter ? Color.Black : Scarlet);
                    Strip(handle, "shine", length, 1.65f, Color.White.WithAlpha((1 - age * 5) * (slash ? 0.48f : 1)));
                }
                break;
            case KnightEffect.Star when move == Vortex:
                var size = shape.Radius / 30;
                if (!warning)
                {
                    Stamp(handle, "star", size * 0.86f, Color.White.WithAlpha(0.28f), -0.47f);
                    Stamp(handle, "star", size * 0.93f, Color.White.WithAlpha(0.5f), -0.24f);
                }
                Stamp(handle, "star", size, warning ? Color.White.WithAlpha(0.46f) : Color.White);
                break;
            case KnightEffect.Nova:
            case KnightEffect.Star:
                var scale = shape.Radius / 30;
                if (warning)
                {
                    Stamp(handle, "star", scale, age < -1.05f ? Color.White : Color.Red);
                    if (age >= -0.45f)
                    {
                        Stamp(handle, "bright", scale * 0.32f, Color.White);
                        Stamp(handle, "white", scale * 1.35f, Color.White.WithAlpha(pulse * 0.4f));
                    }
                    else if (age >= -1.05f)
                        Stamp(handle, "red", scale * 0.27f, Color.White);
                }
                else
                {
                    Stamp(handle, "flash", scale, Color.White.WithAlpha(1 - age / 0.16f));
                    Stamp(handle, "half", scale, Color.White, -age * 3);
                    Stamp(handle, "other", scale, Color.White, age * 3);
                    if (age < 0.07f)
                        Stamp(handle, "bright", scale, Color.White);
                }
                break;
            case KnightEffect.Sword:
                if (warning)
                {
                    if (age > -0.44f)
                        Strip(handle, "line", 11.3f, 0.58f, Scarlet.WithAlpha(pulse * 0.72f), 5.65f);
                    Stamp(handle, "sword", 0.028f, age < -0.6f ? Violet : tint);
                }
                else
                {
                    for (var i = 1; i < 6; i++)
                        Stamp(handle, "sword", 0.028f, Scarlet.WithAlpha(0.55f - i * 0.09f), -i * 0.55f);
                    Stamp(handle, "sword", 0.028f, Color.White);
                }
                break;
            case KnightEffect.OrbitSword:
                Stamp(handle, "sword", 0.026f, Violet.WithAlpha(0.35f), -0.45f);
                Stamp(handle, "sword", 0.026f, warning ? Violet : Color.White);
                break;
            case KnightEffect.Skewer:
                // Leave a fading mark on the original lane while the blade travels down it.
                if (age < 0.6f)
                    Strip(handle, "line", 22, 1.25f, Scarlet.WithAlpha(warning ? pulse : (0.6f - age) * 0.9f),
                        7.5f - Math.Max(0, age) * KnightPatterns.SkewerSpeed);
                if (!warning)
                    Stamp(handle, "pierce", 0.035f, Scarlet.WithAlpha(0.52f), -0.68f);
                Stamp(handle, "blade", 0.035f, Color.White);
                break;
            case KnightEffect.Blade:
            case KnightEffect.ClosingBlade:
                var blade = shape.Effect == KnightEffect.ClosingBlade ? Scarlet : Color.White;
                Stamp(handle, "blade", 0.043f, blade.WithAlpha(warning ? 0.37f : 0.85f));
                break;
            case KnightEffect.Tooth:
                Stamp(handle, shape.Direction.X + shape.Direction.Y < 0 ? "twin" : "tooth", 0.028f, tint);
                break;
            case KnightEffect.ScarletShard:
                if (warning)
                    Strip(handle, "line", 2.4f, 0.48f, Scarlet.WithAlpha(pulse * 0.6f), 1.2f);
                else
                    Stamp(handle, "hollow", 0.024f, Scarlet.WithAlpha(0.45f), -0.25f);
                Stamp(handle, "hollow", 0.026f, warning ? Scarlet.WithAlpha(pulse) : Scarlet);
                break;
            case KnightEffect.Shard:
                Stamp(handle, "trail", 0.021f, Color.White.WithAlpha(0.35f), -0.15f);
                Stamp(handle, "shard", 0.023f, Color.White);
                break;
        }
    }
}
