using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

internal enum PlayerMenuCardPlate
{
    ForSale,
    Owned,
    Equipped,
}

internal enum PlayerMenuCardTone
{
    Gold,
    Sale,
    Warning,
}

// What the card's picture pane holds: the picture, the prefab's NO ICON label, or nothing (a suit
// picture still being rendered).
internal enum PlayerMenuCardPicture
{
    Empty,
    Picture,
    NoIconLabel,
}

/// <summary>
/// Everything one CosmeticCard shows, before colours: object name, texts, plate and status tone,
/// whether the border is the bright Gold frame, and what the picture pane holds.
/// </summary>
internal readonly struct PlayerMenuCardFace
{
    internal readonly string ObjectName;
    internal readonly string Name;
    internal readonly string Status;
    internal readonly PlayerMenuCardTone StatusTone;
    internal readonly PlayerMenuCardPlate Plate;
    internal readonly bool Selected;
    internal readonly bool BrightBorder;
    internal readonly PlayerMenuCardPicture Picture;

    internal PlayerMenuCardFace(
        string objectName,
        string name,
        string status,
        PlayerMenuCardTone statusTone,
        PlayerMenuCardPlate plate,
        bool selected,
        bool brightBorder,
        PlayerMenuCardPicture picture)
    {
        ObjectName = objectName;
        Name = name;
        Status = status;
        StatusTone = statusTone;
        Plate = plate;
        Selected = selected;
        BrightBorder = brightBorder;
        Picture = picture;
    }
}

/// <summary>
/// Unity-free faces of the Player Menu's cards: MoreCompany cosmetics and suits share the CosmeticCard
/// prefab and the CardGrid. Themes find both by the <c>CosCard_</c> object prefix.
/// </summary>
internal static class PlayerMenuCards
{
    internal const string ObjectPrefix = "CosCard_";
    internal const string SuitObjectPrefix = ObjectPrefix + "Suit_";

    // Only the price speaks to affordability: an unowned card keeps the neutral plate whether or not
    // it is affordable. A cosmetic's border is bright when it is worn or selected.
    internal static PlayerMenuCardFace Cosmetic(
        string cosmeticId,
        string label,
        bool owned,
        bool equipped,
        bool selected,
        bool canAfford,
        string priceText,
        bool hasIcon)
    {
        return new PlayerMenuCardFace(
            ObjectPrefix + cosmeticId,
            label,
            owned ? (equipped ? "EQUIPPED" : "OWNED") : priceText,
            Tone(owned, canAfford),
            Plate(owned, equipped),
            selected,
            brightBorder: equipped || selected,
            hasIcon ? PlayerMenuCardPicture.Picture : PlayerMenuCardPicture.NoIconLabel);
    }

    // A suit's border is bright only when the suit is selected: selection, not the worn suit, is the
    // bright frame. The pane stays empty until the suit's picture is ready.
    internal static PlayerMenuCardFace Suit(
        string suitName,
        bool owned,
        bool equipped,
        bool selected,
        bool canAfford,
        string priceText,
        bool pictureReady)
    {
        return new PlayerMenuCardFace(
            SuitObjectPrefix + suitName,
            (suitName ?? string.Empty).ToUpperInvariant(),
            owned ? (equipped ? "[EQUIPPED]" : "[OWNED]") : priceText,
            Tone(owned, canAfford),
            Plate(owned, equipped),
            selected,
            brightBorder: selected,
            pictureReady ? PlayerMenuCardPicture.Picture : PlayerMenuCardPicture.Empty);
    }

    // The suits the Suits tab shows as cards, in catalog order. Each card selects its entry's
    // unlockable id.
    internal static List<SuitCatalogEntry> SuitCards(IReadOnlyList<SuitCatalogEntry> catalog)
    {
        var cards = new List<SuitCatalogEntry>();
        if (catalog == null)
            return cards;
        for (int i = 0; i < catalog.Count; i++)
        {
            if (catalog[i].IsSuit && catalog[i].HasMaterial)
                cards.Add(catalog[i]);
        }
        return cards;
    }

    private static PlayerMenuCardTone Tone(bool owned, bool canAfford) =>
        owned ? PlayerMenuCardTone.Gold : canAfford ? PlayerMenuCardTone.Sale : PlayerMenuCardTone.Warning;

    private static PlayerMenuCardPlate Plate(bool owned, bool equipped) =>
        !owned ? PlayerMenuCardPlate.ForSale : equipped ? PlayerMenuCardPlate.Equipped : PlayerMenuCardPlate.Owned;
}
