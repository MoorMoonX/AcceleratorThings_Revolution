namespace AcceleratorThings
{
    // Reference IDs are written to saves: never change this format.
    internal static class GadgetReferenceIds
    {
        internal const string Prefix = "GadgetDefinition.";
        internal const string Accelerator = "GadgetDefinition.Accelerator";
        internal const string Vaccelerator = "GadgetDefinition.Vaccelerator";
        internal const string Triaccelerator = "GadgetDefinition.Triaccelerator";
        internal const string Upccelerator = "GadgetDefinition.Upccelerator";
        internal const string Accelefilter = "GadgetDefinition.Accelefilter";
        internal const string Bigccelerator = "GadgetDefinition.Bigccelerator";

        internal static string FromName(string name)
        {
            return Prefix + name;
        }
    }
}
