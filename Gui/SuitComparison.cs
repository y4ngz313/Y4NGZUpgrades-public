namespace Y4NGZUpgrades.Gui;

/// <summary>A held key must be released before a new inspector, or one regaining focus, can use it.</summary>
internal struct SuitComparison
{
    private bool _waitForRelease;

    internal static int MissingTokens(bool owned, int price, int wallet) =>
        owned ? 0 : System.Math.Max(0, price - System.Math.Max(0, wallet));

    internal static string ActionLabel(bool equipped, bool owned, int missing, string price) =>
        equipped ? "EQUIPPED" : owned ? "EQUIP" : missing > 0
            ? InspectorRequirements.PurchaseLabel(InspectorPurchaseState.Shortfall, 0, null, missing)
            : "PURCHASE  " + price;

    internal string Hint(string idle) => ShowWorn ? "WORN SUIT  RELEASE TO RETURN" : idle;
    internal bool CanAct(bool enabled) => !ShowWorn && enabled;
    internal int? WatchedWallet(int? quote) => ShowWorn ? null : quote;
    internal bool ShowWorn { get; private set; }

    // A pointer hold starts on this inspector's own hint and cannot carry across a rebind.
    internal bool Update(bool available, bool keyDown, bool pointerDown)
    {
        if (!available || !keyDown) _waitForRelease = keyDown;
        bool next = available && (pointerDown || (keyDown && !_waitForRelease));
        if (next == ShowWorn) return false;
        ShowWorn = next;
        return true;
    }
}
