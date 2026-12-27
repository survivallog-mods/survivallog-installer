using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Scan;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class ConfigCoordinatorTests : IDisposable
    {
        private readonly string _gameDir;

        public ConfigCoordinatorTests()
        {
            _gameDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.CfgTests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_gameDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_gameDir))
                {
                    foreach (var file in Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var attrs = File.GetAttributes(file);
                            if ((attrs & FileAttributes.ReadOnly) != 0)
                            {
                                File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                            }
                        }
                        catch
                        {
                        }
                    }

                    Directory.Delete(_gameDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        [Fact]
        public void QuickActionCfgEditor_PreservesCommentsOverridesAndWritesUtf8NoBom()
        {
            var cfgPath = Path.Combine(_gameDir, QuickActionCfgKeys.CfgRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));

            var original =
                "# 玩家自定义动作时长配置\r\n" +
                "[分类修改]\r\n" +
                "; 保留这行注释\r\n" +
                "物品使用Ms = 200\r\n" +
                "家具功能Ms = 150\r\n" +
                "房屋维护Ms = 300\r\n" +
                "杂项交互Ms = 0\r\n" +
                "娱乐锻炼Ms = 500\r\n" +
                "\r\n" +
                "[其他]\r\n" +
                "Overrides = 1001:200\r\n";

            File.WriteAllText(cfgPath, original, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var before = QuickActionCfgEditor.ReadFiveKeys(cfgPath);
            Assert.Equal(200, before["qa_item"]);

            QuickActionCfgEditor.ApplyFiveKeys(cfgPath, new Dictionary<string, bool>
            {
                ["qa_item"] = true,
                ["qa_furn"] = false,
                ["qa_maint"] = true,
                ["qa_misc"] = false
                // qa_fun omitted -> default true (500)
            });

            AssertNoUtf8Bom(cfgPath);
            var afterText = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("# 玩家自定义动作时长配置", afterText);
            Assert.Contains("; 保留这行注释", afterText);
            Assert.Contains("[其他]\r\nOverrides = 1001:200", afterText);
            Assert.Contains("[迁移]\r\nDefaultsV21 = true", afterText);

            var after = QuickActionCfgEditor.ReadFiveKeys(cfgPath);
            Assert.Equal(500, after["qa_item"]);
            Assert.Equal(0, after["qa_furn"]);
            Assert.Equal(500, after["qa_maint"]);
            Assert.Equal(0, after["qa_misc"]);
            Assert.Equal(500, after["qa_fun"]);
        }

        [Fact]
        public void QuickActionCfgEditor_MissingKeyInSection_AppendsAtSectionEnd()
        {
            var cfgPath = Path.Combine(_gameDir, QuickActionCfgKeys.CfgRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));

            var original =
                "[分类修改]\n" +
                "物品使用Ms = 123\n" +
                "\n" +
                "[其他]\n" +
                "Overrides = 2002:100\n";

            File.WriteAllText(cfgPath, original, new UTF8Encoding(false));

            QuickActionCfgEditor.ApplyFiveKeys(cfgPath, new Dictionary<string, bool>
            {
                ["qa_item"] = false,
                ["qa_furn"] = true,
                ["qa_maint"] = false,
                ["qa_misc"] = true,
                ["qa_fun"] = false
            });

            AssertNoUtf8Bom(cfgPath);
            var expected =
                "[分类修改]\n" +
                "物品使用Ms = 0\n" +
                "家具功能Ms = 500\n" +
                "房屋维护Ms = 0\n" +
                "杂项交互Ms = 500\n" +
                "娱乐锻炼Ms = 0\n" +
                "\n" +
                "[其他]\n" +
                "Overrides = 2002:100\n" +
                "\n" +
                "[迁移]\n" +
                "DefaultsV21 = true\n";
            Assert.Equal(expected, File.ReadAllText(cfgPath, Encoding.UTF8));
        }

        [Fact]
        public void QuickActionCfgEditor_MissingSection_AppendsSectionWithoutDataLoss()
        {
            var cfgPath = Path.Combine(_gameDir, QuickActionCfgKeys.CfgRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));

            var original =
                "# 无分类修改段\r\n" +
                "[其他]\r\n" +
                "Overrides = 1001:200\r\n";

            File.WriteAllText(cfgPath, original, new UTF8Encoding(true));

            QuickActionCfgEditor.ApplyFiveKeys(cfgPath, new Dictionary<string, bool>
            {
                ["qa_item"] = true,
                ["qa_furn"] = false,
                ["qa_maint"] = true,
                ["qa_misc"] = true,
                ["qa_fun"] = false
            });

            AssertNoUtf8Bom(cfgPath);
            var text = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("# 无分类修改段", text);
            Assert.Contains("[其他]\r\nOverrides = 1001:200", text);
            Assert.Contains("[分类修改]", text);
            Assert.Contains("[迁移]\r\nDefaultsV21 = true", text);

            var parsed = QuickActionCfgEditor.ReadFiveKeys(cfgPath);
            Assert.Equal(500, parsed["qa_item"]);
            Assert.Equal(0, parsed["qa_furn"]);
            Assert.Equal(500, parsed["qa_maint"]);
            Assert.Equal(500, parsed["qa_misc"]);
            Assert.Equal(0, parsed["qa_fun"]);
        }

        [Fact]
        public void QuickActionCfgEditor_MissingFile_CreatesMinimalUtf8NoBomCfg()
        {
            var cfgPath = Path.Combine(_gameDir, QuickActionCfgKeys.CfgRelativePath);
            Assert.False(File.Exists(cfgPath));

            QuickActionCfgEditor.ApplyFiveKeys(cfgPath, new Dictionary<string, bool>
            {
                ["qa_item"] = true,
                ["qa_furn"] = false
            });

            Assert.True(File.Exists(cfgPath));
            AssertNoUtf8Bom(cfgPath);
            var text = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("[分类修改]", text);
            Assert.Contains("[其他]", text);
            Assert.Contains("Overrides = ", text);
            Assert.Contains("[迁移]", text);
            Assert.Contains("DefaultsV21 = true", text);

            var parsed = QuickActionCfgEditor.ReadFiveKeys(cfgPath);
            Assert.Equal(500, parsed["qa_item"]);
            Assert.Equal(0, parsed["qa_furn"]);
            Assert.Equal(500, parsed["qa_maint"]);
            Assert.Equal(500, parsed["qa_misc"]);
            Assert.Equal(500, parsed["qa_fun"]);
        }

        [Fact]
        public void ModCenterCoordinator_ClearsOnlyTargetDisabledTpKeyAndPreservesOthers()
        {
            var cfgPath = Path.Combine(_gameDir, ModCenterCoordinator.ModCenterCfgRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));

            var original =
                "# ModCenter 配置文件\r\n" +
                "[General]\r\n" +
                "SurvivalLog.QuickAction.dll = true\r\n" +
                "\r\n" +
                "[DisabledTp]\r\n" +
                "SurvivalLog.Other.dll = true\r\n" +
                "survivallog.quickaction.dll = true\r\n" +
                "SurvivalLog.KeepFalse.dll = false\r\n";

            File.WriteAllText(cfgPath, original, new UTF8Encoding(true));

            var changed = ModCenterCoordinator.ClearDisabledMarker(_gameDir, "SurvivalLog.QuickAction.dll");
            Assert.True(changed);
            AssertNoUtf8Bom(cfgPath);

            var text = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("# ModCenter 配置文件", text);
            Assert.Contains("[General]\r\nSurvivalLog.QuickAction.dll = true", text);
            Assert.Contains("SurvivalLog.Other.dll = true", text);
            Assert.Contains("SurvivalLog.QuickAction.dll = false", text);
            Assert.Contains("SurvivalLog.KeepFalse.dll = false", text);

            var secondBytes = File.ReadAllBytes(cfgPath);
            var secondChanged = ModCenterCoordinator.ClearDisabledMarker(_gameDir, "SurvivalLog.QuickAction.dll");
            Assert.False(secondChanged);
            Assert.Equal(secondBytes, File.ReadAllBytes(cfgPath));
        }

        [Fact]
        public void ModCenterCoordinator_FiltersTargetPendingOpsPreservesOrderAndUnknownFields()
        {
            var pendingPath = Path.Combine(_gameDir, ModCenterCoordinator.PendingJsonRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(pendingPath));

            var originalJson = @"{
  ""ops"": [
    { ""op"": ""disable"", ""target"": ""plugins/SurvivalLog.QuickAction.dll"" },
    { ""op"": ""delete"", ""target"": ""plugins\\survivallog.quickaction.dll.disabled"" },
    { ""op"": ""replace"", ""target"": ""plugins/SurvivalLog.Other.dll"", ""staged"": ""s1"", ""md5"": ""abc"" },
    { ""op"": ""disable"", ""target"": ""plugins/SurvivalLog.QuickAction.dll.bak"" }
  ],
  ""order"": [""SurvivalLog.Other.dll"", ""SurvivalLog.QuickAction.dll""],
  ""extraMeta"": 42,
  ""createdAt"": ""2026-12-27T09:00:00Z""
}";
            File.WriteAllText(pendingPath, originalJson, new UTF8Encoding(true));

            var warnings = new List<string>();
            var removed = ModCenterCoordinator.RemoveConflictingPendingOps(_gameDir, "SurvivalLog.QuickAction.dll", warnings);

            Assert.Equal(2, removed);
            Assert.Empty(warnings);
            AssertNoUtf8Bom(pendingPath);

            var updatedText = File.ReadAllText(pendingPath, Encoding.UTF8);
            Assert.Contains("\"createdAt\": \"2026-12-27T09:00:00Z\"", updatedText);

            var root = JObject.Parse(updatedText);
            Assert.Equal(42, root["extraMeta"].Value<int>());
            Assert.Equal(
                new[] { "SurvivalLog.Other.dll", "SurvivalLog.QuickAction.dll" },
                root["order"].ToObject<string[]>());

            var ops = (JArray)root["ops"];
            Assert.Equal(2, ops.Count);
            Assert.Equal("plugins/SurvivalLog.Other.dll", ops[0]["target"].Value<string>());
            Assert.Equal("plugins/SurvivalLog.QuickAction.dll.bak", ops[1]["target"].Value<string>());

            var unchangedRemoved = ModCenterCoordinator.RemoveConflictingPendingOps(_gameDir, "SurvivalLog.QuickAction.dll", warnings);
            Assert.Equal(0, unchangedRemoved);
        }

        [Theory]
        [InlineData("{bad json")]
        [InlineData("[1, 2, 3]")]
        public void ModCenterCoordinator_CorruptPendingJson_LogsWarningAndReturnsZero(string content)
        {
            var pendingPath = Path.Combine(_gameDir, ModCenterCoordinator.PendingJsonRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(pendingPath));
            File.WriteAllText(pendingPath, content, new UTF8Encoding(false));

            var warnings = new List<string>();
            var removed = ModCenterCoordinator.RemoveConflictingPendingOps(_gameDir, "SurvivalLog.QuickAction.dll", warnings);

            Assert.Equal(0, removed);
            Assert.Single(warnings);
            Assert.Equal(content, File.ReadAllText(pendingPath, Encoding.UTF8));
        }

        [Fact]
        public void QuickActionCfgEditor_ExistingMigrationSection_SetsDefaultsV21True()
        {
            var cfgPath = Path.Combine(_gameDir, QuickActionCfgKeys.CfgRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));

            var withFalse =
                "# 注释保留\r\n" +
                "[迁移]\r\n" +
                "; 迁移说明\r\n" +
                "DefaultsV21 = false\r\n" +
                "\r\n" +
                "[分类修改]\r\n" +
                "物品使用Ms = 500\r\n" +
                "家具功能Ms = 500\r\n" +
                "房屋维护Ms = 500\r\n" +
                "杂项交互Ms = 500\r\n" +
                "娱乐锻炼Ms = 500\r\n" +
                "\r\n" +
                "[其他]\r\n" +
                "Overrides = 7:8\r\n";
            File.WriteAllText(cfgPath, withFalse, new UTF8Encoding(true));

            QuickActionCfgEditor.ApplyFiveKeys(cfgPath, new Dictionary<string, bool> { ["qa_furn"] = false });

            AssertNoUtf8Bom(cfgPath);
            var text = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("# 注释保留", text);
            Assert.Contains("; 迁移说明", text);
            Assert.Contains("DefaultsV21 = true", text);
            Assert.DoesNotContain("DefaultsV21 = false", text);
            Assert.Contains("[其他]\r\nOverrides = 7:8", text);
            Assert.Equal(0, QuickActionCfgEditor.ReadFiveKeys(cfgPath)["qa_furn"]);

            var withoutKey =
                "[迁移]\n" +
                "OtherFlag = true\n" +
                "\n" +
                "[分类修改]\n" +
                "家具功能Ms = 500\n";
            File.WriteAllText(cfgPath, withoutKey, new UTF8Encoding(false));

            QuickActionCfgEditor.ApplyFiveKeys(cfgPath, new Dictionary<string, bool> { ["qa_fun"] = false });

            AssertNoUtf8Bom(cfgPath);
            var insertedText = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("[迁移]\nOtherFlag = true\nDefaultsV21 = true\n", insertedText);
            Assert.Equal(0, QuickActionCfgEditor.ReadFiveKeys(cfgPath)["qa_fun"]);
        }

        [Fact]
        public void ConfigWriters_ReadOnlyTargets_UpdateAtomicallyWithoutThrowing()
        {
            var qaPath = Path.Combine(_gameDir, QuickActionCfgKeys.CfgRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(qaPath));
            File.WriteAllText(qaPath, "[分类修改]\r\n家具功能Ms = 500\r\n[迁移]\r\nDefaultsV21 = false\r\n", new UTF8Encoding(false));
            File.SetAttributes(qaPath, FileAttributes.ReadOnly);

            var mcCfgPath = Path.Combine(_gameDir, ModCenterCoordinator.ModCenterCfgRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(mcCfgPath));
            File.WriteAllText(mcCfgPath, "[DisabledTp]\r\nSurvivalLog.QuickAction.dll = true\r\n", new UTF8Encoding(false));
            File.SetAttributes(mcCfgPath, FileAttributes.ReadOnly);

            var pendingPath = Path.Combine(_gameDir, ModCenterCoordinator.PendingJsonRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(pendingPath));
            File.WriteAllText(
                pendingPath,
                "{\"ops\":[{\"op\":\"disable\",\"target\":\"plugins/SurvivalLog.QuickAction.dll\"}]}",
                new UTF8Encoding(false));
            File.SetAttributes(pendingPath, FileAttributes.ReadOnly);

            QuickActionCfgEditor.ApplyFiveKeys(qaPath, new Dictionary<string, bool> { ["qa_furn"] = false });
            var cleared = ModCenterCoordinator.ClearDisabledMarker(_gameDir, "SurvivalLog.QuickAction.dll");
            var removed = ModCenterCoordinator.RemoveConflictingPendingOps(_gameDir, "SurvivalLog.QuickAction.dll");

            Assert.True(cleared);
            Assert.Equal(1, removed);
            AssertNoUtf8Bom(qaPath);
            AssertNoUtf8Bom(mcCfgPath);
            AssertNoUtf8Bom(pendingPath);
            Assert.Contains("DefaultsV21 = true", File.ReadAllText(qaPath, Encoding.UTF8));
            Assert.Contains("SurvivalLog.QuickAction.dll = false", File.ReadAllText(mcCfgPath, Encoding.UTF8));
            Assert.Empty((JArray)JObject.Parse(File.ReadAllText(pendingPath, Encoding.UTF8))["ops"]);
        }

        private static void AssertNoUtf8Bom(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Assert.False(hasBom, $"File must not contain UTF-8 BOM: {path}");
        }
    }
}
