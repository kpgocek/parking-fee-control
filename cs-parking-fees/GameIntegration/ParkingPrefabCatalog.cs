// This file is part of Parking Fee Control mod.
// Copyright (C) 2026 kpgocek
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
using Game.Net;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using ParkingFeeControl.Diagnostics;
using ParkingFeeControl.Persistence;

namespace ParkingFeeControl.GameIntegration;

/// <summary>
/// Discovers parking building prefabs (vanilla and modded) from the loaded game prefabs.
/// Every building that receives the "Lot Parking Fee" policy has a prefab with ParkingFacilityData.
/// </summary>
public static class ParkingPrefabCatalog
{
    public class Entry
    {
        public string Name { get; }
        public string CategoryType { get; }
        public PrefabBase Prefab { get; }

        public Entry(string name, string categoryType, PrefabBase prefab)
        {
            Name = name;
            CategoryType = categoryType;
            Prefab = prefab;
        }
    }

    /// <summary>
    /// Find all parking building prefabs and classify them into fee categories.
    /// Returns an empty list when prefabs are not loaded yet.
    /// </summary>
    public static List<Entry> Discover(EntityManager entityManager, PrefabSystem prefabSystem)
    {
        var result = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Upgrades and extensions merge into their owner building, whose prefab name keys the fee.
        using var query = entityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[]
            {
                ComponentType.ReadOnly<PrefabData>(),
                ComponentType.ReadOnly<ParkingFacilityData>(),
                ComponentType.ReadOnly<BuildingData>(),
            },
            None = new[]
            {
                ComponentType.ReadOnly<ServiceUpgradeData>(),
                ComponentType.ReadOnly<BuildingExtensionData>(),
            },
        });

        using var entities = query.ToEntityArray(Allocator.Temp);

        foreach (var entity in entities)
        {
            try
            {
                var prefab = prefabSystem.GetPrefab<PrefabBase>(entity);
                if (prefab?.name == null)
                {
                    continue;
                }

                var roadTypes = entityManager.GetComponentData<ParkingFacilityData>(entity).m_RoadTypes;
                if (Classify(roadTypes) is not { } categoryType)
                {
                    ModLogger.Debug($"Skipping parking prefab '{prefab.name}' with road types {roadTypes}");
                    continue;
                }

                if (!seen.Add(prefab.name))
                {
                    ModLogger.Debug($"Duplicate parking prefab name detected: '{prefab.name}'");
                    continue;
                }

                result.Add(new Entry(prefab.name, categoryType, prefab));
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"Failed to inspect parking prefab #{entity.Index}: {ex}");
            }
        }

        return result;
    }

    private static string? Classify(RoadTypes roadTypes)
    {
        if ((roadTypes & RoadTypes.Car) != 0)
        {
            return ParkingFeeConfig.CarCategoryType;
        }

        return (roadTypes & RoadTypes.Bicycle) != 0 ? ParkingFeeConfig.BicycleCategoryType : null;
    }
}
