using System;
using Fika.Core.Networking.Models;

namespace UntarControl.Fika;

// season and other characters don't mix. the server says why in place of the host's version, and fika would complain about that version
internal static class Joining
{
    private const string Mark = "untarcontrol: ";

    internal static void After(bool __result, CreateMatch result, ref string errorMessage)
    {
        if (!__result && result.GameVersion?.StartsWith(Mark, StringComparison.Ordinal) == true) errorMessage = result.GameVersion[Mark.Length..];
    }
}
