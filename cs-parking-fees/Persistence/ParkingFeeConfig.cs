// This file is part of Parking Fee Control mod.
// Copyright (C) 2026 thiago-rcarvalho, kpgocek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using ParkingFeeControl.Diagnostics;

namespace ParkingFeeControl.Persistence
{

    /// <summary>
    /// Configuration class for Parking Fee Control mod.
    /// Only contains fee settings that are persisted to JSON.
    /// </summary>
    public class ParkingFeeConfig
    {
        public const string CarCategoryType = "car";
        public const string BicycleCategoryType = "bicycle";
        public const string DistrictsCategoryType = "districts";

        // Motorcycle lots are car parking with small slots; this category was merged into car.
        private const string LegacyMotorcycleCategoryType = "motorcycle";

        public const int MinFee = 0;
        public const int MaxFee = 50;

        /// <summary>
        /// Clamp a fee to the range accepted by the game's parking fee policies.
        /// </summary>
        public static int ClampFee(int fee) => Math.Max(MinFee, Math.Min(MaxFee, fee));

        public class PrefabEntry
        {
            [JsonProperty("name")]
            public string Name
            {
                get; set;
            }

            // Optional override fee for this prefab
            [JsonProperty("fee")]
            public int? Fee
            {
                get; set;
            }

            public PrefabEntry(string name, int? fee = null)
            {
                Name = name;
                Fee = fee;
            }
        }

        public class Category
        {
            [JsonProperty("type")]
            public string Type
            {
                get; set;
            }

            [JsonProperty("icon")]
            public string? Icon
            {
                get; set;
            }

            [JsonProperty("defaultFee")]
            public int DefaultFee
            {
                get; set;
            }

            [JsonProperty("prefabs")]
            public List<PrefabEntry> Prefabs { get; set; } = new List<PrefabEntry>();

            public Category(string type, int defaultFee, string? icon = null)
            {
                Type = type;
                DefaultFee = defaultFee;
                Icon = icon;
            }
        }

        [JsonProperty("categories")]
        public List<Category> Categories { get; set; } = new List<Category>();

        /// <summary>
        /// Create a new ParkingFeeConfig with default categories.
        /// Prefabs are added once the game's parking prefabs are discovered (see SyncPrefabs).
        /// </summary>
        public static ParkingFeeConfig CreateDefault()
        {
            return new ParkingFeeConfig
            {
                Categories = new List<Category>
                {
                    new(CarCategoryType, 10, "GenericVehicle"),
                    new(BicycleCategoryType, 0, "Bicycle"),
                    new(DistrictsCategoryType, 0, "Districts"),
                }
            };
        }

        /// <summary>
        /// Load configuration from JSON file.
        /// </summary>
        public static ParkingFeeConfig Load()
        {
            try
            {
                var configPath = Path.Combine(Mod.ModPath, "parking-config.json");
                if (File.Exists(configPath))
                {
                    var json = File.ReadAllText(configPath);
                    var config = JsonConvert.DeserializeObject<ParkingFeeConfig>(json);
                    if (config != null)
                    {
                        // Hand-edited files may contain fees the game's policies cannot represent.
                        var changed = ClampFees(config);
                        changed |= NormalizeCategories(config);

                        if (changed)
                        {
                            config.Save();
                            ModLogger.Debug("parking-config.json normalized");
                        }

                        ModLogger.Debug("Configuration loaded from JSON file");

                        return config;
                    }
                }
                else
                {
                    var defaultConfig = CreateDefault();
                    defaultConfig.Save();
                    ModLogger.Debug("Configuration file not found, created default configuration");

                    return defaultConfig;
                }
            }
            catch (Exception ex)
            {
                ModLogger.Error($"Failed to load configuration: {ex.Message}");
            }

            return CreateDefault();
        }

        /// <summary>
        /// Save configuration to JSON file.
        /// </summary>
        public void Save()
        {
            try
            {
                var configPath = Path.Combine(Mod.ModPath, "parking-config.json");
                var json = JsonConvert.SerializeObject(this, Formatting.Indented);
                File.WriteAllText(configPath, json);
            }
            catch (Exception ex)
            {
                ModLogger.Error($"Failed to save configuration: {ex.Message}");
            }
        }

        /// <summary>
        /// Log current configuration settings.
        /// </summary>
        public void LogSettings()
        {
            if (Mod.Settings?.DebugLogging != true)
            {
                return;
            }

            ModLogger.Debug("Configuration settings:");
            LogGeneralSettings();
            LogFeeSettings();
        }

        private static void LogGeneralSettings()
        {
            try
            {
                var settings = Mod.Settings;
                if (settings != null)
                {
                    ModLogger.Debug($"  - Enabled: {settings.Enabled}");
                    ModLogger.Debug($"  - DebugLogging: {settings.DebugLogging}");
                    ModLogger.Debug($"  - UpdateFrequency: {settings.UpdateFrequencyMinutes} ({settings.GetUpdateFrequencySeconds()}s)");
                    ModLogger.Debug($"  - IgnoreTag: {settings.GetIgnoreTagString()}");
                }
                else
                {
                    ModLogger.Debug("  - General settings: <not initialized>");
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"Failed to log general settings: {ex.Message}");
            }
        }

        private void LogFeeSettings()
        {
            ModLogger.Debug("  - Categories:");
            foreach (var cat in Categories)
            {
                try
                {
                    ModLogger.Debug($"    - {cat.Type}: default ${cat.DefaultFee}, prefabs: {string.Join(", ", cat.Prefabs.Select(p => p.Name))}");
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"Failed to log category '{cat?.Type ?? "<null>"}': {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Get the parking fee for a specific prefab name. If a prefab-specific fee exists, return it; otherwise use the category default.
        /// Returns null for prefabs the configuration does not manage, so their policies are left untouched.
        /// </summary>
        public int? GetParkingFeeForPrefab(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName))
            {
                return null;
            }

            foreach (var cat in Categories)
            {
                // Look for prefab entry
                var match = cat.Prefabs.FirstOrDefault(p => string.Equals(p.Name, prefabName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    return match.Fee ?? cat.DefaultFee;
                }
            }

            // Not a managed prefab (e.g. prefabs have not been discovered yet)
            return null;
        }

        /// <summary>
        /// Get the default parking fee for the districts category.
        /// Used as fallback for districts without a DistrictParkingFee ECS component.
        /// </summary>
        public int GetDistrictDefaultFee()
        {
            var category = Categories.FirstOrDefault(c => string.Equals(c.Type, DistrictsCategoryType, StringComparison.OrdinalIgnoreCase));
            return category?.DefaultFee ?? 0;
        }

        /// <summary>
        /// Clamp every category default and prefab override into the valid fee range.
        /// </summary>
        /// <returns>True if any fee was changed.</returns>
        private static bool ClampFees(ParkingFeeConfig config)
        {
            var changed = false;

            foreach (var category in config.Categories)
            {
                var defaultFee = ClampFee(category.DefaultFee);
                if (defaultFee != category.DefaultFee)
                {
                    ModLogger.Warn($"Category '{category.Type}' default fee {category.DefaultFee} is out of range; using {defaultFee}");
                    category.DefaultFee = defaultFee;
                    changed = true;
                }

                foreach (var prefab in category.Prefabs)
                {
                    if (prefab.Fee is { } fee && ClampFee(fee) != fee)
                    {
                        prefab.Fee = ClampFee(fee);
                        ModLogger.Warn($"Prefab '{prefab.Name}' fee {fee} is out of range; using {prefab.Fee}");
                        changed = true;
                    }
                }
            }

            return changed;
        }

        /// <summary>
        /// Sync category prefabs with the parking prefabs discovered in the game:
        /// add new prefabs, move reclassified ones (keeping their fee) and drop prefabs that are no longer present.
        /// Callers must not pass an empty discovery result, or every prefab would be removed.
        /// </summary>
        /// <returns>True if the configuration changed.</returns>
        public bool SyncPrefabs(IEnumerable<(string Name, string CategoryType)> discovered)
        {
            var changed = false;

            var categoryByPrefab = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, categoryType) in discovered)
            {
                categoryByPrefab[name] = categoryType;
            }

            // Detach prefab entries that are missing or belong to another category
            var moved = new Dictionary<string, PrefabEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var category in Categories.Where(c => !IsDistricts(c.Type)))
            {
                var toRemove = category.Prefabs
                    .Where(p => !categoryByPrefab.TryGetValue(p.Name, out var type) || !string.Equals(type, category.Type, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var prefab in toRemove)
                {
                    _ = category.Prefabs.Remove(prefab);
                    if (categoryByPrefab.ContainsKey(prefab.Name))
                    {
                        moved[prefab.Name] = prefab;
                    }
                    changed = true;
                }
            }

            // Add new and reclassified prefabs to their category
            foreach (var kv in categoryByPrefab)
            {
                var category = Categories.FirstOrDefault(c => string.Equals(c.Type, kv.Value, StringComparison.OrdinalIgnoreCase));
                if (category == null || category.Prefabs.Any(p => string.Equals(p.Name, kv.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                category.Prefabs.Add(moved.TryGetValue(kv.Key, out var entry) ? entry : new PrefabEntry(kv.Key));
                changed = true;
            }

            return changed;
        }

        /// <summary>
        /// Bring the stored categories in line with the default categories:
        /// merge the legacy motorcycle category into car, add missing categories, drop unknown ones and sync icons.
        /// User-configured default fees of existing categories are kept.
        /// </summary>
        /// <returns>True if the configuration changed.</returns>
        private static bool NormalizeCategories(ParkingFeeConfig config)
        {
            var changed = false;
            var defaults = CreateDefault().Categories;

            var motorcycle = config.Categories.FirstOrDefault(c => string.Equals(c.Type, LegacyMotorcycleCategoryType, StringComparison.OrdinalIgnoreCase));
            if (motorcycle != null)
            {
                var car = config.Categories.FirstOrDefault(c => string.Equals(c.Type, CarCategoryType, StringComparison.OrdinalIgnoreCase));
                if (car == null)
                {
                    car = defaults.First(c => c.Type == CarCategoryType);
                    config.Categories.Add(car);
                }

                // Keep each motorcycle lot's effective fee as a prefab override
                foreach (var prefab in motorcycle.Prefabs)
                {
                    if (!car.Prefabs.Any(p => string.Equals(p.Name, prefab.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        car.Prefabs.Add(new PrefabEntry(prefab.Name, prefab.Fee ?? motorcycle.DefaultFee));
                    }
                }

                _ = config.Categories.Remove(motorcycle);
                ModLogger.Info("Merged motorcycle parking fees into the car category");
                changed = true;
            }

            var unknown = config.Categories
                .Where(c => !defaults.Any(d => string.Equals(d.Type, c.Type, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (var category in unknown)
            {
                _ = config.Categories.Remove(category);
                changed = true;
            }

            foreach (var defaultCategory in defaults)
            {
                var existing = config.Categories.FirstOrDefault(c => string.Equals(c.Type, defaultCategory.Type, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    config.Categories.Add(defaultCategory);
                    changed = true;
                }
                else if (!string.Equals(existing.Icon, defaultCategory.Icon, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Icon = defaultCategory.Icon;
                    changed = true;
                }
            }

            return changed;
        }

        private static bool IsDistricts(string categoryType) => string.Equals(categoryType, DistrictsCategoryType, StringComparison.OrdinalIgnoreCase);

    }
}