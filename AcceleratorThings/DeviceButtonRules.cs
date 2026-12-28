namespace AcceleratorThings
{
    // Pure constants and checks for the A-style side button mount shared by the Accelefilter
    // and Vaccelerator. The bracket payload is authored in device-root metres: origin on the
    // device post axis at ground level, arm reaching device -X, mounted at 0 degrees.
    internal static class DeviceButtonRules
    {
        internal const float BracketMountX = 0f;
        internal const float BracketMountY = 0f;
        internal const float BracketMountZ = 0.016f;

        // Rejects a bracket whose arm reaches the wrong side (for example a 180 degree yaw).
        internal static bool ExtendsTowardNegativeX(float minX, float maxX)
        {
            return minX < 0f && -minX > maxX;
        }
    }
}
