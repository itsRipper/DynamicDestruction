using System.Diagnostics;
using System.IO;
using BepInEx;
using BepInEx.Logging;

namespace DynamicDestruction.Framework;

public static class SupportedGame
{
    public const string VerifiedBuild = "1.3.5.48982";

    // The numeric fields: the version strings carry a different, longer build label.
    public static string InstalledBuild()
    {
        var executable = Path.Combine(BepInEx.Paths.GameRootPath, "EscapeFromTarkov.exe");
        if (!File.Exists(executable)) return "";
        var info = FileVersionInfo.GetVersionInfo(executable);
        return info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart + "." + info.FilePrivatePart;
    }

    public static bool Check(ManualLogSource log, string supportedBuild = VerifiedBuild)
    {
        var installed = InstalledBuild();
        if (installed == supportedBuild) return true;
        var executable = Path.Combine(BepInEx.Paths.GameRootPath, "EscapeFromTarkov.exe");
        var text = File.Exists(executable) ? FileVersionInfo.GetVersionInfo(executable).FileVersion ?? "" : "missing";
        log.LogError(TraceLine.Format("FND_UNSUPPORTED_GAME", ("installed", installed), ("file_version", text), ("supported", supportedBuild)));
        return false;
    }
}
