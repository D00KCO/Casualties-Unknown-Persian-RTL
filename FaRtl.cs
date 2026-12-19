using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CasualtiesFaRtl
{
    [BepInPlugin("com.sabanet.casualties.fa.rtl", "Casualties Unknown FA RTL", "1.19.0")]
    public class FaRtlPlugin : BaseUnityPlugin
    {
        private static Harmony _harmony;

        private void Awake()
        {
            Log = Logger;
            _harmony = new Harmony("com.sabanet.casualties.fa.rtl");
            _harmony.PatchAll(typeof(Patches));
            PatchOptionalTmpMethods();
            Logger.LogInfo("Persian RTL render patch initialized (v1.19.0).");
        }

        private static void PatchOptionalTmpMethods()
        {
            try
            {
                MethodInfo rebuildUgui = AccessTools.Method(
                    typeof(TextMeshProUGUI), "Rebuild", new Type[] { typeof(CanvasUpdate) });
                if (rebuildUgui != null)
                {
                    _harmony.Patch(rebuildUgui,
                        prefix: new HarmonyMethod(typeof(Patches), "UguiRebuildPrefix"));
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning("Optional hook TextMeshProUGUI.Rebuild skipped: " + ex.Message);
            }

            try
            {
                MethodInfo preWorld = AccessTools.Method(typeof(TextMeshPro), "OnPreRenderObject");
                if (preWorld != null)
                {
                    _harmony.Patch(preWorld,
                        prefix: new HarmonyMethod(typeof(Patches), "WorldPreRenderObjectPrefix"));
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning("Optional hook TextMeshPro.OnPreRenderObject skipped: " + ex.Message);
            }

            try
            {
                MethodInfo[] methods = typeof(TMP_Text).GetMethods(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                HarmonyMethod setTextPre = new HarmonyMethod(typeof(Patches), "TmpSetTextMethodPrefix");
                HarmonyMethod setTextPost = new HarmonyMethod(typeof(Patches), "TmpSetTextMethodPostfix");
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m.Name != "SetText") continue;
                    ParameterInfo[] pars = m.GetParameters();
                    if (pars.Length == 1 && pars[0].ParameterType == typeof(string))
                    {
                        _harmony.Patch(m, prefix: setTextPre, postfix: setTextPost);
                    }
                    else if (pars.Length == 2 &&
                             pars[0].ParameterType == typeof(string) &&
                             pars[1].ParameterType == typeof(bool))
                    {
                        _harmony.Patch(m, prefix: setTextPre, postfix: setTextPost);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning("Optional hook TMP_Text.SetText skipped: " + ex.Message);
            }
        }

        internal static ManualLogSource Log;
    }

    internal static class Patches
    {
        private static bool _genHookLogged = false;

        internal static bool InHandleTooltip = false;
        internal static int HandleTooltipFrame = -1;

        private static TMP_Text _gdNameObj;
        private static TMP_Text _gdDescObj;
        private static RectTransform _gdDescBgRt;
        private static readonly Vector3[] _bgCorners = new Vector3[4];
        private static float _lastShiftedBgMinX = float.NaN;
        private static float _lastShiftedBgMaxX = float.NaN;
        private static bool _origDescWrapCaptured = false;
        private static bool _origDescWrapValue = true;
        private static TMP_Text _escPromptRef;
        private static bool _escLoggedAll = false;
        private static bool _escDiagDone = false;
        private static bool _escDiagOnce = false;
        private static bool _escDeepDiag = false;
        private static bool _escEnumLogged = false;
        private static bool _escCharSpacingLogged = false;
        private static bool _escMesh3Logged = false;
        private static int _escScanLogCount = 0;
        private static readonly HashSet<TMP_Text> _escCenteredSet = new HashSet<TMP_Text>();
        internal static int _escMeshShiftLogCount = 0;

        private static System.Reflection.FieldInfo _gdNameField =
            AccessTools.Field(typeof(GlobalDark), "tooltipNameObj");
        private static System.Reflection.FieldInfo _gdDescField =
            AccessTools.Field(typeof(GlobalDark), "tooltipDescObj");
        private static readonly System.Reflection.FieldInfo _gdDescriptionBackgroundField =
            AccessTools.Field(typeof(GlobalDark), "hoverDescriptionBackground");

        internal static readonly HashSet<TMP_Text> MouseTooltipNames = new HashSet<TMP_Text>();

        internal static bool IsTooltipNameObj(TMP_Text t)
        {
            return t != null && object.ReferenceEquals(t, _gdNameObj);
        }

        internal static bool IsTooltipDescObj(TMP_Text t)
        {
            return t != null && object.ReferenceEquals(t, _gdDescObj);
        }

        internal static bool IsCursorHint(TMP_Text t)
        {
            if (t == null) return false;
            return MouseTooltipNames.Contains(t);
        }

        internal static bool IsEscLorePrompt(TMP_Text t)
        {
            if (t == null) return false;
            string s = t.text;
            if (string.IsNullOrEmpty(s)) return false;
            if (s.Length > 200) return false;
            if (s.IndexOf("ESC", StringComparison.OrdinalIgnoreCase) < 0) return false;
            return FaRtl.ContainsRtl(s);
        }

        internal static bool IsShortEscRtl(TMP_Text t)
        {
            if (t == null) return false;
            string s = t.text;
            if (string.IsNullOrEmpty(s)) return false;
            if (s.Length > 40) return false;
            if (s.IndexOf("ESC", StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (!FaRtl.ContainsRtl(s)) return false;
            return true;
        }

        internal static void FixEscPromptLayout(TMP_Text t)
        {
            try
            {
                if (!IsEscLorePrompt(t)) return;

                _escPromptRef = t;
                if (!_escCharSpacingLogged)
                {
                    _escCharSpacingLogged = true;
                    string rawSpacingText = t.text ?? "";
                    StringBuilder hx = new StringBuilder();
                    for (int i = 0; i < Math.Min(rawSpacingText.Length, 60); i++)
                        hx.Append(((int)rawSpacingText[i]).ToString("X4")).Append(' ');
                    FaRtlPlugin.Log.LogInfo("[ESCHEX2] len=" + rawSpacingText.Length
                        + " charSpacing=" + t.characterSpacing.ToString("F1")
                        + " wordSpacing=" + t.wordSpacing.ToString("F1")
                        + " hex=" + hx);
                }

                if (Math.Abs(t.characterSpacing) > 0.01f)
                    t.characterSpacing = 0f;

                if (!_escEnumLogged)
                {
                    _escEnumLogged = true;
                    Type ljt = FaRtl._fLineJustif != null ? FaRtl._fLineJustif.FieldType : null;
                    Type hat = FaRtl._fHorizAlign != null ? FaRtl._fHorizAlign.FieldType : null;
                    int ljCenter = FaRtl.CenterValueFor(FaRtl._fLineJustif);
                    int haCenter = FaRtl.CenterValueFor(FaRtl._fHorizAlign);
                    FaRtlPlugin.Log.LogInfo("[ESCENUM]"
                        + " ljType=" + (ljt != null ? ljt.Name : "null")
                        + " ljCenterVal=" + ljCenter
                        + " haType=" + (hat != null ? hat.Name : "null")
                        + " haCenterVal=" + haCenter);
                }
                if (!_escDiagOnce)
                {
                    _escDiagOnce = true;
                    string rawText = t.text ?? "";
                    string hex = "";
                    int limit = Math.Min(6, rawText.Length);
                    for (int i = 0; i < limit; i++) hex += ((int)rawText[i]).ToString("X4") + " ";
                    string tail = "";
                    int start = Math.Max(0, rawText.Length - 6);
                    for (int i = start; i < rawText.Length; i++) tail += ((int)rawText[i]).ToString("X4") + " ";
                    FaRtlPlugin.Log.LogInfo("[ESCHEX] head=" + hex + " | tail=" + tail
                        + " | lineJust=" + (FaRtl._fLineJustif != null ? Convert.ToInt32(FaRtl._fLineJustif.GetValue(t)).ToString() : "null")
                        + " | horizAlign=" + (FaRtl._fHorizAlign != null ? Convert.ToInt32(FaRtl._fHorizAlign.GetValue(t)).ToString() : "null"));
                    FaRtlPlugin.Log.LogInfo("[ESCDIAG2] isRTL=" + t.isRightToLeftText
                        + " charSpacing=" + t.characterSpacing.ToString("F1")
                        + " wordSpacing=" + t.wordSpacing.ToString("F1")
                        + " lineSpacing=" + t.lineSpacing.ToString("F1")
                        + " horizOverflow=n/a"
                        + " vertOverflow=n/a"
                        + " overflowMode=" + t.overflowMode
                        + " hasPosTag=" + (rawText.IndexOf("<pos", StringComparison.OrdinalIgnoreCase) >= 0)
                        + " hasIndentTag=" + (rawText.IndexOf("<indent", StringComparison.OrdinalIgnoreCase) >= 0)
                        + " hasAlignTag=" + (rawText.IndexOf("<align", StringComparison.OrdinalIgnoreCase) >= 0)
                        + " rawLen=" + rawText.Length);
                }

                var le = t.GetComponent<LayoutElement>();
                if (le == null) le = t.gameObject.AddComponent<LayoutElement>();
                le.ignoreLayout = true;

                int raw = (int)t.alignment;
                int vert = raw & 0xFF00;
                if (vert == 0) vert = 0x0100;
                TextAlignmentOptions target = (TextAlignmentOptions)(vert | 2);
                if (t.alignment != target) t.alignment = target;

                CenterEscPromptWorld(t);
            }
            catch { }
        }

        internal static void CenterEscPromptWorld(TMP_Text t)
        {
            try
            {
                if (t == null) return;
                if (!IsShortEscRtl(t)) return;
                RectTransform rt = t.rectTransform;
                if (rt == null || !rt.gameObject.activeInHierarchy) return;
                if (Math.Abs(t.characterSpacing) > 0.01f)
                    t.characterSpacing = 0f;

                Canvas canvas = t.canvas;
                if (canvas == null) return;

                if (!_escDeepDiag)
                {
                    _escDeepDiag = true;

                    FaRtlPlugin.Log.LogInfo("[ESCDEEP] type=" + t.GetType().FullName
                        + " isUGUI=" + (t is TextMeshProUGUI)
                        + " isWorld=" + (t is TextMeshPro));

                    Camera diagCam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                    Vector3[] tc = new Vector3[4];
                    rt.GetWorldCorners(tc);
                    float wcx = (tc[0].x + tc[2].x) * 0.5f;
                    Vector3 wp = new Vector3(wcx, (tc[0].y + tc[1].y) * 0.5f, 0f);
                    Vector2 scr = RectTransformUtility.WorldToScreenPoint(diagCam, wp);
                    FaRtlPlugin.Log.LogInfo("[ESCDEEP] worldCX=" + wcx.ToString("F0")
                        + " -> screenX=" + scr.x.ToString("F0")
                        + " lossyScale=" + rt.lossyScale.x.ToString("F3")
                        + " renderMode=" + canvas.renderMode);

                    try
                    {
                        TMP_Text[] all = Resources.FindObjectsOfTypeAll<TMP_Text>();
                        for (int i = 0; i < all.Length; i++)
                        {
                            TMP_Text o = all[i];
                            if (o == null || !o.gameObject.activeInHierarchy) continue;
                            string otxt = o.text ?? "";
                            if (otxt.Length == 0 || otxt.Length > 200) continue;
                            bool interesting = otxt.IndexOf("ESC", StringComparison.OrdinalIgnoreCase) >= 0
                                            || FaRtl.ContainsRtl(otxt)
                                            || otxt.IndexOf("<sprite", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!interesting) continue;

                            Vector3[] oc = new Vector3[4];
                            o.rectTransform.GetWorldCorners(oc);
                            float owc = (oc[0].x + oc[2].x) * 0.5f;
                            Camera c2 = o.canvas != null
                                ? (o.canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : o.canvas.worldCamera)
                                : null;
                            Vector2 osr = RectTransformUtility.WorldToScreenPoint(
                                c2, new Vector3(owc, (oc[0].y + oc[1].y) * 0.5f, 0f));

                            FaRtlPlugin.Log.LogInfo("[ESCDEEP] TMP '" + o.name
                                + "' instID=" + o.GetInstanceID()
                                + " w=" + o.rectTransform.rect.width.ToString("F0")
                                + " worldCX=" + owc.ToString("F0")
                                + " screenX=" + osr.x.ToString("F0")
                                + " align=" + o.alignment
                                + " parent='" + (o.transform.parent != null ? o.transform.parent.name : "null") + "'"
                                + " len=" + otxt.Length
                                + " hasSprite=" + (otxt.IndexOf("<sprite", StringComparison.OrdinalIgnoreCase) >= 0)
                                + " text='" + otxt.Substring(0, Math.Min(40, otxt.Length)).Replace("\n", "\\n") + "'");
                        }
                    }
                    catch { }

                    try
                    {
                        Text[] leg = Resources.FindObjectsOfTypeAll<Text>();
                        for (int i = 0; i < leg.Length; i++)
                        {
                            Text o = leg[i];
                            if (o == null || !o.gameObject.activeInHierarchy) continue;
                            string otxt = o.text ?? "";
                            if (otxt.Length == 0 || otxt.Length > 200) continue;
                            if (otxt.IndexOf("ESC", StringComparison.OrdinalIgnoreCase) < 0 && !FaRtl.ContainsRtl(otxt)) continue;
                            FaRtlPlugin.Log.LogInfo("[ESCDEEP] LEGACY '" + o.name + "' text='" + otxt.Substring(0, Math.Min(40, otxt.Length)).Replace("\n", "\\n") + "'");
                        }
                    }
                    catch { }
                }

                Canvas rootCanvas = canvas.rootCanvas ?? canvas;
                RectTransform rootRt = rootCanvas.transform as RectTransform;
                if (rootRt == null) return;

                if (!_escDiagDone)
                {
                    _escDiagDone = true;
                    Vector3[] rc = new Vector3[4];
                    rootRt.GetWorldCorners(rc);
                    Vector3[] sc = new Vector3[4];
                    rt.GetWorldCorners(sc);

                    FaRtlPlugin.Log.LogInfo("[ESCDIAG] Screen=" + Screen.width + "x" + Screen.height
                        + " canvasScale=" + canvas.scaleFactor
                        + " canvasRect=" + rootRt.rect.width.ToString("F0") + "x" + rootRt.rect.height.ToString("F0")
                        + " canvasWorldX=" + ((rc[0].x + rc[2].x) * 0.5f).ToString("F0")
                        + " canvasWorldMin=" + rc[0].x.ToString("F0")
                        + " canvasWorldMax=" + rc[2].x.ToString("F0")
                        + " renderMode=" + canvas.renderMode
                        + " selfWorldCenterX=" + ((sc[0].x + sc[2].x) * 0.5f).ToString("F0")
                        + " selfWorldMin=" + sc[0].x.ToString("F0")
                        + " selfWorldMax=" + sc[2].x.ToString("F0")
                        + " maxVisibleCharacters=" + t.maxVisibleCharacters
                        + " textLen=" + (t.text != null ? t.text.Length : -1));

                    Transform p = rt.parent;
                    int depth = 0;
                    while (p != null && depth < 10)
                    {
                        RectTransform prt = p as RectTransform;
                        if (prt != null)
                        {
                            Vector3[] pc = new Vector3[4];
                            prt.GetWorldCorners(pc);
                            FaRtlPlugin.Log.LogInfo("[ESCDIAG] anc#" + depth + " '" + p.name
                                + "' w=" + prt.rect.width.ToString("F0")
                                + " worldMin=" + pc[0].x.ToString("F0")
                                + " worldMax=" + pc[2].x.ToString("F0")
                                + " worldCenterX=" + ((pc[0].x + pc[2].x) * 0.5f).ToString("F0"));
                        }
                        if (p == rootCanvas.transform) break;
                        p = p.parent;
                        depth++;
                    }

                    try
                    {
                        Text[] legacy = Resources.FindObjectsOfTypeAll<Text>();
                        for (int i = 0; i < legacy.Length; i++)
                        {
                            Text o = legacy[i];
                            if (o == null || o.text == null) continue;
                            if (o.text.IndexOf("ESC", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            if (!o.gameObject.activeInHierarchy) continue;
                            Vector3[] oc = new Vector3[4];
                            o.rectTransform.GetWorldCorners(oc);
                            FaRtlPlugin.Log.LogInfo("[ESCDIAG] LEGACY_TEXT '" + o.name
                                + "' w=" + o.rectTransform.rect.width.ToString("F0")
                                + " worldCenterX=" + ((oc[0].x + oc[2].x) * 0.5f).ToString("F0")
                                + " align=" + o.alignment
                                + " text='" + o.text.Substring(0, Math.Min(60, o.text.Length)).Replace("\n", "\\n") + "'");
                        }
                    }
                    catch { }
                }

                Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                Vector2 localPoint;
                Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rootRt, screenCenter, cam, out localPoint))
                {
                    Vector3 worldPoint = rootRt.TransformPoint(localPoint);
                    Vector3[] sc = new Vector3[4];
                    rt.GetWorldCorners(sc);
                    float curCenterX = (sc[0].x + sc[2].x) * 0.5f;
                    float dx = worldPoint.x - curCenterX;
                    if (Math.Abs(dx) > 0.5f)
                    {
                        Vector3 pos = rt.position;
                        pos.x += dx;
                        rt.position = pos;
                    }

                    if (!_escMesh3Logged)
                    {
                        _escMesh3Logged = true;
                        try { t.ForceMeshUpdate(true, true); } catch { }
                        TMP_TextInfo ti = t.textInfo;
                        if (ti != null && ti.meshInfo != null && ti.characterCount > 0)
                        {
                            float mnX = float.MaxValue, mxX = float.MinValue;
                            for (int k = 0; k < ti.characterCount; k++)
                            {
                                if (!ti.characterInfo[k].isVisible) continue;
                                int mi = ti.characterInfo[k].materialReferenceIndex;
                                if (mi < 0 || mi >= ti.meshInfo.Length) continue;
                                Vector3[] vv = ti.meshInfo[mi].vertices;
                                int vi = ti.characterInfo[k].vertexIndex;
                                if (vv == null || vi < 0 || vi + 3 >= vv.Length) continue;
                                for (int q = 0; q < 4; q++)
                                {
                                    if (vv[vi + q].x < mnX) mnX = vv[vi + q].x;
                                    if (vv[vi + q].x > mxX) mxX = vv[vi + q].x;
                                }
                            }
                            if (mxX > mnX)
                            {
                                Vector3 wmn = t.transform.TransformPoint(new Vector3(mnX, 0, 0));
                                Vector3 wmx = t.transform.TransformPoint(new Vector3(mxX, 0, 0));
                                FaRtlPlugin.Log.LogInfo("[ESCMESH3] meshLocalX=[" + mnX.ToString("F0") + "," + mxX.ToString("F0")
                                    + "] meshLocalCenterX=" + ((mnX + mxX) * 0.5f).ToString("F0")
                                    + " worldMeshCenterX=" + ((wmn.x + wmx.x) * 0.5f).ToString("F0")
                                    + " worldMeshMinX=" + wmn.x.ToString("F0")
                                    + " worldMeshMaxX=" + wmx.x.ToString("F0")
                                    + " rectCenterLocalX=" + t.rectTransform.rect.center.x.ToString("F0")
                                    + " worldRectCX=" + rt.position.x.ToString("F0"));
                            }
                        }
                    }
                }

                if (t.margin != Vector4.zero) t.margin = Vector4.zero;
                FaRtl.ForceCenterJustification(t);
                int raw = (int)t.alignment;
                int vert = raw & 0xFF00;
                if (vert == 0) vert = 0x0100;
                TextAlignmentOptions target = (TextAlignmentOptions)(vert | 2);
                if (t.alignment != target) t.alignment = target;
            }
            catch (Exception ex)
            {
                FaRtlPlugin.Log.LogError("[ESCDIAG] err: " + ex.Message);
            }
        }

        [HarmonyPatch(typeof(Canvas), "SendWillRenderCanvases")]
        [HarmonyPostfix]
        public static void CanvasSendWillRenderCanvasesPostfix()
        {
            try
            {
                if (_escPromptRef != null && _escPromptRef.gameObject != null
                    && _escPromptRef.gameObject.activeInHierarchy)
                {
                    CenterEscPromptWorld(_escPromptRef);
                }

                var all = Resources.FindObjectsOfTypeAll<TMP_Text>();
                for (int i = 0; i < all.Length; i++)
                {
                    var o = all[i];
                    if (o == null || o.gameObject == null || !o.gameObject.activeInHierarchy) continue;
                    if (!IsShortEscRtl(o)) continue;

                    if (_escScanLogCount < 20 && _escCenteredSet.Add(o))
                    {
                        _escScanLogCount++;
                        string s = o.text ?? "";
                        StringBuilder hx = new StringBuilder();
                        for (int k = 0; k < Math.Min(s.Length, 40); k++)
                            hx.Append(((int)s[k]).ToString("X4")).Append(' ');
                        FaRtlPlugin.Log.LogInfo("[ESCSCAN] '" + o.name
                            + "' parent='" + (o.transform.parent != null ? o.transform.parent.name : "null")
                            + "' len=" + s.Length + " hex=" + hx);
                    }

                    CenterEscPromptWorld(o);
                }
            }
            catch { }
        }

        private static RectTransform AsRectTransform(object obj)
        {
            if (obj == null) return null;
            RectTransform rt = obj as RectTransform;
            if (rt != null) return rt;
            GameObject go = obj as GameObject;
            if (go != null) return go.GetComponent<RectTransform>();
            Component comp = obj as Component;
            if (comp != null) return comp.GetComponent<RectTransform>();
            return null;
        }

        internal static bool TryGetDescBgLocalBounds(TMP_Text desc, out float bgMinX, out float bgMaxX)
        {
            bgMinX = 0f;
            bgMaxX = 0f;
            if (desc == null || !object.ReferenceEquals(desc, _gdDescObj)) return false;
            if (_gdDescBgRt == null || !_gdDescBgRt.gameObject.activeInHierarchy) return false;

            RectTransform textRt = desc.rectTransform;
            if (textRt == null) return false;

            _gdDescBgRt.GetWorldCorners(_bgCorners);
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 local = textRt.InverseTransformPoint(_bgCorners[i]);
                if (local.x < minX) minX = local.x;
                if (local.x > maxX) maxX = local.x;
            }
            if (maxX - minX <= 12f) return false;

            bgMinX = minX;
            bgMaxX = maxX;
            return true;
        }

        internal static void RecordDescShiftApplied(float bgMinX, float bgMaxX)
        {
            _lastShiftedBgMinX = bgMinX;
            _lastShiftedBgMaxX = bgMaxX;
        }

        private static void EnsureDescBgEnclosesText(TMP_Text desc)
        {
            try
            {
                if (desc == null || !object.ReferenceEquals(desc, _gdDescObj)) return;
                if (_gdDescBgRt == null || !desc.gameObject.activeInHierarchy || !_gdDescBgRt.gameObject.activeInHierarchy) return;
                if (desc.rectTransform == null) return;

                if (desc.transform.IsChildOf(_gdDescBgRt) &&
                    Math.Abs(desc.rectTransform.anchorMin.y - desc.rectTransform.anchorMax.y) > 0.01f)
                    return;

                desc.ForceMeshUpdate(true, true);

                TMP_TextInfo ti = desc.textInfo;
                if (ti == null || ti.characterInfo == null || ti.meshInfo == null) return;
                int charCount = Math.Min(ti.characterInfo.Length, ti.characterCount);
                if (ti.lineCount > 0 && ti.lineInfo != null && ti.lineCount <= ti.lineInfo.Length &&
                    ti.lineInfo[ti.lineCount - 1].lastCharacterIndex >= 0)
                {
                    charCount = Math.Min(ti.characterInfo.Length, ti.lineInfo[ti.lineCount - 1].lastCharacterIndex + 1);
                }
                if (charCount <= 0) return;

                float minTextY = float.MaxValue;
                float maxTextY = float.MinValue;
                for (int k = 0; k < charCount; k++)
                {
                    if (!ti.characterInfo[k].isVisible) continue;
                    int mi = ti.characterInfo[k].materialReferenceIndex;
                    if (mi < 0 || mi >= ti.meshInfo.Length) continue;
                    Vector3[] verts = ti.meshInfo[mi].vertices;
                    int vi = ti.characterInfo[k].vertexIndex;
                    if (verts == null || vi < 0 || vi + 3 >= verts.Length) continue;
                    for (int q = 0; q < 4; q++)
                    {
                        float vy = verts[vi + q].y;
                        if (vy < minTextY) minTextY = vy;
                        if (vy > maxTextY) maxTextY = vy;
                    }
                }
                if (maxTextY <= minTextY) return;

                _gdDescBgRt.GetWorldCorners(_bgCorners);
                float bgMinX = float.MaxValue, bgMaxX = float.MinValue;
                float bgMinY = float.MaxValue, bgMaxY = float.MinValue;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 local = desc.rectTransform.InverseTransformPoint(_bgCorners[i]);
                    if (local.x < bgMinX) bgMinX = local.x;
                    if (local.x > bgMaxX) bgMaxX = local.x;
                    if (local.y < bgMinY) bgMinY = local.y;
                    if (local.y > bgMaxY) bgMaxY = local.y;
                }
                if (bgMaxX - bgMinX <= 12f || bgMaxY - bgMinY <= 12f) return;

                float bottomPad = 4f;
                float neededBottomY = minTextY - bottomPad;
                if (neededBottomY >= bgMinY - 0.5f) return;

                Vector3 wOld = desc.rectTransform.TransformPoint(new Vector3(0f, bgMinY, 0f));
                Vector3 wNew = desc.rectTransform.TransformPoint(new Vector3(0f, neededBottomY, 0f));
                Vector3 bgLocalOld = _gdDescBgRt.InverseTransformPoint(wOld);
                Vector3 bgLocalNew = _gdDescBgRt.InverseTransformPoint(wNew);
                float localDeficit = Mathf.Clamp(bgLocalOld.y - bgLocalNew.y, 0f, 300f);
                if (localDeficit <= 0.5f) return;

                Vector3 savedDescWorldPos = desc.rectTransform.position;
                if (Math.Abs(_gdDescBgRt.anchorMin.y - _gdDescBgRt.anchorMax.y) < 0.01f)
                {
                    Vector2 sd = _gdDescBgRt.sizeDelta;
                    sd.y += localDeficit;
                    _gdDescBgRt.sizeDelta = sd;

                    Vector2 ap = _gdDescBgRt.anchoredPosition;
                    ap.y -= localDeficit * (1f - _gdDescBgRt.pivot.y);
                    _gdDescBgRt.anchoredPosition = ap;
                }
                else
                {
                    Vector2 om = _gdDescBgRt.offsetMin;
                    om.y -= localDeficit;
                    _gdDescBgRt.offsetMin = om;
                }

                if (desc.transform.IsChildOf(_gdDescBgRt))
                    desc.rectTransform.position = savedDescWorldPos;

                desc.SetVerticesDirty();
            }
            catch { }
        }

        // --- TextMeshPro (all game text goes through TMP_Text.text or SetText) ---
        private static string LocalizeCalorieUnit(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;

            int end = value.Length;
            while (end > 0 && char.IsWhiteSpace(value[end - 1]))
                end--;
            if (end < 3 || string.Compare(value, end - 3, "cal", 0, 3, StringComparison.OrdinalIgnoreCase) != 0)
                return value;

            int numberEnd = end - 3;
            while (numberEnd > 0 && char.IsWhiteSpace(value[numberEnd - 1]))
                numberEnd--;

            int numberStart = 0;
            while (numberStart < numberEnd && char.IsWhiteSpace(value[numberStart]))
                numberStart++;

            bool hasDigit = false;
            for (int i = numberStart; i < numberEnd; i++)
            {
                char c = value[i];
                if (char.IsDigit(c))
                    hasDigit = true;
                else if (c != ',' && c != '.' && c != '+' && c != '-' && c != '\u066B' && c != '\u066C')
                    return value;
            }
            if (!hasDigit) return value;

            return value.Substring(0, numberEnd) + " کالری" + value.Substring(end);
        }

        private static void AlignCalorieValueRight(TMP_Text text)
        {
            if (text == null) return;
            int vertical = ((int)text.alignment) & 0xFF00;
            if (vertical == 0) vertical = 0x0100;
            text.alignment = (TextAlignmentOptions)(vertical | 4);
        }

        [HarmonyPatch(typeof(TMP_Text), "text", MethodType.Setter)]
        [HarmonyPrefix]
        public static void TmpSetTextPrefix(TMP_Text __instance, ref string value)
        {
            string localized = LocalizeCalorieUnit(value);
            if (!string.Equals(value, localized, StringComparison.Ordinal))
            {
                value = localized;
                AlignCalorieValueRight(__instance);
            }
            bool fromTooltip = InHandleTooltip && HandleTooltipFrame == Time.frameCount;
            if (!fromTooltip && __instance != null)
                MouseTooltipNames.Remove(__instance);
            if (fromTooltip && __instance != null && IsTooltipDescObj(__instance) && FaRtl.ContainsArabic(value))
            {
                MouseTooltipNames.Remove(__instance);
                if (!__instance.enableWordWrapping) __instance.enableWordWrapping = true;
                __instance.alignment = TextAlignmentOptions.TopRight;
            }
            value = FaRtl.ShapeFor(__instance, value);
        }

        [HarmonyPatch(typeof(TMP_Text), "text", MethodType.Setter)]
        [HarmonyPostfix]
        public static void TmpSetTextPostfix(TMP_Text __instance, string value)
        {
            if (__instance == null) return;
            if (!FaRtl.ContainsRtl(value)) return;
            FlipAlignment(__instance);
            FixEscPromptLayout(__instance);
        }

        public static void TmpSetTextMethodPrefix(TMP_Text __instance, ref string sourceText)
        {
            string localized = LocalizeCalorieUnit(sourceText);
            if (!string.Equals(sourceText, localized, StringComparison.Ordinal))
            {
                sourceText = localized;
                AlignCalorieValueRight(__instance);
            }
            bool fromTooltip = InHandleTooltip && HandleTooltipFrame == Time.frameCount;
            if (!fromTooltip && __instance != null)
                MouseTooltipNames.Remove(__instance);
            if (fromTooltip && __instance != null && IsTooltipDescObj(__instance) && FaRtl.ContainsArabic(sourceText))
            {
                MouseTooltipNames.Remove(__instance);
                if (!__instance.enableWordWrapping) __instance.enableWordWrapping = true;
                __instance.alignment = TextAlignmentOptions.TopRight;
            }
            sourceText = FaRtl.ShapeFor(__instance, sourceText);
        }

        public static void TmpSetTextMethodPostfix(TMP_Text __instance, string sourceText)
        {
            if (__instance == null) return;
            if (!FaRtl.ContainsRtl(sourceText)) return;
            FlipAlignment(__instance);
            FixEscPromptLayout(__instance);
        }

        [HarmonyPatch(typeof(TMP_Text), "alignment", MethodType.Setter)]
        [HarmonyPrefix]
        public static void TmpSetAlignmentPrefix(TMP_Text __instance, ref TextAlignmentOptions value)
        {
            if (__instance == null) return;
            if (IsCursorHint(__instance))
            {
                value = TextAlignmentOptions.TopLeft;
                return;
            }
            if (IsEscLorePrompt(__instance))
            {
                int vert = ((int)value) & 0xFF00;
                if (vert == 0) vert = 0x0100;
                value = (TextAlignmentOptions)(vert | 2);
                return;
            }
            if (FaRtl.ContainsRtl(__instance.text))
            {
                value = FaRtl.FlipAlignmentOption(value);
            }
        }

        // --- Safe pre-parse wrap hooks (run BEFORE ParseInputText and SetArraySizes) ---
        public static void UguiRebuildPrefix(TMP_Text __instance, CanvasUpdate update)
        {
            if (update == CanvasUpdate.PreRender)
                FaRtl.PreWrapBeforeRebuild(__instance);
        }

        public static void WorldPreRenderObjectPrefix(TMP_Text __instance)
        {
            FaRtl.PreWrapBeforeRebuild(__instance);
        }

        // --- GenerateTextMesh Prefix: alignment + fontScale only (NEVER mutate m_text or call GetPreferredValues here) ---
        [HarmonyPatch(typeof(TextMeshProUGUI), "GenerateTextMesh")]
        [HarmonyPrefix]
        public static void UguiGeneratePrefix(TMP_Text __instance)
        {
            FaRtl.PrepareForGenerate(__instance);
        }

        [HarmonyPatch(typeof(TextMeshPro), "GenerateTextMesh")]
        [HarmonyPrefix]
        public static void WorldGeneratePrefix(TMP_Text __instance)
        {
            FaRtl.PrepareForGenerate(__instance);
        }

        // --- wrap-order, typewriter & hover box vertex alignment: runs after TMP computed its mesh ---
        [HarmonyPatch(typeof(TextMeshProUGUI), "GenerateTextMesh")]
        [HarmonyPostfix]
        public static void UguiGeneratePostfix(TMP_Text __instance)
        {
            if (!_genHookLogged) { _genHookLogged = true; FaRtlPlugin.Log.LogInfo("[RTLgen] UGUI GenerateTextMesh hook alive"); }
            FaRtl.FixWrappedLineOrder(__instance);
        }

        [HarmonyPatch(typeof(TextMeshPro), "GenerateTextMesh")]
        [HarmonyPostfix]
        public static void WorldGeneratePostfix(TMP_Text __instance)
        {
            if (!_genHookLogged) { _genHookLogged = true; FaRtlPlugin.Log.LogInfo("[RTLgen] world TMP GenerateTextMesh hook alive"); }
            FaRtl.FixWrappedLineOrder(__instance);
        }

        [HarmonyPatch(typeof(TMP_Text), "maxVisibleCharacters", MethodType.Setter)]
        [HarmonyPrefix]
        public static void TmpMaxVisiblePrefix(TMP_Text __instance, ref int value)
        {
            FaRtl.NoteTypewriter(__instance, ref value);
        }

        [HarmonyPatch(typeof(GlobalDark), "HandleTooltip")]
        [HarmonyPrefix]
        public static void GlobalDarkTooltipPrefix(object __instance)
        {
            InHandleTooltip = true;
            HandleTooltipFrame = Time.frameCount;
            try
            {
                if (_gdNameField == null) _gdNameField = AccessTools.Field(typeof(GlobalDark), "tooltipNameObj");
                if (_gdDescField == null) _gdDescField = AccessTools.Field(typeof(GlobalDark), "tooltipDescObj");

                TMP_Text name = _gdNameField != null ? _gdNameField.GetValue(__instance) as TMP_Text : null;
                TMP_Text desc = _gdDescField != null ? _gdDescField.GetValue(__instance) as TMP_Text : null;

                if (name != null)
                {
                    _gdNameObj = name;
                    MouseTooltipNames.Add(name);
                }

                if (desc != null)
                {
                    _gdDescObj = desc;
                    if (!_origDescWrapCaptured)
                    {
                        _origDescWrapCaptured = true;
                        _origDescWrapValue = desc.enableWordWrapping;
                    }
                    MouseTooltipNames.Remove(desc);
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(GlobalDark), "HandleTooltip")]
        [HarmonyPostfix]
        public static void GlobalDarkTooltipPostfix(object __instance)
        {
            try
            {
                if (_gdNameField == null) _gdNameField = AccessTools.Field(typeof(GlobalDark), "tooltipNameObj");
                if (_gdDescField == null) _gdDescField = AccessTools.Field(typeof(GlobalDark), "tooltipDescObj");

                TMP_Text name = _gdNameField != null ? _gdNameField.GetValue(__instance) as TMP_Text : null;
                TMP_Text desc = _gdDescField != null ? _gdDescField.GetValue(__instance) as TMP_Text : null;
                object descBgRaw = _gdDescriptionBackgroundField != null ? _gdDescriptionBackgroundField.GetValue(__instance) : null;
                _gdDescBgRt = AsRectTransform(descBgRaw);

                if (name != null)
                {
                    _gdNameObj = name;
                    MouseTooltipNames.Add(name);
                    if (FaRtl.ContainsRtl(name.text) && name.enableWordWrapping)
                        name.enableWordWrapping = false;
                    name.alignment = TextAlignmentOptions.TopLeft;
                }

                if (desc != null)
                {
                    _gdDescObj = desc;
                    if (string.IsNullOrEmpty(desc.text))
                    {
                        MouseTooltipNames.Remove(desc);
                        if (_origDescWrapCaptured)
                            desc.enableWordWrapping = _origDescWrapValue;
                        _lastShiftedBgMinX = float.NaN;
                        _lastShiftedBgMaxX = float.NaN;
                    }
                    else if (!FaRtl.ContainsRtl(desc.text))
                    {
                        MouseTooltipNames.Add(desc);
                        if (desc.enableWordWrapping) desc.enableWordWrapping = false;
                        desc.alignment = TextAlignmentOptions.TopLeft;
                        _lastShiftedBgMinX = float.NaN;
                        _lastShiftedBgMaxX = float.NaN;
                    }
                    else
                    {
                        MouseTooltipNames.Remove(desc);
                        if (!desc.enableWordWrapping) desc.enableWordWrapping = true;
                        desc.alignment = TextAlignmentOptions.TopRight;
                        FaRtl.PreWrapBeforeRebuild(desc);
                        if (desc.rectTransform != null)
                            LayoutRebuilder.ForceRebuildLayoutImmediate(desc.rectTransform);
                        FaRtl.PreWrapBeforeRebuild(desc);
                        desc.SetLayoutDirty();
                        desc.SetVerticesDirty();
                        EnsureDescBgEnclosesText(desc);

                        float bgMinX, bgMaxX;
                        if (TryGetDescBgLocalBounds(desc, out bgMinX, out bgMaxX))
                        {
                            if (float.IsNaN(_lastShiftedBgMaxX) ||
                                Math.Abs(bgMaxX - _lastShiftedBgMaxX) > 0.5f ||
                                Math.Abs(bgMinX - _lastShiftedBgMinX) > 0.5f)
                            {
                                desc.SetVerticesDirty();
                            }
                        }
                        else
                        {
                            _lastShiftedBgMinX = float.NaN;
                            _lastShiftedBgMaxX = float.NaN;
                        }
                    }
                }
            }
            catch { }
            finally
            {
                InHandleTooltip = false;
            }
        }

        private static void FlipAlignment(TMP_Text t)
        {
            try
            {
                if (t == null) return;
                if (IsCursorHint(t))
                {
                    t.alignment = TextAlignmentOptions.TopLeft;
                    return;
                }
                TextAlignmentOptions flipped = FaRtl.FlipAlignmentOption(t.alignment);
                if (flipped != t.alignment)
                    t.alignment = flipped;
            }
            catch { }
        }

        // --- Legacy UnityEngine.UI.Text ---
        [HarmonyPatch(typeof(Text), "text", MethodType.Setter)]
        [HarmonyPrefix]
        public static void UiTextSetTextPrefix(ref string value)
        {
            value = FaRtl.Shape(value);
        }

        [HarmonyPatch(typeof(Text), "text", MethodType.Setter)]
        [HarmonyPostfix]
        public static void UiTextSetTextPostfix(Text __instance, string value)
        {
            if (!FaRtl.ContainsArabic(value)) return;
            try
            {
                if (__instance.alignment == TextAnchor.MiddleLeft) __instance.alignment = TextAnchor.MiddleRight;
                else if (__instance.alignment == TextAnchor.UpperLeft) __instance.alignment = TextAnchor.UpperRight;
                else if (__instance.alignment == TextAnchor.LowerLeft) __instance.alignment = TextAnchor.LowerRight;
            }
            catch { }
        }
    }

    internal static class FaRtl
    {
        private static bool _forcingEscMeshUpdate;
        private static readonly char[] LineSplit = { '\n' };

        private static FieldInfo FindTmpField(string name)
        {
            try
            {
                return typeof(TMP_Text).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            catch
            {
                return null;
            }
        }

        private static object ResolveInputSourceTextString(FieldInfo f)
        {
            if (f == null || !f.FieldType.IsEnum) return null;
            try
            {
                string[] names = Enum.GetNames(f.FieldType);
                for (int i = 0; i < names.Length; i++)
                {
                    if (names[i] == "TextString" || names[i] == "Text")
                        return Enum.Parse(f.FieldType, names[i]);
                }
            }
            catch { }
            return null;
        }

        private static readonly FieldInfo _fText = FindTmpField("m_text");
        internal static readonly FieldInfo _fHorizAlign = FindTmpField("m_HorizontalAlignment");
        private static readonly FieldInfo _fTextAlign = FindTmpField("m_textAlignment");
        internal static readonly FieldInfo _fLineJustif = FindTmpField("m_lineJustification");
        private static readonly FieldInfo _fFontSize = FindTmpField("m_fontSize");
        private static readonly FieldInfo _fFontSizeMax = FindTmpField("m_fontSizeMax");
        private static readonly FieldInfo _fMargin = FindTmpField("m_margin");
        private static readonly FieldInfo _fHavePropsChanged = FindTmpField("m_havePropertiesChanged");
        private static readonly FieldInfo _fInputParsingReq = FindTmpField("m_isInputParsingRequired");
        private static readonly FieldInfo _fBackingStringDirty = FindTmpField("m_IsTextBackingStringDirty");
        private static readonly FieldInfo _fInputSource = FindTmpField("m_inputSource");
        private static readonly FieldInfo _fPrefWidthDirty = FindTmpField("m_isPreferredWidthDirty");
        private static readonly FieldInfo _fPrefHeightDirty = FindTmpField("m_isPreferredHeightDirty");
        private static readonly FieldInfo _fIsAutoSizeSet = FindTmpField("m_IsAutoSizePointSizeSet");
        private static readonly object _inputSourceTextStringVal = ResolveInputSourceTextString(_fInputSource);

        public static bool ContainsArabic(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '\u0600' && c <= '\u06FF' && !IsFormattingRemoval(c) && !(c >= '\u06F0' && c <= '\u06F9'))
                    return true;
                if (c >= '\u0750' && c <= '\u077F') return true;
            }
            return false;
        }

        public static bool ContainsRtl(string s)
        {
            return ContainsArabic(s) || HasPresentationForms(s);
        }

        public static TextAlignmentOptions FlipAlignmentOption(TextAlignmentOptions a)
        {
            int raw = (int)a;
            if (raw == 65535) return a;
            int horiz = raw & 0xFF;
            if (horiz == 1 || horiz == 8 || horiz == 16)
            {
                int vert = raw & 0xFF00;
                if (vert == 0) vert = 0x0200;
                TextAlignmentOptions candidate = (TextAlignmentOptions)(vert | 4);
                if (Enum.IsDefined(typeof(TextAlignmentOptions), candidate))
                    return candidate;
            }
            return a;
        }

        public static string Shape(string s)
        {
            int[] starts;
            return ShapeCore(s, out starts);
        }

        public static string ShapeFor(TMP_Text target, string s)
        {
            State existing = null;
            bool hadState = target != null && _states.TryGetValue(target, out existing);

            if (hadState && existing.RawSource == s && existing.Visual != null)
            {
                ApplyFontScale(target, existing, 0.92f);
                existing.NeedsFix = true;
                if (target != null && !existing.IsInputField && !target.enableAutoSizing &&
                    !Patches.IsCursorHint(target) && !Patches.IsTooltipNameObj(target) &&
                    !string.IsNullOrEmpty(existing.Logical) && !HasPresentationForms(existing.Logical))
                {
                    float curWrapW = GetWrapWidthIfEligible(target);
                    if (curWrapW > 48f &&
                        (Math.Abs(curWrapW - existing.WrappedForWidth) > 2f ||
                         Math.Abs(existing.AppliedFontSize - existing.WrappedForFontSize) > 0.1f))
                    {
                        int[] newStarts;
                        string newVisual = ShapeCoreWrapped(target, existing.Logical, curWrapW, out newStarts);
                        existing.Visual = newVisual;
                        existing.ParaStarts = newStarts;
                        existing.WrappedForWidth = curWrapW;
                        existing.WrappedForFontSize = existing.AppliedFontSize;
                        existing.NeedsFix = true;
                    }
                }
                return existing.Visual;
            }

            string logicalNorm = FixCompoundOrder(s);
            float origSize = -1f;
            float origMax = -1f;
            if (target != null)
            {
                if (hadState && existing.OriginalFontSize > 0f)
                {
                    if (existing.AppliedFontSize > 0f && Math.Abs(target.fontSize - existing.AppliedFontSize) > 0.1f)
                        origSize = target.fontSize;
                    else
                        origSize = existing.OriginalFontSize;
                }
                else
                {
                    origSize = target.fontSize;
                }

                if (hadState && existing.OriginalFontSizeMax > 0f)
                {
                    if (existing.AppliedFontSizeMax > 0f && Math.Abs(target.fontSizeMax - existing.AppliedFontSizeMax) > 0.1f)
                        origMax = target.fontSizeMax;
                    else
                        origMax = existing.OriginalFontSizeMax;
                }
                else
                {
                    origMax = target.fontSizeMax;
                }
            }

            if (string.IsNullOrEmpty(logicalNorm) || (!ContainsArabic(logicalNorm) && !HasPresentationForms(logicalNorm)))
            {
                if (hadState && target != null && existing.OriginalFontSize > 0f)
                {
                    target.fontSize = existing.OriginalFontSize;
                    if (target.enableAutoSizing && existing.OriginalFontSizeMax > 0f)
                        target.fontSizeMax = existing.OriginalFontSizeMax;
                }
                if (target != null) _states.Remove(target);
                return logicalNorm;
            }

            bool isInputField = hadState ? existing.IsInputField : CheckIsInputField(target);
            State st = null;
            if (target != null)
            {
                st = new State
                {
                    RawSource = s,
                    Logical = logicalNorm,
                    NeedsFix = true,
                    OriginalFontSize = origSize,
                    OriginalFontSizeMax = origMax,
                    IsInputField = isInputField,
                    HasOrigMargin = hadState && existing.HasOrigMargin,
                    OrigMargin = hadState ? existing.OrigMargin : target.margin
                };
                ApplyFontScale(target, st, 0.92f);
            }

            int[] paraStarts;
            float wrapW = -1f;
            string visual;
            if (target != null && !isInputField && !target.enableAutoSizing &&
                !Patches.IsCursorHint(target) && !Patches.IsTooltipNameObj(target))
            {
                wrapW = GetWrapWidthIfEligible(target);
            }

            if (wrapW > 48f && !HasPresentationForms(logicalNorm))
            {
                visual = ShapeCoreWrapped(target, logicalNorm, wrapW, out paraStarts);
            }
            else
            {
                wrapW = -1f;
                visual = ShapeCore(logicalNorm, out paraStarts);
            }

            if (visual == s && !HasPresentationForms(s))
            {
                if (hadState && target != null && existing.OriginalFontSize > 0f)
                {
                    target.fontSize = existing.OriginalFontSize;
                    if (target.enableAutoSizing && existing.OriginalFontSizeMax > 0f)
                        target.fontSizeMax = existing.OriginalFontSizeMax;
                }
                if (target != null) _states.Remove(target);
                return visual;
            }

            if (target != null && st != null)
            {
                st.Visual = visual;
                st.ParaStarts = paraStarts;
                st.WrappedForWidth = wrapW;
                st.WrappedForFontSize = wrapW > 48f ? st.AppliedFontSize : -1f;
                _states.Remove(target);
                _states.Add(target, st);
            }

            if (_loggedTexts.Count < 60 && _loggedTexts.Add(visual))
                FaRtlPlugin.Log.LogInfo("[RTLset] shaped len=" + visual.Length + " start=" + visual.Substring(0, Math.Min(40, visual.Length)));

            return visual;
        }

        private static bool CheckIsInputField(TMP_Text target)
        {
            try { return target != null && target.GetComponentInParent<TMP_InputField>() != null; }
            catch { return false; }
        }

        private static float GetWrapWidthIfEligible(TMP_Text t)
        {
            if (t == null || !t.enableWordWrapping || !t.isActiveAndEnabled || t.font == null) return -1f;
            RectTransform rt = t.rectTransform;
            if (rt == null) return -1f;
            Rect rect = rt.rect;
            Vector4 m = t.margin;
            float availW = rect.width - m.x - m.z;
            if (availW <= 48f) return -1f;
            try
            {
                ContentSizeFitter csf = t.GetComponent<ContentSizeFitter>();
                if (csf != null && csf.horizontalFit != ContentSizeFitter.FitMode.Unconstrained)
                    return -1f;
            }
            catch { }
            return availW;
        }

        private static void ApplyFontScale(TMP_Text target, State st, float scale)
        {
            if (target == null || st == null || st.OriginalFontSize <= 0f) return;
            float scaledSize = st.OriginalFontSize * scale;
            st.AppliedFontSize = scaledSize;
            if (Math.Abs(target.fontSize - scaledSize) > 0.01f)
                target.fontSize = scaledSize;

            if (target.enableAutoSizing && st.OriginalFontSizeMax > 0f)
            {
                float scaledMax = st.OriginalFontSizeMax * scale;
                st.AppliedFontSizeMax = scaledMax;
                if (Math.Abs(target.fontSizeMax - scaledMax) > 0.01f)
                    target.fontSizeMax = scaledMax;
            }
        }

        private static void SetFontScaleDirect(TMP_Text target, State st, float scale)
        {
            if (target == null || st == null || st.OriginalFontSize <= 0f) return;
            float scaledSize = st.OriginalFontSize * scale;
            st.AppliedFontSize = scaledSize;
            if (!target.enableAutoSizing)
            {
                if (Math.Abs(target.fontSize - scaledSize) > 0.01f)
                {
                    if (_fFontSize != null) _fFontSize.SetValue(target, scaledSize);
                    else target.fontSize = scaledSize;
                    if (_fHavePropsChanged != null) _fHavePropsChanged.SetValue(target, true);
                    if (_fPrefWidthDirty != null) _fPrefWidthDirty.SetValue(target, true);
                    if (_fPrefHeightDirty != null) _fPrefHeightDirty.SetValue(target, true);
                }
            }
            else if (st.OriginalFontSizeMax > 0f)
            {
                float scaledMax = st.OriginalFontSizeMax * scale;
                st.AppliedFontSizeMax = scaledMax;
                if (Math.Abs(target.fontSizeMax - scaledMax) > 0.01f)
                {
                    if (_fFontSizeMax != null) _fFontSizeMax.SetValue(target, scaledMax);
                    else target.fontSizeMax = scaledMax;
                    if (_fHavePropsChanged != null) _fHavePropsChanged.SetValue(target, true);
                    if (_fPrefWidthDirty != null) _fPrefWidthDirty.SetValue(target, true);
                    if (_fPrefHeightDirty != null) _fPrefHeightDirty.SetValue(target, true);
                }
            }
        }

        private static void SetRawTextDirect(TMP_Text target, string visual)
        {
            if (target == null) return;
            if (_fText != null)
            {
                _fText.SetValue(target, visual);
                MarkNeedsReparse(target);
            }
            else
            {
                target.text = visual;
            }
        }

        private static void MarkNeedsReparse(TMP_Text target)
        {
            if (target == null) return;
            if (_fBackingStringDirty != null) _fBackingStringDirty.SetValue(target, false);
            if (_fInputSource != null && _inputSourceTextStringVal != null) _fInputSource.SetValue(target, _inputSourceTextStringVal);
            if (_fInputParsingReq != null) _fInputParsingReq.SetValue(target, true);
            if (_fHavePropsChanged != null) _fHavePropsChanged.SetValue(target, true);
            if (_fPrefWidthDirty != null) _fPrefWidthDirty.SetValue(target, true);
            if (_fPrefHeightDirty != null) _fPrefHeightDirty.SetValue(target, true);
        }

        private static void SetMarginDirect(TMP_Text target, Vector4 margin)
        {
            if (target == null || (target.margin - margin).sqrMagnitude <= 0.25f) return;
            if (_fMargin != null)
            {
                _fMargin.SetValue(target, margin);
                if (_fHavePropsChanged != null) _fHavePropsChanged.SetValue(target, true);
                if (_fPrefWidthDirty != null) _fPrefWidthDirty.SetValue(target, true);
                if (_fPrefHeightDirty != null) _fPrefHeightDirty.SetValue(target, true);
            }
            else
            {
                target.margin = margin;
            }
        }

        public static void ForceCenterJustification(TMP_Text t)
        {
            if (t == null) return;
            if (_fLineJustif != null)
            {
                try
                {
                    int cur = Convert.ToInt32(_fLineJustif.GetValue(t));
                    if (cur != 2)
                        _fLineJustif.SetValue(t, Enum.ToObject(_fLineJustif.FieldType, 2));
                }
                catch { }
            }
            if (_fHorizAlign != null)
            {
                try
                {
                    int cur = Convert.ToInt32(_fHorizAlign.GetValue(t));
                    if (cur != 2)
                        _fHorizAlign.SetValue(t, Enum.ToObject(_fHorizAlign.FieldType, 2));
                }
                catch { }
            }
        }

        internal static int CenterValueFor(FieldInfo f)
        {
            if (f == null) return -1;
            Type ft = f.FieldType;
            if (!ft.IsEnum) return -1;
            foreach (string name in Enum.GetNames(ft))
            {
                if (name == "Center")
                    return Convert.ToInt32(Enum.Parse(ft, name));
            }
            return -1;
        }

        private static void ApplyAlignmentDirect(TMP_Text t)
        {
            if (t == null) return;
            TextAlignmentOptions targetAlign;
            if (Patches.IsCursorHint(t))
            {
                targetAlign = TextAlignmentOptions.TopLeft;
            }
            else if (Patches.IsEscLorePrompt(t))
            {
                int vert = ((int)t.alignment) & 0xFF00;
                if (vert == 0) vert = 0x0100;
                targetAlign = (TextAlignmentOptions)(vert | 2);
                int ljC = CenterValueFor(_fLineJustif);
                if (_fLineJustif != null && ljC >= 0)
                    _fLineJustif.SetValue(t, Enum.ToObject(_fLineJustif.FieldType, ljC));

                int haC = CenterValueFor(_fHorizAlign);
                if (_fHorizAlign != null && haC >= 0)
                    _fHorizAlign.SetValue(t, Enum.ToObject(_fHorizAlign.FieldType, haC));

                t.alignment = targetAlign;
                if (!_forcingEscMeshUpdate)
                {
                    _forcingEscMeshUpdate = true;
                    try
                    {
                        t.ForceMeshUpdate(true, true);
                    }
                    finally
                    {
                        _forcingEscMeshUpdate = false;
                    }
                }
            }
            else if (ContainsRtl(t.text))
            {
                targetAlign = FlipAlignmentOption(t.alignment);
            }
            else
            {
                return;
            }

            if (targetAlign != t.alignment)
            {
                if (_fTextAlign != null)
                {
                    _fTextAlign.SetValue(t, targetAlign);
                    if (_fHorizAlign != null)
                    {
                        try
                        {
                            int horiz = ((int)targetAlign) & 0xFF;
                            _fHorizAlign.SetValue(t, Enum.ToObject(_fHorizAlign.FieldType, horiz));
                        }
                        catch { }
                    }
                    if (_fLineJustif != null)
                    {
                        try
                        {
                            int horiz = ((int)targetAlign) & 0xFF;
                            _fLineJustif.SetValue(t, Enum.ToObject(_fLineJustif.FieldType, horiz));
                        }
                        catch { }
                    }
                }
                else
                {
                    t.alignment = targetAlign;
                }
            }
            else if (!Patches.IsCursorHint(t) && !Patches.IsEscLorePrompt(t) && ContainsRtl(t.text) && _fLineJustif != null)
            {
                try
                {
                    int curJust = Convert.ToInt32(_fLineJustif.GetValue(t));
                    if (curJust == 1 || curJust == 8 || curJust == 16)
                        _fLineJustif.SetValue(t, Enum.ToObject(_fLineJustif.FieldType, 4));
                }
                catch { }
            }
        }

        private static string ShapeSingleLine(string logicalLine)
        {
            string clean = SpaceBeforePunct.Replace(logicalLine, "$1").TrimEnd();
            string processed = ProcessLine(clean);
            processed = PadSpriteTags(processed);
            return LeadPunctSpace.Replace(processed, "$1");
        }

        private static string ShapeCore(string s, out int[] paraStarts)
        {
            paraStarts = null;
            if (string.IsNullOrEmpty(s)) return s;
            if (HasPresentationForms(s))
            {
                paraStarts = GetParagraphStarts(s);
                return s;
            }
            if (!ContainsArabic(s)) return s;

            if (s.IndexOf('\r') >= 0) s = s.Replace("\r", "");
            s = BlankLineRuns.Replace(s, "\n");
            s = TrimTrailingEmptyLinesRaw(s);
            s = NormalizeMultilineTags(s);

            string[] lines = s.Split(LineSplit);
            int activeCount = lines.Length;
            while (activeCount > 1 && IsVisuallyEmptyLine(lines[activeCount - 1]))
                activeCount--;

            paraStarts = new int[activeCount];
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < activeCount; i++)
            {
                if (i > 0) sb.Append('\n');
                paraStarts[i] = sb.Length;
                sb.Append(ShapeSingleLine(lines[i]));
            }
            return sb.ToString();
        }

        private static string ShapeCoreWrapped(TMP_Text target, string logicalNorm, float availW, out int[] paraStarts)
        {
            paraStarts = null;
            if (string.IsNullOrEmpty(logicalNorm)) return logicalNorm;
            if (HasPresentationForms(logicalNorm) || !ContainsArabic(logicalNorm))
                return ShapeCore(logicalNorm, out paraStarts);

            string s = logicalNorm;
            if (s.IndexOf('\r') >= 0) s = s.Replace("\r", "");
            s = BlankLineRuns.Replace(s, "\n");
            s = TrimTrailingEmptyLinesRaw(s);
            s = NormalizeMultilineTags(s);

            string[] origLines = s.Split(LineSplit);
            int activeCount = origLines.Length;
            while (activeCount > 1 && IsVisuallyEmptyLine(origLines[activeCount - 1]))
                activeCount--;

            float maxLineW = availW > 54f ? Math.Min(availW - 4f, availW * 0.985f) : availW;
            List<string> wrappedLogicalLines = new List<string>(activeCount + 4);
            for (int i = 0; i < activeCount; i++)
            {
                WrapLogicalParagraph(target, origLines[i], maxLineW, wrappedLogicalLines);
            }

            if (wrappedLogicalLines.Count == 0)
                return ShapeCore(logicalNorm, out paraStarts);

            string balanced = NormalizeMultilineTags(string.Join("\n", wrappedLogicalLines.ToArray()));
            string[] finalLines = balanced.Split(LineSplit);
            int finalCount = finalLines.Length;
            while (finalCount > 1 && IsVisuallyEmptyLine(finalLines[finalCount - 1]))
                finalCount--;

            paraStarts = new int[finalCount];
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < finalCount; i++)
            {
                if (i > 0) sb.Append('\n');
                paraStarts[i] = sb.Length;
                sb.Append(ShapeSingleLine(finalLines[i]));
            }
            return sb.ToString();
        }

        private static void WrapLogicalParagraph(TMP_Text target, string para, float maxLineW, List<string> outLines)
        {
            if (string.IsNullOrEmpty(para))
            {
                outLines.Add("");
                return;
            }
            if (!ContainsArabic(para))
            {
                outLines.Add(para);
                return;
            }

            string clean = SpaceBeforePunct.Replace(para, "$1").TrimEnd();
            if (clean.Length == 0)
            {
                outLines.Add("");
                return;
            }

            if (MeasureLineWidth(target, clean) <= maxLineW)
            {
                outLines.Add(clean);
                return;
            }

            int start = 0;
            int safety = 0;
            string prefixTags = "";
            while (start < clean.Length && safety++ < 128)
            {
                while (start < clean.Length && (clean[start] == ' ' || clean[start] == '\t'))
                    start++;
                if (start >= clean.Length) break;

                string rem = clean.Substring(start);
                if (MeasureLineWidth(target, prefixTags + rem) <= maxLineW)
                {
                    outLines.Add(rem);
                    break;
                }

                List<int> breaks = CollectBreakIndices(clean, start);
                int cutPos = -1;
                if (breaks.Count > 0)
                {
                    int lo = 0;
                    int hi = breaks.Count - 1;
                    while (lo <= hi)
                    {
                        int mid = lo + ((hi - lo) >> 1);
                        string cand = clean.Substring(start, breaks[mid] - start);
                        if (MeasureLineWidth(target, prefixTags + cand) <= maxLineW)
                        {
                            cutPos = breaks[mid];
                            lo = mid + 1;
                        }
                        else
                        {
                            hi = mid - 1;
                        }
                    }
                }

                if (cutPos > start)
                {
                    string chunk = clean.Substring(start, cutPos - start).TrimEnd(' ', '\t');
                    outLines.Add(chunk);
                    prefixTags = TrackActiveOpenTags(prefixTags, chunk);
                    start = cutPos + 1;
                }
                else
                {
                    int tokenEnd = breaks.Count > 0 ? breaks[0] : clean.Length;
                    int charCut = FindSafeCharCut(target, prefixTags, clean, start, tokenEnd, maxLineW);
                    if (charCut <= start) charCut = tokenEnd;
                    string chunk = clean.Substring(start, charCut - start);
                    outLines.Add(chunk);
                    prefixTags = TrackActiveOpenTags(prefixTags, chunk);
                    start = charCut;
                }
            }
        }

        private static float MeasureLineWidth(TMP_Text target, string logicalLine)
        {
            string shaped = ShapeSingleLine(logicalLine);
            if (string.IsNullOrEmpty(shaped)) return 0f;
            Vector2 pref = target.GetPreferredValues(shaped, 100000f, 100000f);
            return pref.x;
        }

        private static List<int> CollectBreakIndices(string s, int start)
        {
            List<int> breaks = new List<int>();
            bool seenVisibleText = false;
            int i = start;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '<')
                {
                    int close = s.IndexOf('>', i);
                    if (close > i)
                    {
                        if (i + 7 <= s.Length &&
                            string.Compare(s, i, "<sprite", 0, 7, StringComparison.OrdinalIgnoreCase) == 0)
                        {
                            seenVisibleText = true;
                        }
                        i = close + 1;
                        continue;
                    }
                }

                if (c == '(')
                {
                    int rp = s.IndexOf(')', i + 1);
                    if (rp > i + 1 && rp - i <= 32)
                    {
                        string inner = s.Substring(i + 1, rp - i - 1);
                        if (!ContainsArabic(inner) && inner.IndexOf('\n') < 0)
                        {
                            seenVisibleText = true;
                            i = rp + 1;
                            continue;
                        }
                    }
                }

                if (c == ' ' || c == '\t')
                {
                    int nextVis = i + 1;
                    while (nextVis < s.Length && (s[nextVis] == ' ' || s[nextVis] == '\t'))
                        nextVis++;
                    if (seenVisibleText && nextVis < s.Length && !IsStandalonePunct(s[nextVis]))
                    {
                        breaks.Add(i);
                    }
                    i = nextVis;
                    continue;
                }

                seenVisibleText = true;
                i++;
            }
            return breaks;
        }

        private static bool IsStandalonePunct(char c)
        {
            switch (c)
            {
                case '.': case ',': case '!': case '?': case ':': case ';':
                case '\u061F': case '\u060C': case '\u061B': case '\u2026':
                    return true;
                default:
                    return false;
            }
        }

        private static int FindSafeCharCut(TMP_Text target, string prefixTags, string s, int start, int end, float maxLineW)
        {
            int lo = start + 1;
            int hi = end - 1;
            int best = start + 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int safeMid = mid;
                int lastLt = s.LastIndexOf('<', safeMid - 1);
                int lastGt = s.LastIndexOf('>', safeMid - 1);
                if (lastLt >= start && lastLt > lastGt) safeMid = lastLt;
                if (safeMid <= start)
                {
                    lo = mid + 1;
                    continue;
                }

                string cand = s.Substring(start, safeMid - start);
                if (MeasureLineWidth(target, prefixTags + cand) <= maxLineW)
                {
                    best = safeMid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return best;
        }

        private static string TrackActiveOpenTags(string currentPrefix, string chunk)
        {
            string combined = string.IsNullOrEmpty(currentPrefix) ? chunk : (currentPrefix + chunk);
            if (combined.IndexOf('<') < 0) return "";

            List<OpenTagEntry> open = new List<OpenTagEntry>();
            string activeAlpha = null;
            MatchCollection matches = TagRegex.Matches(combined);
            for (int i = 0; i < matches.Count; i++)
            {
                string tag = matches[i].Value;
                string name = TagName(tag);
                if (name == "alpha")
                {
                    if (tag.Length > 1 && tag[1] == '/') continue;
                    activeAlpha = IsOpaqueAlphaTag(tag) ? null : tag;
                    continue;
                }
                if (tag.Length > 1 && tag[1] == '/')
                {
                    for (int k = open.Count - 1; k >= 0; k--)
                    {
                        if (open[k].Name == name)
                        {
                            open.RemoveRange(k, open.Count - k);
                            break;
                        }
                    }
                }
                else if (!IsSelfClosing(name) && !tag.EndsWith("/>"))
                {
                    if (open.Count >= 8)
                    {
                        for (int k = open.Count - 1; k >= 0; k--)
                        {
                            if (open[k].Name == name)
                            {
                                open.RemoveAt(k);
                                break;
                            }
                        }
                    }
                    open.Add(new OpenTagEntry { Name = name, OpenTag = tag });
                }
            }

            if (open.Count == 0 && activeAlpha == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int k = 0; k < open.Count; k++) sb.Append(open[k].OpenTag);
            if (activeAlpha != null) sb.Append(activeAlpha);
            return sb.ToString();
        }

        private static readonly Regex TrailingBrRegex = new Regex(
            "(?:<br\\s*/?>|[ \\t\\n])+$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string TrimTrailingEmptyLinesRaw(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = s.TrimEnd(' ', '\t', '\n');
            if (s.IndexOf("<br", StringComparison.OrdinalIgnoreCase) >= 0)
                s = TrailingBrRegex.Replace(s, "").TrimEnd(' ', '\t', '\n');
            return s;
        }

        private static bool IsVisuallyEmptyLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return true;
            if (line.IndexOf("<sprite", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            string stripped = TagRegex.Replace(line, "");
            return string.IsNullOrEmpty(stripped.Trim());
        }

        // --- Compound English [Adjective] [Noun] concatenation -> Persian [Noun] [Adjective] ---

        private static readonly Regex LayerCompoundRegex = new Regex(
            "((?:<[^<>\\n]+>)*)" +
            "(" +
                "\u0645\u0647[ \\t]+\u0622\u0644\u0648\u062F|" +               // مه آلود
                "\u0633\u06CC\u0644[ \\t]+\u0632\u062F\u0647|" +                // سیل زده
                "\u062D\u0634\u0631\u0647[ \\t]+\u0632\u062F\u0647|" +          // حشره زده
                "\u062F\u0644[ \\t]+\u06AF\u06CC\u0631|" +                      // دل گیر
                "\u0645\u0646\u062C\u0645\u062F\u06A9\u0646\u0646\u062F\u0647|" + // منجمدکننده
                "\u062E\u0648\u0631\u0634\u06CC\u062F\u0632\u062F\u0647|" +     // خورشیدزده
                "\u067E\u0631\u0627\u06A9\u0633\u06CC\u0698\u0646|" +           // پراکسیژن
                "\u0646\u0627\u067E\u0627\u06CC\u062F\u0627\u0631|" +           // ناپایدار
                "\u062F\u0631\u062E\u0634\u0627\u0646|" +                       // درخشان
                "\u0627\u0633\u062A\u0631\u06CC\u0644|" +                       // استریل
                "\u0628\u0627\u0631\u0627\u0646\u06CC|" +                       // بارانی
                "\u06CC\u0648\u0646\u06CC\u0632\u0647|" +                       // یونیزه
                "\u067E\u0627\u06CC\u062F\u0627\u0631|" +                       // پایدار
                "\u0633\u0648\u0632\u0627\u0646|" +                             // سوزان
                "\u0632\u06CC\u0628\u0627|" +                                   // زیبا
                "\u062E\u0634\u06A9|" +                                         // خشک
                "\u06AF\u0631\u0645|" +                                         // گرم
                "\u0633\u0631\u062F|" +                                         // سرد
                "\u063A\u0646\u06CC" +                                          // غنی
            ")" +
            "((?:</[^<>\\n]+>)*)" +
            "([ \\t]+)" +
            "((?:<[^<>\\n]+>)*)" +
            "(" +
                "\u0633\u0631\u0632\u0645\u06CC\u0646[ \\t]+\u0647\u0627\u06CC[ \\t]+\u0633\u0646\u06AF\u0631\u06CC\u0632\u0647[ \\t]+\u0627\u06CC[ \\t]+\u0639\u0645\u06CC\u0642[ \\t]+\u062A\u0631|" + // سرزمین های سنگریزه ای عمیق تر
                "\u0633\u0631\u0632\u0645\u06CC\u0646[ \\t]+\u0647\u0627\u06CC[ \\t]+\u0633\u0646\u06AF\u0631\u06CC\u0632\u0647[ \\t]+\u0627\u06CC|" + // سرزمین های سنگریزه ای
                "\u062F\u0647\u0627\u0646\u0647[ \\t]+\u0647\u0627\u06CC[ \\t]+\u0632\u0645\u06CC\u0646[ \\t]+\u06AF\u0631\u0645\u0627\u06CC\u06CC|" + // دهانه های زمین گرمایی
                "\u062C\u0627\u06CC\u06CC[ \\t]+\u06A9\u0647[ \\t]+\u0628\u0627\u06CC\u062F[ \\t]+\u0628\u0647[ \\t]+\u0622\u0646[ \\t]+\u0628\u0631\u0633\u06CC\u0645|" + // جایی که باید به آن برسیم
                "\u0628\u06CC\u0627\u0628\u0627\u0646[ \\t]+\u062E\u0634\u06A9\u06CC\u062F\u0647|" + // بیابان خشکیده
                "\u0627\u0639\u0645\u0627\u0642[ \\t]+\u067E\u0631\u06AF\u06CC\u0627\u0647|" +     // اعماق پرگیاه
                "\u0628\u0631\u06A9\u0647[ \\t]+\u0647\u0627\u06CC[ \\t]+\u0642\u0627\u0631\u0686\u06CC|" + // برکه های قارچی
                "\u0634\u06A9\u0627\u0641[ \\t]+\u06CC\u062E[ \\t]+\u0632\u062F\u0647|" +           // شکاف یخ زده
                "\u062D\u0641\u0631\u0647[ \\t]+\u0628\u0644\u0648\u0631\u06CC\u0646|" +           // حفره بلورین
                "\u0639\u0631\u0648\u062C[ \\t]+\u0633\u0631\u062E|" +                             // عروج سرخ
                "\u0628\u0631\u0647\u0648\u062A" +                                                  // برهوت
            ")" +
            "((?:</[^<>\\n]+>)*)",
            RegexOptions.Compiled);

        private static readonly Regex WetPrefixRegex = new Regex(
            "^((?:<(?:sprite|pos|space)[^<>\\n]*>|[ \\t])*)" +
            "((?:<(?:color|b|i|size|alpha|mark|#)[^<>\\n]*>)*)" +
            "\u062E[\u06CC\u064A]\u0633" +
            "((?:</(?:color|b|i|size|alpha|mark)[^<>\\n]*>)*)" +
            "[ \\t]+(.+?)$",
            RegexOptions.Compiled);

        private static readonly Regex WetTrailingSuffixRegex = new Regex(
            "(?:(?:<[^<>\\n]+>|\\s)*(?:\\((?!\\s*E-PDA\\s*\\))[^()\\n]+\\)|\\[[^\\[\\]\\n]+\\]))+(?:<[^<>\\n]+>|\\s)*$",
            RegexOptions.Compiled);

        private static readonly Regex TrailingCloseTagsRegex = new Regex(
            "(?:</(?:color|b|i|size|alpha|mark)[^<>\\n]*>)+\\s*$",
            RegexOptions.Compiled);

        private static readonly string[] WetNotItemPrefixes =
        {
            "\u0634\u062F\u0645",         // شدم
            "\u0647\u0633\u062A\u0645",   // هستم
            "\u0627\u0633\u062A",         // است
            "\u0628\u0648\u062F",         // بود
            "\u0634\u062F",               // شد
            "\u0645\u06CC ",              // می 
            "\u0645\u06CC\u200C",         // می + ZWNJ
            "\u0648 ",                    // و 
            "\u0622\u0628",               // آب
            "\u062A\u0631",               // تر
            "\u061F",                     // ؟
            "!",
            "."
        };

        private static string FixCompoundOrder(string s)
        {
            if (string.IsNullOrEmpty(s) || !ContainsArabic(s) || HasPresentationForms(s)) return s;

            string cur = LayerCompoundRegex.Replace(s, delegate(Match m)
            {
                string mOpen = m.Groups[1].Value;
                string mod = m.Groups[2].Value;
                string mClose = m.Groups[3].Value;
                string space = m.Groups[4].Value;
                string tOpen = m.Groups[5].Value;
                string title = m.Groups[6].Value;
                string tClose = m.Groups[7].Value;

                if (mOpen.Length > 0 && mClose.Length == 0 && tClose.Length > 0)
                    return mOpen + title + space + mod + tClose;
                if (mOpen.Length > 0 && mClose.Length == 0)
                    return mOpen + title + space + mod;

                return tOpen + title + tClose + space + mOpen + mod + mClose;
            });

            if (cur.IndexOf("\u062E\u06CC\u0633", StringComparison.Ordinal) >= 0 ||
                cur.IndexOf("\u062E\u064A\u0633", StringComparison.Ordinal) >= 0)
            {
                string[] lines = cur.Split(LineSplit);
                bool changed = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    string fixedLine = FixWetPrefixOnLine(lines[i]);
                    if (fixedLine != lines[i])
                    {
                        lines[i] = fixedLine;
                        changed = true;
                    }
                }
                if (changed) cur = string.Join("\n", lines);
            }

            return cur;
        }

        private static string FixWetPrefixOnLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return line;
            Match m = WetPrefixRegex.Match(line);
            if (!m.Success) return line;

            string leadSprites = m.Groups[1].Value;
            string wetOpen = m.Groups[2].Value;
            string wetClose = m.Groups[3].Value;
            string rest = m.Groups[4].Value;

            string plainRest = TagRegex.Replace(rest, "").TrimStart();
            if (string.IsNullOrEmpty(plainRest)) return line;

            for (int i = 0; i < WetNotItemPrefixes.Length; i++)
            {
                if (plainRest.StartsWith(WetNotItemPrefixes[i], StringComparison.Ordinal))
                    return line;
            }

            string outerPrefix = "";
            string wetUnit;
            if (wetOpen.Length > 0 && wetClose.Length == 0)
            {
                outerPrefix = wetOpen;
                wetUnit = "\u062E\u06CC\u0633";
            }
            else
            {
                wetUnit = wetOpen + "\u062E\u06CC\u0633" + wetClose;
            }

            string itemBody = rest;
            string trailingSuffix = "";
            Match sm = WetTrailingSuffixRegex.Match(rest);
            if (sm.Success && sm.Index > 0)
            {
                itemBody = rest.Substring(0, sm.Index).TrimEnd();
                trailingSuffix = sm.Value;
                char nextVis = FindNextVisibleChar(trailingSuffix, 0);
                if (nextVis != '\0' && !char.IsWhiteSpace(nextVis))
                    trailingSuffix = " " + trailingSuffix;
            }
            else if (outerPrefix.Length > 0)
            {
                Match cm = TrailingCloseTagsRegex.Match(rest);
                if (cm.Success && cm.Index > 0)
                {
                    itemBody = rest.Substring(0, cm.Index).TrimEnd();
                    trailingSuffix = cm.Value;
                }
            }

            if (string.IsNullOrEmpty(itemBody)) return line;

            return leadSprites + outerPrefix + itemBody + " " + wetUnit + trailingSuffix;
        }

        private struct OpenTagEntry
        {
            public string Name;
            public string OpenTag;
        }

        private static bool IsOpaqueAlphaTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return false;
            return tag.IndexOf("#FF", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   tag.IndexOf("#FF", StringComparison.OrdinalIgnoreCase) >= tag.Length - 6;
        }

        private static string NormalizeMultilineTags(string s)
        {
            if (s.IndexOf('\n') < 0 || s.IndexOf('<') < 0) return s;

            string[] lines = s.Split(LineSplit);
            List<OpenTagEntry> open = new List<OpenTagEntry>();
            string activeAlpha = null;
            StringBuilder result = new StringBuilder(s.Length + 32);

            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) result.Append('\n');

                string line = lines[i];
                for (int k = 0; k < open.Count; k++)
                    result.Append(open[k].OpenTag);

                if (activeAlpha != null && !line.TrimStart().StartsWith("<alpha", StringComparison.OrdinalIgnoreCase))
                    result.Append(activeAlpha);

                result.Append(line);

                MatchCollection matches = TagRegex.Matches(line);
                for (int mIdx = 0; mIdx < matches.Count; mIdx++)
                {
                    string tag = matches[mIdx].Value;
                    string name = TagName(tag);
                    if (name == "alpha")
                    {
                        if (tag.Length > 1 && tag[1] == '/')
                            continue;
                        activeAlpha = IsOpaqueAlphaTag(tag) ? null : tag;
                        continue;
                    }

                    if (tag.Length > 1 && tag[1] == '/')
                    {
                        for (int k = open.Count - 1; k >= 0; k--)
                        {
                            if (open[k].Name == name)
                            {
                                open.RemoveRange(k, open.Count - k);
                                break;
                            }
                        }
                    }
                    else if (!IsSelfClosing(name) && !tag.EndsWith("/>"))
                    {
                        if (open.Count >= 8)
                        {
                            for (int k = open.Count - 1; k >= 0; k--)
                            {
                                if (open[k].Name == name)
                                {
                                    open.RemoveAt(k);
                                    break;
                                }
                            }
                        }
                        open.Add(new OpenTagEntry { Name = name, OpenTag = tag });
                    }
                }

                for (int k = open.Count - 1; k >= 0; k--)
                    result.Append("</").Append(open[k].Name).Append('>');
            }

            return result.ToString();
        }

        private static readonly Regex BlankLineRuns = new Regex("\\n[ \\t]*\\n+", RegexOptions.Compiled);

        private static int[] GetParagraphStarts(string s)
        {
            string[] lines = s.Split(LineSplit);
            int[] starts = new int[lines.Length];
            int offset = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                starts[i] = offset;
                offset += lines[i].Length + 1;
            }
            return starts;
        }

        private static readonly Regex SpaceBeforePunct = new Regex("\\s+([.!?,;:\u061F\u060C\u061B\u2026]+)", RegexOptions.Compiled);
        private static readonly Regex LeadPunctSpace = new Regex("^([.!?,;:\u061F\u060C\u061B\u2026]+)[ \\t]+", RegexOptions.Compiled);

        // ---------- wrapped line-order, hover box vertex fit, sibling arrow margin & typewriter ----------

        private sealed class State
        {
            public string RawSource;
            public string Logical;
            public string Visual;
            public int[] ParaStarts;
            public bool NeedsFix;
            public bool Logged;
            public int TypewriterK = -1;
            public float OriginalFontSize = -1f;
            public float OriginalFontSizeMax = -1f;
            public float AppliedFontSize = -1f;
            public float AppliedFontSizeMax = -1f;
            public float WrappedForWidth = -1f;
            public float WrappedForFontSize = -1f;
            public bool AutoSizePreWrapped;
            public bool IsInputField;
            public bool HasOrigMargin;
            public Vector4 OrigMargin;
            public int VisualMismatchCount;
            public int LastMismatchFrame = -1;
        }

        private static readonly ConditionalWeakTable<TMP_Text, State> _states = new ConditionalWeakTable<TMP_Text, State>();
        private static bool _stateMissLogged;
        private static bool _wrapErrorLogged;
        private static bool _twLogged;
        private static readonly HashSet<string> _loggedTexts = new HashSet<string>();

        // Runs BEFORE ParseInputText + SetArraySizes (in Rebuild(PreRender), OnPreRenderObject, or GlobalDarkTooltipPostfix)
        public static void PreWrapBeforeRebuild(TMP_Text t)
        {
            try
            {
                if (t == null) return;

                bool didMeasure = false;
                string raw = t.text;
                if (!string.IsNullOrEmpty(raw) && ContainsArabic(raw) && !HasPresentationForms(raw))
                {
                    string shaped = ShapeFor(t, raw);
                    if (shaped != raw)
                    {
                        SetRawTextDirect(t, shaped);
                        didMeasure = true;
                    }
                }

                ApplyAlignmentDirect(t);

                State st;
                if (_states.TryGetValue(t, out st))
                {
                    if (!st.IsInputField &&
                        !Patches.IsCursorHint(t) &&
                        !Patches.IsTooltipNameObj(t) &&
                        !Patches.IsTooltipDescObj(t) &&
                        (((int)t.alignment) & 0xFF) == 4 &&
                        t.rectTransform != null &&
                        !string.IsNullOrEmpty(st.Visual) &&
                        st.Visual.IndexOf('\n') < 0)
                    {
                        if (!st.HasOrigMargin)
                        {
                            st.HasOrigMargin = true;
                            st.OrigMargin = t.margin;
                        }
                        float neededRight = ComputeRightSiblingIconMargin(t, st.OrigMargin);
                        Vector4 targetMargin = new Vector4(st.OrigMargin.x, st.OrigMargin.y, neededRight, st.OrigMargin.w);
                        if ((t.margin - targetMargin).sqrMagnitude > 0.25f)
                        {
                            SetMarginDirect(t, targetMargin);
                        }
                    }

                    SetFontScaleDirect(t, st, 0.92f);

                    if (!st.IsInputField &&
                        !t.enableAutoSizing &&
                        !Patches.IsCursorHint(t) &&
                        !Patches.IsTooltipNameObj(t) &&
                        !string.IsNullOrEmpty(st.Logical) &&
                        !HasPresentationForms(st.Logical))
                    {
                        float wrapW = GetWrapWidthIfEligible(t);
                        if (wrapW > 48f &&
                            (Math.Abs(wrapW - st.WrappedForWidth) > 2f ||
                             Math.Abs(st.AppliedFontSize - st.WrappedForFontSize) > 0.1f))
                        {
                            int[] newStarts;
                            string newVisual = ShapeCoreWrapped(t, st.Logical, wrapW, out newStarts);
                            didMeasure = true;
                            st.WrappedForWidth = wrapW;
                            st.WrappedForFontSize = st.AppliedFontSize;
                            if (newVisual != st.Visual)
                            {
                                st.Visual = newVisual;
                                st.ParaStarts = newStarts;
                                st.NeedsFix = true;
                                SetRawTextDirect(t, newVisual);
                            }
                        }
                    }
                }

                if (didMeasure)
                {
                    MarkNeedsReparse(t);
                }
            }
            catch { }
        }

        // Runs inside GenerateTextMesh Prefix: NEVER touch m_text or call GetPreferredValues here
        public static void PrepareForGenerate(TMP_Text t)
        {
            try
            {
                if (t == null) return;

                ApplyAlignmentDirect(t);

                State st;
                if (_states.TryGetValue(t, out st))
                {
                    if (!st.IsInputField &&
                        !Patches.IsCursorHint(t) &&
                        !Patches.IsTooltipNameObj(t) &&
                        !Patches.IsTooltipDescObj(t) &&
                        (((int)t.alignment) & 0xFF) == 4 &&
                        t.rectTransform != null &&
                        !string.IsNullOrEmpty(st.Visual) &&
                        st.Visual.IndexOf('\n') < 0)
                    {
                        if (!st.HasOrigMargin)
                        {
                            st.HasOrigMargin = true;
                            st.OrigMargin = t.margin;
                        }
                        float neededRight = ComputeRightSiblingIconMargin(t, st.OrigMargin);
                        Vector4 targetMargin = new Vector4(st.OrigMargin.x, st.OrigMargin.y, neededRight, st.OrigMargin.w);
                        if ((t.margin - targetMargin).sqrMagnitude > 0.25f)
                        {
                            SetMarginDirect(t, targetMargin);
                        }
                    }

                    SetFontScaleDirect(t, st, 0.92f);
                }
            }
            catch { }
        }

        private static float ComputeRightSiblingIconMargin(TMP_Text t, Vector4 origMargin)
        {
            try
            {
                RectTransform textRt = t.rectTransform;
                if (textRt == null) return origMargin.z;
                Rect textRect = textRt.rect;
                if (textRect.width < 80f || textRect.height < 8f || textRect.height > 64f) return origMargin.z;

                Transform parent = t.transform.parent;
                if (parent == null) return origMargin.z;

                float bestRight = origMargin.z;
                Vector3[] corners = new Vector3[4];

                CheckSiblingIcons(parent, t.transform, null, textRt, textRect, corners, ref bestRight);

                Transform grandParent = parent.parent;
                if (grandParent != null)
                {
                    RectTransform parentRt = parent as RectTransform;
                    if (parent.childCount <= 2 ||
                        (parentRt != null && Mathf.Abs(parentRt.rect.width - textRect.width) <= 48f))
                    {
                        CheckSiblingIcons(grandParent, parent, t.transform, textRt, textRect, corners, ref bestRight);
                    }
                }

                float maxAllow = Mathf.Min(56f, textRect.width * 0.35f);
                if (bestRight > maxAllow) bestRight = maxAllow;
                return Mathf.Max(origMargin.z, bestRight);
            }
            catch
            {
                return origMargin.z;
            }
        }

        private static void CheckSiblingIcons(
            Transform container, Transform skipA, Transform skipB,
            RectTransform textRt, Rect textRect, Vector3[] corners, ref float bestRight)
        {
            int count = container.childCount;
            for (int i = 0; i < count; i++)
            {
                Transform sib = container.GetChild(i);
                if (sib == null || sib == skipA || sib == skipB || !sib.gameObject.activeInHierarchy) continue;
                if (sib.GetComponent<TMP_Text>() != null || sib.GetComponent<Text>() != null) continue;
                if (sib.GetComponent<Scrollbar>() != null || sib.GetComponent<Mask>() != null || sib.GetComponent<RectMask2D>() != null) continue;
                if (!HasVisibleIconGraphic(sib)) continue;

                RectTransform sibRt = sib as RectTransform;
                if (sibRt == null) continue;

                sibRt.GetWorldCorners(corners);
                float minX = float.MaxValue, maxX = float.MinValue;
                float minY = float.MaxValue, maxY = float.MinValue;
                for (int c = 0; c < 4; c++)
                {
                    Vector3 local = textRt.InverseTransformPoint(corners[c]);
                    if (local.x < minX) minX = local.x;
                    if (local.x > maxX) maxX = local.x;
                    if (local.y < minY) minY = local.y;
                    if (local.y > maxY) maxY = local.y;
                }

                if (maxY <= textRect.yMin + 2f || minY >= textRect.yMax - 2f) continue;

                float iconW = maxX - minX;
                float iconH = maxY - minY;
                if (iconW < 10f || iconW > 64f || iconH < 10f || iconH > 64f) continue;
                if (iconW > textRect.width * 0.40f) continue;

                if (minX <= textRect.xMin + textRect.width * 0.45f) continue;
                if (minX >= textRect.xMax - 2f) continue;
                if (maxX < textRect.xMax - 24f) continue;

                float needed = (textRect.xMax - minX) + 4f;
                if (needed > bestRight) bestRight = needed;
            }
        }

        private static bool HasVisibleIconGraphic(Transform tr)
        {
            Button btn = tr.GetComponent<Button>();
            if (btn != null && btn.enabled) return true;
            Toggle tog = tr.GetComponent<Toggle>();
            if (tog != null && tog.enabled) return true;

            Graphic[] graphics = tr.GetComponentsInChildren<Graphic>(false);
            for (int i = 0; i < graphics.Length; i++)
            {
                Graphic g = graphics[i];
                if (g == null || !g.enabled || !g.gameObject.activeInHierarchy) continue;
                if (g is TMP_Text || g is Text) continue;
                if (g.color.a > 0.05f) return true;
            }
            return false;
        }

        public static void NoteTypewriter(TMP_Text t, ref int value)
        {
            try
            {
                State st;
                if (!_states.TryGetValue(t, out st)) return;
                if (value <= 0 || value >= 100000)
                {
                    st.TypewriterK = -1;
                    return;
                }
                st.TypewriterK = value;
                value = int.MaxValue;
            }
            catch { }
        }

        public static void FixWrappedLineOrder(TMP_Text t)
        {
            try
            {
                ApplyAlignmentDirect(t);
                if (Patches.IsEscLorePrompt(t))
                {
                    int ljC = CenterValueFor(_fLineJustif);
                    if (_fLineJustif != null && ljC >= 0)
                        _fLineJustif.SetValue(t, Enum.ToObject(_fLineJustif.FieldType, ljC));
                    int haC = CenterValueFor(_fHorizAlign);
                    if (_fHorizAlign != null && haC >= 0)
                        _fHorizAlign.SetValue(t, Enum.ToObject(_fHorizAlign.FieldType, haC));
                }

                State st;
                if (!_states.TryGetValue(t, out st))
                {
                    if (!_stateMissLogged) { _stateMissLogged = true; FaRtlPlugin.Log.LogInfo("[RTLwrap] state miss (text set outside .text hook or not Arabic)"); }
                    return;
                }
                if (!st.NeedsFix) return;

                TMP_TextInfo ti = t.textInfo;
                if (ti == null) return;
                TMP_CharacterInfo[] ci = ti.characterInfo;
                TMP_MeshInfo[] meshes = ti.meshInfo;
                if (ci == null || meshes == null) return;

                bool dirtyVerts = false;
                int n = ti.lineCount;
                TMP_LineInfo[] li = ti.lineInfo;
                int charCount = Math.Min(ci.Length, ti.characterCount);
                if (n > 0 && li != null && n <= li.Length && li[n - 1].lastCharacterIndex >= 0)
                    charCount = Math.Min(ci.Length, li[n - 1].lastCharacterIndex + 1);

                if (n > 1)
                {
                    string v = t.text;
                    if (v != st.Visual)
                    {
                        if (st.LastMismatchFrame != Time.frameCount && st.VisualMismatchCount < 4)
                        {
                            st.LastMismatchFrame = Time.frameCount;
                            st.VisualMismatchCount++;
                            t.SetVerticesDirty();
                        }
                        return;
                    }
                    st.VisualMismatchCount = 0;

                    int[] starts = st.ParaStarts;
                    if (li != null && starts != null && starts.Length > 0)
                    {
                        int[] spanStart = new int[n];
                        for (int i = 0; i < n; i++)
                        {
                            int a = li[i].firstCharacterIndex;
                            int b = li[i].lastCharacterIndex;
                            if (a < 0 || b < a || b >= ci.Length)
                            {
                                spanStart[i] = -1;
                                continue;
                            }
                            int s0 = ci[a].index;
                            while (s0 < v.Length && v[s0] == '\n') s0++;
                            spanStart[i] = s0;
                        }

                        List<int>[] paraLines = new List<int>[starts.Length];
                        for (int i = 0; i < n; i++)
                        {
                            if (spanStart[i] < 0) continue;
                            int p = 0;
                            for (int k = 1; k < starts.Length; k++)
                                if (starts[k] <= spanStart[i]) p = k;
                            if (paraLines[p] == null) paraLines[p] = new List<int>();
                            paraLines[p].Add(i);
                        }

                        float[] dy = new float[n];
                        bool any = false;
                        for (int p = 0; p < paraLines.Length; p++)
                        {
                            List<int> g = paraLines[p];
                            if (g == null || g.Count <= 1) continue;
                            int m = g.Count;
                            if (li[g[0]].baseline <= li[g[m - 1]].baseline) continue;

                            for (int j = 0; j < m; j++)
                            {
                                dy[g[j]] = li[g[m - 1 - j]].baseline - li[g[j]].baseline;
                                if (Math.Abs(dy[g[j]]) > 0.0001f) any = true;
                            }
                        }

                        if (any)
                        {
                            for (int k = 0; k < charCount; k++)
                            {
                                int ln = ci[k].lineNumber;
                                if (ln < 0 || ln >= n || Math.Abs(dy[ln]) <= 0.0001f) continue;
                                if (!ci[k].isVisible) continue;
                                int mi = ci[k].materialReferenceIndex;
                                if (mi < 0 || mi >= meshes.Length) continue;
                                Vector3[] verts = meshes[mi].vertices;
                                int vi = ci[k].vertexIndex;
                                if (verts == null || vi < 0 || vi + 3 >= verts.Length) continue;
                                for (int q = 0; q < 4; q++)
                                    verts[vi + q].y += dy[ln];
                                ci[k].topLeft.y += dy[ln];
                                ci[k].topRight.y += dy[ln];
                                ci[k].bottomLeft.y += dy[ln];
                                ci[k].bottomRight.y += dy[ln];
                                ci[k].vertex_BL.position.y += dy[ln];
                                ci[k].vertex_TL.position.y += dy[ln];
                                ci[k].vertex_TR.position.y += dy[ln];
                                ci[k].vertex_BR.position.y += dy[ln];
                                dirtyVerts = true;
                            }

                            for (int p = 0; p < paraLines.Length; p++)
                            {
                                List<int> g = paraLines[p];
                                if (g == null || g.Count <= 1) continue;
                                int m = g.Count;
                                if (li[g[0]].baseline <= li[g[m - 1]].baseline) continue;
                                for (int j = 0; j < m / 2; j++)
                                {
                                    int a = g[j], b = g[m - 1 - j];
                                    float tmp;
                                    tmp = li[a].baseline; li[a].baseline = li[b].baseline; li[b].baseline = tmp;
                                    tmp = li[a].ascender; li[a].ascender = li[b].ascender; li[b].ascender = tmp;
                                    tmp = li[a].descender; li[a].descender = li[b].descender; li[b].descender = tmp;
                                }
                            }

                            if (!st.Logged)
                            {
                                st.Logged = true;
                                string cmp = t is TextMeshProUGUI ? "UGUI" : "WorldTMP";
                                FaRtlPlugin.Log.LogInfo("[RTLwrap] vertex fix applied (" + cmp + " '" + SafeName(t) + "'): lines=" + n + " paras=" + starts.Length);
                            }
                        }
                    }
                }

                if (st.TypewriterK >= 0 && n > 0 && li != null)
                {
                    int[] lineOrder = new int[n];
                    for (int i = 0; i < n; i++) lineOrder[i] = i;
                    Array.Sort(lineOrder, delegate(int a, int b)
                    {
                        return li[b].baseline.CompareTo(li[a].baseline);
                    });

                    int totalChars = ti.characterCount;
                    int revealed = 0;
                    for (int idx = 0; idx < n; idx++)
                    {
                        int ln = lineOrder[idx];
                        int first = li[ln].firstCharacterIndex;
                        int last = li[ln].lastCharacterIndex;
                        if (first < 0 || last < first) continue;
                        if (last >= ci.Length) last = ci.Length - 1;

                        for (int k = last; k >= first; k--)
                        {
                            if (revealed < st.TypewriterK)
                            {
                                revealed++;
                            }
                            else
                            {
                                int mi2 = ci[k].materialReferenceIndex;
                                if (mi2 >= 0 && mi2 < meshes.Length)
                                {
                                    Vector3[] verts2 = meshes[mi2].vertices;
                                    int vi2 = ci[k].vertexIndex;
                                    if (verts2 != null && vi2 >= 0 && vi2 + 3 < verts2.Length)
                                    {
                                        Vector3 bl = verts2[vi2 + 0];
                                        verts2[vi2 + 1] = bl; verts2[vi2 + 2] = bl; verts2[vi2 + 3] = bl;
                                        dirtyVerts = true;
                                    }
                                }
                                ci[k].isVisible = false;
                            }
                        }
                    }

                    if (st.TypewriterK >= totalChars) st.TypewriterK = -1;
                    if (!_twLogged)
                    {
                        _twLogged = true;
                        FaRtlPlugin.Log.LogInfo("[RTLtw] typewriter reveal reordered top-down ('" + SafeName(t) + "')");
                    }
                }

                float bgMinX, bgMaxX;
                if (charCount > 0 && (((int)t.alignment) & 0xFF) == 4 &&
                    Patches.TryGetDescBgLocalBounds(t, out bgMinX, out bgMaxX))
                {
                    float minTextX = float.MaxValue;
                    float maxTextX = float.MinValue;
                    for (int k = 0; k < charCount; k++)
                    {
                        if (!ci[k].isVisible) continue;
                        int mi = ci[k].materialReferenceIndex;
                        if (mi < 0 || mi >= meshes.Length) continue;
                        Vector3[] verts = meshes[mi].vertices;
                        int vi = ci[k].vertexIndex;
                        if (verts == null || vi < 0 || vi + 3 >= verts.Length) continue;
                        for (int q = 0; q < 4; q++)
                        {
                            float vx = verts[vi + q].x;
                            if (vx < minTextX) minTextX = vx;
                            if (vx > maxTextX) maxTextX = vx;
                        }
                    }

                    if (maxTextX > minTextX)
                    {
                        float bgWidth = bgMaxX - bgMinX;
                        float textWidth = maxTextX - minTextX;
                        float actualPad = Mathf.Clamp((bgWidth - textWidth) * 0.5f, 0f, 6f);
                        float dx = (bgMaxX - actualPad) - maxTextX;
                        if (minTextX + dx < bgMinX)
                            dx = bgMinX - minTextX;

                        if (Math.Abs(dx) > 0.25f)
                        {
                            for (int k = 0; k < charCount; k++)
                            {
                                if (!ci[k].isVisible) continue;
                                int mi = ci[k].materialReferenceIndex;
                                if (mi < 0 || mi >= meshes.Length) continue;
                                Vector3[] verts = meshes[mi].vertices;
                                int vi = ci[k].vertexIndex;
                                if (verts == null || vi < 0 || vi + 3 >= verts.Length) continue;
                                for (int q = 0; q < 4; q++)
                                    verts[vi + q].x += dx;
                                ci[k].topLeft.x += dx;
                                ci[k].topRight.x += dx;
                                ci[k].bottomLeft.x += dx;
                                ci[k].bottomRight.x += dx;
                                ci[k].vertex_BL.position.x += dx;
                                ci[k].vertex_TL.position.x += dx;
                                ci[k].vertex_TR.position.x += dx;
                                ci[k].vertex_BR.position.x += dx;
                            }
                            dirtyVerts = true;
                        }
                        Patches.RecordDescShiftApplied(bgMinX, bgMaxX);
                    }
                }

                if (Patches.IsEscLorePrompt(t) && charCount > 0)
                {
                    ForceCenterEscMesh(t, ci, meshes, charCount);
                }

                if (dirtyVerts)
                {
                    t.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices);
                }

                // For AutoSize multi-line components, once AutoSize settles on its final fontSize,
                // queue a single pre-wrapped rebuild for the next pass without dropping this frame's fixes.
                if (t.enableAutoSizing && n > 1 && !st.AutoSizePreWrapped &&
                    !st.IsInputField && !Patches.IsCursorHint(t) && !Patches.IsTooltipNameObj(t) &&
                    !string.IsNullOrEmpty(st.Logical) && !HasPresentationForms(st.Logical))
                {
                    bool autoSizeDone = true;
                    if (_fIsAutoSizeSet != null)
                    {
                        try { autoSizeDone = Convert.ToBoolean(_fIsAutoSizeSet.GetValue(t)); }
                        catch { autoSizeDone = true; }
                    }
                    float wrapW = GetWrapWidthIfEligible(t);
                    if (autoSizeDone && wrapW > 48f)
                    {
                        st.AutoSizePreWrapped = true;
                        int[] newStarts;
                        string newVisual = ShapeCoreWrapped(t, st.Logical, wrapW, out newStarts);
                        if (newVisual != st.Visual)
                        {
                            st.Visual = newVisual;
                            st.ParaStarts = newStarts;
                            st.WrappedForWidth = wrapW;
                            st.WrappedForFontSize = t.fontSize;
                            SetRawTextDirect(t, newVisual);
                            t.SetVerticesDirty();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_wrapErrorLogged)
                {
                    _wrapErrorLogged = true;
                    FaRtlPlugin.Log.LogError("[RTLwrap] vertex adjustment failed: " + ex);
                }
            }
        }

        private static string SafeName(TMP_Text t)
        {
            try { return t != null && t.gameObject != null ? t.gameObject.name : "<null>"; }
            catch { return "<err>"; }
        }

        private static void ForceCenterEscMesh(TMP_Text t, TMP_CharacterInfo[] ci, TMP_MeshInfo[] meshes, int charCount)
        {
            try
            {
                ForceCenterJustification(t);
                RectTransform rt = t.rectTransform;
                if (rt == null) return;
                float targetCenterX = rt.rect.center.x;

                float minX = float.MaxValue, maxX = float.MinValue;
                for (int k = 0; k < charCount; k++)
                {
                    if (!ci[k].isVisible) continue;
                    int mi = ci[k].materialReferenceIndex;
                    if (mi < 0 || mi >= meshes.Length) continue;
                    Vector3[] verts = meshes[mi].vertices;
                    int vi = ci[k].vertexIndex;
                    if (verts == null || vi < 0 || vi + 3 >= verts.Length) continue;
                    for (int q = 0; q < 4; q++)
                    {
                        float vx = verts[vi + q].x;
                        if (vx < minX) minX = vx;
                        if (vx > maxX) maxX = vx;
                    }
                }
                if (maxX <= minX) return;
                float currentCenter = (minX + maxX) * 0.5f;
                float dx = targetCenterX - currentCenter;
                if (Math.Abs(dx) < 0.5f) return;

                for (int k = 0; k < charCount; k++)
                {
                    if (!ci[k].isVisible) continue;
                    int mi = ci[k].materialReferenceIndex;
                    if (mi < 0 || mi >= meshes.Length) continue;
                    Vector3[] verts = meshes[mi].vertices;
                    int vi = ci[k].vertexIndex;
                    if (verts == null || vi < 0 || vi + 3 >= verts.Length) continue;
                    for (int q = 0; q < 4; q++) verts[vi + q].x += dx;
                    ci[k].topLeft.x += dx;
                    ci[k].topRight.x += dx;
                    ci[k].bottomLeft.x += dx;
                    ci[k].bottomRight.x += dx;
                    ci[k].vertex_BL.position.x += dx;
                    ci[k].vertex_TL.position.x += dx;
                    ci[k].vertex_TR.position.x += dx;
                    ci[k].vertex_BR.position.x += dx;
                }
                t.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices);

                if (Patches._escMeshShiftLogCount < 5)
                {
                    Patches._escMeshShiftLogCount++;
                    FaRtlPlugin.Log.LogInfo("[ESCMESH] dx=" + dx.ToString("F0")
                        + " currentCenter=" + currentCenter.ToString("F0")
                        + " targetCenter=" + targetCenterX.ToString("F0"));
                }
            }
            catch { }
        }

        private static bool HasPresentationForms(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '\uFB50' && c <= '\uFDFF') return true;
                if (c >= '\uFE70' && c <= '\uFEFF') return true;
            }
            return false;
        }

        private static bool IsFormattingRemoval(char c)
        {
            return (c >= '\u200B' && c <= '\u200F') || (c >= '\u202A' && c <= '\u202E')
                || (c >= '\u064B' && c <= '\u065F') || c == '\u0670';
        }

        // ---------- line-level: rich-text aware tree reordering + sprite spacing ----------

        private static readonly Regex TagRegex = new Regex("</?(?:[A-Za-z]|#[0-9A-Fa-f]{3,8})[^<>\n]*>", RegexOptions.Compiled);

        private abstract class Node { }
        private sealed class TextNode : Node { public string Text; }
        private sealed class TagNode : Node
        {
            public string Open;
            public string Close;
            public string Name;
            public List<Node> Children = new List<Node>();
        }
        private sealed class RawNode : Node { public string Raw; }

        private static bool HasPrecedingContent(List<Node> roots, List<TagNode> stack, TagNode target)
        {
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                if (stack[i] == target)
                {
                    if (i > 0)
                        return stack[i - 1].Children.Count > 0;
                    return roots.Count > 0;
                }
            }
            return roots.Count > 0;
        }

        private static string ProcessLine(string line)
        {
            if (!ContainsArabic(line)) return line;

            MatchCollection matches = TagRegex.Matches(line);
            if (matches.Count == 0) return ReorderRun(line);

            List<Node> roots = new List<Node>();
            List<TagNode> stack = new List<TagNode>();
            int pos = 0;
            foreach (Match m in matches)
            {
                if (m.Index > pos) AddText(roots, stack, line.Substring(pos, m.Index - pos));
                pos = m.Index + m.Length;
                string tag = m.Value;
                string name = TagName(tag);

                if (name == "alpha")
                {
                    if (tag.Length > 1 && tag[1] == '/') continue;

                    TagNode prevAlpha = null;
                    for (int i = stack.Count - 1; i >= 0; i--)
                        if (stack[i].Name == "alpha") { prevAlpha = stack[i]; break; }

                    if (prevAlpha != null)
                    {
                        while (stack.Count > 0 && stack[stack.Count - 1] != prevAlpha)
                        {
                            TagNode orphan = stack[stack.Count - 1];
                            stack.RemoveAt(stack.Count - 1);
                            AttachNode(roots, stack, new TagNode
                            {
                                Open = orphan.Open,
                                Close = "</" + orphan.Name + ">",
                                Name = orphan.Name,
                                Children = orphan.Children
                            });
                        }
                        bool needRestore = HasPrecedingContent(roots, stack, prevAlpha);
                        stack.Remove(prevAlpha);
                        prevAlpha.Close = needRestore ? "<alpha=#FF>" : "";
                        AttachNode(roots, stack, prevAlpha);
                    }

                    stack.Add(new TagNode { Open = tag, Name = "alpha" });
                }
                else if (tag.Length > 1 && tag[1] == '/')
                {
                    TagNode match = null;
                    for (int i = stack.Count - 1; i >= 0; i--)
                        if (stack[i].Name == name) { match = stack[i]; break; }
                    if (match != null)
                    {
                        while (stack.Count > 0 && stack[stack.Count - 1] != match)
                        {
                            TagNode orphan = stack[stack.Count - 1];
                            stack.RemoveAt(stack.Count - 1);
                            string orphanClose = orphan.Name == "alpha"
                                ? (HasPrecedingContent(roots, stack, orphan) ? "<alpha=#FF>" : "")
                                : ("</" + orphan.Name + ">");
                            AttachNode(roots, stack, new TagNode
                            {
                                Open = orphan.Open,
                                Close = orphanClose,
                                Name = orphan.Name,
                                Children = orphan.Children
                            });
                        }
                        stack.Remove(match);
                        match.Close = tag;
                        AttachNode(roots, stack, match);
                    }
                    else
                    {
                        AttachNode(roots, stack, new RawNode { Raw = tag });
                    }
                }
                else if (IsSelfClosing(name) || tag.EndsWith("/>"))
                {
                    AttachNode(roots, stack, new RawNode { Raw = tag });
                }
                else
                {
                    TagNode tn = new TagNode { Open = tag, Name = name };
                    stack.Add(tn);
                }
            }
            if (pos < line.Length) AddText(roots, stack, line.Substring(pos));

            for (int i = 0; i < stack.Count; i++)
            {
                TagNode leftover = stack[i];
                if (leftover.Close == null)
                {
                    if (leftover.Name == "alpha")
                        leftover.Close = (i == 0 && roots.Count > 0) || (i > 0 && stack[i - 1].Children.Count > 0) ? "<alpha=#FF>" : "";
                    else
                        leftover.Close = "</" + leftover.Name + ">";
                }
                if (i + 1 < stack.Count)
                    leftover.Children.Add(stack[i + 1]);
            }
            if (stack.Count > 0)
                roots.Add(stack[0]);

            return Render(roots);
        }

        private static string PadSpriteTags(string visualLine)
        {
            if (string.IsNullOrEmpty(visualLine) ||
                visualLine.IndexOf("<sprite", StringComparison.OrdinalIgnoreCase) < 0)
                return visualLine;

            StringBuilder sb = new StringBuilder(visualLine.Length + 8);
            int i = 0;
            while (i < visualLine.Length)
            {
                if (visualLine[i] == '<')
                {
                    int close = visualLine.IndexOf('>', i);
                    if (close > i)
                    {
                        string tag = visualLine.Substring(i, close - i + 1);
                        if (tag.StartsWith("<sprite", StringComparison.OrdinalIgnoreCase))
                        {
                            char prevChar = FindPrevVisibleChar(sb);
                            if (prevChar != '\0' && !char.IsWhiteSpace(prevChar))
                                sb.Append(' ');

                            sb.Append(tag);

                            char nextChar = FindNextVisibleChar(visualLine, close + 1);
                            if (nextChar != '\0' && !char.IsWhiteSpace(nextChar))
                                sb.Append(' ');
                        }
                        else
                        {
                            sb.Append(tag);
                        }
                        i = close + 1;
                        continue;
                    }
                }
                sb.Append(visualLine[i]);
                i++;
            }
            return sb.ToString();
        }

        private static char FindPrevVisibleChar(StringBuilder sb)
        {
            int idx = sb.Length - 1;
            while (idx >= 0)
            {
                if (sb[idx] == '>')
                {
                    int open = -1;
                    for (int j = idx - 1; j >= 0; j--)
                    {
                        if (sb[j] == '<') { open = j; break; }
                    }
                    if (open >= 0)
                    {
                        idx = open - 1;
                        continue;
                    }
                }
                return sb[idx];
            }
            return '\0';
        }

        private static char FindNextVisibleChar(string s, int startIdx)
        {
            int idx = startIdx;
            while (idx < s.Length)
            {
                if (s[idx] == '<')
                {
                    int close = s.IndexOf('>', idx);
                    if (close > idx)
                    {
                        idx = close + 1;
                        continue;
                    }
                }
                return s[idx];
            }
            return '\0';
        }

        private static void AddText(List<Node> roots, List<TagNode> stack, string text)
        {
            AttachNode(roots, stack, new TextNode { Text = text });
        }

        private static void AttachNode(List<Node> roots, List<TagNode> stack, Node n)
        {
            if (stack.Count > 0) stack[stack.Count - 1].Children.Add(n);
            else roots.Add(n);
        }

        private static string TagName(string tag)
        {
            int i = 1;
            if (i < tag.Length && tag[i] == '/') i++;
            if (i < tag.Length && tag[i] == '#') return "color";
            int j = i;
            while (j < tag.Length && (char.IsLetterOrDigit(tag[j]) || tag[j] == '-')) j++;
            return tag.Substring(i, j - i).ToLowerInvariant();
        }

        private static bool IsSelfClosing(string name)
        {
            switch (name)
            {
                case "sprite":
                case "br":
                case "page":
                case "space":
                case "pos":
                case "line-indent":
                case "alpha":
                    return true;
                default:
                    return false;
            }
        }

        private static string Render(List<Node> nodes)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                Node n = nodes[i];
                TextNode tn = n as TextNode;
                if (tn != null) { sb.Append(ReorderRun(tn.Text)); continue; }
                RawNode raw = n as RawNode;
                if (raw != null) { sb.Append(raw.Raw); continue; }
                TagNode pair = n as TagNode;
                if (pair != null)
                {
                    sb.Append(pair.Open);
                    sb.Append(Render(pair.Children));
                    if (!string.IsNullOrEmpty(pair.Close)) sb.Append(pair.Close);
                }
            }
            return sb.ToString();
        }

        // ---------- run-level bidi reorder ----------

        private static bool IsLtrChar(char c)
        {
            if (c >= 'A' && c <= 'Z') return true;
            if (c >= 'a' && c <= 'z') return true;
            if (c >= '0' && c <= '9') return true;
            if (c >= '\u06F0' && c <= '\u06F9') return true;
            return false;
        }

        private static bool IsNeutral(char c)
        {
            switch (c)
            {
                case ' ': case '.': case ',': case ':': case ';': case '%':
                case '+': case '-': case '/': case '\'': case '"': case '!':
                case '\u00B0': case '\u00D7': case '\u00A0':
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsOpenBracket(char c)
        {
            return c == '(' || c == '[' || c == '{' || c == '\u00AB';
        }

        private static bool IsCloseBracket(char c)
        {
            return c == ')' || c == ']' || c == '}' || c == '\u00BB';
        }

        private static bool BracketMatch(char open, char close)
        {
            return (open == '(' && close == ')') || (open == '[' && close == ']')
                || (open == '{' && close == '}') || (open == '\u00AB' && close == '\u00BB');
        }

        private static bool HasLtr(string s)
        {
            for (int i = 0; i < s.Length; i++) if (IsLtrChar(s[i])) return true;
            return false;
        }

        private static string ReorderRun(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string shaped = ShapeChars(text);
            return ReorderShapedRun(shaped);
        }

        private static string ReorderShapedRun(string shaped)
        {
            if (string.IsNullOrEmpty(shaped)) return shaped;

            List<object> segs = new List<object>();
            List<int> stack = new List<int>();
            int plainStart = 0;
            for (int i = 0; i < shaped.Length; i++)
            {
                char c = shaped[i];
                if (IsOpenBracket(c)) { stack.Add(i); continue; }
                if (IsCloseBracket(c) && stack.Count > 0)
                {
                    int o = stack[stack.Count - 1];
                    if (!BracketMatch(shaped[o], c)) continue;
                    stack.RemoveAt(stack.Count - 1);
                    if (stack.Count == 0)
                    {
                        if (o > plainStart) segs.Add(shaped.Substring(plainStart, o - plainStart));
                        segs.Add(new[] { o, i });
                        plainStart = i + 1;
                    }
                }
            }
            if (plainStart < shaped.Length) segs.Add(shaped.Substring(plainStart));

            StringBuilder sb = new StringBuilder();
            for (int k = segs.Count - 1; k >= 0; k--)
            {
                string plain = segs[k] as string;
                if (plain != null) { sb.Append(RenderPlain(plain)); continue; }
                int[] pr = (int[])segs[k];
                string inner = shaped.Substring(pr[0] + 1, pr[1] - pr[0] - 1);
                if (HasLtr(inner))
                    sb.Append(shaped[pr[0]]).Append(ReorderShapedRun(inner)).Append(shaped[pr[1]]);
                else
                    sb.Append(MirrorReverse(shaped.Substring(pr[0], pr[1] - pr[0] + 1)));
            }
            return sb.ToString();
        }

        private static string RenderPlain(string s)
        {
            List<string> parts = new List<string>();
            List<bool> isLtr = new List<bool>();
            int i = 0;
            while (i < s.Length)
            {
                if (IsLtrChar(s[i]))
                {
                    int start = i;
                    if (start > 0 && (s[start - 1] == '+' || s[start - 1] == '-') &&
                        (start - 1 == 0 || !IsLtrChar(s[start - 2])))
                        start--;
                    int j = i, lastLtr = i;
                    while (j < s.Length && (IsLtrChar(s[j]) || IsNeutral(s[j])))
                    {
                        if (IsLtrChar(s[j])) lastLtr = j;
                        j++;
                    }
                    int end = lastLtr + 1;
                    while (end < s.Length && (s[end] == '%' || s[end] == '\u00B0' || s[end] == '\u00D7')) end++;
                    parts.Add(s.Substring(start, end - start));
                    isLtr.Add(true);
                    i = end;
                }
                else
                {
                    int j = i;
                    while (j < s.Length && !IsLtrChar(s[j])) j++;
                    parts.Add(s.Substring(i, j - i));
                    isLtr.Add(false);
                    i = j;
                }
            }

            StringBuilder sb = new StringBuilder();
            for (int k = parts.Count - 1; k >= 0; k--)
                sb.Append(isLtr[k] ? parts[k] : MirrorReverse(parts[k]));
            return sb.ToString();
        }

        private static string MirrorReverse(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = s.Length - 1; i >= 0; i--)
                sb.Append(Mirror(s[i]));
            return sb.ToString();
        }

        private static char Mirror(char c)
        {
            switch (c)
            {
                case '(': return ')';
                case ')': return '(';
                case '[': return ']';
                case ']': return '[';
                case '{': return '}';
                case '}': return '{';
                case '\u00AB': return '\u00BB';
                case '\u00BB': return '\u00AB';
                default: return c;
            }
        }

        // ---------- contextual shaping ----------

        private struct Forms
        {
            public int Iso, Fin, Ini, Med;
            public bool Dual;
        }

        private static readonly Dictionary<char, Forms> Table = BuildTable();

        private static Dictionary<char, Forms> BuildTable()
        {
            Dictionary<char, Forms> d = new Dictionary<char, Forms>();
            Add(d, '\u0621', 0xFE80, 0xFE80, 0xFE80, 0xFE80, false); // ء
            Add(d, '\u0622', 0xFE81, 0xFE82, 0xFE81, 0xFE82, false); // آ
            Add(d, '\u0623', 0xFE83, 0xFE84, 0xFE83, 0xFE84, false); // أ
            Add(d, '\u0624', 0xFE85, 0xFE86, 0xFE85, 0xFE86, false); // ؤ
            Add(d, '\u0625', 0xFE87, 0xFE88, 0xFE87, 0xFE88, false); // إ
            Add(d, '\u0626', 0xFE89, 0xFE8A, 0xFE8B, 0xFE8C, true);  // ئ
            Add(d, '\u0627', 0xFE8D, 0xFE8E, 0xFE8D, 0xFE8E, false); // ا
            Add(d, '\u0628', 0xFE8F, 0xFE90, 0xFE91, 0xFE92, true);  // ب
            Add(d, '\u0629', 0xFE93, 0xFE94, 0xFE93, 0xFE94, false); // ة
            Add(d, '\u062A', 0xFE95, 0xFE96, 0xFE97, 0xFE98, true);  // ت
            Add(d, '\u062B', 0xFE99, 0xFE9A, 0xFE9B, 0xFE9C, true);  // ث
            Add(d, '\u062C', 0xFE9D, 0xFE9E, 0xFE9F, 0xFEA0, true);  // ج
            Add(d, '\u062D', 0xFEA1, 0xFEA2, 0xFEA3, 0xFEA4, true);  // ح
            Add(d, '\u062E', 0xFEA5, 0xFEA6, 0xFEA7, 0xFEA8, true);  // خ
            Add(d, '\u062F', 0xFEA9, 0xFEAA, 0xFEA9, 0xFEAA, false); // د
            Add(d, '\u0630', 0xFEAB, 0xFEAC, 0xFEAB, 0xFEAC, false); // ذ
            Add(d, '\u0631', 0xFEAD, 0xFEAE, 0xFEAD, 0xFEAE, false); // ر
            Add(d, '\u0632', 0xFEAF, 0xFEB0, 0xFEAF, 0xFEB0, false); // ز
            Add(d, '\u0633', 0xFEB1, 0xFEB2, 0xFEB3, 0xFEB4, true);  // س
            Add(d, '\u0634', 0xFEB5, 0xFEB6, 0xFEB7, 0xFEB8, true);  // ش
            Add(d, '\u0635', 0xFEB9, 0xFEBA, 0xFEBB, 0xFEBC, true);  // ص
            Add(d, '\u0636', 0xFEBD, 0xFEBE, 0xFEBF, 0xFEC0, true);  // ض
            Add(d, '\u0637', 0xFEC1, 0xFEC2, 0xFEC3, 0xFEC4, true);  // ط
            Add(d, '\u0638', 0xFEC5, 0xFEC6, 0xFEC7, 0xFEC8, true);  // ظ
            Add(d, '\u0639', 0xFEC9, 0xFECA, 0xFECB, 0xFECC, true);  // ع
            Add(d, '\u063A', 0xFECD, 0xFECE, 0xFECF, 0xFED0, true);  // غ
            Add(d, '\u0641', 0xFED1, 0xFED2, 0xFED3, 0xFED4, true);  // ف
            Add(d, '\u0642', 0xFED5, 0xFED6, 0xFED7, 0xFED8, true);  // ق
            Add(d, '\u0643', 0xFED9, 0xFEDA, 0xFEDB, 0xFEDC, true);  // ك
            Add(d, '\u0644', 0xFEDD, 0xFEDE, 0xFEDF, 0xFEE0, true);  // ل
            Add(d, '\u0645', 0xFEE1, 0xFEE2, 0xFEE3, 0xFEE4, true);  // م
            Add(d, '\u0646', 0xFEE5, 0xFEE6, 0xFEE7, 0xFEE8, true);  // ن
            Add(d, '\u0647', 0xFEE9, 0xFEEA, 0xFEEB, 0xFEEC, true);  // ه
            Add(d, '\u0648', 0xFEED, 0xFEEE, 0xFEED, 0xFEEE, false); // و
            Add(d, '\u0649', 0xFEEF, 0xFEF0, 0xFEEF, 0xFEF0, false); // ى
            Add(d, '\u064A', 0xFEF1, 0xFEF2, 0xFEF3, 0xFEF4, true);  // ي
            // Persian letters
            Add(d, '\u067E', 0xFB56, 0xFB57, 0xFB58, 0xFB59, true);  // پ
            Add(d, '\u0686', 0xFB7A, 0xFB7B, 0xFB7C, 0xFB7D, true);  // چ
            Add(d, '\u0698', 0xFB8A, 0xFB8B, 0xFB8A, 0xFB8B, false); // ژ
            Add(d, '\u06A9', 0xFB8E, 0xFB8F, 0xFB90, 0xFB91, true);  // ک
            Add(d, '\u06AF', 0xFB92, 0xFB93, 0xFB94, 0xFB95, true);  // گ
            Add(d, '\u06CC', 0xFBFC, 0xFBFD, 0xFBFE, 0xFBFF, true);  // ی
            Add(d, '\u0640', -1, -1, -1, -1, true);                  // tatweel
            return d;
        }

        private static void Add(Dictionary<char, Forms> d, char c, int iso, int fin, int ini, int med, bool dual)
        {
            d[c] = new Forms { Iso = iso, Fin = fin, Ini = ini, Med = med, Dual = dual };
        }

        private static bool Joinable(char c)
        {
            return Table.ContainsKey(c);
        }

        private static string ShapeChars(string text)
        {
            StringBuilder sb = new StringBuilder(text.Length);
            bool prevJoins = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (IsFormattingRemoval(c)) { prevJoins = false; continue; }

                if (c == '\u0640') { sb.Append(c); prevJoins = true; continue; }

                if (c == '\u0644' && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    int lig = LamAlefLigature(next);
                    if (lig >= 0)
                    {
                        int form = prevJoins ? lig + 1 : lig;
                        sb.Append((char)form);
                        i++;
                        prevJoins = false;
                        continue;
                    }
                }

                Forms f;
                if (!Table.TryGetValue(c, out f))
                {
                    sb.Append(c);
                    prevJoins = false;
                    continue;
                }

                bool nextJoinsBack = i + 1 < text.Length &&
                    (text[i + 1] == '\u0640' || Joinable(text[i + 1]));

                int code;
                if (f.Dual)
                {
                    if (prevJoins && nextJoinsBack) code = f.Med;
                    else if (prevJoins) code = f.Fin;
                    else if (nextJoinsBack) code = f.Ini;
                    else code = f.Iso;
                }
                else
                {
                    code = prevJoins ? f.Fin : f.Iso;
                }
                sb.Append((char)code);
                prevJoins = f.Dual;
            }
            return sb.ToString();
        }

        private static int LamAlefLigature(char alef)
        {
            switch (alef)
            {
                case '\u0622': return 0xFEF5; // آ
                case '\u0623': return 0xFEF7; // أ
                case '\u0625': return 0xFEF9; // إ
                case '\u0627': return 0xFEFB; // ا
                default: return -1;
            }
        }
    }
}
