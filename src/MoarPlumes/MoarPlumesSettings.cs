using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace MoarPlumes
{
    internal sealed class MoarPlumesSettings
    {
        private const string NodeName = "MOAR_PLUMES_SETTINGS";

        public bool Enabled = true;
        public bool UseBurstBatch = true;
        public bool TrueSleep = true;
        public bool QueueCache = true;
        public bool DistanceLod = true;
        public float LodMidDistance = 250f;
        public float LodFarDistance = 800f;
        public float LodCullDistance = 2500f;
        public bool ShowWindow = false;
        public float WindowX = 48f;
        public float WindowY = 120f;

        private string _configPath;

        public static MoarPlumesSettings Load()
        {
            var settings = new MoarPlumesSettings();
            settings._configPath = ResolveConfigPath();

            try
            {
                if (File.Exists(settings._configPath))
                {
                    ConfigNode root = ConfigNode.Load(settings._configPath);
                    ConfigNode node = root != null && root.HasNode(NodeName) ? root.GetNode(NodeName) : root;
                    if (node != null)
                    {
                        node.TryGetValue("Enabled", ref settings.Enabled);
                        node.TryGetValue("UseBurstBatch", ref settings.UseBurstBatch);
                        node.TryGetValue("TrueSleep", ref settings.TrueSleep);
                        node.TryGetValue("QueueCache", ref settings.QueueCache);
                        node.TryGetValue("DistanceLod", ref settings.DistanceLod);
                        node.TryGetValue("LodMidDistance", ref settings.LodMidDistance);
                        node.TryGetValue("LodFarDistance", ref settings.LodFarDistance);
                        node.TryGetValue("LodCullDistance", ref settings.LodCullDistance);
                        node.TryGetValue("ShowWindow", ref settings.ShowWindow);
                        node.TryGetValue("WindowX", ref settings.WindowX);
                        node.TryGetValue("WindowY", ref settings.WindowY);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MoarPlumes] Failed to load settings, using defaults: " + ex.Message);
            }

            settings.Clamp();
            return settings;
        }

        public void Save()
        {
            Clamp();
            if (string.IsNullOrEmpty(_configPath))
                _configPath = ResolveConfigPath();

            try
            {
                string dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var node = new ConfigNode(NodeName);
                node.AddValue("Enabled", Enabled);
                node.AddValue("UseBurstBatch", UseBurstBatch);
                node.AddValue("TrueSleep", TrueSleep);
                node.AddValue("QueueCache", QueueCache);
                node.AddValue("DistanceLod", DistanceLod);
                node.AddValue("LodMidDistance", LodMidDistance);
                node.AddValue("LodFarDistance", LodFarDistance);
                node.AddValue("LodCullDistance", LodCullDistance);
                node.AddValue("ShowWindow", ShowWindow);
                node.AddValue("WindowX", WindowX);
                node.AddValue("WindowY", WindowY);

                var root = new ConfigNode();
                root.AddNode(node);
                root.Save(_configPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MoarPlumes] Failed to save settings: " + ex.Message);
            }
        }

        private void Clamp()
        {
            LodMidDistance = Mathf.Clamp(LodMidDistance, 50f, 1500f);
            LodFarDistance = Mathf.Clamp(LodFarDistance, LodMidDistance + 100f, 4000f);
            LodCullDistance = Mathf.Clamp(LodCullDistance, LodFarDistance + 200f, 10000f);
            WindowX = Mathf.Clamp(WindowX, 0f, Mathf.Max(0f, Screen.width - 120f));
            WindowY = Mathf.Clamp(WindowY, 0f, Mathf.Max(0f, Screen.height - 120f));
        }

        private static string ResolveConfigPath()
        {
            string asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(asmDir))
                return Path.Combine(KSPUtil.ApplicationRootPath, "GameData", "MoarPlumes", "PluginData", "MoarPlumes.cfg");

            // Standalone layout: GameData/MoarPlumes/Plugins/MoarPlumes.dll -> ../PluginData/MoarPlumes.cfg
            // Staged agent-plugins layout: GameData/zzzzzz-agent-folder/plugins/MoarPlumes.dll -> PluginData/MoarPlumes.cfg
            DirectoryInfo dirInfo = new DirectoryInfo(asmDir);
            if (string.Equals(dirInfo.Name, "Plugins", StringComparison.OrdinalIgnoreCase)
                && dirInfo.Parent != null
                && string.Equals(dirInfo.Parent.Name, "MoarPlumes", StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(dirInfo.Parent.FullName, "PluginData", "MoarPlumes.cfg");
            }

            return Path.Combine(asmDir, "PluginData", "MoarPlumes.cfg");
        }
    }
}
