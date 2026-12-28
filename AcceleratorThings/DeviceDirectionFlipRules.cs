using System;
using System.Collections.Generic;

namespace AcceleratorThings
{
    // Pure rules shared by any reversible gadget path. The persisted direction is the
    // vanilla GadgetModel.GadgetBehaviorRotation angle around Y in degrees: 0 keeps the
    // prefab's original direction and 180 reverses the straight path. Old saves default
    // to 0, so a missing rotation keeps the original entrance and exit.
    internal static class DeviceDirectionFlipRules
    {
        internal const double OriginalRotation = 0.0;
        internal const double ReversedRotation = 180.0;
        internal const double ReversedTolerance = 0.5;
        internal const double ShellMinimumDepth = 0.35;

        internal static double NormalizeDegrees(double degrees)
        {
            if (double.IsNaN(degrees) || double.IsInfinity(degrees))
                return OriginalRotation;
            double normalized = degrees % 360.0;
            if (normalized < 0.0)
                normalized += 360.0;
            return normalized;
        }

        internal static bool IsReversed(double degrees)
        {
            double normalized = NormalizeDegrees(degrees);
            double distance = Math.Abs(normalized - ReversedRotation);
            return distance <= ReversedTolerance;
        }

        internal static double ToSavedRotation(bool reversed)
        {
            return reversed ? ReversedRotation : OriginalRotation;
        }

        internal static bool ComputeTarget(bool currentReversed)
        {
            return !currentReversed;
        }

        // Depth scale of the visible shell while it turns: 1 is the original direction and -1
        // the mirrored one. It squeezes to ShellMinimumDepth, swaps sides halfway and expands,
        // so the scale never reaches zero.
        internal static double ShellFactor(bool targetReversed, double progress)
        {
            double p = Math.Max(0.0, Math.Min(1.0, progress));
            double depth = ShellMinimumDepth + (1.0 - ShellMinimumDepth) * Math.Abs(Math.Cos(Math.PI * p));
            bool showReversed = p < 0.5 ? !targetReversed : targetReversed;
            return showReversed ? -depth : depth;
        }

        internal static bool IsCooldownActive(double unscaledTime, double nextAllowedTime)
        {
            return unscaledTime < nextAllowedTime;
        }

        internal static bool CanBeginSwitch(
            bool coopInSession,
            bool pending,
            bool hasModel,
            double unscaledTime,
            double nextAllowedTime)
        {
            if (coopInSession || pending || !hasModel)
                return false;
            return !IsCooldownActive(unscaledTime, nextAllowedTime);
        }

        internal static bool CanShowPrompt(
            bool coopInSession,
            bool pending,
            bool hasModel,
            double unscaledTime,
            double nextAllowedTime)
        {
            return CanBeginSwitch(coopInSession, pending, hasModel, unscaledTime, nextAllowedTime);
        }

        internal static bool ShouldCompleteSwitch(
            double pendingFixedTime,
            double currentFixedTime,
            double tolerance)
        {
            return currentFixedTime > pendingFixedTime + tolerance;
        }
    }

    // Tracks entries that arrive while a direction switch is waiting for the old exit
    // queue to drain. Entries already queued for launch are ignored so the same rigidbody
    // cannot be launched twice; new entries are held once and flushed under the new route.
    internal sealed class SwitchCaptureBuffer
    {
        private readonly List<int> pending = new List<int>();

        internal bool Capturing { get; private set; }
        internal int Count { get { return pending.Count; } }

        internal bool Begin()
        {
            if (Capturing)
                return false;
            pending.Clear();
            Capturing = true;
            return true;
        }

        internal bool TryCapture(int id, bool alreadyQueued)
        {
            if (!Capturing || alreadyQueued)
                return false;
            if (pending.Contains(id))
                return false;
            pending.Add(id);
            return true;
        }

        internal int[] Finish()
        {
            int[] result = pending.ToArray();
            pending.Clear();
            Capturing = false;
            return result;
        }

        internal void Cancel()
        {
            pending.Clear();
            Capturing = false;
        }
    }
}
