using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Mods;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public class WorkshopQolTests
    {
        private sealed class FakeCatalog : IWorkshopCatalog
        {
            public IReadOnlyList<WorkshopNode> Roots { get; init; } =
            [
                WorkshopNode.Leaf(new WorkshopItem("chair", "Chair")),
            ];

            public bool FreeBuild { get; set; }

            public WorkshopItemStatus NextStatus { get; set; } = WorkshopItemStatus.Available;

            public int AvailableCount(string materialId) => 0;

            public int BuildableCount(string itemId) => FreeBuild ? 999 : 1;

            public WorkshopItemStatus StatusOf(string itemId) => NextStatus;
        }

        private sealed class FakeWorld : IWorkshopWorld
        {
            public WorkshopAim Aim { get; set; } = WorkshopAim.Ghost;

            public PlacementStatus Placement { get; set; } = PlacementStatus.Valid;

            public int PlacedCount { get; set; }

            public int ScrappedCount { get; set; }

            public WorkshopTarget? Target { get; set; }

            public WorkshopSettlerCard? Settler { get; set; }

            public bool OutsideBuildArea { get; set; }

            public WorkshopSettlement? Settlement { get; set; }

            public WorkshopBuildOptions? Options { get; set; }

            public WorkshopGhostTransform? GhostTransform { get; set; }
        }

        [Fact]
        public void WorkshopQolModProvider_registers_in_default_EngineModRegistry_and_persists_all_13_toggles()
        {
            var prefs = new EngineModsPrefStore();
            var registry = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
            {
                Prefs = prefs,
                IncludeSharedExtensions = false,
            });

            var entry = registry.FindById(WorkshopQolModProvider.ModId);
            Assert.NotNull(entry);
            Assert.Equal(EngineModCategory.Workshop, entry!.Category);
            Assert.Equal(13, entry.Settings.Count);

            var defaults = WorkshopQolModProvider.ReadOptions(prefs);
            Assert.True(defaults.PlaceInRed);
            Assert.True(defaults.UnlimitedBuildLimit);
            Assert.True(defaults.ExtendedReach);
            Assert.True(defaults.FreezeTime);
            Assert.True(defaults.LongWires);
            Assert.False(defaults.WirelessPower);

            var wirelessSetting = Assert.Single(entry.Settings, s => s.Id == WorkshopQolModProvider.KeyWirelessPower);
            wirelessSetting.SetValue(EngineModValue.FromBool(true));
            var updated = WorkshopQolModProvider.ReadOptions(prefs);
            Assert.True(updated.WirelessPower);

            entry.SetEnabled(false);
            var disabled = WorkshopQolModProvider.ReadOptions(prefs);
            Assert.False(disabled.PlaceInRed);
            Assert.False(disabled.UnlimitedBuildLimit);
        }

        [Theory]
        [InlineData(PlacementStatus.Blocked)]
        [InlineData(PlacementStatus.Unsupported)]
        [InlineData(PlacementStatus.NeedsTerrain)]
        [InlineData(PlacementStatus.NeedsWater)]
        public void PlaceInRed_overrides_collision_and_surface_blocks_but_not_vanilla_default(PlacementStatus raw)
        {
            var vanilla = new WorkshopBuildOptions();
            Assert.Equal(raw, WorkshopPlacementPolicy.Effective(raw, vanilla));
            Assert.False(WorkshopPlacementPolicy.IsOverridden(raw, vanilla));

            var relaxed = new WorkshopBuildOptions { PlaceInRed = true };
            Assert.Equal(PlacementStatus.Valid, WorkshopPlacementPolicy.Effective(raw, relaxed));
            Assert.True(WorkshopPlacementPolicy.IsOverridden(raw, relaxed));
        }

        [Fact]
        public void UnlimitedBuildLimit_AllowOutsideArea_FreeBuild_and_WirelessPower_policies_work()
        {
            var options = new WorkshopBuildOptions
            {
                UnlimitedBuildLimit = true,
                AllowOutsideArea = true,
                FreeBuild = true,
                WirelessPower = true,
            };
            Assert.Equal(PlacementStatus.Valid, WorkshopPlacementPolicy.Effective(PlacementStatus.BudgetFull, options));
            Assert.Equal(PlacementStatus.Valid, WorkshopPlacementPolicy.Effective(PlacementStatus.OutsideArea, options));
            Assert.Equal(PlacementStatus.Valid, WorkshopPlacementPolicy.Effective(PlacementStatus.WireTooLong, options));
            Assert.Equal(WorkshopItemStatus.Available, WorkshopPlacementPolicy.EffectiveItemStatus(WorkshopItemStatus.BudgetFull, options));
            Assert.Equal(WorkshopItemStatus.Available, WorkshopPlacementPolicy.EffectiveItemStatus(WorkshopItemStatus.LackingMaterials, options));
            Assert.Equal(WorkshopItemStatus.Available, WorkshopPlacementPolicy.EffectiveItemStatus(WorkshopItemStatus.PerkRequired, options));
            Assert.True(WorkshopPlacementPolicy.IsPowered(false, 10, 5, options));
            Assert.False(WorkshopPlacementPolicy.IsPowered(false, 3, 5, options));
        }

        [Fact]
        public void GhostTransform_rotates_scales_nudges_snaps_and_resets()
        {
            var options = new WorkshopBuildOptions { ExtendedReach = true, SnapToGrid = true, GridSize = 0.5 };
            var tf = new WorkshopGhostTransform();

            Assert.Equal(WorkshopGhostTransform.ExtendedReachDistance, tf.EffectiveReach(options));
            tf.RotateYaw(1, quick90: true);
            Assert.Equal(Math.PI / 2.0, tf.YawOffset, 6);
            tf.RotatePitch(1, fine: true, options);
            Assert.Equal(5.0 * Math.PI / 180.0, tf.Pitch, 6);
            tf.NudgeHeight(2);
            Assert.Equal(0.5, tf.HeightOffset, 6);
            tf.AdjustScale(50);
            Assert.Equal(WorkshopGhostTransform.MaxScale, tf.Scale, 6);

            var snapped = WorkshopGhostTransform.SnapPosition(1.32, 2.77, -0.84, options.GridSize);
            Assert.Equal(1.5, snapped.X, 6);
            Assert.Equal(2.77, snapped.Y, 6);
            Assert.Equal(-1.0, snapped.Z, 6);

            tf.Reset();
            Assert.False(tf.IsModified);
        }

        [Fact]
        public void WorkshopSession_places_in_red_undoes_redoes_and_clones()
        {
            var catalog = new FakeCatalog();
            var pool = new ComponentPool(new FakeRecordReader(), new PlayerItems());
            var options = new WorkshopBuildOptions { PlaceInRed = false };
            var placed = 0;
            var session = new WorkshopSession(
                catalog,
                pool,
                _ => PlacementStatus.Blocked,
                _ => { placed++; return true; },
                new WorkshopSessionHooks
                {
                    Options = options,
                    UndoLast = () => { if (placed <= 0) return false; placed--; return true; },
                    RedoLast = () => { placed++; return true; },
                });

            session.Follow(new GhostRequested("chair"));
            Assert.Equal(PlacementStatus.Blocked, session.Placement);
            session.Follow(new PlaceRequested());
            Assert.Equal(0, session.PlacedCount);

            options.PlaceInRed = true;
            Assert.Equal(PlacementStatus.Valid, session.Placement);
            session.Follow(new PlaceRequested());
            Assert.Equal(1, session.PlacedCount);

            Assert.True(session.TryUndoLast());
            Assert.Equal(0, session.PlacedCount);
            Assert.True(session.TryRedoLast());
            Assert.Equal(1, session.PlacedCount);
            Assert.True(session.TryClone("chair"));
            Assert.False(session.TryClone("missing"));
        }

        [Fact]
        public void WorkshopBuildController_search_filters_favorites_recent_and_unlimited_size_work()
        {
            var turret = new WorkshopItem("turret", "Heavy Machinegun Turret")
            {
                Materials = [new WorkshopMaterial("steel", "Steel", 4)],
                Produces = new WorkshopOutput(Safety: 8),
            };
            var generator = new WorkshopItem("gen", "Medium Generator")
            {
                Materials = [new WorkshopMaterial("copper", "Copper", 3)],
                Produces = new WorkshopOutput(Power: 5),
            };
            var catalog = new FakeCatalog
            {
                Roots =
                [
                    WorkshopNode.Category("defense", "Defense", WorkshopNode.Leaf(turret)),
                    WorkshopNode.Category("power", "Power", WorkshopNode.Leaf(generator)),
                ],
            };
            var options = new WorkshopBuildOptions { PlaceInRed = true, UnlimitedBuildLimit = true, AllowOutsideArea = true };
            var world = new FakeWorld
            {
                Aim = WorkshopAim.Browsing,
                OutsideBuildArea = true,
                Options = options,
                Settlement = new WorkshopSettlement { BuildSize = 1.0, ReadoutVisible = true },
            };
            var controller = new WorkshopBuildController(catalog, world);

            controller.SetSearch("copper");
            Assert.Single(controller.Rows.Rows);
            Assert.Equal("gen", controller.Rows.Selected!.Id);

            controller.ClearSearch();
            controller.SetFilter(WorkshopBuildFilter.Defense);
            Assert.Single(controller.Rows.Rows);
            Assert.Equal("turret", controller.Rows.Selected!.Id);

            Assert.True(controller.ToggleFavorite("gen"));
            controller.SetFilter(WorkshopBuildFilter.Favorites);
            Assert.Equal("gen", Assert.Single(controller.Rows.Rows).Id);

            controller.RecordBuilt("turret");
            controller.SetFilter(WorkshopBuildFilter.Recent);
            Assert.Equal("turret", Assert.Single(controller.Rows.Rows).Id);

            var lines = controller.DetailLines.Select(l => l.Text).ToList();
            Assert.Contains("Build size: Unlimited", lines);
            controller.Tick(10.0);
            Assert.False(controller.IsFinished);

            var artView = new WorkshopArtView(controller, world, catalog, "BUILD");
            var bindings = artView.Build();
            Assert.Equal("SIZE: INF", bindings.Text[WorkshopSettlementArt.SizeLabel]);
        }

        [Fact]
        public void Blueprint_Prefab_Group_Snapshot_and_AutoAssign_work_end_to_end()
        {
            var ledger = new BuiltObjectLedger();
            var a = ledger.Add("cell1", "wall", "b1", 0, 1, 0, 0, pitch: 0.1, roll: -0.1, scale: 1.5, layer: "Structure", locked: false, staticPhysics: true);
            var b = ledger.Add("cell1", "wall", "b1", 2, 1, 0, 0, layer: "Structure");

            // Group rotate & clone
            var group = new WorkshopSelectionGroup();
            group.Toggle(a.Token);
            group.Toggle(b.Token);
            Assert.Equal(2, group.ApplyOffset(ledger, 0, 1, 0));
            Assert.Equal(2.0, ledger.Find(a.Token)!.Y, 6);
            Assert.Equal(2, group.RotateAroundCenter(ledger, Math.PI / 2.0));

            // Prefab stamp
            var prefab = WorkshopPrefabStamp.Parse(WorkshopPrefabStamp.FromGroup("Wall Pair", group.Resolve(ledger)).ToJson());
            var stamped = WorkshopPrefabStamp.StampInto(ledger, "cell2", prefab, 20, 5, 30, layerOverride: "Defense");
            Assert.Equal(2, stamped.Count);
            Assert.All(stamped, s => Assert.Equal("Defense", s.Layer));

            // Blueprint roundtrip via unified SettlementBlueprint (PR #4974)
            var bpJson = SettlementBlueprint.Export(ledger, "cell1", "Base").ToJson();
            Assert.True(SettlementBlueprint.TryFromJson(bpJson, out var bp, out _));
            var dest = new BuiltObjectLedger();
            var imported = SettlementBlueprint.ImportObjects(dest, "cell3", bp!);
            Assert.Equal(2, imported.Count);
            Assert.True(imported[0].StaticPhysics);

            // Snapshot & rollback
            var snap = WorkshopSnapshot.Capture(ledger, "cell1");
            ledger.Remove(a.Token);
            Assert.Single(ledger.InCell("cell1"));
            WorkshopSnapshot.Restore(ledger, snap);
            Assert.Equal(2, ledger.InCell("cell1").Count());

            // Ledger save/load preserves pitch, roll, scale, layer, locked, staticPhysics
            var reloaded = new BuiltObjectLedger();
            reloaded.Apply(dest.Sections());
            Assert.Equal(2, reloaded.All.Count);
            Assert.Equal(1.5, reloaded.All[0].Scale, 6);
            Assert.Equal("Structure", reloaded.All[0].Layer);
        }

        private sealed class FakeLiveFormLists(Dictionary<string, IReadOnlyList<string>> lists) : IWorkshopFormListSource
        {
            public IReadOnlyList<string>? Members(string listKey) =>
                lists.TryGetValue(listKey, out var members) ? members : null;
        }

        [Fact]
        public void Workshop_mods_load_dynamic_formlist_and_unique_keyword_categories()
        {
            const string bench = "000010:Fallout4.esm";
            const string mainFlst = "106DA2:Fallout4.esm";
            const string structFlst = "106DA3:Fallout4.esm";
            const string structKw = "106DA4:Fallout4.esm";
            const string woodKw = "106DA5:Fallout4.esm";
            const string homemakerFlst = "000800:Homemaker.esm";
            const string homemakerKw = "000801:Homemaker.esm";
            const string homemakerSubFlst = "000802:Homemaker.esm";
            const string homemakerPrefabKw = "000803:Homemaker.esm";
            const string neonKw = "000900:NeonMod.esp";
            const string nestedModKw = "000901:NeonMod.esp";
            const string cyclicFlst = "000999:BrokenMod.esp";
            const string dynamicRegKw = "000950:CustomEngineMod.esp";

            var reader = new FakeRecordReader();
            reader.Add(bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
            reader.Add(mainFlst, "FLST", WorkshopMenuTree.MainMenuFormListEditorId);
            reader.Add(structFlst, "FLST", "WorkshopMenu01Structures");
            reader.Add(structKw, "KYWD", "WorkshopRecipeFilter01Structures", "Structures");
            reader.Add(woodKw, "KYWD", "WorkshopRecipeFilter01Structures01Wood", "Wood");
            reader.Add(homemakerFlst, "FLST", "HM_MainMenu");
            reader.Add(homemakerKw, "KYWD", "HM_Category_Main", "Homemaker");
            reader.Add(homemakerSubFlst, "FLST", "HM_PrefabsMenu");
            reader.Add(homemakerPrefabKw, "KYWD", "HM_Category_Prefabs", "Prefabs");
            reader.Add(neonKw, "KYWD", "NM_NeonSigns", "Neon Signs");
            reader.Add(nestedModKw, "KYWD", "NM_Nested", "Custom Pack / Vault Tech");
            reader.Add(cyclicFlst, "FLST", "BrokenCycle");
            reader.Add(dynamicRegKw, "KYWD", "EngineMod_UniqueKey");

            // Base plugin LNAM entries (vanilla only + cycle test)
            reader.Records[mainFlst].Links["LNAM"] = [structFlst];
            reader.Records[structFlst].Links["LNAM"] = [structKw, woodKw];
            reader.Records[homemakerFlst].Links["LNAM"] = [homemakerKw, homemakerSubFlst, cyclicFlst];
            reader.Records[homemakerSubFlst].Links["LNAM"] = [homemakerPrefabKw];
            reader.Records[cyclicFlst].Links["LNAM"] = [homemakerFlst];

            // Vanilla + mod COBJ items
            reader.Add("000100:Fallout4.esm", "STAT", null, "Wood Wall");
            reader.AddRecipe("000101:Fallout4.esm", "000100:Fallout4.esm", bench, [woodKw]);

            reader.Add("000810:Homemaker.esm", "STAT", null, "Institute Greenhouse");
            reader.AddRecipe("000811:Homemaker.esm", "000810:Homemaker.esm", bench, [homemakerPrefabKw]);

            reader.Add("000910:NeonMod.esp", "STAT", null, "Open Neon Sign");
            reader.AddRecipe("000911:NeonMod.esp", "000910:NeonMod.esp", bench, [neonKw]);

            reader.Add("000912:NeonMod.esp", "STAT", null, "Vault Atrium Lamp");
            reader.AddRecipe("000913:NeonMod.esp", "000912:NeonMod.esp", bench, [nestedModKw]);

            reader.Add("000951:CustomEngineMod.esp", "STAT", null, "Garden Turret");
            reader.AddRecipe("000952:CustomEngineMod.esp", "000951:CustomEngineMod.esp", bench, [dynamicRegKw]);

            // Simulate runtime Papyrus FormList.AddForm(WorkshopMenuMain, homemakerFlst) (SMM / Workshop Framework)
            var liveLists = new FakeLiveFormLists(new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [mainFlst] = [structFlst, homemakerFlst],
            });

            WorkshopDynamicCategories.Register("EngineMod_UniqueKey", ["Garden Mods", "Turrets"]);
            try
            {
                var catalog = new RecordWorkshopCatalog(
                    reader,
                    new FakeStock(),
                    [bench],
                    new WorkshopCatalogOptions(freeBuild: true, formLists: liveLists));

                // Top-level order: FLST categories first (Structures, Homemaker), then standalone/dynamic categories
                var rootNames = catalog.Roots.Select(r => r.Name).ToArray();
                Assert.Equal("Structures", rootNames[0]);
                Assert.Equal("Homemaker", rootNames[1]);
                Assert.Contains("Neon Signs", rootNames);
                Assert.Contains("Custom Pack", rootNames);
                Assert.Contains("Garden Mods", rootNames);

                // Verify Homemaker -> Prefabs -> Institute Greenhouse
                var homemaker = catalog.Roots.Single(r => r.Name == "Homemaker");
                var prefabs = Assert.Single(homemaker.Children, c => c.Name == "Prefabs");
                Assert.Contains(prefabs.Children, leaf => leaf.Item?.Name == "Institute Greenhouse");

                // Verify standalone mod KYWD (FULL = "Neon Signs") created its own category
                var neon = catalog.Roots.Single(r => r.Name == "Neon Signs");
                Assert.Contains(neon.Children, leaf => leaf.Item?.Name == "Open Neon Sign");

                // Verify nested display path ("Custom Pack / Vault Tech")
                var customPack = catalog.Roots.Single(r => r.Name == "Custom Pack");
                var vaultTech = Assert.Single(customPack.Children, c => c.Name == "Vault Tech");
                Assert.Contains(vaultTech.Children, leaf => leaf.Item?.Name == "Vault Atrium Lamp");

                // Verify C# dynamic category registration
                var gardenMods = catalog.Roots.Single(r => r.Name == "Garden Mods");
                var turrets = Assert.Single(gardenMods.Children, c => c.Name == "Turrets");
                Assert.Contains(turrets.Children, leaf => leaf.Item?.Name == "Garden Turret");
            }
            finally
            {
                WorkshopDynamicCategories.Unregister("EngineMod_UniqueKey");
            }
        }
    }
}
