namespace ForgeBridge
{
    public static class NativeFourPlayerOverview
    {
        public static bool Request(bool keyReleased, uint focusedSeat) => CommanderNavigation.AllowNativeNavigation(keyReleased) ||
            (focusedSeat != 0 && !CommanderNavigation.HasFocus && LocalMatch.CommanderOverview);
    }
}
