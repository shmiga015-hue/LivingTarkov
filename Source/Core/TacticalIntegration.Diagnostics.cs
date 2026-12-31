#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using BepInEx.Configuration;
using EFT;
using UnityEngine;
using Il2CppInterop.Runtime;
using BotCurrentTactic = global::BotsGroup.BotCurrentTactic;

namespace LivingTarkov.Core;
// Frame and processing-budget measurements; log helpers.
public static partial class TacticalIntegration
{
    // Uses the already sampled frame duration; no extra per-frame game reads,
    // threads or callbacks. Hysteresis prevents rapid mode switching. This
    // is a soft load-shedding heuristic, not a CPU/GPU bottleneck classifier.
    private static void AiBudgetSample(float seconds)
    {
        if (!AiGovernor || !Adaptive || _processingBudget?.Value == ProcessingBudget.LowImpact)
        {
            _aiWindowSeconds = 0;
            _aiWindowFrames = _aiBadWindows = _aiGoodWindows = 0;
            _aiThrottled = false;
            return;
        }

        if (_aiThrottled)
            _aiThrottleSeconds += seconds;
        _aiWindowSeconds += seconds;
        _aiWindowFrames++;
        if (_aiWindowSeconds < 2.0)
            return;
        double meanMs = _aiWindowSeconds * 1000.0 / _aiWindowFrames;
        _aiBudgetWindows++;
        _aiWindowFrames = 0;
        _aiWindowSeconds = 0;
        if (meanMs >= WorldBudget.BadFrameMs(_targetFps?.Value ?? 60))
        {
            _aiBadWindows = Math.Min(2, _aiBadWindows + 1);
            _aiGoodWindows = 0;
        }
        else if (meanMs <= WorldBudget.GoodFrameMs(_targetFps?.Value ?? 60))
        {
            _aiGoodWindows = Math.Min(3, _aiGoodWindows + 1);
            _aiBadWindows = 0;
        }
        else
        {
            _aiBadWindows = _aiGoodWindows = 0;
        }

        if (!_aiThrottled && _aiBadWindows >= 2)
        {
            _aiThrottled = true;
            _aiDownshifts++;
            _aiBadWindows = _aiGoodWindows = 0;
        }
        else if (_aiThrottled && _aiGoodWindows >= 3)
        {
            _aiThrottled = false;
            _aiUpshifts++;
            _aiBadWindows = _aiGoodWindows = 0;
        }
    }

    private static void SampleFrame()
    {
        if (_frameSensorFailed)
            return;
        try
        {
            int frame = UnityEngine.Time.frameCount;
            if (frame == _lastFrame)
                return;
            _lastFrame = frame;
            float seconds = UnityEngine.Time.unscaledDeltaTime;
            if (!float.IsFinite(seconds) || seconds <= 0 || seconds > 10)
            {
                _badFrames++;
                return;
            }

            AiBudgetSample(seconds);
            if (!PerformanceDiagnostics)
                return;
            _diagnosticsSampled = true;
            double ms = seconds * 1000.0;
            _frameSamples++;
            _frameSeconds += seconds;
            _frameMaxMs = Math.Max(_frameMaxMs, ms);
            FrameHistogram[Math.Min(FrameHistogram.Length - 1, (int)Math.Ceiling(ms))]++;
            if (ms > 33.333)
                _slowFrames++;
            if (ms > 50)
                _verySlowFrames++;
        }
        catch
        {
            _frameSensorFailed = true;
        }
    }

    private static double Percentile(int[] bins, int count, double fraction, double unit) =>
        HistogramStatistics.Percentile(bins, count, fraction, unit);

    private static void FirstAction(string message)
    {
        if (_reportedAction)
            return;
        _reportedAction = true;
        Info("First native action: " + message);
    }

    private static void Fault(Exception ex)
    {
        if (++_errors <= 2)
            Warn("Skipped native call: " + ex.GetType().Name + ": " + ex.Message);
        if (_errors >= MaxErrors && !_disabled)
        {
            _disabled = true;
            Warn("Tactical integration paused for this raid; original AI remains enabled.");
        }
    }

    private static void Info(string message) => _log?.LogInfo("[TacticalIntegration] " + message);
    private static void Warn(string message) => _log?.LogWarning("[TacticalIntegration] " + message);
}
