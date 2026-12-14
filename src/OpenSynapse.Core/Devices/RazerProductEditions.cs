using System.Collections.Frozen;

namespace OpenSynapse.Core.Devices;

/// <summary>
/// Display and artwork identities only. The enumerated PID, connection name and profile key
/// remain unchanged. Source: Synapse product bundles' editionId and productTranslations
/// (decimal PID_EID), supplemented by matching Chroma DeviceManifest_PID_EID entries.
/// </summary>
public static class RazerProductEditions
{
    private static readonly FrozenDictionary<ushort, Dictionary<int, string>> Names = Build();

    // These links share artwork but must not change driver or protocol selection.
    public static ushort ProductId(ushort pid) => pid switch
    {
        0x0271 => 0x0258,
        0x0290 or 0x0291 => 0x0292,
        0x0296 or 0x0297 => 0x0298,
        0x00AC => 0x00AA,
        0x00BA => 0x00B9,
        0x00CE => 0x00CC,
        0x00D8 => 0x00D6,
        0x056C => 0x056B,
        0x057A => 0x0579,
        0x0588 => 0x0587,
        0x0A55 => 0x0A4E,
        0x0A58 => 0x0A51,
        0x101E => 0x101F,
        _ => RazerProductAliases.Canonical(pid),
    };

    public static bool HasEditions(ushort pid) => Names.ContainsKey(ProductId(pid));

    public static string DisplayName(ushort pid, int? edition, string catalogName)
    {
        var product = ProductId(pid);
        if (edition is { } id && Names.TryGetValue(product, out var variants) &&
            variants.TryGetValue(id, out var name)) return name;

        // The original catalog labels these PIDs with the colour of edition zero.
        // A missing or unrecognised reply is not evidence of that colour.
        return product switch
        {
            0x00D6 => "Razer Basilisk V3 Pro 35K Phantom",
            0x0071 => "Razer DeathAdder Essential",
            0x0211 => "Razer BlackWidow Chroma",
            _ => catalogName,
        };
    }

    public static int ArtworkEdition(ushort pid, int? edition) =>
        edition is > 0 and <= byte.MaxValue && Names.TryGetValue(ProductId(pid), out var variants) &&
        variants.ContainsKey(edition.Value) ? edition.Value : 0;

    private static FrozenDictionary<ushort, Dictionary<int, string>> Build()
    {
        var names = new Dictionary<ushort, Dictionary<int, string>>();
        void Add(ushort pid, string model, params (int Id, string Variant)[] variants)
        {
            var entries = new Dictionary<int, string>();
            foreach (var (id, variant) in variants)
                entries.Add(id, variant.Length == 0 ? $"Razer {model}" : $"Razer {model} {variant}");
            names.Add(pid, entries);
        }

        Add(0x005C, "DeathAdder Elite", (128, "Overwatch Edition"), (129, "Destiny 2 Edition"), (130, "SKT T1 Edition"));
        Add(0x0060, "Lancehead TE", (128, "Mercury White"), (129, "Gunmetal Grey"), (130, "Quartz Pink"));
        Add(0x0062, "Atheris", (128, "Mercury Edition"), (129, "Stormtrooper Edition"),
            (130, "Pokémon Pikachu Limited Edition"), (131, "Quartz Edition"));
        Add(0x0064, "Basilisk", (128, "Quartz Pink"), (129, "Mercury White"));
        Add(0x0065, "Basilisk Essential", (128, "CrossFire Edition"));
        Add(0x0071, "DeathAdder Essential", (0, "White Edition"), (128, "Pokémon Pikachu Limited Edition"),
            (129, "Pokémon Limited Edition"));
        Add(0x0073, "Mamba Wireless", (128, "Gears 5 Edition"));
        Add(0x0078, "Viper", (130, "Quartz Edition"), (131, "Mercury Edition"));
        (int, string)[] viperAndDock = [(128, "Quartz Edition"), (129, "Mercury Edition"),
            (130, "Cyberpunk 2077 Edition"), (131, "LPL Limited Edition"), (132, "Pokémon Edition")];
        Add(0x007A, "Viper Ultimate", viperAndDock);
        Add(0x007E, "Mouse Dock Chroma", viperAndDock);
        Add(0x007C, "DeathAdder V2 Pro", (128, "Genshin Impact Edition"));
        Add(0x0083, "Basilisk X HyperSpeed", (128, "CrossFire 2021 Edition"), (129, "Minions Edition"));
        Add(0x0084, "DeathAdder V2", (128, "BAPE Edition"), (129, "Halo Infinite Edition"), (130, "Special Edition"));
        Add(0x008A, "Viper Mini", (128, "One Piece Edition"), (129, "Doraemon Edition"),
            (131, "Doraemon Edition"), (132, "Sanrio Limited Edition"));
        Add(0x008C, "DeathAdder V2 Mini", (128, "Tencent Esports Edition"));
        Add(0x0091, "Viper 8KHz", (129, "ESL Edition"));
        Add(0x0094, "Orochi V2", (128, "Customs Edition"), (129, "White Edition"), (130, "Customs White Edition"),
            (131, "Roblox Edition"), (132, "Minions Edition"), (133, "Pokémon Edition"), (134, "Strike Edition"),
            (135, "Quartz Edition"), (136, "EVISU Edition"), (138, "Hello Kitty and Friends Edition"));
        Add(0x0098, "DeathAdder Essential", (128, "White Edition"), (130, "Sanrio Global Edition"),
            (131, "Pokémon Pikachu Edition"), (132, "Cinnamoroll Edition"), (133, "Kuromi Limited Edition"),
            (134, "Kuromi Limited Edition"), (135, "Hello Kitty and Friends Edition"), (136, "BLACKPINK Edition (Pink)"),
            (144, "Hello Kitty and Friends Edition"), (145, "Pompompurin Edition"));
        Add(0x0099, "Basilisk V3", (128, "White Edition"));
        Add(0x009C, "DeathAdder V2 X HyperSpeed", (128, "Customs Edition"));
        Add(0x00A3, "Cobra", (128, "Minecraft Edition"), (129, "Pokémon Edition"), (130, "Gengar Edition"),
            (131, "Zenless Zone Zero Edition"), (132, "Cinnamoroll Edition"), (133, "Espeon & Umbreon Edition"),
            (134, "Pikachu & Eevee Edition"));
        Add(0x00A5, "Viper V2 Pro", (128, "White Edition"), (130, "PUBG: BATTLEGROUNDS Edition"));
        Add(0x00AA, "Basilisk V3 Pro", (128, "White Edition"));
        Add(0x00AF, "Cobra Pro", (128, "White Edition"));
        Add(0x00B6, "DeathAdder V3 Pro", (128, "White Edition"), (129, "Faker Edition"),
            (130, "Gamers8 2023 Edition"), (131, "Gamers8 | Qiddiya Edition"), (132, "Fortnite Edition"));
        Add(0x00B9, "Basilisk V3 X HyperSpeed", (128, "White Edition"));
        Add(0x00BE, "DeathAdder V4 Pro", (128, "White Edition"), (130, "Esports Green Edition"),
            (131, "NiKo Edition"), (132, "Evangelion (EVA-01) Edition"));
        Add(0x00C0, "Viper V3 Pro", (128, "White Edition"), (129, "Pokémon Gengar Edition"),
            (130, "Sentinels Edition"), (131, "Faker Edition"), (132, "Esports Green Edition"),
            (133, "Pokémon Pikachu Edition"), (134, "Counter-Strike 2 Edition"), (135, "Evangelion-02 Edition"));
        Add(0x00C2, "DeathAdder V3 Pro HyperPolling", (128, "White Edition"));
        Add(0x00CC, "Basilisk V3 Pro 35K", (128, "White Edition"));
        Add(0x00D6, "Basilisk V3 Pro 35K Phantom", (0, "Green Edition"), (128, "White Edition"), (129, "Black Edition"));
        Add(0x00DD, "Boomslang 20th Anniversary", (128, "Krakoff White Edition"));
        Add(0x00DE, "Viper V3 Pro SE", (128, "Pokémon Pikachu Edition (2026)"), (129, "Pokémon Gengar Edition (2026)"),
            (130, "Delta Force Edition"), (131, "Wuthering Waves Edition"), (132, "Honkai Star Rail Edition"));
        Add(0x00E0, "Orochi V2", (128, "White Edition"), (129, "Quartz Edition"));
        Add(0x00E2, "Basilisk V4 Pro", (128, "White Edition"));
        Add(0x00E5, "Viper V4 Pro", (128, "White Edition"), (129, "Carbon Fiber Edition"),
            (130, "Esports Green Edition"), (131, "Faker Edition"), (132, "Purple Edition"),
            (133, "Pokémon Pixel Art Edition"), (134, "Karmine Corp Edition"));
        Add(0x00EB, "Basilisk V4 HyperSpeed", (128, "White Edition"));

        Add(0x0203, "BlackWidow Chroma", (1, "Origin PC"), (2, "Stealth"), (3, "Call of Duty Edition"));
        Add(0x0209, "BlackWidow TE Chroma", (1, "Stealth"), (128, "V2"), (129, "V2"), (130, "V2"), (131, "V2 Quartz Pink"));
        Add(0x0211, "BlackWidow Chroma", (0, "Overwatch"), (1, "Deus Ex"));
        Add(0x0216, "BlackWidow X Chroma", (128, "Mercury Edition"), (129, "Gunmetal Edition"), (130, "Gold Edition"));
        Add(0x021E, "Ornata Chroma", (128, "Destiny 2 Edition"), (129, "Pokémon Edition"));
        Add(0x0227, "Huntsman", (128, "Quartz Pink"), (129, "Mercury White"), (130, "Gears 5 Edition"), (131, "Quartz Pink"));
        Add(0x022A, "Cynosa Chroma", (128, "CrossFire Edition"));
        Add(0x0235, "BlackWidow Lite", (128, "Mercury White"), (129, "Stormtrooper Edition"));
        Add(0x0237, "BlackWidow Essential", (130, "Pokémon Edition"), (131, "Arknights Rhodes Island Limited Edition"));
        Add(0x0241, "BlackWidow", (128, ""), (129, "Halo Infinite Edition"), (130, "Mercury Edition"));
        Add(0x0243, "Huntsman Tournament Edition", (128, "Green On Black"));
        Add(0x0244, "Tartarus Pro", (128, "Mercury White"));
        Add(0x024E, "BlackWidow V3", (128, "Quartz Edition"), (129, "Yellow Switch Edition"),
            (130, "Halo Infinite Edition"), (131, "Roblox Edition"), (132, "BAPE Edition"),
            (133, "EVISU Edition"), (134, "Special Edition"));
        Add(0x0257, "Huntsman Mini", (128, "Mercury White"), (129, ""), (130, "Mercury White"),
            (131, "Special Edition"), (132, "Quartz Edition"));
        Add(0x0258, "BlackWidow V3 Mini HyperSpeed", (128, ""), (129, "Phantom Edition"), (130, "Phantom Edition"));
        Add(0x025D, "Ornata V2", (128, "Tencent Esports Edition"));
        Add(0x0269, "Huntsman Mini JP", (128, "Mercury White"), (129, ""), (130, "Mercury White"));
        Add(0x026B, "Huntsman V2 Tenkeyless", (128, ""), (129, "ESL Edition"), (130, "Quartz Edition"), (132, "Special Edition"));
        Add(0x026C, "Huntsman V2", (128, ""), (129, "PUBG: BATTLEGROUNDS Edition"));
        Add(0x0287, "BlackWidow V4", (128, ""), (129, "Quartz Edition"));
        Add(0x028D, "BlackWidow V4 Pro", (128, ""), (129, ""), (130, "White Edition"));
        Add(0x0292, "DeathStalker V2 Pro", (128, ""), (129, "White Edition"), (130, "White Edition"));
        Add(0x0293, "BlackWidow V4 X", (128, ""), (129, "Fortnite Edition"), (130, "Minecraft Edition"),
            (131, "Pokémon Edition"), (132, "Nissin Edition"), (133, "Zenless Zone Zero Edition"));
        Add(0x0298, "DeathStalker V2 Pro Tenkeyless", (128, ""), (130, "White Edition"));
        Add(0x02A2, "Ornata V3 X", (128, "Special Edition"));
        Add(0x02A3, "Ornata V3 Tenkeyless", (128, "Hello Kitty and Friends Edition"), (129, "Kuromi Limited Edition"),
            (130, "Sanrio Characters Limited Edition"), (131, "Kuromi Edition"), (132, "Cinnamoroll Edition"),
            (133, "BLACKPINK Edition"), (134, "BLACKPINK Edition"), (135, "Pompompurin Edition"),
            (136, "Espeon/Umbreon Edition"), (137, "Pikachu/Eevee Edition"));
        Add(0x02A5, "BlackWidow V4 75%", (128, ""), (129, "White Edition"), (130, ""), (131, "White Edition"),
            (132, "Phantom Green Edition"), (133, "Phantom White Edition"), (134, "Phantom Black Edition"));
        Add(0x02A7, "Huntsman V3 Pro Tenkeyless", (128, "White Edition"), (130, "Counter-Strike 2 Edition"));
        Add(0x02B0, "Huntsman V3 Pro Mini", (128, "White Edition"));
        Add(0x02D7, "BlackWidow V4 Tenkeyless HyperSpeed", (129, "Evangelion Edition"), (130, ""),
            (131, "Wuthering Waves Edition"), (132, "Honkai Star Rail Edition"), (133, "Evangelion (EVA-01) Edition"));
        Add(0x0A24, "BlackWidow V3 Tenkeyless", (128, ""), (130, "Pokémon Edition"), (131, "Pokémon Edition"));

        Add(0x0C00, "Firefly", (0, "Hard Edition"), (1, "Cloth Edition"));
        Add(0x0C02, "Goliathus Extended Chroma", (128, "Quartz Pink"), (129, "Mercury White"),
            (130, "Gears of War 5 Edition"), (132, "Halo Infinite Edition"), (133, "Fortnite Edition"));
        Add(0x0C08, "Firefly V2 Pro", (128, "White Edition"), (129, "Phantom Black Edition"),
            (130, "Phantom Green Edition"), (131, "Phantom White Edition"));
        Add(0x0F08, "Base Station Chroma", (128, "Quartz Pink"), (129, "Mercury White"));
        Add(0x0F17, "Tomahawk", (128, "ATX"), (129, "Mini-ITX"));
        Add(0x0F20, "Base Station V2 Chroma", (128, "Quartz Pink"), (129, "Mercury White"));
        Add(0x0F21, "Thunderbolt 4 Dock Chroma", (128, "Mercury"));
        Add(0x0F52, "Thunderbolt 5 Dock Chroma", (128, "Mercury White"));
        Add(0x0F59, "Monitor Stand Chroma", (128, "Mercury"));
        Add(0x0F5A, "Laptop Monitor Stand Chroma", (128, "Mercury"));
        Add(0x0F5C, "Handheld Dock Chroma", (128, "Mercury White"));

        // Audio uses the edition from its own transport, never a generic HID probe.
        Add(0x051A, "Nari Ultimate", (128, "Overwatch Lucio Edition"), (129, "PewDiePie Edition"));
        Add(0x0528, "BlackShark V2 Pro", (128, "Rainbow Six Edition"), (129, "White Edition"));
        Add(0x056B, "Kraken V4", (128, "Evangelion Edition"));
        Add(0x0574, "Barracuda X Chroma", (128, "White Edition"), (129, "Phantom Green Edition"),
            (130, "Phantom Black Edition"), (131, "Phantom White Edition"));
        Add(0x0579, "BlackShark V3", (128, "White Edition"), (130, "Delta Force Edition"));
        Add(0x0587, "Kraken Kitty V3 Pro", (128, "White Edition"), (129, "Quartz Edition"));
        Add(0x0A4E, "BlackShark V3 Pro For Xbox", (128, "White Edition"), (129, "Esports Green Edition"),
            (130, "2XKO Edition"));
        Add(0x0A51, "BlackShark V3 For Xbox", (128, "White Edition"));
        Add(0x101F, "BlackShark V3 For PlayStation", (128, "White Edition"));
        return names.ToFrozenDictionary();
    }
}
