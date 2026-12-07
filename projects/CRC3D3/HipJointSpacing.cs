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
    [BepInPlugin(PluginId, "CRC3D3 Joint Spacing", "0.4.0")]
    [BepInProcess("CRC 3D 3.exe")]
    public sealed class HipJointSpacing : BaseUnityPlugin
    {
        private const string PluginId = "moddev.crc3d3.hipjointspacing";
        private static readonly ConditionalWeakTable<Maid, BoneSpacing> active =
            new ConditionalWeakTable<Maid, BoneSpacing>();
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
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TBody), "LateUpdate"),
                transpiler: Hook(nameof(AdjustAfterBodyUpdate)));
            Logger.LogInfo("CRC3D3 joint spacing hooks ready.");
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(HipJointSpacing), name);

        private static void ReadMetadata(VirtualDirectory virtualDirectory, bool loadCoreOnly, MaidPreset __result)
        {
            if (__result == null || virtualDirectory == null)
                return;

            // CRC3D3 stores this dictionary in "metadata". KCES2 writes the same keyed fields in "meta".
            var metadata = __result.presetMeta.metaData;
            if (loadCoreOnly && virtualDirectory.FileExists("metadata"))
                metadata = MaidPreset.LoadPresetMeta(virtualDirectory).metaData;

            if (!JointSpacingSettings.HasMetadata(metadata) && virtualDirectory.FileExists("meta"))
            {
                try
                {
                    metadata = MessagePackSerializer.Deserialize<MaidPreset.MaidPresetMeta>(
                        virtualDirectory.GetFile("meta").ReadAllBytes(), MessagePackOption.PrivateLz4BlockArray)
                        ?.metaData;
                }
                catch (MessagePackSerializationException)
                {
                    log.LogWarning("Could not read KCES2 joint spacing metadata.");
                }
            }

            int percent = JointSpacingSettings.Read(metadata);
            if (JointSpacingSettings.HasMetadata(metadata))
            {
                __result.presetMeta.metaData ??= new Dictionary<string, string>();
                JointSpacingSettings.Write(__result.presetMeta.metaData, percent);
            }
        }

        private static void WriteMetadata(Maid maid, MaidPreset __result)
        {
            if (__result != null && maid != null && active.TryGetValue(maid, out var spacing))
                JointSpacingSettings.Write(__result.presetMeta.metaData, spacing.Percent);
        }

        private static void ApplyPreset(Maid __instance, IMaidPresetCore presetData, MaidPreset.ApplyTargetType type)
        {
            if (type == MaidPreset.ApplyTargetType.Wear)
                return;

            ClearSpacing(__instance);
            int percent = JointSpacingSettings.Read((presetData as IMaidPreset)?.presetMeta?.metaData);
            if (percent != 0)
                active.Add(__instance, new BoneSpacing(percent));
        }

        private static void ApplyPrefab(Maid __instance) => ClearSpacing(__instance);

        private static void ClearSpacing(Maid maid)
        {
            if (active.TryGetValue(maid, out var spacing))
            {
                spacing.Restore();
                active.Remove(maid);
            }
        }

        private static IEnumerable<CodeInstruction> AdjustAfterBodyUpdate(IEnumerable<CodeInstruction> instructions)
        {
            var lateEvent = AccessTools.PropertyGetter(typeof(TBody), nameof(TBody.onLateUpdateEnd));
            var restore = AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(RestoreBeforeUpdate));
            var apply = AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(ApplyAfterUpdate));
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Call, restore);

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

        private static void RestoreBeforeUpdate(TBody body)
        {
            if (body.maid != null && active.TryGetValue(body.maid, out var spacing))
                spacing.Restore();
        }

        private static void ApplyAfterUpdate(TBody body)
        {
            if (body.maid != null && active.TryGetValue(body.maid, out var spacing))
                spacing.Apply(body);
        }

        private sealed class BoneSpacing
        {
            private readonly JointSpacingRig rig = new JointSpacingRig();
            private int? reported;

            internal BoneSpacing(int percent) => Percent = percent;

            internal int Percent { get; }

            internal void Apply(TBody body)
            {
                rig.Apply(body, Percent);
                rig.ReportChanges(Percent, ref reported, log);
            }

            internal void Restore() => rig.Restore();
        }
    }
}
