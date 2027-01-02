// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._ScavPrototype.RoaringKnight;

[Serializable, NetSerializable]
public enum KnightMove : byte
{
    Dormant,
    Awaken,
    Enrage,
    Stars,
    Swords,
    Split,
    Corridor,
    Cross,
    Flurry,
    Blink,
    Vortex,
    Finish,
    Recover,
    Defeated,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class RoaringKnightComponent : Component
{
    [AutoNetworkedField, ViewVariables]
    public KnightMove Move;

    [AutoNetworkedField, AutoPausedField]
    public TimeSpan Started;

    // Locked in the knight's local space so the pattern follows a moving shuttle.
    [AutoNetworkedField]
    public Vector2 Aim;

    [AutoNetworkedField]
    public int Phase = 1;

    [AutoNetworkedField]
    public int Sequence;

    [AutoNetworkedField]
    public float Health = 1f;

    [AutoNetworkedField, AutoPausedField]
    public TimeSpan LastHit;

    [AutoNetworkedField, AutoPausedField]
    public TimeSpan LastBlock;

    public bool Guarded => Move is KnightMove.Dormant or KnightMove.Awaken or KnightMove.Enrage or KnightMove.Blink
        or KnightMove.Vortex or KnightMove.Finish or KnightMove.Defeated;

    public const float WakeRange = 7f;
    public const float FightRange = 11f;
}

[Serializable, NetSerializable]
public sealed class KnightImpactEvent : EntityEventArgs;
