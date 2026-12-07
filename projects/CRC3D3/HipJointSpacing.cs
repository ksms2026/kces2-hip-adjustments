using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using MessagePack;
using WfSystem.Serialization;

namespace MODDEV.CRC3D3
{
    [BepInPlugin(PluginId, "CRC3D3 Hip Adjustment", "0.5.0")]
    [BepInProcess("CRC 3D 3.exe")]
    public sealed class HipJointSpacing : BaseUnityPlugin
    {
        private const string PluginId = "moddev.crc3d3.hipjointspacing";
        private static readonly ConditionalWeakTable<Maid, CharacterAdjustment> active =
            new ConditionalWeakTable<Maid, CharacterAdjustment>();
        private static ManualLogSource log;

        private void Awake()
        {
            log = Logger;
            var harmony = new Harmony(PluginId);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(MaidPreset), nameof(MaidPreset.LoadPreset),
                    new[] { typeof(VirtualDirectory), typeof(bool) }),
                postfix: Hook(nameof(ReadMetadata)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(MaidPreset), nameof(MaidPreset.CreatePreset)),
                postfix: Hook(nameof(WriteMetadata)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Maid), nameof(Maid.ApplyPreset)),
                postfix: Hook(nameof(ApplyPreset)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Maid), nameof(Maid.ApplyPrefabPreset)),
                postfix: Hook(nameof(ApplyPrefab)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TBody), nameof(TBody.VertexMorph_FromProcItem)),
                prefix: Hook(nameof(ApplyHipSizeOffset)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TBody), nameof(TBody.MoveMomoniku)),
                postfix: Hook(nameof(ApplyContour)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TBody), "LateUpdate"),
                transpiler: Hook(nameof(AdjustBodyUpdate)));
            Logger.LogInfo("CRC3D3 hip adjustment hooks ready.");
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(HipJointSpacing), name);

        private static void ReadMetadata(VirtualDirectory virtualDirectory, bool loadCoreOnly, MaidPreset __result)
        {
            if (__result == null || virtualDirectory == null)
                return;

            // CRC3D3 saves the dictionary in "metadata"; the KCES2 bridge stores it in "meta".
            var metadata = __result.presetMeta.metaData;
            if (loadCoreOnly && virtualDirectory.FileExists("metadata"))
                metadata = MaidPreset.LoadPresetMeta(virtualDirectory)?.metaData;

            if (!AdjustmentValues.HasMetadata(metadata) && virtualDirectory.FileExists("meta"))
            {
                try
                {
                    metadata = MessagePackSerializer.Deserialize<MaidPreset.MaidPresetMeta>(
                        virtualDirectory.GetFile("meta").ReadAllBytes(), MessagePackOption.PrivateLz4BlockArray)
                        ?.metaData;
                }
                catch (MessagePackSerializationException)
                {
                    log.LogWarning("Could not read KCES2 hip adjustment metadata.");
                }
            }

            if (AdjustmentValues.HasMetadata(metadata))
            {
                __result.presetMeta.metaData ??= new Dictionary<string, string>();
                new AdjustmentValues(metadata).Write(__result.presetMeta.metaData);
            }
        }

        private static void WriteMetadata(Maid maid, MaidPreset __result)
        {
            if (__result != null && maid != null && active.TryGetValue(maid, out var adjustment))
                adjustment.Values.Write(__result.presetMeta.metaData);
        }

        private static void ApplyPreset(Maid __instance, IMaidPresetCore presetData, MaidPreset.ApplyTargetType type)
        {
            if (type != MaidPreset.ApplyTargetType.Wear)
                SetAdjustment(__instance, (presetData as IMaidPreset)?.presetMeta?.metaData);
        }

        private static void ApplyPrefab(Maid __instance) => SetAdjustment(__instance, null);

        private static void SetAdjustment(Maid maid, IReadOnlyDictionary<string, string> metadata)
        {
            var values = new AdjustmentValues(metadata);
            bool refreshSize = values.Size != 0;
            if (active.TryGetValue(maid, out var previous))
            {
                refreshSize |= previous.Values.Size != 0 || previous.NeedsSizeRefresh;
                previous.RestoreBones();
                active.Remove(maid);
            }

            if (values.Any || refreshSize)
                active.Add(maid, new CharacterAdjustment(values, refreshSize));
        }

        private static void ApplyHipSizeOffset(TBody __instance, string tag, ref float f)
        {
            if (string.Equals(tag, HipShapeAdjustment.MorphName, StringComparison.OrdinalIgnoreCase) &&
                __instance.maid != null && active.TryGetValue(__instance.maid, out var adjustment))
                f = HipShapeAdjustment.Apply(f, adjustment.Values.Size);
        }

        private static void ApplyContour(TBody __instance)
        {
            var maid = __instance.maid;
            if (maid != null && __instance == maid.body0 && active.TryGetValue(maid, out var adjustment))
                adjustment.ApplyContour(__instance);
        }

        private static IEnumerable<CodeInstruction> AdjustBodyUpdate(IEnumerable<CodeInstruction> instructions)
        {
            var lateEvent = AccessTools.PropertyGetter(typeof(TBody), nameof(TBody.onLateUpdateEnd));
            var prepare = AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(PrepareBodyUpdate));
            var apply = AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(ApplySpacingAfterUpdate));
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Call, prepare);

            foreach (var instruction in instructions)
            {
                yield return instruction;
                if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt)
                    && Equals(instruction.operand, lateEvent))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, apply);
                }
            }
        }

        private static void PrepareBodyUpdate(TBody body)
        {
            var maid = body.maid;
            if (maid == null || body != maid.body0 || !active.TryGetValue(maid, out var adjustment))
                return;
            adjustment.RestoreBones();
            adjustment.RefreshSize(body, maid);
            if (!adjustment.Values.Any && !adjustment.NeedsSizeRefresh)
                active.Remove(maid);
        }

        private static void ApplySpacingAfterUpdate(TBody body)
        {
            var maid = body.maid;
            if (maid != null && body == maid.body0 && active.TryGetValue(maid, out var adjustment))
                adjustment.ApplySpacing(body);
        }

        private sealed class CharacterAdjustment
        {
            private readonly JointSpacingRig spacing = new JointSpacingRig();
            private readonly PelvisContourRig contour = new PelvisContourRig();
            private int? reportedSpacing;

            internal CharacterAdjustment(AdjustmentValues values, bool refreshSize)
            {
                Values = values;
                NeedsSizeRefresh = refreshSize;
            }

            internal AdjustmentValues Values { get; }
            internal bool NeedsSizeRefresh { get; private set; }

            internal void ApplySpacing(TBody body)
            {
                if (Values.Spacing == 0)
                    return;
                spacing.Apply(body, Values.Spacing);
                spacing.ReportChanges(Values.Spacing, ref reportedSpacing, log);
            }

            internal void ApplyContour(TBody body)
            {
                if (!Values.HasPose)
                    return;
                var pelvis = PelvisContourRig.FindVerifiedPelvis(body);
                if (pelvis != null)
                    contour.Apply(pelvis, body.maid.transform, Values.Pose);
            }

            internal void RestoreBones()
            {
                spacing.Restore();
                contour.Restore();
            }

            internal void RefreshSize(TBody body, Maid maid)
            {
                if (!NeedsSizeRefresh || !body.isLoadedBody || maid.IsAllProcPropBusy ||
                    body.goSlot == null || body.goSlot.Count == 0)
                    return;

                if (body.goSlot[0]?.morph?.Contains(HipShapeAdjustment.MorphName) == true)
                {
                    var prop = maid.GetProp(MPN.HipSize);
                    body.VertexMorph_FromProcItem(HipShapeAdjustment.MorphName, prop.value / 100f);
                    body.UpdateVertexMorph();
                }
                NeedsSizeRefresh = false;
            }
        }

        private sealed class AdjustmentValues
        {
            internal AdjustmentValues(IReadOnlyDictionary<string, string> metadata)
            {
                Spacing = JointSpacingSettings.Read(metadata);
                Size = HipShapeAdjustment.Read(metadata);
                Pose = PelvisContourPose.Read(metadata);
                HasPose = PelvisContourPose.HasAdjustments(Pose);
            }

            internal int Spacing { get; }
            internal int Size { get; }
            internal int[] Pose { get; }
            internal bool HasPose { get; }
            internal bool Any => Spacing != 0 || Size != 0 || HasPose;

            internal static bool HasMetadata(IReadOnlyDictionary<string, string> metadata)
            {
                if (metadata == null)
                    return false;
                if (JointSpacingSettings.HasMetadata(metadata) || metadata.ContainsKey(HipShapeAdjustment.MetadataKey))
                    return true;
                foreach (var control in PelvisContourPose.Controls)
                    if (metadata.ContainsKey(control.Key))
                        return true;
                return false;
            }

            internal void Write(IDictionary<string, string> metadata)
            {
                JointSpacingSettings.Write(metadata, Spacing);
                HipShapeAdjustment.Write(metadata, Size);
                PelvisContourPose.Write(metadata, Pose);
            }
        }
    }
}
