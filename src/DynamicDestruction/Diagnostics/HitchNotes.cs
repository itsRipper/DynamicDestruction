using UnityEngine;

namespace DynamicDestruction.Diagnostics;

internal static class HitchNotes
{
    private static string _what = "";
    private static int _frame = -1000;

    public static void Note(string what)
    {
        _what = what;
        _frame = Time.frameCount;
    }

    public static string Recent() => Time.frameCount - _frame <= 1 ? _what : "none";
}
