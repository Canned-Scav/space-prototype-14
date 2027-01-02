// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._ScavPrototype.RoaringKnight;
using Content.Shared.Damage;
using Robust.Shared.Prototypes;

namespace Content.Server._ScavPrototype.RoaringKnight;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class RoaringKnightBrainComponent : Component
{
    [DataField(required: true)]
    public DamageSpecifier ProjectileDamage = default!;

    [DataField(required: true)]
    public DamageSpecifier CutDamage = default!;

    [DataField(required: true)]
    public DamageSpecifier VortexDamage = default!;

    [DataField(required: true)]
    public DamageSpecifier FinisherDamage = default!;

    [DataField(required: true)]
    public DamageSpecifier BreachDamage = default!;

    [DataField(required: true)]
    public EntProtoId Reward;

    [AutoPausedField] public TimeSpan NextUpdate;
    [AutoPausedField] public TimeSpan LastContact;
    [AutoPausedField] public TimeSpan NextPursuit;
    [AutoPausedField] public TimeSpan PursuitAt;
    public bool DistantBlink;
    public EntityUid? Target;
    public readonly Dictionary<EntityUid, TimeSpan> HitCooldown = new();
    public bool ResumeVortex;
    public readonly HashSet<KnightMove> UsedMoves = new();
    public int Cue;
}
