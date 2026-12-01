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
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Policies;
using Game.Prefabs;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using ParkingFeeControl.Diagnostics;
using ParkingFeeControl.Persistence;
using Unity.Collections;
using Unity.Entities;
using ParkingFacility = Game.Buildings.ParkingFacility;

namespace ParkingFeeControl.GameIntegration;

/// <summary>
/// System to modify parking policies on buildings (parking lots, facilities).
/// Policies control the actual parking fees shown in UI.
/// </summary>
public partial class ParkingPolicyModifierSystem : SystemBase
{
    // Known policy prefab names for parking fees
    private const string ParkingFeePolicyName = "Lot Parking Fee";
    private const string DistrictParkingFeePolicyName = "Roadside Parking Fee";

    // Assigned in OnCreate, which the game calls before any other member runs.
    private PrefabSystem prefabSystem = null!;
    private NameSystem nameSystem = null!;
    private PoliciesUISystem policiesUISystem = null!;

    // Queries
    private EntityQuery districtQuery;
    private EntityQuery createdDistrictQuery;
    private EntityQuery parkingFacilityQuery;
    private EntityQuery createdParkingFacilityQuery;

    // Requests
    private bool parkingRefreshRequested;
    private bool districtRefreshRequested;

    // States
    private bool initialSetupCompleted;
    private bool missingPolicyWarned;
    private bool outOfRangeFeeWarned;
    private float secondsSinceRefresh;

    // Policy prefab entities, resolved once the policy prefabs are loaded
    private Entity parkingFeePolicyEntity = Entity.Null;
    private Entity districtParkingFeePolicyEntity = Entity.Null;

    /// <summary>
    /// Parking prefabs found by the last successful <see cref="SyncConfigWithPrefabs"/>.
    /// Empty until prefabs have been discovered.
    /// </summary>
    public IReadOnlyList<ParkingPrefabCatalog.Entry> DiscoveredPrefabs { get; private set; } = Array.Empty<ParkingPrefabCatalog.Entry>();

    public void ApplyNow()
    {
        parkingRefreshRequested = true;
        districtRefreshRequested = true;
        secondsSinceRefresh = 0f;
    }

    /// <summary>
    /// Discover parking prefabs in the game and sync the fee configuration with them.
    /// </summary>
    public void SyncConfigWithPrefabs()
    {
        var discovered = ParkingPrefabCatalog.Discover(EntityManager, prefabSystem);
        if (discovered.Count == 0)
        {
            // Prefabs not loaded yet; syncing now would remove every configured prefab.
            ModLogger.Warn("No parking prefabs found; keeping the current prefab configuration.");
            return;
        }

        DiscoveredPrefabs = discovered;

        ModLogger.Info($"Discovered {discovered.Count} parking prefabs ({string.Join(", ", discovered.GroupBy(e => e.CategoryType).Select(g => $"{g.Key}: {g.Count()}"))})");
        ModLogger.Debug(() => string.Join("\n", discovered.Select(e => $"  - {e.CategoryType}: {e.Name}")));

        if (Mod.Config.SyncPrefabs(discovered.Select(e => (e.Name, e.CategoryType))))
        {
            Mod.Config.Save();
            ModLogger.Debug("parking-config.json updated from discovered parking prefabs");
        }
    }

    protected override void OnCreate()
    {
        base.OnCreate();

        prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
        nameSystem = World.GetOrCreateSystemManaged<NameSystem>();
        policiesUISystem = World.GetOrCreateSystemManaged<PoliciesUISystem>();

        // Buildings with ParkingFacility component and Policy buffer
        parkingFacilityQuery = GetEntityQuery(
            ComponentType.ReadOnly<Building>(),
            ComponentType.ReadOnly<ParkingFacility>(),
            ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.ReadWrite<Policy>(),
            ComponentType.Exclude<Deleted>(),
            ComponentType.Exclude<Temp>()
        );

        createdParkingFacilityQuery = GetEntityQuery(
            ComponentType.ReadOnly<Building>(),
            ComponentType.ReadOnly<ParkingFacility>(),
            ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.ReadWrite<Policy>(),
            ComponentType.ReadOnly<Created>(),
            ComponentType.Exclude<Deleted>(),
            ComponentType.Exclude<Temp>()
        );

        // Districts
        districtQuery = GetEntityQuery(
            ComponentType.ReadWrite<District>(),
            ComponentType.ReadWrite<Policy>(),
            ComponentType.Exclude<Deleted>(),
            ComponentType.Exclude<Temp>()
        );

        createdDistrictQuery = GetEntityQuery(
            ComponentType.ReadWrite<District>(),
            ComponentType.ReadWrite<Policy>(),
            ComponentType.ReadOnly<Created>(),
            ComponentType.Exclude<Deleted>(),
            ComponentType.Exclude<Temp>()
        );

        ModLogger.Info("ParkingPolicyModifierSystem created");
    }

    protected override void OnStartRunning()
    {
        base.OnStartRunning();

        if (initialSetupCompleted)
        {
            return;
        }

        // Prefabs are loaded by now; make sure every parking prefab is managed before fees are applied.
        SyncConfigWithPrefabs();
        ApplyNow();

        initialSetupCompleted = true;
    }

    protected override void OnUpdate()
    {
        if (!Mod.Settings.Enabled)
        {
            return;
        }

        if (!EnsurePolicyEntities() && !missingPolicyWarned)
        {
            ModLogger.Warn("Parking policy prefabs are not available yet; will retry.");
            missingPolicyWarned = true;
        }

        // Periodically re-apply fees, as configured by the Update Frequency option.
        secondsSinceRefresh += UnityEngine.Time.unscaledDeltaTime;
        if (secondsSinceRefresh >= Mod.Settings.GetUpdateFrequencySeconds())
        {
            ApplyNow();
        }

        if (parkingFeePolicyEntity != Entity.Null)
        {
            ApplyParkingFacilityFees(createdParkingFacilityQuery);

            if (parkingRefreshRequested)
            {
                ApplyParkingFacilityFees(parkingFacilityQuery);
                parkingRefreshRequested = false;
            }
        }

        if (districtParkingFeePolicyEntity != Entity.Null)
        {
            ApplyDistrictFees(createdDistrictQuery);

            if (districtRefreshRequested)
            {
                ApplyDistrictFees(districtQuery);
                districtRefreshRequested = false;
            }
        }
    }

    private void ApplyParkingFacilityFees(EntityQuery query)
    {
        using var facilities = query.ToEntityArray(Allocator.Temp);

        foreach (var facility in facilities)
        {
            if (ShouldIgnore(facility)
                || TryGetPrefabName(facility) is not { } prefabName
                || Mod.Config.GetParkingFeeForPrefab(prefabName) is not { } fee)
            {
                // Unmanaged prefabs keep whatever policy they already have
                continue;
            }

            ApplyPolicy(facility, parkingFeePolicyEntity, fee);
        }
    }

    private void ApplyDistrictFees(EntityQuery query)
    {
        using var districts = query.ToEntityArray(Allocator.Temp);

        var defaultFee = Mod.Config.GetDistrictDefaultFee();

        foreach (var district in districts)
        {
            if (ShouldIgnore(district))
            {
                continue;
            }

            // Districts without their own fee component use the category default
            var fee = EntityManager.HasComponent<DistrictParkingFee>(district)
                ? EntityManager.GetComponentData<DistrictParkingFee>(district).Fee
                : defaultFee;

            ApplyPolicy(district, districtParkingFeePolicyEntity, fee);
        }
    }

    private void ApplyPolicy(Entity entity, Entity policyEntity, int targetFee)
    {
        var fee = ParkingFeeConfig.ClampFee(targetFee);
        if (fee != targetFee && !outOfRangeFeeWarned)
        {
            ModLogger.Warn($"Parking fee {targetFee} is out of range; clamping to {fee}");
            outOfRangeFeeWarned = true;
        }

        if (!EntityManager.Exists(entity) || EntityManager.HasComponent<Deleted>(entity))
        {
            return;
        }

        // An inactive policy represents a fee of 0.
        // The policy slider value itself stays within 1–50.
        policiesUISystem.SetPolicy(entity, policyEntity, fee > 0, Math.Max(1, fee));
    }

    /// <summary>
    /// Resolves the prefab name of a building, or null if it cannot be resolved.
    /// </summary>
    private string? TryGetPrefabName(Entity buildingEntity)
    {
        try
        {
            var prefabRef = EntityManager.GetComponentData<PrefabRef>(buildingEntity);
            var prefabData = EntityManager.GetComponentData<PrefabData>(prefabRef.m_Prefab);
            return prefabSystem.GetPrefab<PrefabBase>(prefabData)?.name;
        }
        catch (Exception ex)
        {
            ModLogger.Debug($"Failed to resolve prefab for #{buildingEntity.Index}: {ex}");
            return null;
        }
    }

    private bool ShouldIgnore(Entity entity)
    {
        try
        {
            return nameSystem.TryGetCustomName(entity, out var customName)
                && Mod.Settings.ShouldIgnoreByName(customName);
        }
        catch (Exception ex)
        {
            ModLogger.Debug($"Failed to read custom name for entity #{entity.Index}: {ex}");
            return false;
        }
    }

    /// <summary>
    /// Resolves any policy prefab entity that is still missing.
    /// </summary>
    /// <returns>True once both policy entities are available.</returns>
    private bool EnsurePolicyEntities()
    {
        if (parkingFeePolicyEntity == Entity.Null)
        {
            parkingFeePolicyEntity = TryGetPolicyEntity(ParkingFeePolicyName);
        }

        if (districtParkingFeePolicyEntity == Entity.Null)
        {
            districtParkingFeePolicyEntity = TryGetPolicyEntity(DistrictParkingFeePolicyName);
        }

        return parkingFeePolicyEntity != Entity.Null && districtParkingFeePolicyEntity != Entity.Null;
    }

    /// <summary>
    /// Get a policy entity from the PrefabSystem by its PolicySliderPrefab name.
    /// </summary>
    /// <returns>The policy entity, or Entity.Null if the prefab is not loaded.</returns>
    private Entity TryGetPolicyEntity(string policyName)
    {
        try
        {
            if (prefabSystem.TryGetPrefab(new PrefabID("PolicySliderPrefab", policyName), out var prefab)
                && prefabSystem.TryGetEntity(prefab, out var entity))
            {
                ModLogger.Info($"Found policy prefab '{policyName}': {entity}");
                return entity;
            }
        }
        catch (Exception ex)
        {
            ModLogger.Error($"Failed resolving policy prefab '{policyName}': {ex}");
        }

        return Entity.Null;
    }
}
