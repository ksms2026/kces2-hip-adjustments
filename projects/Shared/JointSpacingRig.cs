using System;
using BepInEx.Logging;
using UnityEngine;

namespace MODDEV
{
    internal sealed class JointSpacingRig
    {
        private Transform left;
        private Transform right;
        private Vector3 leftBase;
        private Vector3 rightBase;
        private Vector3 leftApplied;
        private Vector3 rightApplied;
        private float baseline;
        private bool applied;

        internal bool Available { get; private set; }

        internal void ReportChanges(int percent, ref int? reported, ManualLogSource log)
        {
            if (!Available || reported == percent)
                return;

            float distance = Vector3.Distance(left.position, right.position);
            log.LogInfo(FormattableString.Invariant(
                $"Hip joint spacing: {percent:+0;-0;0}%; baseline={baseline:F6}; actual={distance:F6} (Unity units)"));
            reported = percent;
        }

        internal void Apply(TBody body, int percent)
        {
            left = body.GetBone(JointSpacingSettings.LeftBone);
            right = body.GetBone(JointSpacingSettings.RightBone);
            Available = left != null && right != null && left != right;
            if (!Available)
                return;

            var leftPosition = left.position;
            var rightPosition = right.position;
            var span = rightPosition - leftPosition;
            baseline = span.magnitude;
            if (percent == 0 || span.sqrMagnitude <= 1e-8f)
                return;

            leftBase = left.localPosition;
            rightBase = right.localPosition;
            var offset = span * (percent / 200f);
            left.position = leftPosition - offset;
            right.position = rightPosition + offset;
            leftApplied = left.localPosition;
            rightApplied = right.localPosition;
            applied = true;
        }

        internal void Restore()
        {
            if (!applied)
                return;

            if (left != null && left.localPosition.Equals(leftApplied))
                left.localPosition = leftBase;
            if (right != null && right.localPosition.Equals(rightApplied))
                right.localPosition = rightBase;
            applied = false;
        }
    }
}
