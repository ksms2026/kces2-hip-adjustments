using System;
using System.Collections.Generic;
using System.Globalization;

namespace MODDEV.CREditSystem
{
    internal static class HipShapeAdjustment
    {
        internal const string MorphName = "hipsize";
        internal const string MetadataKey = "moddev.kces2.hipshape.size.tenths";
        internal const int MaximumTenths = 200;

        internal static float Apply(float value, int tenths)
        {
            return tenths == 0 ? value : Math.Max(0f, Math.Min(1f, value + tenths / 1000f));
        }

        internal static int Read(IReadOnlyDictionary<string, string> metadata) =>
            metadata != null && metadata.TryGetValue(MetadataKey, out string text) &&
            int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) &&
            value >= -MaximumTenths && value <= MaximumTenths ? value : 0;

        internal static void Write(IDictionary<string, string> metadata, int tenths)
        {
            if (tenths == 0)
                metadata.Remove(MetadataKey);
            else
                metadata[MetadataKey] = tenths.ToString(CultureInfo.InvariantCulture);
        }
    }
}
