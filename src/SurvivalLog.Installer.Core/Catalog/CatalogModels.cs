using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace SurvivalLog.Installer.Core.Catalog
{
    public class CatalogDocument
    {
        public string SuiteVersion { get; set; }
        public string BaseVersion { get; set; }
        public string GameAppId { get; set; }
        public string DouyinUrl { get; set; }
        public List<string> RetiredSuiteFiles { get; set; } = new List<string>();
        public List<CatalogCategory> Categories { get; set; } = new List<CatalogCategory>();
        public List<CatalogPreset> Presets { get; set; } = new List<CatalogPreset>();
        public List<CatalogItem> Items { get; set; } = new List<CatalogItem>();
    }

    public class CatalogCategory
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string ShortTitle { get; set; }
        public string Description { get; set; }
    }

    public class CatalogPreset
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
    }

    public class CatalogBadge
    {
        public string Text { get; set; }
        public string Tone { get; set; }
    }

    public class CatalogSubOption
    {
        public string Id { get; set; }
        public string CfgKey { get; set; }
        public string Label { get; set; }
        public string Detail { get; set; }
        public bool DefaultEnabled { get; set; }
        public int EnabledMs { get; set; }
    }

    public class CatalogItem
    {
        public string Id { get; set; }
        public string Category { get; set; }
        public string Format { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public int SizeKB { get; set; }
        public string PayloadPath { get; set; }
        public string DllName { get; set; }
        public List<string> ExtraDeployFiles { get; set; } = new List<string>();
        public string OfficialId { get; set; }
        public string FolderName { get; set; }
        public string ReadmeDestName { get; set; }
        public List<CatalogBadge> Badges { get; set; } = new List<CatalogBadge>();
        public string Desc { get; set; }
        public string RiskLevel { get; set; } = "none";
        public string RiskTitle { get; set; }
        public string RiskText { get; set; }
        public List<CatalogSubOption> SubOptions { get; set; } = new List<CatalogSubOption>();
        public List<string> Presets { get; set; } = new List<string>();
        public bool DefaultChecked { get; set; }
        public List<string> LegacyCleanup { get; set; } = new List<string>();
    }

    public static class CatalogLoader
    {
        private static readonly HashSet<string> ValidFormats = new HashSet<string>(StringComparer.Ordinal)
        {
            "base",
            "bepinex",
            "official"
        };

        private static readonly HashSet<string> ValidCategories = new HashSet<string>(StringComparer.Ordinal)
        {
            "core",
            "qol",
            "balance",
            "content"
        };

        private static readonly HashSet<string> ValidRiskLevels = new HashSet<string>(StringComparer.Ordinal)
        {
            "none",
            "med",
            "high"
        };

        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        };

        public static CatalogDocument LoadFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("Catalog JSON is empty.");
            }

            CatalogDocument doc;
            try
            {
                doc = JsonConvert.DeserializeObject<CatalogDocument>(json, SerializerSettings);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("Catalog JSON is malformed: " + ex.Message, ex);
            }

            if (doc == null)
            {
                throw new InvalidDataException("Catalog JSON deserialized to null.");
            }

            NormalizeAndValidate(doc);
            return doc;
        }

        private static void NormalizeAndValidate(CatalogDocument doc)
        {
            Require(doc.SuiteVersion, "suiteVersion");
            Require(doc.BaseVersion, "baseVersion");
            Require(doc.GameAppId, "gameAppId");
            Require(doc.DouyinUrl, "douyinUrl");

            doc.RetiredSuiteFiles = doc.RetiredSuiteFiles ?? new List<string>();
            doc.Categories = doc.Categories ?? new List<CatalogCategory>();
            doc.Presets = doc.Presets ?? new List<CatalogPreset>();
            doc.Items = doc.Items ?? new List<CatalogItem>();

            foreach (var retired in doc.RetiredSuiteFiles)
            {
                if (string.IsNullOrWhiteSpace(retired))
                {
                    throw new InvalidDataException("retiredSuiteFiles contains an empty path.");
                }

                if (retired.Trim().EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("retiredSuiteFiles must not contain .cfg files: " + retired);
                }
            }

            if (doc.Categories.Count == 0)
            {
                throw new InvalidDataException("categories must not be empty.");
            }

            var categoryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cat in doc.Categories)
            {
                if (cat == null)
                {
                    throw new InvalidDataException("categories contains a null entry.");
                }

                Require(cat.Id, "category.id");
                Require(cat.Title, "category.title");
                if (!categoryIds.Add(cat.Id))
                {
                    throw new InvalidDataException("Duplicate category id: " + cat.Id);
                }
            }

            var presetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var preset in doc.Presets)
            {
                if (preset == null)
                {
                    throw new InvalidDataException("presets contains a null entry.");
                }

                Require(preset.Id, "preset.id");
                Require(preset.Title, "preset.title");
                if (!presetIds.Add(preset.Id))
                {
                    throw new InvalidDataException("Duplicate preset id: " + preset.Id);
                }
            }

            if (doc.Items.Count == 0)
            {
                throw new InvalidDataException("items must not be empty.");
            }

            var itemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in doc.Items)
            {
                if (item == null)
                {
                    throw new InvalidDataException("items contains a null entry.");
                }

                ValidateItem(item, itemIds, doc.BaseVersion);
            }
        }

        private static void ValidateItem(CatalogItem item, HashSet<string> itemIds, string baseVersion)
        {
            Require(item.Id, "item.id");
            if (!itemIds.Add(item.Id))
            {
                throw new InvalidDataException("Duplicate item id: " + item.Id);
            }

            Require(item.Name, $"item[{item.Id}].name");
            Require(item.Version, $"item[{item.Id}].version");
            Require(item.PayloadPath, $"item[{item.Id}].payloadPath");

            if (string.IsNullOrWhiteSpace(item.Format) || !ValidFormats.Contains(item.Format))
            {
                throw new InvalidDataException($"Invalid format '{item.Format}' for item '{item.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(item.Category) || !ValidCategories.Contains(item.Category))
            {
                throw new InvalidDataException($"Invalid category '{item.Category}' for item '{item.Id}'.");
            }

            if (item.SizeKB < 0)
            {
                throw new InvalidDataException($"Negative sizeKB for item '{item.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(item.RiskLevel))
            {
                item.RiskLevel = "none";
            }
            else if (!ValidRiskLevels.Contains(item.RiskLevel))
            {
                throw new InvalidDataException($"Invalid riskLevel '{item.RiskLevel}' for item '{item.Id}'.");
            }

            if (item.Format == "base" &&
                !string.Equals(SemVer.Normalize(item.Version), SemVer.Normalize(baseVersion), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Base item '{item.Id}' version '{item.Version}' does not match baseVersion '{baseVersion}'.");
            }

            if (item.Format == "bepinex")
            {
                Require(item.DllName, $"item[{item.Id}].dllName");
            }
            else if (item.Format == "official")
            {
                Require(item.OfficialId, $"item[{item.Id}].officialId");
                Require(item.FolderName, $"item[{item.Id}].folderName");
            }

            item.ExtraDeployFiles = item.ExtraDeployFiles ?? new List<string>();
            item.Badges = item.Badges ?? new List<CatalogBadge>();
            item.SubOptions = item.SubOptions ?? new List<CatalogSubOption>();
            item.Presets = item.Presets ?? new List<string>();
            item.LegacyCleanup = item.LegacyCleanup ?? new List<string>();
        }

        private static void Require(string value, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidDataException($"Required field '{fieldName}' is missing or empty.");
            }
        }
    }
}
