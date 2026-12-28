using System;

namespace AcceleratorThings
{
    // Pure rules for the Vaccelerator suction switch. The persisted state reuses the vanilla
    // GadgetModel.GadgetBehaviorRotation field: 0 (unspecified / open) keeps suction on and
    // 180 turns suction off. Old saves carry 0, so pre-placed vacuums stay open. An unsynced
    // runtime behaves like closed so nothing is sucked before the saved state is known.
    internal static class VacuumSwitchRules
    {
        internal const double OpenRotation = 0.0;
        internal const double ClosedRotation = 180.0;
        internal const double ClosedTolerance = 0.5;
        internal const double SwitchCooldownSeconds = 0.25;
        internal const double ModelPollSeconds = 0.25;
        internal const float ButtonBrightnessOpen = 1.0f;
        internal const float ButtonBrightnessClosed = 0.35f;

        internal static double NormalizeDegrees(double degrees)
        {
            if (double.IsNaN(degrees) || double.IsInfinity(degrees))
                return OpenRotation;
            double normalized = degrees % 360.0;
            if (normalized < 0.0)
                normalized += 360.0;
            return normalized;
        }

        internal static bool IsClosed(double degrees)
        {
            double normalized = NormalizeDegrees(degrees);
            double distance = Math.Abs(normalized - ClosedRotation);
            return distance <= ClosedTolerance;
        }

        internal static double ToSavedRotation(bool closed)
        {
            return closed ? ClosedRotation : OpenRotation;
        }

        internal static bool ComputeTargetClosed(bool currentClosed)
        {
            return !currentClosed;
        }

        // New placements start closed in single-player, but stay open in a co-op session
        // because switching (and therefore reopening) is disabled there.
        internal static double NewPlacementRotation(bool coopInSession)
        {
            return coopInSession ? OpenRotation : ClosedRotation;
        }

        internal static bool IsCooldownActive(double unscaledTime, double nextAllowedTime)
        {
            return unscaledTime < nextAllowedTime;
        }

        internal static double NextAllowedTime(double unscaledTime)
        {
            return unscaledTime + SwitchCooldownSeconds;
        }

        internal static bool CanBeginSwitch(
            bool coopInSession,
            bool hasModel,
            bool gadgetInactive,
            double unscaledTime,
            double nextAllowedTime)
        {
            if (coopInSession || !hasModel || gadgetInactive)
                return false;
            return !IsCooldownActive(unscaledTime, nextAllowedTime);
        }

        // Co-op still shows the prompt (read-only feedback of the saved/open state); the
        // request itself is rejected by CanBeginSwitch.
        internal static bool CanShowPrompt(bool hasModel, bool gadgetInactive)
        {
            return hasModel && !gadgetInactive;
        }

        internal static bool CanSuck(bool synced, bool closed, bool gadgetInactive)
        {
            return synced && !closed && !gadgetInactive;
        }

        internal static bool TreatAsClosed(bool closed, bool synced)
        {
            return !synced || closed;
        }

        internal static bool ShouldForgetRelayRecord(bool hasRecord, bool sameBody)
        {
            return hasRecord && sameBody;
        }

        // Polling (initial sync, external model changes and retries after a failure) waits for
        // the 0.25s interval instead of retrying every frame.
        internal static bool ShouldPollModel(double unscaledTime, double nextPollTime)
        {
            return unscaledTime >= nextPollTime;
        }

        internal static bool ShouldApplyModelState(bool hasApplied, bool appliedClosed, bool modelClosed)
        {
            return !hasApplied || appliedClosed != modelClosed;
        }

        internal static float GetButtonBrightness(bool closed)
        {
            return closed ? ButtonBrightnessClosed : ButtonBrightnessOpen;
        }

        internal static bool IsChineseLanguage(string languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
                return false;
            string code = languageCode.Trim().ToLowerInvariant();
            return code == "zh" ||
                code.StartsWith("zh-", StringComparison.Ordinal) ||
                code.StartsWith("zh_", StringComparison.Ordinal);
        }

        internal static string GetSuctionPromptText(string languageCode, bool currentlyClosed)
        {
            if (IsChineseLanguage(languageCode))
                return currentlyClosed ? "开启吸力" : "关闭吸力";
            return currentlyClosed ? "Turn Suction On" : "Turn Suction Off";
        }
    }
}
