// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared._ScavPrototype.RoaringKnight;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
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
    private static readonly ProtoId<ShaderPrototype> Unshaded = "unshaded";

    private readonly IEntityManager _entities;
    private readonly SharedTransformSystem _transform;
    private readonly IGameTiming _timing;
    private readonly ShaderInstance _shader;
    private readonly List<KnightHazard> _hazards = new();
    private readonly Dictionary<string, Texture[]> _frames = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public RoaringKnightOverlay(IEntityManager entities, SpriteSystem sprites,
        SharedTransformSystem transform, IGameTiming timing, IPrototypeManager prototypes)
    {
        _entities = entities;
        _transform = transform;
        _timing = timing;
        _shader = prototypes.Index(Unshaded).Instance();

        void Load(string file, string name, int count = 1)
        {
            var path = new ResPath($"/Textures/_ScavPrototype/Mobs/RoaringKnight/{file}.rsi");
            var state = sprites.RsiStateLike(new SpriteSpecifier.Rsi(path, name));
            var frames = new Texture[count];
            for (var i = 0; i < count; i++)
                frames[i] = state.GetFrame(RsiDirection.South, i);
            _frames.Add(name, frames);
        }

        foreach (var name in new[] { "star", "white", "bright", "red", "half", "other", "shard", "trail", "tooth", "blade", "sword" })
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

        if (boss.Move == Stars && time < 3.65f)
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
        else if (boss.Move == Split && time >= KnightPatterns.CutTime)
        {
            var age = time - KnightPatterns.CutTime;
            handle.SetTransform(Matrix3x2.CreateRotation(KnightPatterns.SplitAngle(time))
                * Matrix3x2.CreateTranslation(boss.Aim) * world);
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
                if (move == Finish)
                {
                    if (warning)
                        Strip(handle, "line", 32, 2.4f, Color.Black);
                    else
                        Strip(handle, "cut0", 25, width * 2, Color.White.WithAlpha(1 - age * 5));
                    break;
                }

                if (warning)
                {
                    Strip(handle, "line", length, 2.4f, Color.Black);
                    Strip(handle, age < -0.22f ? "line" : "mark", length, 1.4f, tint);
                    if (move is Cross or Flurry)
                        Strip(handle, "double", length, 2, Scarlet.WithAlpha(0.6f));
                }
                else
                {
                    var state = age switch { < 0.05f => "cut0", < 0.1f => "cut1", < 0.15f => "cut2", _ => "cut3" };
                    Strip(handle, state, length, width * 2.3f, Color.White);
                    Strip(handle, "line", length, width * 2, move == Split ? Color.Black : Scarlet);
                    Strip(handle, "shine", length, 1.65f, Color.White.WithAlpha(1 - age * 5));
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
                    Stamp(handle, "sword", 0.027f, Scarlet.WithAlpha(0.3f), -0.18f);
                else
                    Stamp(handle, "sword", 0.027f, Violet.WithAlpha(0.45f), -0.56f);
                Stamp(handle, "sword", 0.027f, tint);
                break;
            case KnightEffect.Blade:
                Stamp(handle, "blade", 0.043f, tint.WithAlpha(warning ? 0.37f : 0.78f));
                break;
            case KnightEffect.Tooth:
                Stamp(handle, "tooth", 0.028f, tint);
                break;
            case KnightEffect.Shard:
                Stamp(handle, "trail", 0.021f, Color.White.WithAlpha(0.35f), -0.15f);
                Stamp(handle, "shard", 0.023f, Color.White);
                break;
        }
    }
}
