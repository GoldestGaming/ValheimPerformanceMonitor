using System;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace ValheimPerformanceMonitor
{
    // Holds this client's time of day and/or weather and wind fixed for one benchmark through
    // EnvMan's own debug overrides, then restores whatever values they had before. Time and
    // weather lock independently.
    // Both directions blend over TransitionSeconds: time of day by a tween driven from
    // Tick, weather and wind by the game's own blends with their durations shortened
    // to match while the lock or its release runs.
    internal sealed class EnvironmentLock
    {
        public const float TransitionSeconds = 2.5f;
        // After the time tween ends, the game's weather and wind blends (started one
        // physics step later) finish before their durations go back to the game's values.
        private const float RestoreMarginSeconds = 1f;
        private const float RestoreLimitSeconds = 10f;
        // Wind direction is irrelevant to cost; angle 0 points the wind north.
        private const float WindAngle = 0f;
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly FieldInfo WindDir1 = typeof(EnvMan).GetField("m_windDir1", Any);
        private static readonly FieldInfo Wind = typeof(EnvMan).GetField("m_wind", Any);
        private static readonly FieldInfo WindTransitionTimer = typeof(EnvMan).GetField("m_windTransitionTimer", Any);
        private static readonly FieldInfo WindTransitionDuration = typeof(EnvMan).GetField("m_windTransitionDuration", Any);
        private static readonly FieldInfo EnvTransitionDuration = typeof(EnvMan).GetField("m_transitionDuration", Any);
        private static readonly FieldInfo ForceEnv = typeof(EnvMan).GetField("m_forceEnv", Any);
        private static readonly MethodInfo Rescale = typeof(EnvMan).GetMethod("RescaleDayFraction", Any, null, new[] { typeof(float) }, null);

        private enum TimeState { Free, Holding, Releasing }

        private EnvMan locked;
        private bool holding, releasing;
        private TimeState time;
        private float elapsed, fromTime, toTime;
        private bool priorDebugTimeOfDay;
        private float priorDebugTime;
        private string priorDebugEnv;
        private bool priorDebugWind;
        private float priorDebugWindAngle;
        private float priorDebugWindIntensity;
        private bool durationsSet;
        private float priorEnvTransition, priorWindTransition;

        // Returns the run metadata record and appends any quality flags.
        public object Apply(bool lockTime, bool lockWeather, bool lockWind, float hour, string weather, float windIntensity, ref string quality)
        {
            EnvMan env = EnvMan.instance;
            if (locked != null && locked != env) ReleaseNow();
            if (!lockTime && !lockWeather && !lockWind) { Release(); return new { enabled = false, timeLocked = false, weatherLocked = false, windLocked = false }; }
            if (env == null)
            {
                ReleaseNow();
                quality += "environment_lock_unavailable;";
                return new { enabled = true, applied = false, reason = "No world environment is loaded." };
            }
            string requested = lockWeather ? (weather ?? "").Trim() : "";
            string resolved = Resolve(env, requested);
            if (requested.Length > 0 && resolved == null) quality += "weather_lock_unknown_name;";
            // A lock applied while the last one is still blending back keeps the
            // values from before the first lock as the ones to restore.
            if (locked == null)
            {
                locked = env;
                priorDebugTimeOfDay = env.m_debugTimeOfDay;
                priorDebugTime = env.m_debugTime;
                priorDebugEnv = env.m_debugEnv;
                priorDebugWind = env.m_debugWind;
                priorDebugWindAngle = env.m_debugWindAngle;
                priorDebugWindIntensity = env.m_debugWindIntensity;
            }
            SetDurations(env);
            holding = true;
            releasing = false;
            elapsed = 0f;

            float fraction = Math.Max(0f, Math.Min(24f, hour)) / 24f;
            if (lockTime) { StartTimeBlend(env, fraction); time = TimeState.Holding; }
            // A time lock still blending back from the last run finishes its way home.
            else if (time != TimeState.Free) { StartTimeBlend(env, ReleaseTarget(env)); time = TimeState.Releasing; }

            // The game blends to the new environment over the shortened transition.
            env.m_debugEnv = resolved ?? priorDebugEnv;
            SettleWind(env);
            float? wind = null;
            if (lockWind)
            {
                // EnvMan clamps wind intensity to 0.05-1 before using it.
                wind = Mathf.Clamp(windIntensity, 0.05f, 1f);
                env.m_debugWind = true;
                env.m_debugWindAngle = WindAngle;
                env.m_debugWindIntensity = wind.Value;
            }
            else
            {
                env.m_debugWind = priorDebugWind;
                env.m_debugWindAngle = priorDebugWindAngle;
                env.m_debugWindIntensity = priorDebugWindIntensity;
            }

            string forced = ForceEnv?.GetValue(env) as string;
            if (resolved != null && !string.IsNullOrEmpty(forced)) quality += "weather_lock_forced_environment;";
            return new
            {
                enabled = true, applied = true,
                timeLocked = lockTime, weatherLocked = lockWeather, windLocked = lockWind,
                hour = lockTime ? (double?)Math.Round(fraction * 24f, 2) : null,
                weather = resolved,
                requestedWeather = requested,
                windIntensity = wind.HasValue ? (double?)Math.Round(wind.Value, 2) : null,
                transitionSeconds = TransitionSeconds,
                forcedEnvironment = string.IsNullOrEmpty(forced) ? null : forced,
                scope = "Local client view only: EnvMan debug time-of-day, environment and wind overrides, blended in and restored over the transition when the run ends. A location's forced environment (dungeons) still replaces the weather inside it."
            };
        }

        // Blends back to the game's own time, weather and wind over TransitionSeconds.
        public void Release()
        {
            EnvMan env = locked;
            if (env == null) { Clear(); return; }
            if (!holding) return;
            holding = false;
            releasing = true;
            env.m_debugEnv = priorDebugEnv;
            SettleWind(env);
            env.m_debugWind = priorDebugWind;
            env.m_debugWindAngle = priorDebugWindAngle;
            env.m_debugWindIntensity = priorDebugWindIntensity;
            elapsed = 0f;
            if (time != TimeState.Free) { StartTimeBlend(env, ReleaseTarget(env)); time = TimeState.Releasing; }
        }

        // Restores everything at once: scene changes, plugin shutdown.
        public void ReleaseNow()
        {
            EnvMan env = locked;
            if (env != null)
            {
                env.m_debugTimeOfDay = priorDebugTimeOfDay;
                env.m_debugTime = priorDebugTime;
                env.m_debugEnv = priorDebugEnv;
                env.m_debugWind = priorDebugWind;
                env.m_debugWindAngle = priorDebugWindAngle;
                env.m_debugWindIntensity = priorDebugWindIntensity;
                RestoreDurations(env);
            }
            Clear();
        }

        // Called every frame; does nothing unless a lock or its release is blending.
        public void Tick(float deltaSeconds)
        {
            EnvMan env = locked;
            // Unity's null check also covers an EnvMan destroyed by a scene change.
            if (env == null) { if ((object)locked != null) Clear(); return; }
            if (!holding && !releasing) return;
            elapsed += deltaSeconds;
            // Held time: tween to the locked time, then leave it there.
            if (time == TimeState.Holding && elapsed <= TransitionSeconds + RestoreMarginSeconds) TweenTime(env, toTime);
            else if (time == TimeState.Releasing)
            {
                if (elapsed <= TransitionSeconds) TweenTime(env, ReleaseTarget(env));
                else
                {
                    // Release blend done: hand time back to the game. Its own smoothing starts
                    // from the value just set, which is where the game's clock already is.
                    env.m_debugTimeOfDay = priorDebugTimeOfDay;
                    env.m_debugTime = priorDebugTime;
                    time = TimeState.Free;
                }
            }
            if (holding || time == TimeState.Releasing) return;
            bool windBlending = WindTransitionTimer != null && (float)WindTransitionTimer.GetValue(env) >= 0f;
            if (elapsed < TransitionSeconds + RestoreMarginSeconds || (windBlending && elapsed < RestoreLimitSeconds)) return;
            RestoreDurations(env);
            Clear();
        }

        private void TweenTime(EnvMan env, float target)
        {
            float t = Mathf.Clamp01(elapsed / TransitionSeconds);
            t = t * t * (3f - 2f * t);
            env.m_debugTime = Mathf.Repeat(Mathf.LerpAngle(fromTime * 360f, target * 360f, t), 360f) / 360f;
        }

        private void StartTimeBlend(EnvMan env, float target)
        {
            fromTime = env.GetDayFraction();
            toTime = target;
            elapsed = 0f;
            env.m_debugTime = fromTime;
            env.m_debugTimeOfDay = true;
        }

        // Where time goes back to: a debug time set before the lock, or the game's own clock.
        private float ReleaseTarget(EnvMan env)
        {
            if (priorDebugTimeOfDay) return priorDebugTime;
            ZNet net = ZNet.instance;
            if (net == null || env.m_dayLengthSec <= 0) return env.GetDayFraction();
            double length = env.m_dayLengthSec;
            float fraction = Mathf.Clamp01((float)((net.GetTimeSeconds() % length) / length));
            if (Rescale == null) return fraction;
            try { return (float)Rescale.Invoke(env, new object[] { fraction }); }
            catch (Exception) { return fraction; }
        }

        private void SetDurations(EnvMan env)
        {
            if (durationsSet) return;
            durationsSet = true;
            priorEnvTransition = EnvTransitionDuration == null ? 0f : (float)EnvTransitionDuration.GetValue(env);
            priorWindTransition = WindTransitionDuration == null ? 0f : (float)WindTransitionDuration.GetValue(env);
            if (EnvTransitionDuration != null) EnvTransitionDuration.SetValue(env, TransitionSeconds);
            if (WindTransitionDuration != null) WindTransitionDuration.SetValue(env, TransitionSeconds);
        }

        private void RestoreDurations(EnvMan env)
        {
            if (!durationsSet) return;
            durationsSet = false;
            if (EnvTransitionDuration != null) EnvTransitionDuration.SetValue(env, priorEnvTransition);
            if (WindTransitionDuration != null) WindTransitionDuration.SetValue(env, priorWindTransition);
        }

        // SetTargetWind ignores new targets while a blend runs, so end any blend at the
        // wind as it is now; the next target then blends from there over the transition.
        private static void SettleWind(EnvMan env)
        {
            if (WindDir1 == null || Wind == null || WindTransitionTimer == null) return;
            WindDir1.SetValue(env, Wind.GetValue(env));
            WindTransitionTimer.SetValue(env, -1f);
        }

        private void Clear()
        {
            locked = null;
            holding = false;
            releasing = false;
            time = TimeState.Free;
            durationsSet = false;
        }

        public static string Describe(bool lockTime, bool lockWeather, bool lockWind, float hour, string weather, float windIntensity)
        {
            float clamped = Math.Max(0f, Math.Min(24f, hour));
            int minutes = (int)Math.Round(clamped * 60f) % (24 * 60);
            string time = !lockTime ? "game time" : (minutes / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
            string sky = (!lockWeather || string.IsNullOrWhiteSpace(weather) ? "game weather" : weather.Trim())
                + (lockWind ? ", wind " + Mathf.Clamp(windIntensity, 0.05f, 1f).ToString("0.00", CultureInfo.InvariantCulture) : ", game wind");
            return "Time and weather: " + time + ", " + sky;
        }

        private static string Resolve(EnvMan env, string name)
        {
            if (name.Length == 0 || env.m_environments == null) return null;
            foreach (EnvSetup setup in env.m_environments)
                if (setup != null && string.Equals(setup.m_name, name, StringComparison.OrdinalIgnoreCase)) return setup.m_name;
            return null;
        }
    }
}
