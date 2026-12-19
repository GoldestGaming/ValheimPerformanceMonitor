using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Tools;
using ValheimPerformanceMonitor.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;

namespace ValheimPerformanceMonitor
{
    [BepInPlugin("GoodEnoughForNow.ValheimPerformanceMonitor", "Valheim Performance Monitor", ToolVersion)]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        public const string ToolVersion = VersionInfo.Tool;
        internal static bool MenuInputBlocked { get; private set; }
        private ConfigEntry<KeyboardShortcut> toggle, overlayKey, menuKey, detailKey;
        private ConfigEntry<bool> replaceF2;
        // Which overlay level shows: OverlayDetail.Compact, Performance or Network.
        private int overlayLevel;
        private Stopwatch overlayTimer;
        private ConfigEntry<int> keepRuns;
        private bool confirmCleanup;
        private YesNoPopup cleanupPopup;
        private static readonly System.Reflection.FieldInfo PopupInstance = typeof(UnifiedPopup).GetField("instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo PopupStack = typeof(UnifiedPopup).GetField("popupStack", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        internal static string OutputRoot { get { return Path.Combine(Paths.BepInExRootPath, "Diagnostics", "ValheimPerformanceMonitor"); } }
        private ConfigEntry<string> scenario, profile, addedScenarios, addedProfiles;
        private ConfigEntry<float> seconds, warmup;
        private ConfigEntry<bool> showBenchmarkStatus, lockTime, lockWeather, lockWind;
        private ConfigEntry<float> lockedHour;
        private ConfigEntry<string> lockedWeather;
        private ConfigEntry<float> lockedWindIntensity;
        private readonly EnvironmentLock environmentLock = new EnvironmentLock();
        // A dedicated server runs headless: only the server stats tool, no menus, overlay or benchmarks.
        private bool serverOnly;
        private ConfigEntry<string> collectionPreset;
        private ConfigEntry<float> sampleRate, hitchThreshold;
        private readonly Dictionary<Collectors, ConfigEntry<bool>> collectorToggles = new Dictionary<Collectors, ConfigEntry<bool>>();
        private CollectionSession collection;
        // Per-tool switches used by the Custom preset, one per registered tool.
        private readonly Dictionary<string, ConfigEntry<bool>> toolSwitches = new Dictionary<string, ConfigEntry<bool>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<VpmTool> tickFailed = new HashSet<VpmTool>();
        private VpmRunInfo currentRun;
        // Diagnose probes left in place after a run, removed a few at a time.
        private DiagnoseProfiler unpatching;
        private double unpatchStarted;
        private ConfigEntry<Color> overlayBorderColor;
        private bool runStatusEnabled;
        private double nextStatusPreparation;
        private readonly BenchmarkStatus benchmarkStatus = new BenchmarkStatus();
        private readonly AdaptiveOverlay adaptiveOverlay = new AdaptiveOverlay();
        private string hotkeyText;
        private readonly FrameCapture capture = new FrameCapture(262144);
        private readonly double[] rolling = new double[240];
        private int rollingIndex, rollingCount;
        private double rollingSum, duration, deadline, nextText, boundary;
        private bool preparing, overlay = true;
        private string text = "Valheim Performance Monitor", lastSummary = "", quality = "";
        private object environment;
        private string runName, runConfiguration;
        private float requestedSeconds;
        private DateTime started;
        private SessionExport pendingExport;
        private bool mainMenuOpen, closeMenuBeforeRecording;
        private bool pendingMenuInputRelease;
        private int menuClosedFrame;
        private double menuClosedAt;
        private object lockRecord;
        private int recordedFrameCap = int.MinValue;
        private string menuScenario, menuProfile;
        private string menuFeedback = "";
        private const string WarmupCancelledText = "Warm-up cancelled.";
        private double lastWarmupTick;
        private bool warmupHeld;
        private double sceneStopAt = double.NegativeInfinity;
        private string sceneStopNotice = "";
        private string[] menuScenarioChoices, menuProfileChoices;
        private bool cursorStateSaved, priorCursorVisible, pausedGameForMenu;
        private CursorLockMode priorCursorLock;
        private EventSystem savedEventSystem;
        private bool priorNavigationEvents;
        private GameObject priorSelectedObject, inputBlocker;
        private GameObject temporaryEventSystemObject;
        private UnityEngine.EventSystems.BaseInputModule addedInputModule;
        private bool priorInputModuleEnabled;
        private bool inputModuleEnabledStateSaved;
        private bool priorCameraCapture;
        private bool cameraCaptureStateSaved;
        private NativeMenuView nativeMenu;
        // Closing hides the menu instead of destroying it; the next open in the same scene shows it again
        // instead of rebuilding every page (135-440 ms in a large modpack). A scene change discards it.
        private NativeMenuView keptMenu;
        private GameObject keptBlocker;
        private string keptScene;
        private BenchmarkResult latestSavedResult;
        private string latestSavedResultDirectory;
        internal const int ChoiceNameLimit = 32;
        internal static double Clock { get { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; } }

        private void Awake()
        {
            MoveOldConfig();
            if (Application.isBatchMode)
            {
                serverOnly = true;
                VpmApi.ErrorSink = message => Logger.LogWarning(message);
                ToolServices.Host = this;
                BuiltInTools.RegisterServer();
                Logger.LogInfo("Valheim Performance Monitor " + ToolVersion + ": dedicated server mode, answering server stats requests from players running VPM.");
                return;
            }
            new Harmony("GoodEnoughForNow.ValheimPerformanceMonitor.input-blocker").PatchAll(typeof(Plugin).Assembly);
            toggle = Config.Bind("Controls", "StartStop", new KeyboardShortcut(KeyCode.F8), "Start a benchmark; press again to stop or cancel warm-up.");
            overlayKey = Config.Bind("Controls", "Overlay", new KeyboardShortcut(KeyCode.F9), "Show or hide the overlay.");
            menuKey = Config.Bind("Controls", "MainMenu", new KeyboardShortcut(KeyCode.F10), "Open or close the menu.");
            detailKey = Config.Bind("Controls", "OverlayDetail", new KeyboardShortcut(KeyCode.F2), "Step the overlay through its levels: compact, performance (where frame time goes), network (what Valheim's F2 panel shows), hidden.");
            keepRuns = Config.Bind("Storage", "KeepNewestRuns", 20, new ConfigDescription("Keep this many completed unprotected runs across all dates/scenarios. 0 keeps everything. Cleanup runs only after successful export. Add KEEP.txt to a run folder to preserve it.", new AcceptableValueRange<int>(0, 1000)));
            scenario = Config.Bind("Benchmark", "Name", "", "Scenario label; blank shows as Default.");
            profile = Config.Bind("Benchmark", "Profile", "",
                "Profile label for the expected mod environment; blank shows as Default. This does not verify loaded mods.");
            // 0.x kept the profile under "Configuration" with a shipped value of Baseline, which 1.0.0
            // copied into Profile's default; a migrated Baseline goes back to Default.
            string legacyProfile = TakeLegacySetting("Benchmark", "Configuration");
            if (legacyProfile != null)
            {
                legacyProfile = legacyProfile.Trim();
                if (profile.Value.Trim() == "Baseline") profile.Value = "";
                if (profile.Value.Trim().Length == 0 && legacyProfile.Length > 0 && legacyProfile != "Baseline") profile.Value = legacyProfile;
            }
            addedScenarios = Config.Bind("Benchmark", "Scenarios", "", "Scenario names offered on the Benchmark tab, separated by commas. Default is always offered.");
            addedProfiles = Config.Bind("Benchmark", "Profiles", "", "Profile names offered on the Benchmark tab, separated by commas. Default is always offered.");
            seconds = Config.Bind("Benchmark", "Seconds", 60f, new ConfigDescription("Automatic stop duration.", new AcceptableValueRange<float>(1, 1800)));
            warmup = Config.Bind("Benchmark", "WarmupSeconds", 5f, new ConfigDescription("Warm-up after metadata capture.", new AcceptableValueRange<float>(1, 60)));
            string legacyLock = TakeLegacySetting("Benchmark", "LockTimeAndWeather");
            bool lockDefault = legacyLock == null || !string.Equals(legacyLock.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            // Each lock is bound just before its value so the settings list pairs them.
            lockTime = Config.Bind("Benchmark", "LockTime", true, "Hold this client's time of day at LockedHour from the start of warm-up until the run ends, then restore it. Affects only your own view.");
            lockedHour = Config.Bind("Benchmark", "LockedHour", 12f, new ConfigDescription("Time of day used while the time is locked (12:00 = noon).", new AcceptableValueRange<float>(0, 24)));
            lockWeather = Config.Bind("Benchmark", "LockWeather", true, "Hold this client's weather at LockedWeather from the start of warm-up until the run ends, then restore it. Affects only your own view.");
            lockedWeather = Config.Bind("Benchmark", "LockedWeather", "Clear", "Valheim environment name used while the weather is locked, such as Clear, Misty, Rain or Snow.");
            lockWind = Config.Bind("Benchmark", "LockWind", true, "Hold this client's wind at LockedWindIntensity from the start of warm-up until the run ends, then restore it. Wind moves trees and particles, so it changes frame cost.");
            lockedWindIntensity = Config.Bind("Benchmark", "LockedWindIntensity", 0.5f, new ConfigDescription("Wind strength used while the wind is locked (0.05 to 1).", new AcceptableValueRange<float>(0.05f, 1f)));
            if (!lockDefault) { lockTime.Value = false; lockWeather.Value = false; lockWind.Value = false; }
            collectionPreset = Config.Bind("Collection", "Preset", "Quick", new ConfigDescription(
                "What a benchmark records. Quick: frame times, CPU and memory, hitches, log errors. Standard adds the frame breakdown, hitch causes, memory trend, render counters, network and world counts. " +
                "Full adds the mod patch list and a position timeline. Diagnose times every mod's code (large FPS drop; read the ranking, not the FPS). Custom uses the switches below.",
                new AcceptableValueList<string>(CollectionPresets.Names.Concat(new[] { CollectionPresets.Custom }).ToArray())));
            sampleRate = Config.Bind("Collection", "SampleRateHz", 1f, new ConfigDescription("Custom only: samples per second for CPU, memory, render, network, world and position data.", new AcceptableValueRange<float>(0.5f, 10f)));
            hitchThreshold = Config.Bind("Collection", "HitchThresholdMs", 33.33f, new ConfigDescription("Frame time in milliseconds above which a frame can count as a hitch (33.33 = 30 FPS); it must also take 2.5 times the recent median frame. The menu shows it as a framerate.", new AcceptableValueRange<float>(8f, 250f)));
            Collectors quick; float quickRate;
            CollectionPresets.TryGet("Quick", out quick, out quickRate);
            foreach (Collectors collector in CollectionPresets.All)
                collectorToggles[collector] = Config.Bind("Collection", CollectionPresets.Key(collector), (quick & collector) != 0,
                    "Custom only: record " + CollectionPresets.Label(collector) + ".");
            showBenchmarkStatus = Config.Bind("Overlay", "ShowBenchmarkStatus", true, "Show an independent benchmark countdown and brief completion message. Applied at the next benchmark; disable for UI-free recording.");
            replaceF2 = Config.Bind("Overlay", "ReplaceF2", true, "Keep Valheim's F2 panel closed: F2 (and the controller combination for it) steps through the VPM overlay levels instead. Turn off to get the vanilla panel back, including its Kick buttons; then give Controls > OverlayDetail another key.");
            F2Replacement.Set(replaceF2.Value);
            replaceF2.SettingChanged += OnReplaceF2Changed;
            overlayBorderColor = Config.Bind("Overlay", "BorderColor", new Color(1f, 0.65f, 0.15f, 1f), "Overlay top-edge accent color (default amber); the main rounded border stays dark.");
            VpmApi.ErrorSink = message => Logger.LogWarning(message);
            VpmApi.MarkSink = label => { if (collection != null && collection.Tools != null) collection.Tools.Mark(label); };
            VpmApi.ToolRegistered += BindToolSwitch;
            ToolServices.Host = this;
            BuiltInTools.RegisterAll(this);
            foreach (VpmTool tool in VpmApi.Tools) BindToolSwitch(tool);
            RefreshHotkeyText();
            toggle.SettingChanged += OnHotkeyChanged;
            overlayKey.SettingChanged += OnHotkeyChanged;
            menuKey.SettingChanged += OnHotkeyChanged;
            detailKey.SettingChanged += OnHotkeyChanged;
            RefreshOverlay(Clock, 0);
            guiDriver = gameObject.AddComponent<GuiDriver>();
            guiDriver.Owner = this;
            SceneManager.activeSceneChanged += OnSceneChanged;
            SceneManager.sceneLoaded += OnSceneLoaded;
            Logger.LogInfo("Valheim Performance Monitor " + ToolVersion + ": " + toggle.Value + " Start/Stop Benchmark, " + overlayKey.Value + " Overlay, " + detailKey.Value + " Overlay detail, " + menuKey.Value + " Menu.");
        }

        private void Update()
        {
            if (serverOnly) { TickTools(); return; }
            environmentLock.Tick(Time.unscaledDeltaTime);
            // Keep the game input gate active through the frame that closes VPM,
            // so the key used to dismiss it cannot reach the underlying game.
            if (pendingMenuInputRelease && !mainMenuOpen && MenuInputReleaseReady())
            {
                pendingMenuInputRelease = false;
                MenuInputBlocked = false;
                SetGameInputBlocked(false);
            }
            double now = Clock;
            double ms = (double)Time.unscaledDeltaTime * 1000;
            bool endedThisFrame = false;
            if (confirmCleanup && !UnifiedPopup.IsVisible()) confirmCleanup = false;
            if (menuKey.Value.IsDown() && !UnifiedPopup.IsVisible() && (mainMenuOpen || !IsValheimMenuVisible()) && !(mainMenuOpen && nativeMenu != null && nativeMenu.OwnsKeyboard))
            {
                if (mainMenuOpen) CloseMainMenu();
                else
                {
                    if (capture.IsRecording) quality += "main_menu_opened_during_capture;";
                    OpenMainMenu();
                }
            }
            if (mainMenuOpen && nativeMenu != null) nativeMenu.HandleKeyInput();
            if (capture.IsRecording)
            {
                if (capture.Add(ms))
                {
                    duration += ms / 1000;
                    if (recordedFrameCap == int.MinValue && duration >= 0.5) recordedFrameCap = Application.targetFrameRate;
                    if (collection != null) collection.OnFrame(capture.Count - 1, ms);
                }
                if (capture.CapacityExceeded || duration >= requestedSeconds)
                {
                    Finish(capture.CapacityExceeded ? "capacity_exceeded" : "timed", now);
                    endedThisFrame = true;
                    SyncMenuPause();
                }
            }
            // Starting occurs after sampling: the preceding interval is excluded.
            if (!mainMenuOpen && toggle.Value.IsDown() && !endedThisFrame && !confirmCleanup)
            {
                if (capture.IsRecording) Finish("manual", now);
                else if (preparing) CancelWarmup();
                else if (pendingExport != null) RetryExport();
                else Prepare();
            }
            if (preparing)
            {
                // Valheim's own pause menu, logout dialog or a native popup holds
                // the warm-up countdown; the VPM menu deliberately does not.
                bool held = !mainMenuOpen && IsWarmupHeld();
                if (held) deadline += now - lastWarmupTick;
                if (held != warmupHeld) { warmupHeld = held; nextText = 0; }
                lastWarmupTick = now;
                if (collection != null)
                {
                    collection.WarmupTick();
                    DiagnoseProfiler diagnose = collection.Diagnose;
                    // Probes go in during warm-up, a slice per frame; recording waits for them
                    // plus half a second for the patched code to settle.
                    if (diagnose != null && !diagnose.Prepared)
                    {
                        try { diagnose.PrepareStep(0.025); }
                        catch (Exception ex) { diagnose.Abort(ex); Logger.LogError("VPM Diagnose preparation failed: " + ex); }
                        deadline = Math.Max(deadline, now + 0.5);
                        nextText = 0;
                    }
                }
            }
            if (preparing && now >= deadline)
            {
                preparing = false;
                if (closeMenuBeforeRecording && mainMenuOpen) CloseMainMenu();
                closeMenuBeforeRecording = false;
                BeginStatus();
                capture.Start();
                duration = 0;
                started = DateTime.UtcNow;
                boundary = now;
                if (collection != null)
                {
                    try { collection.Begin(); }
                    catch (Exception ex) { CollectionFailed(ex); }
                }
                VpmApi.IsRecording = true;
                currentRun = new VpmRunInfo { Preset = collection != null ? collection.PresetName : "Frames only", Profile = string.IsNullOrWhiteSpace(runConfiguration) ? "Default" : runConfiguration, Scenario = runName, RequestedSeconds = requestedSeconds };
                VpmApi.OnRunStarted(currentRun);
            }
            if (capture.IsRecording)
            {
                if (runStatusEnabled) TickStatus();
            }
            else
            {
                benchmarkStatus.TickIdle(now);
                if (preparing && runStatusEnabled && now >= nextStatusPreparation)
                {
                    nextStatusPreparation = now + 1;
                    PrepareStatusUI();
                }
            }
            TickTools();
            if (!mainMenuOpen && overlayKey.Value.IsDown())
            {
                overlay = !overlay;
                nextText = 0;
                overlayTimer = overlay ? Stopwatch.StartNew() : null;
                if (capture.IsRecording) quality += "overlay_toggled;";
            }
            if (!mainMenuOpen && (detailKey.Value.IsDown() || (replaceF2.Value && OverlayDetail.VanillaKeyDown())))
            {
                // Hidden -> compact -> performance -> network -> hidden; the overlay key keeps the level.
                if (!overlay) { overlay = true; overlayLevel = OverlayDetail.Compact; overlayTimer = Stopwatch.StartNew(); }
                else if (++overlayLevel >= OverlayDetail.Levels) { overlay = false; overlayLevel = OverlayDetail.Compact; }
                nextText = 0;
                if (capture.IsRecording) quality += "overlay_toggled;";
            }
            if (unpatching != null && !capture.IsRecording && !preparing && unpatching.UnpatchStep(0.02))
            {
                Logger.LogInfo("Diagnose probes removed in " + (Clock - unpatchStarted).ToString("F1", CultureInfo.InvariantCulture) + " s.");
                unpatching.Dispose();
                unpatching = null;
            }
            if (mainMenuOpen && nativeMenu != null) nativeMenu.RefreshIfNeeded();
            bool drawOverlay = overlay && !capture.IsRecording;
            if (!drawOverlay && rollingCount != 0)
            {
                rollingIndex = rollingCount = 0;
                rollingSum = 0;
            }
            if (drawOverlay && ms > 0 && !double.IsNaN(ms) && !double.IsInfinity(ms))
            {
                if (rollingCount == rolling.Length) rollingSum -= rolling[rollingIndex];
                rolling[rollingIndex] = ms;
                rollingSum += ms;
                rollingIndex = (rollingIndex + 1) % rolling.Length;
                rollingCount = Math.Min(rollingCount + 1, rolling.Length);
            }
            OverlayDetail.Track(drawOverlay && overlayLevel == OverlayDetail.Performance, ms);
            if (drawOverlay && now >= nextText)
            {
                RefreshOverlay(now, ms);
            }
        }

        private void RefreshOverlay(double now, double ms)
        {
            nextText = now + 0.25;
            text = string.Format(CultureInfo.InvariantCulture,
                    "Valheim Performance Monitor " + ToolVersion + "\n" + hotkeyText + "\nLast frame: {0:F1} ms | {1:F0} FPS\nLast {2} frames: {3:F1} FPS\n{4}{6}{5}",
                    ms, ms > 0 ? 1000 / ms : 0, rollingCount, rollingSum > 0 ? 1000 * rollingCount / rollingSum : 0,
                    preparing ? WarmupText() : unpatching != null ? "Removing Diagnose probes: " + unpatching.ProbesLeft.ToString(CultureInfo.InvariantCulture) + " left (FPS stays low until done)" : ToolActivity() ?? "Ready",
                    string.IsNullOrEmpty(lastSummary) ? "" : "\n\n" + lastSummary.TrimEnd(),
                    overlayLevel == OverlayDetail.Performance ? "\n\n" + OverlayDetail.PerformanceText() : overlayLevel == OverlayDetail.Network ? "\n\n" + OverlayDetail.NetworkText() : "");
                adaptiveOverlay.SetText(text);
        }

        // 1.0.0 used the plugin ID "jewelheim.diagnostics"; its settings file moves to the new ID's name once.
        private void MoveOldConfig()
        {
            try
            {
                string old = Path.Combine(Paths.ConfigPath, "jewelheim.diagnostics.cfg");
                if (!File.Exists(old) || File.Exists(Config.ConfigFilePath)) return;
                File.Move(old, Config.ConfigFilePath);
                Config.Reload();
                Logger.LogInfo("Moved settings from jewelheim.diagnostics.cfg to " + Path.GetFileName(Config.ConfigFilePath) + ".");
            }
            catch (Exception e)
            {
                Logger.LogWarning("Could not move the old settings file: " + e.Message);
            }
        }

        // Reads and drops a key this version no longer binds; null when the file never had it.
        private string TakeLegacySetting(string section, string key)
        {
            var orphans = typeof(ConfigFile).GetProperty("OrphanedEntries", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(Config, null) as Dictionary<ConfigDefinition, string>;
            var definition = new ConfigDefinition(section, key);
            string value;
            if (orphans == null || !orphans.TryGetValue(definition, out value)) return null;
            orphans.Remove(definition);
            Config.Save();
            return value;
        }

        // The first tool reporting activity, as "Scripted routes: Recording route: 12 s".
        private static string ToolActivity()
        {
            foreach (VpmTool tool in VpmApi.Tools)
            {
                string activity;
                try { activity = tool.Activity; } catch { continue; }
                if (!string.IsNullOrEmpty(activity)) return tool.Label + ": " + activity;
            }
            return null;
        }

        private string WarmupText()
        {
            DiagnoseProfiler diagnose = collection == null ? null : collection.Diagnose;
            if (diagnose != null && !diagnose.Prepared)
                return "Preparing Diagnose: " + diagnose.PatchedCount.ToString(CultureInfo.InvariantCulture) + " / " + diagnose.TargetCount.ToString(CultureInfo.InvariantCulture) + " methods";
            return (warmupHeld ? "Warm-up paused: " : "Warming up: ") + Math.Max(0, Math.Ceiling(deadline - Clock)).ToString(CultureInfo.InvariantCulture) + " s";
        }

        // Used by tools that run benchmarks themselves (scripted routes).
        internal string ScenarioOverride;
        internal float SecondsOverride;
        internal bool MenuOpen { get { return mainMenuOpen; } }
        internal bool DiagnoseProbesActive { get { return unpatching != null; } }
        internal void CloseMenuFromTool() { CloseMainMenu(); }
        // A tool that the menu interrupted shows its page, with the partial result, in the menu just opened.
        internal void ShowToolInMenu(VpmTool tool) { if (mainMenuOpen && nativeMenu != null) nativeMenu.ShowTool(tool); }
        internal bool BenchmarkBusy { get { return preparing || capture.IsRecording || pendingExport != null; } }
        internal float BenchmarkSeconds { get { return seconds.Value; } }
        internal string LatestRunFolder { get { return latestSavedResultDirectory; } }
        internal BepInEx.Logging.ManualLogSource Log { get { return Logger; } }
        internal bool StartBenchmarkFromTool()
        {
            if (BenchmarkBusy) return false;
            Prepare();
            return true;
        }

        // Stops a recording (saved like an F8 stop) or cancels warm-up.
        internal void StopBenchmarkFromTool()
        {
            if (capture.IsRecording) Finish("manual", Clock);
            else if (preparing) CancelWarmup();
        }

        private void CancelWarmup()
        {
            preparing = false;
            environmentLock.Release();
            EndCollection(false);
            benchmarkStatus.Hide();
            lastSummary = WarmupCancelledText;
            nextText = 0;
        }

        private void BindToolSwitch(VpmTool tool)
        {
            if (tool == null || !tool.HasCollector || toolSwitches.ContainsKey(tool.Id)) return;
            toolSwitches[tool.Id] = Config.Bind("Tools", tool.Id, (tool.DefaultIn & VpmPresets.Standard) != 0,
                "Custom only: run " + tool.Label + " during benchmarks. " + tool.Description);
        }

        internal static VpmPresets PresetFlag(string name)
        {
            switch (name)
            {
                case "Quick": return VpmPresets.Quick;
                case "Standard": return VpmPresets.Standard;
                case "Full": return VpmPresets.Full;
                case "Diagnose": return VpmPresets.Diagnose;
                default: return VpmPresets.None;
            }
        }

        // A named preset runs the tools made for it; Custom runs the switched-on tools.
        internal bool ToolSelected(VpmTool tool, string presetName)
        {
            if (presetName == CollectionPresets.Custom)
            {
                ConfigEntry<bool> entry;
                return toolSwitches.TryGetValue(tool.Id, out entry) && entry.Value;
            }
            return (tool.DefaultIn & PresetFlag(presetName)) != 0;
        }

        private List<VpmTool> SelectedTools(string presetName)
        {
            return VpmApi.Tools.Where(t => ToolSelected(t, presetName)).ToList();
        }

        internal void SetToolSwitch(string id, bool on)
        {
            ConfigEntry<bool> entry;
            if (toolSwitches.TryGetValue(id, out entry)) entry.Value = on;
        }

        private void TickTools()
        {
            IList<VpmTool> tools = VpmApi.Tools;
            for (int i = 0; i < tools.Count; i++)
            {
                VpmTool tool = tools[i];
                if (!tool.WantsTick || tickFailed.Contains(tool)) continue;
                try { tool.Tick(); }
                catch (Exception ex) { tickFailed.Add(tool); Logger.LogWarning("VPM tool " + tool.Id + " failed in Tick and stopped ticking: " + ex); }
            }
        }

        // Route series refuse Diagnose: probes slow the game, so their runs would not compare with normal ones.
        internal bool DiagnoseSelected
        {
            get { string name; Collectors collectors; float rate; ResolveCollection(out name, out collectors, out rate); return (collectors & Collectors.Diagnose) != 0; }
        }

        // The preset, or the Custom switches.
        private void ResolveCollection(out string name, out Collectors collectors, out float rate)
        {
            name = collectionPreset.Value;
            if (name == CollectionPresets.Custom)
            {
                collectors = 0;
                foreach (KeyValuePair<Collectors, ConfigEntry<bool>> toggle in collectorToggles)
                    if (toggle.Value.Value) collectors |= toggle.Key;
                rate = sampleRate.Value;
            }
            else if (!CollectionPresets.TryGet(name, out collectors, out rate)) name = "Quick";
        }

        private void StartCollection()
        {
            EndCollection(true);
            // Probes from the previous run are removed now; warm-up is not recorded.
            if (unpatching != null) { unpatching.Dispose(); unpatching = null; }
            try
            {
                string name; Collectors collectors; float rate;
                ResolveCollection(out name, out collectors, out rate);
                var tools = new ToolHost(SelectedTools(name), message => Logger.LogWarning(message));
                collection = new CollectionSession(name, collectors, rate, hitchThreshold.Value, requestedSeconds, tools);
                if (collection.Has(Collectors.Diagnose)) collection.Diagnose = new DiagnoseProfiler(requestedSeconds, IsModAssembly);
            }
            catch (Exception ex) { CollectionFailed(ex); }
        }

        // Ends the collectors without exporting. Diagnose probes are removed at once or in slices.
        private void EndCollection(bool immediate)
        {
            if (collection == null) return;
            DiagnoseProfiler diagnose = collection.Diagnose;
            try { collection.Dispose(); } catch (Exception ex) { Logger.LogWarning("Collection cleanup failed: " + ex.Message); }
            collection = null;
            if (diagnose == null) return;
            if (immediate) diagnose.Dispose();
            else
            {
                if (unpatching != null) unpatching.Dispose();
                unpatching = diagnose;
                unpatchStarted = Clock;
            }
        }

        private void RemoveProbesNow()
        {
            ImpactGate.Restore();
            EndCollection(true);
            if (unpatching != null) { unpatching.Dispose(); unpatching = null; }
        }

        private void CollectionFailed(Exception ex)
        {
            quality += "collection_failed;";
            Logger.LogWarning("Collection failed; the run records frame times only: " + ex);
            EndCollection(true);
        }

        private void Prepare()
        {
            runName = string.IsNullOrEmpty(ScenarioOverride) ? scenario.Value : ScenarioOverride;
            runConfiguration = profile.Value;
            requestedSeconds = SecondsOverride > 0 ? SecondsOverride : seconds.Value;
            runStatusEnabled = showBenchmarkStatus.Value;
            try { benchmarkStatus.Prepare(runStatusEnabled, runName, requestedSeconds); }
            catch (Exception ex) { StatusFailed(ex); }
            quality = Application.isFocused ? "" : "started_unfocused;";
            // Locked at warm-up start so the weather transition settles before recording.
            lockRecord = environmentLock.Apply(lockTime.Value, lockWeather.Value, lockWind.Value, lockedHour.Value, lockedWeather.Value, lockedWindIntensity.Value, ref quality);
            recordedFrameCap = int.MinValue;
            StartCollection();
            // Metadata work precedes the entire warm-up period.
            // The time and weather blend finishes inside the warm-up.
            deadline = Clock + (lockTime.Value || lockWeather.Value || lockWind.Value ? Math.Max(warmup.Value, EnvironmentLock.TransitionSeconds + 0.5f) : warmup.Value);
            lastWarmupTick = Clock;
            warmupHeld = false;
            closeMenuBeforeRecording = mainMenuOpen;
            preparing = true;
            menuFeedback = "";
            // A cancel notice belongs to the previous attempt; results stay shown.
            if (lastSummary == WarmupCancelledText) lastSummary = "";
            // Populate the new state on the F8 action, without waiting for the 4 Hz refresh.
            RefreshOverlay(Clock, (double)Time.unscaledDeltaTime * 1000);
        }

        // Built when recording ends. The frame cap is read half a second into recording: Valheim
        // caps menus at 60 FPS, so a value read at warm-up start would show the menu's cap.
        private object BuildEnvironment()
        {
            return new {
                unityVersion = Application.unityVersion, applicationVersion = Application.version,
                valheimVersion = global::Version.GetVersionString(false),
                bepinexVersion = typeof(BaseUnityPlugin).Assembly.GetName().Version.ToString(),
                os = SystemInfo.operatingSystem, cpu = SystemInfo.processorType, gpu = SystemInfo.graphicsDeviceName,
                width = Screen.width, height = Screen.height, fullscreen = Screen.fullScreenMode.ToString(),
                qualityLevel = QualitySettings.GetQualityLevel(), vSyncCount = QualitySettings.vSyncCount,
                targetFrameRate = recordedFrameCap != int.MinValue ? recordedFrameCap : Application.targetFrameRate, overlayEnabled = false,
                benchmarkStatusEnabled = runStatusEnabled,
                timeAndWeatherLock = lockRecord,
                plugins = Chainloader.PluginInfos.Values.Select(p => new { guid = p.Metadata.GUID, name = p.Metadata.Name, version = p.Metadata.Version.ToString() }).OrderBy(p => p.guid).ToArray(),
                pluginInventoryScope = "BepInEx chainloader plugins only; excludes preloader patchers.",
                loadedModAssembliesScope = "Loaded libraries located in BepInEx plugin/patcher directories; not execution tracking. Libraries without a file location or outside these directories are omitted.",
                loadedModAssemblies = AppDomain.CurrentDomain.GetAssemblies().Where(IsModAssembly).Select(a => a.GetName())
                    .Select(a => new { name = a.Name, version = a.Version == null ? null : a.Version.ToString() })
                    .OrderBy(a => a.name).ThenBy(a => a.version).ToArray()
            };
        }

        internal static bool IsModAssembly(System.Reflection.Assembly assembly)
        {
            if (assembly.IsDynamic) return false;
            try
            {
                string location = assembly.Location;
                if (string.IsNullOrEmpty(location)) return false;
                string full = Path.GetFullPath(location);
                return IsInsideDirectory(full, Paths.PluginPath) || IsInsideDirectory(full, Paths.PatcherPluginPath);
            }
            catch (NotSupportedException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }

        private static bool IsInsideDirectory(string file, string directory)
        {
            string prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return file.StartsWith(prefix, Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        private void Finish(string reason, double now)
        {
            capture.Stop();
            VpmApi.IsRecording = false;
            environmentLock.Release();
            if (capture.Count == 0) { currentRun = null; EndCollection(false); benchmarkStatus.Hide(); lastSummary = "No complete frames captured."; return; }
            double[] samples = capture.CopySamples();
            var stats = FrameStatistics.Calculate(samples);
            environment = BuildEnvironment();
            CollectionExport collected = null;
            if (collection != null)
            {
                try { collected = collection.Finish(samples, ref quality); }
                catch (Exception ex) { quality += "collection_export_failed;"; Logger.LogWarning("Collection export failed: " + ex); }
                EndCollection(false);
            }
            pendingExport = new SessionExport(runName, runConfiguration, started, requestedSeconds, now - boundary,
                reason, quality, capture.RejectedSamples, capture.CapacityExceeded, environment, samples, stats, collected);
            lastSummary = pendingExport.ShortSummary + "\nFull results: " + menuKey.Value + " Menu";
            Logger.LogInfo(pendingExport.Summary);
            RetryExport();
            // Start the notification lifetime after synchronous export has finished.
            try { benchmarkStatus.Complete(reason == "timed", Clock); }
            catch (Exception ex) { StatusFailed(ex); }
            nextText = 0;
        }

        private void RetryExport()
        {
            string directory;
            try
            {
                BenchmarkResult result = pendingExport.Result;
                directory = pendingExport.Write(OutputRoot);
                latestSavedResult = result;
                latestSavedResultDirectory = directory;
                Logger.LogInfo("Benchmark exported: " + directory);
                pendingExport = null;
                if (currentRun != null)
                {
                    currentRun.ResultFolder = directory;
                    if (result.Statistics != null) { currentRun.AverageFps = result.Statistics.AverageFps; currentRun.OnePercentLowFps = result.Statistics.OnePercentLowFps; }
                    VpmRunInfo finished = currentRun;
                    currentRun = null;
                    VpmApi.OnRunFinished(finished);
                }
            }
            catch (Exception ex)
            {
                string retryNote = "\nExport failed. " + toggle.Value + " retries before another run.";
                if (!lastSummary.EndsWith(retryNote, StringComparison.Ordinal)) lastSummary += retryNote;
                Logger.LogError("Benchmark retained in memory; export failed: " + ex.Message);
                return;
            }
            // Cleanup failure must never turn a successful export into a retry/duplicate.
            try { Logger.LogInfo("Storage cleanup removed " + RunStorage.Prune(OutputRoot, keepRuns.Value, directory) + " older run(s)."); }
            catch (Exception ex) { Logger.LogWarning("Benchmark saved; storage cleanup failed: " + ex.Message); }
        }

        private void OpenResultsFolder()
        {
            try
            {
                Directory.CreateDirectory(OutputRoot);
                // Launch the directory through the OS shell, without constructing a command line.
                Process.Start(new ProcessStartInfo { FileName = OutputRoot, UseShellExecute = true });
            }
            catch (Exception ex) { lastSummary = "Could not open results folder: " + ex.Message; Logger.LogWarning(lastSummary); }
        }

        private void OpenMostRecentResultFolder()
        {
            try
            {
                string folder = latestSavedResultDirectory;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    OpenResultsFolder();
                    return;
                }
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            }
            catch (Exception ex) { lastSummary = "Could not open benchmark result: " + ex.Message; Logger.LogWarning(lastSummary); }
        }

        private void OpenRunFolder(string folder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) { OpenResultsFolder(); return; }
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            }
            catch (Exception ex) { lastSummary = "Could not open benchmark result: " + ex.Message; Logger.LogWarning(lastSummary); }
        }

        private void RefreshLatestSavedResult()
        {
            try { latestSavedResult = RunStorage.ReadMostRecentResult(OutputRoot, out latestSavedResultDirectory); }
            catch (Exception ex)
            {
                latestSavedResult = null;
                latestSavedResultDirectory = null;
                Logger.LogWarning("Could not read the latest saved benchmark summary: " + ex.Message);
            }
        }

        private void OpenCleanupMenu()
        {
            OpenConfirmation("Permanently delete all completed, unprotected benchmark runs?\n\nKEEP.txt folders and incomplete/unknown files are preserved.\nChoose No to cancel.", ClearSavedRuns);
        }

        private void OpenResetSettings()
        {
            OpenConfirmation("Reset every setting to its default?\n\nScenario and profile names are kept.\nChoose No to cancel.", ResetAllSettings);
        }

        // Every setting back to its default, saved once; the scenario and profile names are the owner's data and stay.
        private void ResetAllSettings()
        {
            bool save = Config.SaveOnConfigSet;
            Config.SaveOnConfigSet = false;
            try
            {
                foreach (ConfigEntryBase entry in Config.Keys.Select(k => Config[k]).ToList())
                    if (entry != scenario && entry != profile && entry != addedScenarios && entry != addedProfiles) entry.BoxedValue = entry.DefaultValue;
            }
            finally
            {
                Config.SaveOnConfigSet = save;
                Config.Save();
            }
            lastSummary = "Settings reset to their defaults.";
            if (nativeMenu != null) nativeMenu.RefreshNow();
        }

        private Action confirmAction;

        // Valheim's yes/no popup over the menu; Yes runs the action unless a benchmark started meanwhile.
        private void OpenConfirmation(string message, Action yes)
        {
            if (!UnifiedPopup.IsAvailable() || UnifiedPopup.IsVisible()) return;
            confirmCleanup = true;
            confirmAction = yes;
            if (nativeMenu != null) nativeMenu.SetVisible(false);
            if (inputBlocker != null)
            {
                inputBlocker.GetComponent<GraphicRaycaster>().enabled = false;
                inputBlocker.GetComponent<Image>().color = new Color(0, 0, 0, 0);
            }
            cleanupPopup = new YesNoPopup("Valheim Performance Monitor", message,
                () => CloseCleanupMenu(true), () => CloseCleanupMenu(false), false, false);
            UnifiedPopup.Push(cleanupPopup);
            PutYesOnLeft(() => CloseCleanupMenu(true), () => CloseCleanupMenu(false));
        }

        // Valheim's yes/no popup puts Yes on the right; VPM's confirmations read Yes, No.
        private void PutYesOnLeft(UnityEngine.Events.UnityAction yes, UnityEngine.Events.UnityAction no)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            try
            {
                object instance = PopupInstance == null ? null : PopupInstance.GetValue(null);
                if (instance == null) return;
                Button left = typeof(UnifiedPopup).GetField("buttonLeft", flags)?.GetValue(instance) as Button;
                Button right = typeof(UnifiedPopup).GetField("buttonRight", flags)?.GetValue(instance) as Button;
                TMP_Text leftText = typeof(UnifiedPopup).GetField("buttonLeftText", flags)?.GetValue(instance) as TMP_Text;
                TMP_Text rightText = typeof(UnifiedPopup).GetField("buttonRightText", flags)?.GetValue(instance) as TMP_Text;
                if (left == null || right == null || leftText == null || rightText == null) return;
                string yesLabel = rightText.text;
                rightText.text = leftText.text;
                leftText.text = yesLabel;
                left.onClick.RemoveAllListeners();
                right.onClick.RemoveAllListeners();
                left.onClick.AddListener(yes);
                right.onClick.AddListener(no);
            }
            catch (Exception ex) { Logger.LogWarning("Could not reorder the confirmation buttons: " + ex.Message); }
        }

        private void CloseCleanupMenu(bool delete)
        {
            // A game/mod popup may have appeared on top. Never pop somebody else's dialog.
            // Private-field inspection happens only on a close action, never while benchmarking.
            object instance = PopupInstance == null ? null : PopupInstance.GetValue(null);
            var stack = instance == null || PopupStack == null ? null : PopupStack.GetValue(instance) as System.Collections.Generic.Stack<PopupBase>;
            if (stack == null || stack.Count == 0 || !ReferenceEquals(stack.Peek(), cleanupPopup)) return;
            bool allowed = confirmCleanup && isActiveAndEnabled && !capture.IsRecording && !preparing && pendingExport == null;
            confirmCleanup = false;
            cleanupPopup = null;
            UnifiedPopup.Pop();
            if (mainMenuOpen && inputBlocker != null)
            {
                inputBlocker.GetComponent<Image>().color = new Color(0, 0, 0, 0.68f);
                inputBlocker.GetComponent<GraphicRaycaster>().enabled = true;
                if (nativeMenu != null) nativeMenu.SetVisible(true);
            }
            Action action = confirmAction;
            confirmAction = null;
            if (delete && allowed && action != null) action();
        }

        private void ClearSavedRuns()
        {
            try
            {
                lastSummary = "Deleted " + RunStorage.Clear(OutputRoot) + " saved run(s). Protected/incomplete folders were kept.";
                RefreshLatestSavedResult();
                if (nativeMenu != null) nativeMenu.RefreshNow();
            }
            catch (Exception ex) { lastSummary = "Cleanup stopped: " + ex.Message; Logger.LogWarning(lastSummary); }
            overlay = true;
            nextText = 0;
        }

        private void OnApplicationFocus(bool focused) { if (!focused && capture.IsRecording) quality += "focus_lost;"; }
        private void OnApplicationPause(bool paused) { if (paused && capture.IsRecording) quality += "application_paused;"; }
        private void OnSceneChanged(Scene before, Scene after)
        {
            CloseMainMenu(false);
            DropKeptMenu();
            if (preparing)
            {
                preparing = false;
                closeMenuBeforeRecording = false;
                benchmarkStatus.Hide();
            }
            if (capture.IsRecording) StopForSceneChange("active_scene_changed;");
            RemoveProbesNow();
            environmentLock.ReleaseNow();
            benchmarkStatus.DisposeUI();
            ClearDisplayedResult();
        }
        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            CloseMainMenu(false);
            DropKeptMenu();
            if (preparing)
            {
                preparing = false;
                closeMenuBeforeRecording = false;
                benchmarkStatus.Hide();
            }
            if (capture.IsRecording) StopForSceneChange("scene_loaded;");
            RemoveProbesNow();
            environmentLock.ReleaseNow();
            benchmarkStatus.DisposeUI();
            if (mode == LoadSceneMode.Single) ClearDisplayedResult();
        }
        // Frames after a scene change belong to loading screens and menus, not the
        // scenario, so the run ends at the first scene event of the transition.
        private void StopForSceneChange(string flag)
        {
            quality += flag;
            bool hadFrames = capture.Count > 0;
            Finish("scene_changed", Clock);
            sceneStopAt = Clock;
            sceneStopNotice = !hadFrames ? "Benchmark stopped: scene changed. No frames captured."
                : pendingExport == null ? "Benchmark stopped: scene changed. Partial run saved with flags."
                : "Benchmark stopped: scene changed.";
        }
        private void ClearDisplayedResult()
        {
            // Display state only: saved runs and any pending export remain intact.
            // A scene-change stop notice survives the rest of the same transition.
            lastSummary = pendingExport != null ? "Export pending. " + toggle.Value + " retries before another run."
                : Clock - sceneStopAt < 10 ? sceneStopNotice : "";
            nextText = 0;
            if (!capture.IsRecording) RefreshOverlay(Clock, 0);
        }
        private void OnDestroy()
        {
            if (serverOnly) { BuiltInTools.Shutdown(); return; }
            CloseMainMenu();
            DropKeptMenu();
            if (guiDriver != null) Destroy(guiDriver);
            ReleaseGameInputBlockImmediately();
            SceneManager.activeSceneChanged -= OnSceneChanged;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            toggle.SettingChanged -= OnHotkeyChanged;
            overlayKey.SettingChanged -= OnHotkeyChanged;
            menuKey.SettingChanged -= OnHotkeyChanged;
            detailKey.SettingChanged -= OnHotkeyChanged;
            replaceF2.SettingChanged -= OnReplaceF2Changed;
            F2Replacement.Set(false);
            RemoveProbesNow();
            environmentLock.ReleaseNow();
            benchmarkStatus.DisposeUI();
            BuiltInTools.Shutdown();
        }
        private void OnDisable()
        {
            if (serverOnly) return;
            CloseMainMenu();
            DropKeptMenu();
            if (guiDriver != null) guiDriver.enabled = false;
            ReleaseGameInputBlockImmediately();
            confirmCleanup = false;
            preparing = false;
            if (capture.IsRecording) Finish("plugin_disabled", Clock);
            RemoveProbesNow();
            environmentLock.ReleaseNow();
            benchmarkStatus.DisposeUI();
        }
        // Unity sends IMGUI events every frame to every enabled OnGUI, even with nothing to draw, so the
        // drawing lives on its own component that is switched on only while the overlay, a tool's on-screen
        // drawing or the menu needs it. It skips the Layout pass: nothing in VPM uses GUILayout.
        private sealed class GuiDriver : MonoBehaviour
        {
            internal Plugin Owner;
            private void Awake() { useGUILayout = false; }
            private void OnGUI() { if (Owner != null) Owner.DrawGui(); }
        }
        private GuiDriver guiDriver;

        private void LateUpdate()
        {
            if (guiDriver == null) return;
            bool needed = mainMenuOpen || (!capture.IsRecording && (overlay || ToolServices.HasGui));
            if (guiDriver.enabled != needed) guiDriver.enabled = needed;
        }

        private void DrawGui()
        {
            // Key events stay with VPM while its menu is open, except while one of its text fields has
            // focus: TMP_InputField reads its characters from these same IMGUI events.
            bool typing = nativeMenu != null && nativeMenu.TypingInVpmField;
            if (mainMenuOpen && !typing && (Event.current.isKey || Event.current.type == EventType.ValidateCommand || Event.current.type == EventType.ExecuteCommand))
            {
                Event.current.Use();
            }
            if (overlay && !capture.IsRecording && !mainMenuOpen)
            {
                adaptiveOverlay.Draw(overlayBorderColor.Value);
                if (overlayTimer != null && Event.current.type == EventType.Repaint)
                {
                    Logger.LogInfo("VPM overlay first drawn " + overlayTimer.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms after the key.");
                    overlayTimer = null;
                }
            }
            if (!capture.IsRecording && !mainMenuOpen) ToolServices.DrawGui();
        }

        private void OpenMainMenu()
        {
            Stopwatch openTimer = Stopwatch.StartNew();
            pendingMenuInputRelease = false;
            mainMenuOpen = true;
            ReloadMenuChoices();
            menuFeedback = "";
            RefreshLatestSavedResult();
            priorCursorVisible = Cursor.visible;
            priorCursorLock = Cursor.lockState;
            cursorStateSaved = true;
            MenuInputBlocked = true;
            SetValheimMenuOpen(true);
            BlockUiInput();
            SetGameInputBlocked(true);
            bool reused = keptMenu != null && inputBlocker != null && inputBlocker == keptBlocker;
            nativeMenu = reused ? keptMenu : new NativeMenuView(this);
            keptMenu = null;
            keptBlocker = null;
            if (!(reused ? nativeMenu.Reopen(menuScenarioChoices, menuProfileChoices) : nativeMenu.Open(menuScenarioChoices, menuProfileChoices)))
            {
                Logger.LogError("Could not create the VPM menu from Valheim UI prefabs.");
                nativeMenu = null;
                CloseMainMenu();
                return;
            }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            SyncMenuPause();
            Logger.LogInfo((reused ? "VPM menu reopened in " : "VPM menu built in ") + openTimer.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms.");
        }

        // Valheim's Menu.Show pauses the game. While a benchmark is warming up
        // or recording, the world keeps running behind the VPM menu so time,
        // weather and streaming settle before collection; otherwise the menu
        // pauses like Valheim's own. Menu.Hide unpauses when the menu closes.
        private void SyncMenuPause()
        {
            if (!mainMenuOpen) return;
            bool benchmarkActive = preparing || capture.IsRecording;
            try
            {
                if (benchmarkActive)
                {
                    if (Game.IsPaused()) Game.Unpause();
                    pausedGameForMenu = false;
                }
                else if (Game.instance != null && !Game.IsPaused())
                {
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                    System.Reflection.MethodInfo canPause = typeof(Game).GetMethod("CanPause", flags);
                    if (canPause != null && (bool)canPause.Invoke(null, null))
                    {
                        Game.Pause();
                        pausedGameForMenu = Game.IsPaused();
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Could not update the game pause state for the VPM menu: " + ex.Message);
            }
        }

        private void CloseMainMenu(bool restoreCursor = true)
        {
            if (!mainMenuOpen && !cursorStateSaved) return;
            mainMenuOpen = false;
            pendingMenuInputRelease = true;
            menuClosedFrame = Time.frameCount;
            menuClosedAt = Clock;
            SetValheimMenuOpen(false);
            NativeMenuView closing = nativeMenu;
            nativeMenu = null;
            RestoreUiInput(restoreCursor ? closing : null);
            if (cursorStateSaved)
            {
                if (restoreCursor)
                {
                    Cursor.lockState = priorCursorLock;
                    Cursor.visible = priorCursorVisible;
                }
                cursorStateSaved = false;
            }
        }

        // The key that closed VPM (Escape or the menu key) must not reach Valheim's own menu:
        // hold the gate until it is released and a few frames have passed, at most 2 seconds.
        private bool MenuInputReleaseReady()
        {
            double since = Clock - menuClosedAt;
            if (since >= 2) return true;
            bool keysUp = !Input.GetKey(KeyCode.Escape) && !menuKey.Value.IsPressed();
            return keysUp && Time.frameCount - menuClosedFrame >= 3 && since >= 0.1;
        }

        private void ReleaseGameInputBlockImmediately()
        {
            pendingMenuInputRelease = false;
            MenuInputBlocked = false;
            SetGameInputBlocked(false);
        }

        private void SetValheimMenuOpen(bool open)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
            try
            {
                object menu = NativeMenuView.GetSingleton(typeof(Menu), flags);
                if (menu == null) return;
                System.Reflection.MethodInfo method = typeof(Menu).GetMethod(open ? "Show" : "Hide", flags);
                if (method == null) return;
                method.Invoke(menu, null);

                System.Reflection.MethodInfo canPause = typeof(Game).GetMethod("CanPause", flags);
                bool canPauseNow = Game.instance != null && canPause != null && (bool)canPause.Invoke(null, null);
                if (open && canPauseNow && !Game.IsPaused())
                {
                    Game.Pause();
                    pausedGameForMenu = Game.IsPaused();
                }
                else if (!open && pausedGameForMenu)
                {
                    Game.Unpause();
                    pausedGameForMenu = false;
                }

                // Keep Valheim's pause/input state, while replacing its stock
                // dialog contents with the VPM view on the same menu layer.
                if (open)
                {
                    var dialogField = typeof(Menu).GetField("m_menuDialog", flags);
                    Transform dialog = dialogField == null ? null : dialogField.GetValue(menu) as Transform;
                    if (dialog != null) dialog.gameObject.SetActive(false);
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Could not use Valheim's native menu state: " + ex.Message);
            }
        }

        private static bool IsValheimMenuVisible()
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
            object menu = NativeMenuView.GetSingleton(typeof(Menu), flags);
            var rootField = typeof(Menu).GetField("m_root", flags);
            Transform root = menu == null || rootField == null ? null : rootField.GetValue(menu) as Transform;
            return root != null && root.gameObject.activeInHierarchy;
        }

        // Warm-up only (never during recording): reflection here stays outside the measured path.
        private static bool IsWarmupHeld()
        {
            try { return Game.IsPaused() || UnifiedPopup.IsVisible() || IsValheimMenuVisible(); }
            catch (Exception) { return false; }
        }

        private void BlockUiInput()
        {
            savedEventSystem = EventSystem.current;
            if (savedEventSystem == null)
            {
                temporaryEventSystemObject = new GameObject("VPM EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
                savedEventSystem = temporaryEventSystemObject.GetComponent<EventSystem>();
            }
            else if (savedEventSystem.GetComponent<BaseInputModule>() == null)
            {
                addedInputModule = savedEventSystem.gameObject.AddComponent<StandaloneInputModule>();
            }
            else
            {
                BaseInputModule module = savedEventSystem.GetComponent<BaseInputModule>();
                priorInputModuleEnabled = module.enabled;
                inputModuleEnabledStateSaved = true;
                module.enabled = true;
            }
            if (savedEventSystem != null)
            {
                priorNavigationEvents = savedEventSystem.sendNavigationEvents;
                priorSelectedObject = savedEventSystem.currentSelectedGameObject;
                // Keep EventSystem navigation alive for the VPM controls. Valheim's
                // own input consumers are gated separately by Harmony below.
                savedEventSystem.sendNavigationEvents = true;
                savedEventSystem.SetSelectedGameObject(null);
            }
            if (keptBlocker != null && keptMenu != null && keptScene == SceneManager.GetActiveScene().name)
            {
                inputBlocker = keptBlocker;
                inputBlocker.SetActive(true);
                return;
            }
            DropKeptMenu();
            if (inputBlocker != null) Destroy(inputBlocker);
            inputBlocker = new GameObject("VPM Input Blocker", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster), typeof(Image));
            var canvas = inputBlocker.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.overrideSorting = true;
            canvas.sortingOrder = short.MaxValue;
            var rect = inputBlocker.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            var image = inputBlocker.GetComponent<Image>();
            image.color = new Color(0, 0, 0, 0);
            image.raycastTarget = true;
        }

        private void DropKeptMenu()
        {
            if (keptBlocker != null) Destroy(keptBlocker);
            keptBlocker = null;
            keptMenu = null;
        }

        // keep: the menu that was showing, kept hidden for the next open; null destroys it.
        private void RestoreUiInput(NativeMenuView keep)
        {
            if (savedEventSystem != null)
            {
                savedEventSystem.sendNavigationEvents = priorNavigationEvents;
                // A hidden VPM button left selected would stop the game's menus picking their default focus.
                if (priorSelectedObject != null && priorSelectedObject.activeInHierarchy)
                    savedEventSystem.SetSelectedGameObject(priorSelectedObject);
                else savedEventSystem.SetSelectedGameObject(null);
            }
            if (inputModuleEnabledStateSaved && savedEventSystem != null)
            {
                BaseInputModule module = savedEventSystem.GetComponent<BaseInputModule>();
                if (module != null) module.enabled = priorInputModuleEnabled;
            }
            inputModuleEnabledStateSaved = false;
            if (addedInputModule != null) Destroy(addedInputModule);
            addedInputModule = null;
            if (temporaryEventSystemObject != null) Destroy(temporaryEventSystemObject);
            temporaryEventSystemObject = null;
            savedEventSystem = null;
            priorSelectedObject = null;
            if (inputBlocker != null)
            {
                inputBlocker.SetActive(false);
                if (keep != null)
                {
                    DropKeptMenu();
                    keptBlocker = inputBlocker;
                    keptMenu = keep;
                    keptScene = SceneManager.GetActiveScene().name;
                }
                else Destroy(inputBlocker);
                inputBlocker = null;
            }
        }

        private void SetGameInputBlocked(bool blocked)
        {
            VpmGameInputConsumers.InputBlocked = blocked;
            try
            {
                GameCamera camera = GameCamera.instance;
                if (camera == null)
                {
                    if (!blocked) cameraCaptureStateSaved = false;
                    return;
                }
                System.Reflection.FieldInfo captureField = typeof(GameCamera).GetField("m_mouseCapture", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (captureField == null) return;
                if (blocked)
                {
                    if (!cameraCaptureStateSaved)
                    {
                        priorCameraCapture = (bool)captureField.GetValue(camera);
                        cameraCaptureStateSaved = true;
                    }
                    captureField.SetValue(camera, false);
                }
                else if (cameraCaptureStateSaved)
                {
                    captureField.SetValue(camera, priorCameraCapture);
                    cameraCaptureStateSaved = false;
                }
                camera.UpdateMouseCapture();
            }
            catch (Exception ex) { Logger.LogWarning("Could not update Valheim camera input state: " + ex.Message); }
        }


        // Default first, then the names added from the menu in the order they were added.
        private static string[] MenuChoices(string saved)
        {
            var choices = new System.Collections.Generic.List<string> { "Default" };
            foreach (string part in (saved ?? "").Split(','))
            {
                string name = part.Trim();
                if (name.Length > 0 && !choices.Any(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase))) choices.Add(name);
            }
            return choices.ToArray();
        }

        // Adds a scenario or profile name typed in the menu, selects it and saves it to the config.
        // Returns an error for the menu to show, or null when the name was added or already existed.
        internal string AddMenuChoice(bool isScenario, string typed)
        {
            string name = new string((typed ?? "").Where(c => c != ',' && !char.IsControl(c)).ToArray()).Trim();
            if (name.Length == 0) return "Type a name first.";
            if (name.Length > ChoiceNameLimit) name = name.Substring(0, ChoiceNameLimit).Trim();
            ConfigEntry<string> saved = isScenario ? addedScenarios : addedProfiles;
            string[] choices = MenuChoices(saved.Value);
            string existing = choices.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                saved.Value = string.Join(",", choices.Skip(1).Concat(new[] { name }).ToArray());
                existing = name;
            }
            if (isScenario) { menuScenario = existing; menuScenarioChoices = IncludeCurrent(MenuChoices(saved.Value), existing); }
            else { menuProfile = existing; menuProfileChoices = IncludeCurrent(MenuChoices(saved.Value), existing); }
            SaveMenuSelection();
            return null;
        }

        // Reads the selected and added scenario and profile names from the config.
        internal void ReloadMenuChoices()
        {
            menuScenario = string.IsNullOrWhiteSpace(scenario.Value) ? "Default" : scenario.Value.Trim();
            menuProfile = string.IsNullOrWhiteSpace(profile.Value) ? "Default" : profile.Value.Trim();
            menuScenarioChoices = IncludeCurrent(MenuChoices(addedScenarios.Value), menuScenario);
            menuProfileChoices = IncludeCurrent(MenuChoices(addedProfiles.Value), menuProfile);
        }

        internal string[] MenuScenarioChoices { get { return menuScenarioChoices; } }
        internal string[] MenuProfileChoices { get { return menuProfileChoices; } }

        private static string[] IncludeCurrent(string[] choices, string current)
        {
            if (Array.IndexOf(choices, current) >= 0) return choices;
            string[] expanded = new string[choices.Length + 1];
            Array.Copy(choices, expanded, choices.Length);
            expanded[choices.Length] = current;
            return expanded;
        }

        // Menu choices persist as soon as they are picked, so a closed and reopened menu keeps them.
        private void SaveMenuSelection()
        {
            scenario.Value = menuScenario == "Default" ? "" : menuScenario;
            profile.Value = menuProfile == "Default" ? "" : menuProfile;
            Config.Save();
        }

        private void StartMenuBenchmark()
        {
            try
            {
                SaveMenuSelection();
                Prepare();
                closeMenuBeforeRecording = true;
            }
            catch (Exception ex)
            {
                menuFeedback = "Could not start benchmark: " + ex.Message;
            }
        }

        private void CancelMenuWarmup()
        {
            preparing = false;
            environmentLock.Release();
            EndCollection(false);
            closeMenuBeforeRecording = false;
            benchmarkStatus.Hide();
            nextText = 0;
            menuFeedback = WarmupCancelledText;
            RefreshOverlay(Clock, (double)Time.unscaledDeltaTime * 1000);
        }

        private void OnReplaceF2Changed(object sender, EventArgs args) { F2Replacement.Set(replaceF2.Value); }

        private void OnHotkeyChanged(object sender, EventArgs args) { if (KeysTool.Instance != null) KeysTool.Instance.Stale(); RefreshHotkeyText(); nextText = 0; }
        // The Hotkeys tool found (or stopped finding) other mods on VPM's keys.
        internal void HotkeysScanned() { RefreshHotkeyText(); nextText = 0; }
        private void RefreshHotkeyText()
        {
            hotkeyText = toggle.Value + " Benchmark | " + overlayKey.Value + " Overlay | " + detailKey.Value + " Detail | " + menuKey.Value + " Menu" + KeysTool.OverlayNote;
        }

        private void PrepareStatusUI()
        {
            try { benchmarkStatus.TryPrepareUI(); }
            catch (Exception ex) { StatusFailed(ex); }
        }
        private void BeginStatus()
        {
            if (!runStatusEnabled) return;
            try
            {
                if (!benchmarkStatus.Begin())
                {
                    runStatusEnabled = false;
                    quality += "status_ui_unavailable;";
                    Logger.LogWarning("Benchmark status unavailable: no usable game HUD. Recording will continue without the label.");
                }
            }
            catch (Exception ex) { StatusFailed(ex); }
        }
        private void TickStatus()
        {
            try
            {
                if (!benchmarkStatus.TickRecording(duration))
                {
                    runStatusEnabled = false;
                    quality += "status_ui_lost;";
                }
            }
            catch (Exception ex) { StatusFailed(ex); }
        }
        private void StatusFailed(Exception ex)
        {
            runStatusEnabled = false;
            benchmarkStatus.DisposeUI();
            if (capture.IsRecording) quality += "status_ui_failed;";
            Logger.LogWarning("Benchmark status disabled for this run: " + ex.Message);
        }
    }

}

[HarmonyPatch]
internal static class VpmGameInputConsumers
{
    internal static bool InputBlocked;

    private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        // VPM enters Valheim's pause state explicitly. Suppress Menu.Update while
        // VPM is open so native Escape handling cannot dismiss or toggle that state;
        // title screen keyboard handlers are also suppressed below.
        string[][] targets =
        {
            new[] { typeof(FejdStartup).FullName, "UpdateKeyboard" },
            new[] { typeof(FejdStartup).FullName, "UpdateGamepad" },
            new[] { typeof(FejdStartup).FullName, "UpdateCharacterRotation" },
            new[] { typeof(Menu).FullName, "Update" }
        };
        foreach (string[] target in targets)
        {
            Type type = typeof(ValheimPerformanceMonitor.Plugin).Assembly.GetType(target[0]) ?? typeof(FejdStartup).Assembly.GetType(target[0]);
            System.Reflection.MethodInfo method = type?.GetMethod(target[1], flags);
            if (method != null) yield return method;
        }
    }

    private static bool Prefix()
    {
        return !ValheimPerformanceMonitor.Plugin.MenuInputBlocked;
    }
}

[HarmonyPatch]
internal static class VpmPlayerAndCameraInput
{
    private static bool IsBlocked { get { return VpmGameInputConsumers.InputBlocked; } }
    // A route replay moves the player itself: player input is off, the camera still follows.
    internal static bool ReplayActive;

    [HarmonyPatch(typeof(Player), "TakeInput"), HarmonyPostfix]
    private static void PlayerTakeInput(ref bool __result)
    {
        if (IsBlocked || ReplayActive) __result = false;
    }

    [HarmonyPatch(typeof(PlayerController), "TakeInput"), HarmonyPostfix]
    private static void PlayerControllerTakeInput(ref bool __result)
    {
        if (IsBlocked || ReplayActive) __result = false;
    }

    [HarmonyPatch(typeof(TextInput), "IsVisible"), HarmonyPostfix]
    private static void TextInputIsVisible(ref bool __result)
    {
        if (IsBlocked) __result = true;
    }

    [HarmonyPatch(typeof(InventoryGui), "Update"), HarmonyPrefix]
    private static bool InventoryGuiUpdate()
    {
        return !IsBlocked;
    }

    [HarmonyPatch(typeof(GameCamera), "UpdateCamera"), HarmonyPrefix]
    private static bool GameCameraUpdate()
    {
        return !IsBlocked;
    }
}
