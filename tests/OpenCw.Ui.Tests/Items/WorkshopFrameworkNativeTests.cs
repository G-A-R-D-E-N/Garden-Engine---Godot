using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Ui.Mods;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests.Items
{
    public class WorkshopFrameworkNativeTests
    {
        [Fact]
        public void Workshop_framework_mod_registers_in_engine_mod_registry_and_persists_options()
        {
            var path = Path.Combine(Path.GetTempPath(), $"garden_wsfw_native_{System.Guid.NewGuid():N}.json");
            try
            {
                var prefs = new EngineModsPrefStore(path);
                var registry = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
                {
                    Prefs = prefs,
                    IncludeSharedExtensions = false,
                });

                var entry = registry.FindById(WorkshopFrameworkModProvider.ModId);
                Assert.NotNull(entry);
                Assert.Equal(EngineModCategory.Workshop, entry!.Category);
                Assert.True(entry.Settings.Count >= 15);

                prefs.SetSetting(WorkshopFrameworkModProvider.ModId, WorkshopFrameworkModProvider.CapSettlersByBedCountKey, "true");
                prefs.SetSetting(WorkshopFrameworkModProvider.ModId, WorkshopFrameworkModProvider.AllowSettlementsToLeaveKey, "false");
                prefs.SetSetting(WorkshopFrameworkModProvider.ModId, WorkshopFrameworkModProvider.BypassShelterPenaltyKey, "true");
                prefs.SetSetting(WorkshopFrameworkModProvider.ModId, WorkshopFrameworkModProvider.RobotsCountTowardsMaxPopKey, "false");
                prefs.SetSetting(WorkshopFrameworkModProvider.ModId, WorkshopFrameworkModProvider.RobotHappinessLevelKey, "80");
                prefs.SetSetting(WorkshopFrameworkModProvider.ModId, WorkshopFrameworkModProvider.MaxFoodWorkKey, "12");
                prefs.Save();

                var reloaded = new EngineModsPrefStore(path);
                var opts = WorkshopFrameworkModProvider.ReadOptions(reloaded);

                Assert.Equal(14, opts.ComputeMaxPopulation(basePop: 10, charisma: 6, bedCount: 12, robotCount: 2));
                Assert.False(opts.ShouldLoseSettlement(0.0));
                Assert.True(opts.EffectiveShelterCovered(roofDetected: false));
                Assert.Equal(80, opts.EffectiveRobotHappiness());
                Assert.Equal(12, opts.EffectiveMaxFoodWork());

                var calc = new SettlementResourceCalculator();
                var withoutBypass = calc.TargetHappiness(population: 5, food: 5, water: 5, beds: 5, shelteredBeds: 0, defense: 5, bonusHappiness: 0, framework: new WorkshopFrameworkOptions { BypassShelterPenalty = false });
                var withBypass = calc.TargetHappiness(population: 5, food: 5, water: 5, beds: 5, shelteredBeds: 0, defense: 5, bonusHappiness: 0, framework: opts);
                Assert.True(withBypass > withoutBypass);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void Power_grid_repair_scan_and_reset_work_natively()
        {
            var grid = new WorkshopPowerGrid();
            grid.Register(new PowerNodeState("gen1", PowerNodeKind.Generator, Supply: 10, Demand: 0, X: 0, Y: 0, Z: 0, Connectable: true, HasConnector: true));
            grid.Register(new PowerNodeState("lamp1", PowerNodeKind.Consumer, Supply: 0, Demand: 2, X: 1, Y: 0, Z: 0, Connectable: true, HasConnector: true));
            grid.Connect("gen1", "lamp1");

            var scanBefore = grid.Scan();
            Assert.Equal(2, scanBefore.NodeCount);
            Assert.Equal(1, scanBefore.WireCount);
            Assert.Equal(2, scanBefore.PoweredCount);
            Assert.Equal(0, scanBefore.DanglingWireCount);

            var repair = grid.Repair();
            Assert.Equal(0, repair.RemovedDanglingWires);
            Assert.Equal(2, repair.PoweredCount);

            Assert.Equal(1, grid.ResetWires());
            Assert.Equal(0, grid.Scan().WireCount);
        }

        [Fact]
        public void Custom_bench_kwda_keywords_surface_mod_recipes_in_catalog()
        {
            const string customBench = "000010:CustomBenchMod.esp";
            const string customKw = "000020:CustomBenchMod.esp";
            const string catKw = "000030:CustomBenchMod.esp";

            var reader = new FakeRecordReader();
            reader.Add(customBench, "FURN", "CustomWorkshopBench");
            reader.Records[customBench].Links["KWDA"] = [customKw];
            reader.Add(customKw, "KYWD", "CustomModWorkbenchType");
            reader.Add(catKw, "KYWD", "WorkshopRecipeFilter01Structures", "Structures");
            reader.Add("000040:CustomBenchMod.esp", "STAT", null, "Custom Mod Turret");
            reader.AddRecipe("000041:CustomBenchMod.esp", "000040:CustomBenchMod.esp", customKw, [catKw]);

            var sources = new UiDataSources(reader);
            var catalog = sources.Workshop(new FakeStock(), freeBuild: true, benchBaseKey: customBench);

            var root = Assert.Single(catalog.Roots);
            Assert.Contains(root.Children, child => child.Item?.Name == "Custom Mod Turret");
        }

        [Fact]
        public void Base_object_swapper_parses_global_and_location_override_swap_ini()
        {
            const string ini = """
                [Forms]
                ; Replace useless static bed with usable bed
                HospitalBed01Mattress_static|NpcBedHospitalMattressLay01
                NpcBedWoodLay01Static|NpcBedWoodLay01(100)

                [Forms|LibertaliaLocation]
                ; Undo swap in Libertalia
                NpcBedHospitalMattressLay01|HospitalBed01Mattress_static
                """;

            var swapper = new BaseObjectSwapper();
            Assert.Equal(3, swapper.LoadText(ini));

            Assert.Equal("NpcBedHospitalMattressLay01", swapper.Resolve("HospitalBed01Mattress_static"));
            Assert.Equal("NpcBedWoodLay01", swapper.Resolve("NpcBedWoodLay01Static"));
            Assert.Equal(
                "HospitalBed01Mattress_static",
                swapper.Resolve("HospitalBed01Mattress_static", ["LibertaliaLocation"]));
        }
    }
}
