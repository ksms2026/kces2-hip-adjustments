using System.Collections.Generic;
using System.Globalization;

namespace MODDEV
{
    internal static class JointSpacingSettings
    {
        internal const int Maximum = 15;
        internal const string Key = "moddev.kces2.hipjointspacing.percent";
        internal const string LeftBone = "Bip01 L Thigh";
        internal const string RightBone = "Bip01 R Thigh";

        internal static int Read(IReadOnlyDictionary<string, string> metadata) =>
            metadata != null && metadata.TryGetValue(Key, out var text) &&
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) &&
            value >= 0 && value <= Maximum ? value : 0;

        internal static bool HasMetadata(IReadOnlyDictionary<string, string> metadata) =>
            metadata != null && metadata.ContainsKey(Key);

        internal static void Write(IDictionary<string, string> metadata, int percent)
        {
            if (percent == 0)
                metadata.Remove(Key);
            else
                metadata[Key] = percent.ToString(CultureInfo.InvariantCulture);
        }
    }
}
