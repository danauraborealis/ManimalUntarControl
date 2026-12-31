using UntarControl.Client;

namespace UntarControl.Fika;

// whoever reconnects gets the exits as they are on the host. the ones that are only shut for the host himself would stay shut for him
internal static class Rejoining
{
    internal static void Swap() => Plugin.Try("the exits for a player who reconnects", () => UnTicker.Here?.SwapExits());
}
