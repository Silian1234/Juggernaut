// F12 (BepInEx Configuration Manager). Server settings mirror the server (owner rule); the hotkey is local.
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;

namespace JuggernautClient
{
    /// <summary>Raid maps for the F12 toggles; the order matches the server's map ids (Ids).</summary>
    [Flags]
    internal enum RaidMaps
    {
        None = 0,
        Customs = 1 << 0, FactoryDay = 1 << 1, FactoryNight = 1 << 2, Interchange = 1 << 3, Labs = 1 << 4, Labyrinth = 1 << 5,
        Lighthouse = 1 << 6, Reserve = 1 << 7, GroundZero = 1 << 8, GroundZeroHigh = 1 << 9, Shoreline = 1 << 10, Streets = 1 << 11, Woods = 1 << 12,
    }

    internal static class SettingsMenu
    {
        private const string Power = "1. Power", Thermal = "2. Thermal module", Boss = "3. Juggernaut boss", Suit = "4. Suit",
            Armor = "5. Armor durability", Loot = "6. Raid loot";
        private static readonly string[] Sections = { Power, Thermal, Boss, Suit, Armor, Loot };

        private static readonly string[] MapIds =
            { "bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "labyrinth", "lighthouse", "rezervbase",
              "sandbox", "sandbox_high", "shoreline", "tarkovstreets", "woods" };

        // armor zones (server keys) and their F12 names
        private static readonly (string Key, string Name)[] Zones =
        {
            ("torso", "Front / back plates"), ("side", "Sides"), ("collar", "Collar"), ("shoulder", "Shoulders"), ("forearm", "Forearms"),
            ("groin", "Groin"), ("thigh", "Thighs"), ("calf", "Calves"),
            ("helmet_top", "Helmet: top"), ("helmet_back", "Helmet: back"), ("helmet_ears", "Helmet: ears"), ("helmet_face", "Helmet: face"),
        };

        private static ConfigEntry<float> _drain, _range;
        private static ConfigEntry<bool> _thermal;
        private static ConfigEntry<bool> _bossOn, _bossTest, _bossUnarmed;
        private static ConfigEntry<float> _bossChance, _bossHealth, _bossDamage, _bossBack, _bossGrenadeDmg, _bossGrenadeRadius, _bossInterval;
        private static ConfigEntry<RaidMaps> _bossMaps, _setMaps, _cellMaps;
        private static ConfigEntry<float> _jump, _setChance, _cellChance;
        private static readonly Dictionary<string, ConfigEntry<float>> _durability = new();
        private static ConfigEntry<string> _color;
        private static bool _syncing, _dirty;
        private static float _changedAt;

        internal static Color OutlineColor { get; private set; } = new Color(1f, 0.1f, 0.1f, 1f);

        internal static void Init(ConfigFile config)
        {
            _drain = config.Bind(Power, "Minutes per power cell", 5f, Desc("How long one power cell powers the set in raid. Server setting.", 4, new AcceptableValueRange<float>(0.5f, 60f)));
            _thermal = config.Bind(Thermal, "Enabled", true, Desc("Allow the thermal targeting module. Server setting.", 3));
            _range = config.Bind(Thermal, "Range (m)", 250f, Desc("Maximum outline distance. Server setting.", 2, new AcceptableValueRange<float>(10f, 1000f)));
            _color = config.Bind(Thermal, "Outline colour", "#FF1A1A", Desc("Outline colour as #RRGGBB. Server setting.", 1));
            const string Restart = " Takes effect when the server loads: restart the game (SPT server) after changing it.";
            const string NextRaid = " Applied from the next raid.";
            _bossOn = config.Bind(Boss, "Boss enabled", true, Desc("The Juggernaut boss can spawn in raids on the maps below." + NextRaid, 10));
            _bossMaps = config.Bind(Boss, "Boss maps", RaidMaps.Labs, Desc("Maps where the boss can spawn. On Labs and Factory he uses the old spawn zones, elsewhere the zones of the map's own bosses." + NextRaid, 9));
            _bossChance = config.Bind(Boss, "Spawn chance (%)", 25f, Desc("Chance per raid on a boss map that the boss spawns. Independent of the loot chances." + NextRaid, 8, new AcceptableValueRange<float>(0f, 100f)));
            _bossTest = config.Bind(Boss, "Test mode", false, Desc("Boss spawns in every raid on every map, 100%, about 10 seconds after the raid starts, close to the first human player. Ignores the map list." + NextRaid, 7));
            _bossUnarmed = config.Bind(Boss, "Test mode: unarmed boss", false, Desc("Test mode only: the boss spawns without his PKP and grenade launcher (melee only), so you can walk around him and check the battery pack hits on his back and sides." + NextRaid, 7));
            _bossHealth = config.Bind(Boss, "Health multiplier", 1.5f, Desc("Multiplier on the boss's health per body part." + NextRaid, 6, new AcceptableValueRange<float>(0.1f, 20f)));
            _bossDamage = config.Bind(Boss, "Damage taken multiplier", 0.35f, Desc("Multiplier on all damage the boss takes (not from behind). Applied live on the raid host.", 5, new AcceptableValueRange<float>(0.01f, 2f)));
            _bossBack = config.Bind(Boss, "Damage from behind multiplier", 1.0f, Desc("Multiplier instead of the one above for hits on the battery pack (back and sides of the torso). Any such hit switches his armor off for 25 s: full damage from every side, no sprint. Applied live on the raid host.", 4, new AcceptableValueRange<float>(0.01f, 5f)));
            _bossGrenadeDmg = config.Bind(Boss, "Grenade damage multiplier", 0.4f, Desc("Multiplier on the damage of the boss's grenades." + Restart, 3, new AcceptableValueRange<float>(0.05f, 5f)));
            _bossGrenadeRadius = config.Bind(Boss, "Grenade radius multiplier", 0.5f, Desc("Multiplier on the explosion radius of the boss's grenades." + Restart, 2, new AcceptableValueRange<float>(0.1f, 5f)));
            _bossInterval = config.Bind(Boss, "Seconds between grenade shots", 0.6f, Desc("Minimum time between the boss's grenade shots. Applied live on the raid host.", 1, new AcceptableValueRange<float>(0.1f, 10f)));

            _jump = config.Bind(Suit, "Jump height", 2f, Desc("Jump height multiplier while the suit is powered (1 = normal jump). Applied live.", 1, new AcceptableValueRange<float>(1f, 4f)));

            int order = Zones.Length;
            foreach (var (key, name) in Zones)
                _durability[key] = config.Bind(Armor, name + " (max durability)", 85f, Desc("Maximum durability of this armor zone (class 6 Aramid, the wear rate does not change). " +
                    "Parts you already own keep their share of wear: a part at half durability stays at half." + Restart, order--, new AcceptableValueRange<float>(10f, 1000f)));

            _setChance = config.Bind(Loot, "Suit + helmet chance (%)", 1f, Desc("Chance per raid on the maps below that the full set (suit and helmet together) lies somewhere on the map as loose loot. One roll for both: if two free spots are not found, neither spawns." + NextRaid, 4, new AcceptableValueRange<float>(0f, 100f)));
            _setMaps = config.Bind(Loot, "Suit + helmet maps", RaidMaps.Labs | RaidMaps.Reserve | RaidMaps.Interchange | RaidMaps.Lighthouse | RaidMaps.Streets,
                Desc("Maps where the set can lie as loot." + NextRaid, 3));
            _cellChance = config.Bind(Loot, "Power cell weight (% of powerbank)", 25f, Desc("Power cells are added to every container that can hold a Portable Powerbank, with this share of the powerbank's chance there (100 = as often as a powerbank). Separate from the set." + NextRaid, 2, new AcceptableValueRange<float>(0f, 500f)));
            _cellMaps = config.Bind(Loot, "Power cell maps", AllMaps(), Desc("Maps where power cells can be found in containers." + NextRaid, 1));

            ServerSettings.Loaded += Show;
            config.SettingChanged += OnChanged;
            Show(ServerSettings.Get());
        }

        private static RaidMaps AllMaps()
        {
            var all = RaidMaps.None;
            for (int i = 0; i < MapIds.Length; i++) all |= (RaidMaps)(1 << i);
            return all;
        }

        private static RaidMaps ToFlags(List<string> maps, RaidMaps fallback)
        {
            if (maps == null) return fallback;
            var flags = RaidMaps.None;
            for (int i = 0; i < MapIds.Length; i++)
                if (maps.Any(m => string.Equals(m, MapIds[i], StringComparison.OrdinalIgnoreCase))) flags |= (RaidMaps)(1 << i);
            return flags;
        }

        private static List<string> ToIds(RaidMaps flags)
        {
            var ids = new List<string>();
            for (int i = 0; i < MapIds.Length; i++)
                if ((flags & (RaidMaps)(1 << i)) != 0) ids.Add(MapIds[i]);
            return ids;
        }

        private static ConfigDescription Desc(string text, int order, AcceptableValueBase range = null) =>
            new ConfigDescription(text + " Shared by everyone on this server; only the settings owner can change it.",
                range, new ConfigurationManagerAttributes { Order = order });

        private static void Show(JugSettings s)
        {
            if (_drain == null || s == null) return;
            _syncing = true;
            try
            {
                _drain.Value = s.DrainMinutes; _thermal.Value = s.ThermalEnabled; _range.Value = s.ThermalRange; _color.Value = s.OutlineColor;
                _bossOn.Value = s.BossEnabled; _bossChance.Value = s.BossChance; _bossTest.Value = s.BossTestMode; _bossUnarmed.Value = s.BossTestUnarmed; _bossHealth.Value = s.BossHealth;
                _bossDamage.Value = s.BossDamageTaken; _bossBack.Value = s.BossBackDamage; _bossGrenadeDmg.Value = s.BossGrenadeDamage;
                _bossGrenadeRadius.Value = s.BossGrenadeRadius; _bossInterval.Value = s.BossFireInterval;
                _bossMaps.Value = ToFlags(s.BossMaps, _bossMaps.Value);
                _jump.Value = s.JumpHeight;
                foreach (var entry in _durability)
                    if (s.ArmorDurability != null && s.ArmorDurability.TryGetValue(entry.Key, out var max)) entry.Value.Value = max;
                _setChance.Value = s.SetLootChance; _setMaps.Value = ToFlags(s.SetLootMaps, _setMaps.Value);
                _cellChance.Value = s.CellLootChance; _cellMaps.Value = ToFlags(s.CellLootMaps, _cellMaps.Value);
                if (ColorUtility.TryParseHtmlString(s.OutlineColor, out var c)) OutlineColor = c;
            }
            finally { _syncing = false; }
        }

        private static void OnChanged(object sender, SettingChangedEventArgs e)
        {
            if (_syncing || e?.ChangedSetting == null) return;
            if (Array.IndexOf(Sections, e.ChangedSetting.Definition.Section) < 0) return;
            _dirty = true;
            _changedAt = Time.realtimeSinceStartup;
        }

        internal static void Tick()
        {
            if (!_dirty || Time.realtimeSinceStartup - _changedAt < 0.6f) return;
            _dirty = false;
            var wanted = ServerSettings.Get().Copy();
            wanted.DrainMinutes = _drain.Value; wanted.ThermalEnabled = _thermal.Value; wanted.ThermalRange = _range.Value; wanted.OutlineColor = _color.Value;
            wanted.BossEnabled = _bossOn.Value; wanted.BossChance = _bossChance.Value; wanted.BossTestMode = _bossTest.Value; wanted.BossTestUnarmed = _bossUnarmed.Value; wanted.BossHealth = _bossHealth.Value;
            wanted.BossDamageTaken = _bossDamage.Value; wanted.BossBackDamage = _bossBack.Value; wanted.BossGrenadeDamage = _bossGrenadeDmg.Value;
            wanted.BossGrenadeRadius = _bossGrenadeRadius.Value; wanted.BossFireInterval = _bossInterval.Value;
            wanted.BossMaps = ToIds(_bossMaps.Value);
            wanted.JumpHeight = _jump.Value;
            wanted.ArmorDurability = _durability.ToDictionary(x => x.Key, x => x.Value.Value);
            wanted.SetLootChance = _setChance.Value; wanted.SetLootMaps = ToIds(_setMaps.Value);
            wanted.CellLootChance = _cellChance.Value; wanted.CellLootMaps = ToIds(_cellMaps.Value);
            var answer = ServerSettings.Update(wanted);
            if (answer == null) { Show(ServerSettings.Get()); return; }
            if (!answer.Accepted) Plugin.Log.LogWarning("[Juggernaut] settings change refused: this profile is not the settings owner");
            Show(answer);
        }
    }

    // Read by BepInEx Configuration Manager through reflection.
    internal sealed class ConfigurationManagerAttributes
    {
        public int? Order;
    }
}
