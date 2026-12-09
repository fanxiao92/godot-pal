namespace Pal.Core.Events;

/// <summary>Existing Basic script-update word rules, shared by the world and private battles.</summary>
internal static class ScriptWorldUpdateRules
{
    internal static int CountVanishTime(int value) => value == 0 ? 0 : value + (value < 0 ? 1 : -1);

    internal static (int State, int Frame) RestoreNegativeState(int state, int frame, int x, int y,
        int viewportX, int viewportY) => state < 0 &&
        (x < viewportX || x > viewportX + 320 || y < viewportY || y > viewportY + 320)
            ? (Math.Abs(state), 0) : (state, frame);
}
