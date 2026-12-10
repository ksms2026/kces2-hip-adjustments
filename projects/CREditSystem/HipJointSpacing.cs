using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using KCES2;
using MaidEdit;
using MessagePack;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using WfSystem.Serialization;

namespace MODDEV.CREditSystem
{
    [BepInPlugin(PluginId, PluginName, "0.8.6")]
    [BepInProcess("CR EditSystem.exe")]
    public sealed class HipJointSpacing : BaseUnityPlugin
    {
        private const string PluginId = "moddev.kces2.hipjointspacing";
        internal const string PluginName = "KCES2 Hip Adjustment";
        private static HipJointSpacingPreview preview;

        private void Awake()
        {
            preview = new HipJointSpacingPreview(Logger,
                Config.Bind("Controls", "ToggleKey", KeyCode.F8, "Key to toggle the body adjustment panel."));
            var harmony = new Harmony(PluginId);
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(SceneKCES2EditManager), "Update"),
                transpiler: new HarmonyMethod(typeof(HipJointSpacing), nameof(ObserveEditor)));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(MaidPreset), nameof(MaidPreset.CreatePreset),
                    new[] { typeof(Maid), typeof(bool) }),
                transpiler: new HarmonyMethod(typeof(HipJointSpacing), nameof(WritePresetMetadata)));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(MaidEditManager), nameof(MaidEditManager.ApplyPresetWithHairRestore)),
                transpiler: new HarmonyMethod(typeof(HipJointSpacing), nameof(ObservePresetCompletion)));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(PresetPanel), "CreateButton"),
                transpiler: new HarmonyMethod(typeof(HipJointSpacing), nameof(LoadLegacyPresetMetadata)));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(ImportCM), nameof(ImportCM.ImportBridgeGP03)),
                transpiler: new HarmonyMethod(typeof(HipJointSpacing), nameof(RestoreBridgeAdjustments)));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(TBody), nameof(TBody.VertexMorph_FromProcItem)),
                prefix: new HarmonyMethod(typeof(HipJointSpacing), nameof(ApplyHipShapeOffset)));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(TBody), nameof(TBody.MoveMomoniku)),
                prefix: new HarmonyMethod(typeof(HipJointSpacing), nameof(BeforeHipBoneUpdate)),
                postfix: new HarmonyMethod(typeof(HipJointSpacing), nameof(AfterHipBoneUpdate)));
            Logger.LogInfo("Body adjustment panel ready. See Controls/ToggleKey to change its shortcut.");
        }

        private static IEnumerable<CodeInstruction> ObserveEditor(IEnumerable<CodeInstruction> instructions)
        {
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Call,
                AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(BindEditor)));
            foreach (var instruction in instructions)
                yield return instruction;
        }

        private static void BindEditor(SceneKCES2EditManager editor)
        {
            preview.UpdateEditor(editor);
        }

        private static IEnumerable<CodeInstruction> WritePresetMetadata(IEnumerable<CodeInstruction> instructions)
        {
            var write = AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(StoreSpacing));
            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ret)
                {
                    // Route all return branches through the helper and leave the original result on the stack.
                    var loadMaid = new CodeInstruction(OpCodes.Ldarg_0);
                    loadMaid.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    yield return loadMaid;
                    yield return new CodeInstruction(OpCodes.Call, write);
                }

                yield return instruction;
            }
        }

        private static MaidPreset StoreSpacing(MaidPreset preset, Maid maid)
        {
            if (preset?.presetMeta?.metaData != null)
                preview.WriteMetadata(maid, preset.presetMeta.metaData);
            return preset;
        }

        private static IEnumerable<CodeInstruction> LoadLegacyPresetMetadata(IEnumerable<CodeInstruction> instructions)
        {
            var load = AccessTools.DeclaredMethod(typeof(MaidPresetManager), nameof(MaidPresetManager.LoadPresetFile),
                new[] { typeof(string), typeof(bool) });
            var readMetadata = AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(LoadPresetWithMetadata));
            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Call && Equals(instruction.operand, load))
                    instruction.operand = readMetadata;
                yield return instruction;
            }
        }

        private static IMaidPreset LoadPresetWithMetadata(string path, bool loadCoreOnly) =>
            MaidPresetManager.LoadPresetFile(path, loadCoreOnly: false);

        private static IEnumerable<CodeInstruction> RestoreBridgeAdjustments(IEnumerable<CodeInstruction> instructions)
        {
            var load = typeof(MaidPreset).GetMethod(nameof(MaidPreset.LoadPreset),
                new[] { typeof(byte[]), typeof(bool) });
            var apply = typeof(Maid).GetMethod(nameof(Maid.ApplyPreset),
                new[] { typeof(IMaidPresetCore), typeof(MaidPreset.ApplyTargetType), typeof(bool) });
            const BindingFlags helperFlags = BindingFlags.NonPublic | BindingFlags.Static;
            var loadBridge = typeof(HipJointSpacing).GetMethod(nameof(LoadBridgePreset), helperFlags);
            var applyBridge = typeof(HipJointSpacing).GetMethod(nameof(ApplyBridgePreset), helperFlags);
            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Call && Equals(instruction.operand, load))
                    instruction.operand = loadBridge;
                else if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
                    Equals(instruction.operand, apply))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = applyBridge;
                }
                yield return instruction;
            }
        }

        private static MaidPreset LoadBridgePreset(byte[] binary, bool loadCoreOnly)
        {
            var directory = VirtualDirectory.Deserialize(binary);
            var preset = MaidPreset.LoadPreset(directory, loadCoreOnly: false);
            if (preset == null || !directory.FileExists("metadata"))
                return preset;

            // CRC3D3 and KCES2 use compatible dictionaries but different virtual filenames.
            try
            {
                var metadata = MessagePackSerializer.Deserialize<MaidPreset.MaidPresetMeta>(
                    directory.GetFile("metadata").ReadAllBytes(), MessagePackOption.PrivateLz4BlockArray)?.metaData;
                if (metadata != null)
                {
                    var target = preset.presetMeta.metaData ??= new Dictionary<string, string>();
                    CopyBridgeSetting(metadata, target, JointSpacingSettings.Key);
                    CopyBridgeSetting(metadata, target, HipShapeAdjustment.MetadataKey);
                    foreach (var control in PelvisContourPose.Controls)
                        CopyBridgeSetting(metadata, target, control.Key);
                }
            }
            catch (MessagePackSerializationException)
            {
                preview.LogBridgeMetadataFailure();
            }
            return preset;
        }

        private static void CopyBridgeSetting(IReadOnlyDictionary<string, string> source,
            IDictionary<string, string> target, string key)
        {
            if (!target.ContainsKey(key) && source.TryGetValue(key, out string value))
                target[key] = value;
        }

        private static void ApplyBridgePreset(Maid maid, IMaidPresetCore preset, MaidPreset.ApplyTargetType type,
            bool exceptBodyReload)
        {
            maid.ApplyPreset(preset, type, exceptBodyReload);
            if (type != MaidPreset.ApplyTargetType.Wear && preset is IMaidPreset completePreset)
                RestorePresetValues(maid, completePreset.presetMeta?.metaData);
        }

        private static void ApplyHipShapeOffset(TBody __instance, string tag, ref float f)
        {
            if (string.Equals(tag, HipShapeAdjustment.MorphName, StringComparison.OrdinalIgnoreCase))
                f = preview.OffsetHipShape(__instance.maid, f);
        }

        private static void BeforeHipBoneUpdate(TBody __instance) => preview.RestoreContour(__instance);

        private static void AfterHipBoneUpdate(TBody __instance) => preview.ApplyContour(__instance);

        private static IEnumerable<CodeInstruction> ObservePresetCompletion(IEnumerable<CodeInstruction> instructions)
        {
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Ldarg_2);
            yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)4);
            yield return new CodeInstruction(OpCodes.Call,
                AccessTools.DeclaredMethod(typeof(HipJointSpacing), nameof(WrapPresetCompletion)));
            yield return new CodeInstruction(OpCodes.Starg_S, (byte)4);
            foreach (var instruction in instructions)
                yield return instruction;
        }

        private static Action<bool> WrapPresetCompletion(MaidEditManager manager, IMaidPreset preset,
            MaidPreset.ApplyTargetType type, Action<bool> completed)
        {
            var maid = manager.maid;
            if (preset == null || maid == null || type == MaidPreset.ApplyTargetType.Wear)
                return completed;

            var metadata = preset.presetMeta?.metaData;
            int spacing = JointSpacingSettings.Read(metadata);
            int hipShape = HipShapeAdjustment.Read(metadata);
            int[] contourPose = PelvisContourPose.Read(metadata);
            return success =>
            {
                if (success)
                    preview.ApplyPresetValues(maid, spacing, hipShape, contourPose);
                completed?.Invoke(success);
            };
        }

        private static void RestorePresetValues(Maid maid, IReadOnlyDictionary<string, string> metadata) =>
            preview.ApplyPresetValues(maid, JointSpacingSettings.Read(metadata), HipShapeAdjustment.Read(metadata),
                PelvisContourPose.Read(metadata));
    }

    internal sealed class HipJointSpacingPreview
    {
        private const float HeaderHeight = 24f;
        private const int HipSpacing = 0;
        private const int HipShape = 1;
        private const int PelvisWidth = 2;
        private const int PelvisDepth = 3;
        private const int FirstContourPose = 4;
        private readonly ManualLogSource log;
        private readonly ConfigEntry<KeyCode> toggleKey;
        private readonly JointSpacingRig rig = new JointSpacingRig();
        private readonly PelvisContourRig contourRig = new PelvisContourRig();
        private readonly ConditionalWeakTable<Maid, Adjustments> savedValues = new ConditionalWeakTable<Maid, Adjustments>();
        private Adjustments adjustments;
        private int? reported;
        private SceneKCES2EditManager editor;
        private Maid character;
        private TBody body;
        private GameObject panel;
        private Slider slider;
        private Text label;
        private Font panelFont;
        private GameObject[] contourModes;
        private RectTransform backgroundRect;
        private RectTransform sliderRect;
        private RectTransform resetRect;
        private int selected;
        private bool refreshingControls;
        private bool panelRequested;

        internal HipJointSpacingPreview(ManualLogSource log, ConfigEntry<KeyCode> toggleKey)
        {
            this.log = log;
            this.toggleKey = toggleKey;
        }

        internal void LogBridgeMetadataFailure() => log.LogWarning("Could not read CRC3D3 hip adjustment metadata.");

        internal void UpdateEditor(SceneKCES2EditManager nextEditor)
        {
            Bind(nextEditor);
            if (CanShowPanel() && toggleKey.Value != KeyCode.None && Input.GetKeyDown(toggleKey.Value))
                panelRequested = !panelRequested;
            UpdatePanelVisibility();
        }

        private void Bind(SceneKCES2EditManager nextEditor)
        {
            var maid = nextEditor.maid;
            var nextBody = maid != null ? maid.body0 : null;
            if (editor == nextEditor && character == maid && body == nextBody)
                return;

            rig.Restore();
            contourRig.Restore();
            if (body != null)
                body.onLateUpdateEnd.Remove(Refresh);
            if (panel != null)
                UnityEngine.Object.Destroy(panel);

            if (editor != nextEditor || character != maid)
                panelRequested = false;

            editor = nextEditor;
            character = maid;
            adjustments = maid != null ? savedValues.GetValue(maid, _ => new Adjustments()) : null;
            body = nextBody;
            panel = null;
            slider = null;
            reported = null;
            if (body != null)
            {
                body.onLateUpdateEnd.Add(Refresh);
                if (adjustments.HipShape != 0)
                    adjustments.HipShapeDirty = true;
            }
        }

        internal bool IsEditing(Maid maid)
        {
            return maid != null && maid == character && editor != null && editor.isActiveAndEnabled;
        }

        internal void WriteMetadata(Maid maid, IDictionary<string, string> metadata)
        {
            if (maid == null || !savedValues.TryGetValue(maid, out var current))
                return;

            JointSpacingSettings.Write(metadata, current.Spacing);
            HipShapeAdjustment.Write(metadata, current.HipShape);
            PelvisContourPose.Write(metadata, current.ContourPose);
        }

        internal void ApplyPresetValues(Maid maid, int spacing, int hipShape, int[] contourPose)
        {
            if (maid == null)
                return;
            var current = savedValues.GetValue(maid, _ => new Adjustments());
            current.Spacing = spacing;
            current.HipShapeDirty |= current.HipShape != hipShape;
            current.HipShape = hipShape;
            current.ContourPose = contourPose;
            if (maid == character && slider != null && body != null && body.isLoadedBody)
                UpdateControls();
            log.LogInfo("Joint spacing applied from preset.");
        }

        internal float OffsetHipShape(Maid maid, float value) =>
            maid != null && savedValues.TryGetValue(maid, out var current)
                ? HipShapeAdjustment.Apply(value, current.HipShape) : value;

        internal void RestoreContour(TBody target)
        {
            if (target == body)
                contourRig.Restore();
        }

        internal void ApplyContour(TBody target)
        {
            if (target != body || !IsEditing(character) || !target.isLoadedBody ||
                !PelvisContourPose.HasAdjustments(adjustments.ContourPose))
                return;

            var bone = FindVerifiedPelvis();
            if (bone != null)
                contourRig.Apply(bone, character.transform, adjustments.ContourPose);
        }

        private void RefreshHipShape()
        {
            if (!adjustments.HipShapeDirty || character.IsAllProcPropBusy)
                return;
            var prop = character.GetProp(MPN.HipSize);
            body.VertexMorph_FromProcItem(HipShapeAdjustment.MorphName, prop.value / 100f);
            body.UpdateVertexMorph();
            adjustments.HipShapeDirty = false;
        }

        private void Refresh()
        {
            rig.Restore();
            if (!IsEditing(character) || body == null || !body.isLoadedBody)
            {
                UpdatePanelVisibility();
                return;
            }

            RefreshHipShape();
            rig.Apply(body, adjustments.Spacing);
            rig.ReportChanges(adjustments.Spacing, ref reported, log);
            if (panel != null && panel.activeSelf)
            {
                slider.interactable = SupportsSelected();
                if (IsNativePelvisAxis() && slider.value != PelvisProp().value)
                {
                    slider.SetValueWithoutNotify(PelvisProp().value);
                    UpdateLabel();
                }
            }
        }

        private bool CanShowPanel()
        {
            return IsEditing(character) && body != null && body.isLoadedBody
                && !editor.IsNoUI && !editor.IsHairMakeMode;
        }

        private void UpdatePanelVisibility()
        {
            bool visible = panelRequested && CanShowPanel();
            if (panel == null)
            {
                if (!visible)
                    return;

                CreateControls();
                log.LogInfo("Joint spacing panel shown.");
            }
            else if (panel.activeSelf != visible)
            {
                panel.SetActive(visible);
                log.LogInfo(visible ? "Joint spacing panel shown." : "Joint spacing panel hidden.");
            }
        }

        private void UpdateControls()
        {
            refreshingControls = true;
            try
            {
                if (selected >= FirstContourPose)
                {
                    int index = selected - FirstContourPose;
                    int maximum = PelvisContourPose.Controls[index].Maximum;
                    slider.minValue = -maximum;
                    slider.maxValue = maximum;
                    slider.SetValueWithoutNotify(adjustments.ContourPose[index]);
                }
                else if (IsNativePelvisAxis())
                {
                    var prop = PelvisProp();
                    slider.minValue = prop.min;
                    slider.maxValue = prop.max;
                    slider.SetValueWithoutNotify(prop.value);
                }
                else if (selected == HipShape)
                {
                    slider.minValue = -HipShapeAdjustment.MaximumTenths;
                    slider.maxValue = HipShapeAdjustment.MaximumTenths;
                    slider.SetValueWithoutNotify(adjustments.HipShape);
                }
                else
                {
                    slider.minValue = 0;
                    slider.maxValue = JointSpacingSettings.Maximum;
                    slider.SetValueWithoutNotify(adjustments.Spacing);
                }
                slider.interactable = SupportsSelected();
            }
            finally
            {
                refreshingControls = false;
            }
            UpdateLabel();
        }

        private void UpdateLabel()
        {
            if (selected >= FirstContourPose)
            {
                int index = selected - FirstContourPose;
                var poseControl = PelvisContourPose.Controls[index];
                label.text = $"{poseControl.Label}  {adjustments.ContourPose[index]:+0;-0;0}{poseControl.Unit}";
                return;
            }
            if (IsNativePelvisAxis())
            {
                label.text = $"{(selected == PelvisWidth ? "Width" : "Depth")}  {PelvisProp().value}";
                return;
            }
            if (selected == HipShape)
            {
                label.text = $"Size  {adjustments.HipShape / 10f:+0.0;-0.0;0.0} pt";
                return;
            }
            label.text = $"Hip Joint Spacing  {adjustments.Spacing:+0;0;0}%";
        }

        private bool SupportsSelected()
        {
            if (selected == HipSpacing)
                return rig.Available;
            if (character.IsAllProcPropBusy)
                return false;
            if (selected == HipShape)
                return body.goSlot[0].morph?.Contains(HipShapeAdjustment.MorphName) == true;
            return FindVerifiedPelvis() != null;
        }

        private Transform FindVerifiedPelvis()
        {
            return editor.EditMaidManager?.maid == character ? PelvisContourRig.FindVerifiedPelvis(body) : null;
        }

        private bool IsNativePelvisAxis() => selected == PelvisWidth || selected == PelvisDepth;

        private MPN PelvisAxis() => selected == PelvisWidth ? MPN.DouThick5X : MPN.DouThick5Y;

        private MaidProp PelvisProp() => character.GetProp(PelvisAxis());

        private void SelectControl(int index)
        {
            selected = index;
            bool contour = index != HipSpacing;
            foreach (var mode in contourModes)
                mode.SetActive(contour);
            label.rectTransform.anchoredPosition = new Vector2(0f, contour ? -61f : -38f);
            backgroundRect.sizeDelta = new Vector2(448f, HeaderHeight + (contour ? 103f : 78f));
            float sliderY = contour ? -86f : -61f;
            SetVerticalPosition(sliderRect, sliderY);
            SetVerticalPosition(resetRect, sliderY);
            UpdateControls();
        }

        private static void SetVerticalPosition(RectTransform control, float y) =>
            control.anchoredPosition = new Vector2(control.anchoredPosition.x, y);

        private void CreateControls()
        {
            panel = new GameObject("MODDEV Joint Spacing", typeof(RectTransform),
                typeof(Canvas), typeof(GraphicRaycaster));
            SceneManager.MoveGameObjectToScene(panel, editor.gameObject.scene);
            var canvas = panel.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;

            var background = new GameObject("Panel", typeof(RectTransform), typeof(Image));
            background.GetComponent<Image>().color = new Color(0.10f, 0.16f, 0.18f, 0.92f);
            Place(background, panel, new Vector2(0f, -6f), new Vector2(448f, HeaderHeight + 78f));
            backgroundRect = (RectTransform)background.transform;
            backgroundRect.pivot = new Vector2(0.5f, 1f);
            panelFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var handle = DraggablePanel.CreateHandle(backgroundRect, panelFont, HipJointSpacing.PluginName);
            Place(handle, background, new Vector2(0f, -12f), new Vector2(428f, 18f));
            var controls = new GameObject("Controls", typeof(RectTransform));
            Place(controls, background, new Vector2(0f, -HeaderHeight), new Vector2(448f, 0f));
            CreateButton("Hip Joints", -59f, -16f, 112f, controls, () => SelectControl(HipSpacing));
            CreateButton("Glutes", 59f, -16f, 112f, controls, () => SelectControl(HipShape));

            var heading = new GameObject("Heading", typeof(RectTransform), typeof(Text));
            label = heading.GetComponent<Text>();
            label.font = panelFont;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = Color.white;
            label.raycastTarget = false;
            Place(heading, controls, new Vector2(0f, -38f), new Vector2(320f, 20f));

            contourModes = new GameObject[3 + PelvisContourPose.Controls.Length];
            contourModes[0] = CreateButton("Size", -186f, -38f, 60f, controls, () => SelectControl(HipShape));
            contourModes[1] = CreateButton("Width", -124f, -38f, 60f, controls, () => SelectControl(PelvisWidth));
            contourModes[2] = CreateButton("Depth", -62f, -38f, 60f, controls, () => SelectControl(PelvisDepth));
            for (int i = 0; i < PelvisContourPose.Controls.Length; i++)
            {
                int controlIndex = FirstContourPose + i;
                contourModes[3 + i] = CreateButton(PelvisContourPose.Controls[i].Label, 62f * i, -38f, 60f, controls,
                    () => SelectControl(controlIndex));
            }

            var sliderObject = DefaultControls.CreateSlider(new DefaultControls.Resources());
            slider = sliderObject.GetComponent<Slider>();
            slider.maxValue = JointSpacingSettings.Maximum;
            slider.wholeNumbers = true;
            slider.onValueChanged.AddListener(value =>
            {
                if (!refreshingControls)
                {
                    if (selected >= FirstContourPose)
                        adjustments.ContourPose[selected - FirstContourPose] = (int)value;
                    else if (IsNativePelvisAxis())
                    {
                        if (SupportsSelected())
                        {
                            // The stock grouped slider writes both axes. Execute just the selected native property.
                            editor.EditMaidManager.bodyManager.Exec(new MaidEditManager.ExecParameter
                            {
                                mpn = PelvisAxis(),
                                value = (int)value
                            });
                        }
                    }
                    else if (selected == HipShape)
                    {
                        adjustments.HipShape = (int)value;
                        adjustments.HipShapeDirty = true;
                    }
                    else
                        adjustments.Spacing = (int)value;
                    UpdateLabel();
                }
            });
            Place(sliderObject, controls, new Vector2(-44f, -61f), new Vector2(324f, 20f));
            sliderRect = (RectTransform)sliderObject.transform;
            SliderDragInput.Attach(slider, value => slider.value = value);

            var reset = CreateButton("Reset", 175f, -61f, 64f, controls, () =>
            {
                if (slider.interactable)
                    slider.value = IsNativePelvisAxis() ? PelvisProp().def : 0f;
            });
            resetRect = (RectTransform)reset.transform;
            SelectControl(selected);
        }

        private GameObject CreateButton(string text, float x, float y, float width, GameObject background,
            UnityEngine.Events.UnityAction select)
        {
            var button = DefaultControls.CreateButton(new DefaultControls.Resources());
            var caption = button.GetComponentInChildren<Text>();
            caption.font = panelFont;
            caption.text = text;
            caption.resizeTextForBestFit = true;
            caption.resizeTextMinSize = 9;
            caption.resizeTextMaxSize = 13;
            button.GetComponent<Button>().onClick.AddListener(select);
            Place(button, background, new Vector2(x, y), new Vector2(width, 20f));
            return button;
        }

        private static void Place(GameObject child, GameObject parent, Vector2 position, Vector2 size)
        {
            var rect = (RectTransform)child.transform;
            rect.SetParent(parent.transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        private sealed class Adjustments
        {
            internal int Spacing;
            internal int[] ContourPose = new int[PelvisContourPose.Controls.Length];
            internal int HipShape;
            internal bool HipShapeDirty;
        }
    }
}
