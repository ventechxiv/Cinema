using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Cinema.Plugin;

/// <summary>A100: when KittyCast must not open prompts or notifications (combat and duties).</summary>
internal static class PlayState
{
    private static readonly ConditionFlag[] BusyFlags =
    [
        ConditionFlag.InCombat, ConditionFlag.BoundByDuty, ConditionFlag.BoundByDuty56, ConditionFlag.BoundByDuty95,
        ConditionFlag.InDeepDungeon,
    ];

    public static bool Busy(ICondition condition) => condition.Any(BusyFlags);
}
