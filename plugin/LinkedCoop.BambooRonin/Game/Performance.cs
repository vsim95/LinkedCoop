using System;
using System.Reflection;
using BambooRonin.UI;
using DCDev.GameSettings;
using HarmonyLib;
using UnityEngine;
using QualityLevel = DCDev.GameSettings.QualityLevel;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Runs this copy at the frame rate cap and graphics level the app asked for, through the game's own settings.
    ///
    /// The game keeps its settings in one place that solo play and both copies share, so the turned-down
    /// values only ever live in memory: whenever the game saves its settings or shows them in its settings
    /// panel, the player's own values are put back first. Values are only turned down, never up.
    /// </summary>
    [HarmonyPatch]
    public static class Performance
    {
        /// <summary>The graphics values the mod changes, as the player set them.</summary>
        private struct Values
        {
            public int Level;
            public int FrameRate;
            public QualityLevel Textures;
            public QualityLevel Shadows;
            public AntiAliasingLevel AntiAliasing;
            public float DrawDistance;
            public float GrassDistance;
        }

        private static GraphicsSettingsGroup held; // The settings object whose values are currently turned down.
        private static Values own;                 // What the player set on it.
        private static bool isLogged;

        private static bool IsOn => Plugin.Config != null && Plugin.Config.Enabled &&
                                    (Plugin.Config.Fps > 0 || Plugin.Config.Graphics == "medium" || Plugin.Config.Graphics == "low");

        /// <summary>Covers a game that loaded its settings before the mod was in place.</summary>
        public static void Start()
        {
            if (!IsOn || held != null || !SettingsManager.InstanceExists)
            {
                return;
            }
            try
            {
                typeof(SettingsManager).GetMethod("ApplyAll", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(SettingsManager.Instance, null);
            }
            catch (Exception ex)
            {
                Plugin.Log("PROBLEM Performance.Start: " + ex);
            }
        }

        [HarmonyPatch(typeof(SettingsManager), "ApplyAll")]
        [HarmonyPrefix]
        private static void BeforeApply(SettingsManager __instance) => TurnDown(__instance);

        [HarmonyPatch(typeof(SettingsManager), "SaveSettings")]
        [HarmonyPrefix]
        private static void BeforeSave(SettingsManager __instance) => PutBack(__instance);

        [HarmonyPatch(typeof(SettingsManager), "SaveSettings")]
        [HarmonyPostfix]
        private static void AfterSave(SettingsManager __instance) => TurnDown(__instance);

        // The settings panel starts from a copy of the settings: it must show, and later save, the player's own.
        [HarmonyPatch(typeof(SettingsPanel), nameof(SettingsPanel.Open))]
        [HarmonyPrefix]
        private static void BeforePanelOpens()
        {
            if (SettingsManager.InstanceExists)
            {
                PutBack(SettingsManager.Instance);
            }
        }

        [HarmonyPatch(typeof(SettingsPanel), nameof(SettingsPanel.Open))]
        [HarmonyPostfix]
        private static void AfterPanelOpens()
        {
            if (SettingsManager.InstanceExists)
            {
                TurnDown(SettingsManager.Instance);
            }
        }

        private static void TurnDown(SettingsManager manager)
        {
            if (!IsOn)
            {
                return;
            }
            GraphicsSettingsGroup graphics = manager.Data?.GetGroup<GraphicsSettingsGroup>();
            if (graphics == null)
            {
                return;
            }
            if (graphics != held)
            {
                // New settings: loaded at start, applied from the panel, or reset to defaults.
                held = graphics;
                own = Read(graphics);
            }
            Values lighter = Lower(own);
            Write(graphics, lighter);
            if (!isLogged)
            {
                isLogged = true;
                Plugin.Log($"Lighter copy: quality level {own.Level} -> {lighter.Level} of [{string.Join(", ", QualitySettings.names)}], " +
                           $"frame rate limit {own.FrameRate} -> {lighter.FrameRate}, textures {own.Textures} -> {lighter.Textures}, " +
                           $"shadows {own.Shadows} -> {lighter.Shadows}, anti-aliasing {own.AntiAliasing} -> {lighter.AntiAliasing}.");
            }
        }

        private static void PutBack(SettingsManager manager)
        {
            GraphicsSettingsGroup graphics = manager.Data?.GetGroup<GraphicsSettingsGroup>();
            if (graphics != null && graphics == held)
            {
                Write(graphics, own);
            }
        }

        private static Values Lower(Values values)
        {
            int cap = Plugin.Config.Fps;
            if (cap > 0 && (values.FrameRate <= 0 || values.FrameRate > cap))
            {
                values.FrameRate = cap; // 0 is the game's "unlimited".
            }

            string graphics = Plugin.Config.Graphics;
            if (graphics != "medium" && graphics != "low")
            {
                return values;
            }
            bool isLow = graphics == "low";
            QualityLevel detail = isLow ? QualityLevel.Low : QualityLevel.Medium;
            AntiAliasingLevel antiAliasing = isLow ? AntiAliasingLevel.Disabled : AntiAliasingLevel.X2;

            values.Level = Math.Min(values.Level, FindLevel(isLow ? "Low" : "Medium", isLow ? 0 : 1));
            values.Textures = (QualityLevel)Math.Min((int)values.Textures, (int)detail);
            values.Shadows = (QualityLevel)Math.Min((int)values.Shadows, (int)detail);
            values.AntiAliasing = (AntiAliasingLevel)Math.Min((int)values.AntiAliasing, (int)antiAliasing);
            // The player's own draw and grass distances would overrule the quality level; -1 lets the level decide.
            values.DrawDistance = GraphicsSettingsGroup.QualityLevelsOwn;
            values.GrassDistance = GraphicsSettingsGroup.QualityLevelsOwn;
            return values;
        }

        /// <summary>The game's quality levels run from lightest to best; a game update may rename them.</summary>
        private static int FindLevel(string name, int fallback)
        {
            string[] names = QualitySettings.names;
            int found = Array.FindIndex(names, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            return found >= 0 ? found : Math.Min(fallback, names.Length - 1);
        }

        private static Values Read(GraphicsSettingsGroup graphics) => new Values
        {
            Level = graphics.QualityLevelIndex,
            FrameRate = graphics.FrameRateLimit,
            Textures = graphics.TextureQuality,
            Shadows = graphics.ShadowDistance,
            AntiAliasing = graphics.AntiAliasing,
            DrawDistance = graphics.DrawDistance,
            GrassDistance = graphics.GrassDistance
        };

        private static void Write(GraphicsSettingsGroup graphics, Values values)
        {
            graphics.QualityLevelIndex = values.Level;
            graphics.FrameRateLimit = values.FrameRate;
            graphics.TextureQuality = values.Textures;
            graphics.ShadowDistance = values.Shadows;
            graphics.AntiAliasing = values.AntiAliasing;
            graphics.DrawDistance = values.DrawDistance;
            graphics.GrassDistance = values.GrassDistance;
        }
    }
}
