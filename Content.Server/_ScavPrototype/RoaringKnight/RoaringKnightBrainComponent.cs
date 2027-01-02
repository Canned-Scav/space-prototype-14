// SPDX-License-Identifier: AGPL-3.0-or-later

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
    public DamageSpecifier BreachDamage = default!;

    [DataField(required: true)]
    public EntProtoId Reward;

    [AutoPausedField] public TimeSpan NextUpdate;
    [AutoPausedField] public TimeSpan LastContact;
    [AutoPausedField] public TimeSpan NextPursuit;
    public EntityUid? Target;
    public readonly Dictionary<EntityUid, TimeSpan> HitCooldown = new();
    public bool ResumeVortex;
    public int Cue;
}
