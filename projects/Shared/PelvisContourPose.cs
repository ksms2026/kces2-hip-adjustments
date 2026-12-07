using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace MODDEV
{
    internal static class PelvisContourPose
    {
        internal const int Tilt = 0;
        internal const int Lift = 1;
        internal const int Projection = 2;
        internal const int Height = 3;
        private const string Prefix = "moddev.kces2.hipshape.";

        internal static readonly Control[] Controls =
        {
            new Control("Tilt", "tilt.degrees", 25, "°"),
            new Control("Lift", "lift.millimeters", 30, " mm"),
            new Control("Projection", "projection.millimeters", 30, " mm"),
            new Control("Stretch", "height.percent", 20, "%")
        };

        internal static int[] Read(IReadOnlyDictionary<string, string> metadata)
        {
            var values = new int[Controls.Length];
            for (int index = 0; index < values.Length; index++)
            {
                var control = Controls[index];
                if (metadata != null && metadata.TryGetValue(control.Key, out string text) &&
                    int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) &&
                    value >= -control.Maximum && value <= control.Maximum)
                    values[index] = value;
            }
            return values;
        }

        internal static void Write(IDictionary<string, string> metadata, int[] values)
        {
            for (int index = 0; index < Controls.Length; index++)
            {
                string key = Controls[index].Key;
                if (values[index] == 0)
                    metadata.Remove(key);
                else
                    metadata[key] = values[index].ToString(CultureInfo.InvariantCulture);
            }
        }

        internal static bool HasAdjustments(int[] values)
        {
            foreach (int value in values)
                if (value != 0)
                    return true;
            return false;
        }

        internal sealed class Control
        {
            internal Control(string label, string key, int maximum, string unit)
            {
                Label = label;
                Key = Prefix + key;
                Maximum = maximum;
                Unit = unit;
            }

            internal string Label { get; }
            internal string Key { get; }
            internal int Maximum { get; }
            internal string Unit { get; }
        }
    }

    internal sealed class PelvisContourRig
    {
        private Transform bone;
        private Vector3 basePosition;
        private Quaternion baseRotation;
        private float baseVerticalScale;
        private Vector3 appliedPosition;
        private Quaternion appliedRotation;
        private float appliedVerticalScale;

        internal static Transform FindVerifiedPelvis(TBody body)
        {
            if (body.goSlot == null || body.goSlot.Count == 0 || body.goSlot[0] == null ||
                !string.Equals(body.goSlot[0].m_strModelFileName, "crc_body001.model", System.StringComparison.OrdinalIgnoreCase))
                return null;

            var pelvis = body.GetBone("PelvisScale");
            var left = body.GetBone(JointSpacingSettings.LeftBone);
            var right = body.GetBone(JointSpacingSettings.RightBone);
            var hipLeft = body.GetBone("Hip_L");
            var hipRight = body.GetBone("Hip_R");
            return pelvis != null && left != null && right != null && pelvis.parent != null &&
                pelvis.parent == left.parent && pelvis.parent == right.parent &&
                hipLeft != null && hipRight != null && hipLeft.parent == pelvis && hipRight.parent == pelvis
                ? pelvis : null;
        }

        internal void Apply(Transform target, Transform character, int[] values)
        {
            bone = target;
            basePosition = bone.localPosition;
            baseRotation = bone.localRotation;
            var scale = bone.localScale;
            baseVerticalScale = scale.x;

            var offset = new Vector3(0f, values[PelvisContourPose.Lift] / 1000f,
                -values[PelvisContourPose.Projection] / 1000f);
            bone.localPosition = basePosition + bone.parent.InverseTransformVector(character.TransformVector(offset));
            bone.rotation = Quaternion.AngleAxis(values[PelvisContourPose.Tilt], character.right) * bone.rotation;
            scale.x *= 1f + values[PelvisContourPose.Height] / 100f;
            bone.localScale = scale;

            appliedPosition = bone.localPosition;
            appliedRotation = bone.localRotation;
            appliedVerticalScale = bone.localScale.x;
        }

        internal void Restore()
        {
            if (bone != null)
            {
                // Preserve new values written by the game or another animation component.
                if (bone.localPosition.Equals(appliedPosition))
                    bone.localPosition = basePosition;
                if (bone.localRotation.Equals(appliedRotation))
                    bone.localRotation = baseRotation;
                var scale = bone.localScale;
                if (scale.x.Equals(appliedVerticalScale))
                {
                    scale.x = baseVerticalScale;
                    bone.localScale = scale;
                }
            }
            bone = null;
        }
    }
}
