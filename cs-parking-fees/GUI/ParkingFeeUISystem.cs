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
using System.Linq;
using System.Text;
using Colossal.UI.Binding;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using ParkingFeeControl.Diagnostics;
using ParkingFeeControl.Persistence;
using Unity.Collections;
using Unity.Entities;

namespace ParkingFeeControl.GUI;

public class ParkingFeeUIData : IJsonWritable
{
    public List<CategoryData> Categories
    {
        get;
        set;
    } = new List<CategoryData>();

    public void Write(IJsonWriter writer)
    {
        writer.TypeBegin(GetType().FullName);
        writer.PropertyName("categories");
        writer.ArrayBegin(Categories.Count);
        foreach (var category in Categories)
        {
            category.Write(writer);
        }
        writer.ArrayEnd();
        writer.TypeEnd();
    }

    public class CategoryData : IJsonWritable
    {
        public string Type { get; set; } = string.Empty;
        public string Icon { get; set; } = string.Empty;
        public float DefaultFee
        {
            get; set;
        }
        public List<PrefabData> Prefabs { get; set; } = new List<PrefabData>();

        public void Write(IJsonWriter writer)
        {
            writer.TypeBegin(GetType().FullName);
            writer.PropertyName("type");
            writer.Write(Type);
            writer.PropertyName("icon");
            writer.Write(Icon);
            writer.PropertyName("defaultFee");
            writer.Write(DefaultFee);
            writer.PropertyName("prefabs");
            writer.ArrayBegin(Prefabs.Count);
            foreach (var prefab in Prefabs)
            {
                prefab.Write(writer);
            }
            writer.ArrayEnd();
            writer.TypeEnd();
        }
    }

    public class PrefabData : IJsonWritable
    {
        public string Name { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Thumbnail { get; set; } = string.Empty;
        public float Fee
        {
            get; set;
        }

        public void Write(IJsonWriter writer)
        {
            writer.TypeBegin(GetType().FullName);
            writer.PropertyName("name");
            writer.Write(Name);
            writer.PropertyName("displayName");
            writer.Write(DisplayName);
            writer.PropertyName("thumbnail");
            writer.Write(Thumbnail);
            writer.PropertyName("fee");
            writer.Write(Fee);
            writer.TypeEnd();
        }
    }
}

// Payload fields stay null when the UI omits a property, so they are nullable.
public struct CategoryFeeUpdate : IJsonReadable
{
    internal string? CategoryType;
    internal float NewFee;

    public void Read(IJsonReader reader)
    {
        _ = reader.ReadMapBegin();

        if (reader.ReadProperty("categoryType"))
        {
            reader.Read(out CategoryType);
        }

        if (reader.ReadProperty("newFee"))
        {
            reader.Read(out NewFee);
        }

        reader.ReadMapEnd();
    }
}

public struct PrefabFeeUpdate : IJsonReadable
{
    internal string? CategoryType;
    internal string? PrefabName;
    internal float NewFee;

    public void Read(IJsonReader reader)
    {
        _ = reader.ReadMapBegin();

        if (reader.ReadProperty("categoryType"))
        {
            reader.Read(out CategoryType);
        }

        if (reader.ReadProperty("prefabName"))
        {
            reader.Read(out PrefabName);
        }

        if (reader.ReadProperty("newFee"))
        {
            reader.Read(out NewFee);
        }

        reader.ReadMapEnd();
    }
}

public partial class ParkingFeeUISystem : UISystemBase
{
    private const string BindingGroup = "parkingfee";
    private const string DistrictPrefabIconPath = "Media/Game/Policies/PaidParking.svg";
    private const string DistrictEntityKeyPrefix = "district:";
    private const string DefaultFallbackIcon = "Media/Game/Icons/Parking.svg";
    private const string PlaceholderThumbnail = "Media/Placeholder.svg";

    // Assigned in OnCreate, which the game calls before any other member runs.
    private ValueBinding<ParkingFeeUIData> configBinding = null!;
    private PrefabSystem prefabSystem = null!;
    private PrefabUISystem prefabUISystem = null!;
    private NameSystem nameSystem = null!;
    private ImageSystem imageSystem = null!;
    private GameIntegration.ParkingPolicyModifierSystem policySystem = null!;
    private EntityQuery districtQuery;

    private ParkingFeeUIData currentConfig = new();

    /// <summary>
    /// Parking prefabs by name, taken from the policy system's last discovery.
    /// Built on first lookup and dropped on refresh.
    /// </summary>
    private Dictionary<string, PrefabBase>? prefabByNameCache;

    /// <summary>
    /// Maps Entity.Index to Entity for district fee lookups within the current session.
    /// Rebuilt on each UI refresh. Not persisted — entity handles are session-stable.
    /// </summary>
    private readonly Dictionary<int, Entity> districtEntityMap = new();

    protected override void OnCreate()
    {
        base.OnCreate();

        prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
        prefabUISystem = World.GetOrCreateSystemManaged<PrefabUISystem>();
        nameSystem = World.GetOrCreateSystemManaged<NameSystem>();
        imageSystem = World.GetOrCreateSystemManaged<ImageSystem>();
        policySystem = World.GetOrCreateSystemManaged<GameIntegration.ParkingPolicyModifierSystem>();
        districtQuery = GetEntityQuery(ComponentType.ReadOnly<District>());

        LoadConfigFromMod();

        AddBinding(configBinding = new ValueBinding<ParkingFeeUIData>(BindingGroup, "config", currentConfig));
        AddBinding(new TriggerBinding<CategoryFeeUpdate>(BindingGroup, "updateCategoryFee", UpdateCategoryFee));
        AddBinding(new TriggerBinding<PrefabFeeUpdate>(BindingGroup, "updatePrefabFee", UpdatePrefabFee));
        AddBinding(new TriggerBinding(BindingGroup, "applyNow", ApplyNow));
        AddBinding(new TriggerBinding(BindingGroup, "refreshConfig", RefreshConfigFromMod));

        ModLogger.Info("UI System initialized");
    }

<gk-ai-resolved>
    protected override void OnUpdate()
    {
        // UI System doesn't need constant updates
    }

    private void LoadConfigFromMod()
    {
        currentConfig = new ParkingFeeUIData
        {
            Categories = Mod.Config.Categories.Select(c => new ParkingFeeUIData.CategoryData
            {
                Type = c.Type,
                Icon = c.Icon ?? string.Empty,
                DefaultFee = c.DefaultFee,
                Prefabs = (IsDistrictsCategory(c.Type) ? BuildDistrictPrefabData(c) : BuildPrefabData(c))
                    .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            }).ToList()
        };
    }

    private List<ParkingFeeUIData.PrefabData> BuildPrefabData(ParkingFeeConfig.Category category)
    {
        return category.Prefabs.Select(p => new ParkingFeeUIData.PrefabData
        {
            Name = p.Name,
            DisplayName = GetDisplayName(p.Name),
            Thumbnail = GetThumbnail(p.Name),
            Fee = p.Fee ?? category.DefaultFee
        }).ToList();
    }

<gk-ai-resolved>
    /// <summary>
    /// Builds UI data for all districts. Fee is read from the DistrictParkingFee
    /// ECS component on each entity (persisted in the save file). Districts without
    /// the component use the category default fee.
    /// </summary>
    private List<ParkingFeeUIData.PrefabData> BuildDistrictPrefabData(ParkingFeeConfig.Category category)
    {
        var result = new List<ParkingFeeUIData.PrefabData>();
        districtEntityMap.Clear();
            // Get required systems
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _prefabUISystem = World.GetOrCreateSystemManaged<PrefabUISystem>();
            _imageSystem = World.GetOrCreateSystemManaged<ImageSystem>();
            _policySystem = World.GetOrCreateSystemManaged<ParkingPolicyModifierSystem>();
            _nameSystem = World.GetOrCreateSystemManaged<NameSystem>();
            _districtQuery = GetEntityQuery(
                ComponentType.ReadOnly<District>()
            );
            _placedParkingQuery = GetEntityQuery(
                ComponentType.ReadOnly<Building>(),
                ComponentType.ReadOnly<Game.Buildings.ParkingFacility>(),
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>()
            );

        var districts = districtQuery.ToEntityArray(Allocator.Temp);
        try
        {
<gk-ai-resolved>
            // Initialize _currentConfig with data from Mod.Config
            // This ensures the binding has a valid object to work with
            var config = Mod.Config;
            var placedPrefabs = GetPlacedParkingPrefabNames();
            _currentConfig = new ParkingFeeUIData
            {
                districtEntityMap[district.Index] = district;

<gk-ai-resolved>
                    prefabList =
                        string.Equals(c.Type, ParkingFeeConfig.DistrictsCategoryType, StringComparison.OrdinalIgnoreCase)
                        ? BuildDistrictPrefabData(c)
                        : c.Prefabs.Where(p => placedPrefabs.Contains(p.Name)).Select(p => new ParkingFeeUIData.PrefabData
                        {
                            Name = p.Name,
                            DisplayName = GetDisplayName(p.Name),
                            Thumbnail = GetThumbnail(p.Name),
                            Fee = p.Fee ?? c.DefaultFee
                        }).ToList();

                ModLogger.Debug($"  [UI] District '{displayName}' (#{district.Index}): hasComponent={hasComponent}, fee=${fee}{(hasComponent ? "" : " (default)")}");

                result.Add(new ParkingFeeUIData.PrefabData
                {
                    Name = $"{DistrictEntityKeyPrefix}{district.Index}",
                    DisplayName = displayName,
                    Thumbnail = DistrictPrefabIconPath,
                    Fee = fee
                });
            }
        }
<gk-ai-resolved>
        finally

        /// <summary>
        /// Names of parking prefabs that have at least one building placed in the loaded city.
        /// Empty outside a game, so the panel only lists what the player can actually charge.
        /// </summary>
        private HashSet<string> GetPlacedParkingPrefabNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var prefabRefs = _placedParkingQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp);
            foreach (var prefabRef in prefabRefs)
            {
                if (PrefabSystem.TryGetPrefab<PrefabBase>(prefabRef.m_Prefab, out var prefab) && prefab != null)
                {
                    _ = names.Add(prefab.name);
                }
            }

            return names;
        }

        /// <summary>
        /// Builds UI data for all districts. Fee is read from the DistrictParkingFee
        /// ECS component on each entity (persisted in the save file). Districts without
        /// the component use the category default fee.
        /// </summary>
        private List<ParkingFeeUIData.PrefabData> BuildDistrictPrefabData(ParkingFeeConfig.Category category)
        {
            districts.Dispose();
        }

        return result;
    }

    private string GetDistrictDisplayName(Entity district)
    {
        try
        {
            return nameSystem.GetRenderedLabelName(district);
        }
        catch (Exception ex)
        {
            ModLogger.Debug($"Failed to resolve district display name for entity #{district.Index}: {ex}");
            return $"District #{district.Index}";
        }
    }

    private void RefreshConfigFromMod()
    {
        try
        {
            Mod.ReloadConfig();
            policySystem.SyncConfigWithPrefabs();
            prefabByNameCache = null;
            LoadConfigFromMod();
            NotifyConfigChanged();

            ModLogger.Debug("UI config refreshed on panel open");
        }
        catch (Exception ex)
        {
            ModLogger.Warn($"Failed to refresh UI config: {ex.Message}");
        }
    }

    private void ApplyNow()
    {
        try
        {
            policySystem.ApplyNow();
            ModLogger.Debug("Apply now requested");
        }
        catch (Exception ex)
        {
            ModLogger.Warn($"Failed to apply fees immediately: {ex.Message}");
        }
    }

    private void NotifyConfigChanged()
    {
        // Push a fresh copy so the binding sees a new reference.
        currentConfig = CloneConfig(currentConfig);
        configBinding.Update(currentConfig);
    }

    private static ParkingFeeUIData CloneConfig(ParkingFeeUIData source)
    {
        return new ParkingFeeUIData
        {
            Categories = source.Categories.Select(c => new ParkingFeeUIData.CategoryData
            {
                Type = c.Type,
                Icon = c.Icon,
                DefaultFee = c.DefaultFee,
                Prefabs = c.Prefabs.Select(p => new ParkingFeeUIData.PrefabData
                {
                    Name = p.Name,
                    DisplayName = p.DisplayName,
                    Thumbnail = p.Thumbnail,
                    Fee = p.Fee
                }).ToList()
            }).ToList()
        };
    }

    private void UpdateCategoryFee(CategoryFeeUpdate update)
    {
        if (update.CategoryType is not { } categoryType || FindUICategory(categoryType) is not { } category)
        {
            return;
        }

        var oldDefaultFee = category.DefaultFee;
        var newDefaultFee = ParkingFeeConfig.ClampFee((int)Math.Round(update.NewFee));

        // Shift every prefab by the same amount as the category default
        category.DefaultFee = newDefaultFee;
        foreach (var prefab in category.Prefabs)
        {
            prefab.Fee = ShiftFee(prefab.Fee, oldDefaultFee, update.NewFee);
        }

        NotifyConfigChanged();

        var modCategory = FindModCategory(categoryType);
        if (modCategory != null)
        {
            modCategory.DefaultFee = newDefaultFee;
        }

        if (IsDistrictsCategory(categoryType))
        {
            // Districts: per-district fees live in ECS components (saved with the game);
            // the config only keeps the default for newly created districts
            foreach (var prefab in category.Prefabs)
            {
                if (TryParseDistrictEntityIndex(prefab.Name, out var entityIndex))
                {
                    SetDistrictFee(entityIndex, (int)prefab.Fee);
                }
            }
        }
        else if (modCategory != null)
        {
            // Other categories: shift the explicit per-prefab fees in the JSON config
            foreach (var modPrefab in modCategory.Prefabs)
            {
                if (modPrefab.Fee is { } fee)
                {
                    modPrefab.Fee = ShiftFee(fee, oldDefaultFee, update.NewFee);
                }
            }
        }

        Mod.Config.Save();
    }

    private void UpdatePrefabFee(PrefabFeeUpdate update)
    {
        if (update.CategoryType is not { } categoryType
            || update.PrefabName is not { } prefabName
            || FindUICategory(categoryType)?.Prefabs.FirstOrDefault(p => p.Name == prefabName) is not { } prefab)
        {
            return;
        }

        var newFee = ParkingFeeConfig.ClampFee((int)Math.Round(update.NewFee));

        prefab.Fee = newFee;
        NotifyConfigChanged();

        if (IsDistrictsCategory(categoryType))
        {
            // Districts: persist fee to ECS component on the entity (saved with the game)
            if (TryParseDistrictEntityIndex(prefabName, out var entityIndex))
            {
                SetDistrictFee(entityIndex, newFee);
            }
            return;
        }

        // Non-district: persist to JSON config
        var modPrefab = FindModCategory(categoryType)?.Prefabs.FirstOrDefault(p => p.Name == prefabName);
        if (modPrefab != null)
        {
            modPrefab.Fee = newFee;
        }

        Mod.Config.Save();
    }

    private ParkingFeeUIData.CategoryData? FindUICategory(string categoryType) =>
        currentConfig.Categories.FirstOrDefault(c => c.Type == categoryType);

    private static ParkingFeeConfig.Category? FindModCategory(string categoryType) =>
        Mod.Config.Categories.FirstOrDefault(c => string.Equals(c.Type, categoryType, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Moves a fee by the same amount the category default moved, keeping its
    /// offset from the default, then rounds and clamps it to the valid range.
    /// </summary>
    private static int ShiftFee(float fee, float oldDefaultFee, float newDefaultFee) =>
        ParkingFeeConfig.ClampFee((int)Math.Round(newDefaultFee - (oldDefaultFee - fee)));

    // ── Prefab display helpers ───────────────────────────────────────────

    /// <summary>
    /// Gets the localized display name for a prefab, falling back to a
    /// friendly rendering of the raw prefab name when no localization entry exists.
    /// </summary>
    private string GetDisplayName(string prefabName)
    {
        var prefabBase = TryResolvePrefabByName(prefabName);
        return prefabBase == null
            ? ToFriendlyName(prefabName)
            : TryGetLocalizedTitle(prefabBase) ?? ToFriendlyName(prefabBase.name);
    }

    /// <summary>
    /// Gets the thumbnail image path for a prefab using the game's ImageSystem,
    /// falling back to the prefab group icon and finally to a mod-provided icon.
    /// </summary>
    private string GetThumbnail(string prefabName)
    {
        var prefabBase = TryResolvePrefabByName(prefabName);
        return prefabBase == null
            ? DefaultFallbackIcon
            : TryGetPrefabThumbnail(prefabBase) ?? TryGetPrefabGroupIcon(prefabBase) ?? DefaultFallbackIcon;
    }

    private string? TryGetLocalizedTitle(PrefabBase prefabBase)
    {
        try
        {
            var entity = prefabSystem.GetEntity(prefabBase);
            prefabUISystem.GetTitleAndDescription(entity, out var titleId, out _);

            var dictionary = GameManager.instance.localizationManager.activeDictionary;
            return dictionary.TryGetValue(titleId, out var title) && !string.IsNullOrWhiteSpace(title)
                ? title
                : null;
        }
        catch (Exception ex)
        {
            ModLogger.Debug($"Failed to resolve localized display name for prefab '{prefabBase.name}': {ex}");
            return null;
        }
    }

    private static string? TryGetPrefabThumbnail(PrefabBase prefabBase)
    {
        try
        {
            var thumbnail = ImageSystem.GetThumbnail(prefabBase);
            return string.IsNullOrEmpty(thumbnail)
                || string.Equals(thumbnail, PlaceholderThumbnail, StringComparison.OrdinalIgnoreCase)
                ? null
                : thumbnail;
        }
        catch (Exception ex)
        {
            ModLogger.Debug($"Failed to resolve thumbnail for prefab '{prefabBase.name}': {ex}");
            return null;
        }
    }

    private string? TryGetPrefabGroupIcon(PrefabBase prefabBase)
    {
        try
        {
            var entity = prefabSystem.GetEntity(prefabBase);
            var groupIcon = imageSystem.GetGroupIcon(entity);
            return string.IsNullOrEmpty(groupIcon) ? null : groupIcon;
        }
        catch (Exception ex)
        {
            ModLogger.Debug($"Failed to resolve group icon for prefab '{prefabBase.name}': {ex}");
            return null;
        }
    }

    private PrefabBase? TryResolvePrefabByName(string prefabName)
    {
        if (string.IsNullOrWhiteSpace(prefabName))
        {
            return null;
        }

        // An empty cache means prefabs were not discovered when it was built, so try again
        if (prefabByNameCache is not { Count: > 0 })
        {
            prefabByNameCache = policySystem.DiscoveredPrefabs
                .ToDictionary(e => e.Name, e => e.Prefab, StringComparer.OrdinalIgnoreCase);
        }

        return prefabByNameCache.TryGetValue(prefabName, out var prefab) ? prefab : null;
    }

    // ── District ECS helpers ──────────────────────────────────────────────

    private static bool IsDistrictsCategory(string categoryType) =>
        string.Equals(categoryType, ParkingFeeConfig.DistrictsCategoryType, StringComparison.OrdinalIgnoreCase);

    private static bool TryParseDistrictEntityIndex(string key, out int entityIndex)
    {
        entityIndex = 0;

        return key.StartsWith(DistrictEntityKeyPrefix, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(key.AsSpan(DistrictEntityKeyPrefix.Length), out entityIndex);
    }

    /// <summary>
    /// Writes or updates the DistrictParkingFee component on a district entity.
    /// </summary>
    private void SetDistrictFee(int entityIndex, int fee)
    {
        if (!districtEntityMap.TryGetValue(entityIndex, out var entity))
        {
            return;
        }

        var districtName = GetDistrictDisplayName(entity);
        var feeComponent = new DistrictParkingFee(fee);
        if (EntityManager.HasComponent<DistrictParkingFee>(entity))
        {
            EntityManager.SetComponentData(entity, feeComponent);
            ModLogger.Debug($"  District '{districtName}' (#{entityIndex}): updated fee to ${fee}");
        }
        else if (EntityManager.AddComponentData(entity, feeComponent))
        {
            ModLogger.Debug($"  District '{districtName}' (#{entityIndex}): added component with fee ${fee}");
        }
        else
        {
            ModLogger.Warn($"  District '{districtName}' (#{entityIndex}): failed to add DistrictParkingFee component");
        }
    }

    // ── Shared UI helpers ────────────────────────────────────────────────

    private static string ToFriendlyName(string prefabName)
    {
        if (string.IsNullOrWhiteSpace(prefabName))
        {
            return prefabName;
        }

        var sb = new StringBuilder(prefabName.Length + 8);
        var prev = '\0';

        foreach (var ch in prefabName)
        {
            if (ch is '_' or '-')
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb = sb.Append(' ');
                }
                prev = ch;
                continue;
            }

            if (sb.Length > 0)
            {
                var addSpace = (char.IsUpper(ch) && (char.IsLower(prev) || char.IsDigit(prev)))
                    || (char.IsDigit(ch) && !char.IsDigit(prev) && prev != ' ')
                    || (char.IsLetter(ch) && char.IsDigit(prev));

                if (addSpace && sb[^1] != ' ')
                {
                    sb = sb.Append(' ');
                }
            }

            sb = sb.Append(ch);
            prev = ch;
        }

        return sb.ToString().Trim();
    }
}
