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
    [BepInPlugin("com.sabanet.casualties.fa.rtl", "Casualties Unknown FA RTL", "1.22.2")]
    public class FaRtlPlugin : BaseUnityPlugin
    {
        private static Harmony _harmony;
        private void Awake()
        {
            Log = Logger;
            _harmony = new Harmony("com.sabanet.casualties.fa.rtl");
            _harmony.PatchAll(typeof(Patches));
            PatchOptionalTmpMethods();
            Logger.LogInfo("Persian RTL render patch initialized (v1.22.2).");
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
        // Tooltip steady-state cache to avoid per-frame layout/mesh rebuilds
        private static TMP_Text _lastTooltipDescRef;
        private static string _lastTooltipDescText;
        private static float _lastTooltipDescW = float.NaN;
        private static bool _lastTooltipHasBg = false;
        private static float _lastTooltipBgMinX = float.NaN;
        private static float _lastTooltipBgMaxX = float.NaN;
        private static float _lastTooltipBgMinY = float.NaN;
        private static float _lastTooltipBgMaxY = float.NaN;
        // Reflection only for private PlayerCamera.recipeItemPreviewObjects
        private static readonly FieldInfo _pcRecipePreviewsField =
            typeof(PlayerCamera).GetField("recipeItemPreviewObjects", BindingFlags.Instance | BindingFlags.NonPublic);
        // Reusable buffers for trade & crafting alignment (zero per-call allocations)
        private static readonly Vector3[] _tradeCornersA = new Vector3[4];
        private static readonly Vector3[] _tradeCornersB = new Vector3[4];
        private static readonly Vector3[] _tradeCornersC = new Vector3[4];
        private static readonly List<Transform> _repGroup = new List<Transform>(16);
        private static readonly List<Transform> _pinnedBtns = new List<Transform>(4);
        private static readonly List<Vector3> _pinnedPos = new List<Vector3>(4);
        private static readonly List<Vector3> _pinnedScale = new List<Vector3>(4);
        private static readonly List<PreviewEntry> _previewEntries = new List<PreviewEntry>(16);
        private static int _tradeFixLogCount = 0;
        private struct PreviewEntry
        {
            public RectTransform IconRt;
            public RectTransform BoxRt;
            public float MinX, MaxX, MinY, MaxY, CenterY;
            public bool Grouped;
        }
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
        private static void ResetTooltipCache()
        {
            _lastShiftedBgMinX = float.NaN;
            _lastShiftedBgMaxX = float.NaN;
            _lastTooltipDescRef = null;
            _lastTooltipDescText = null;
            _lastTooltipDescW = float.NaN;
            _lastTooltipHasBg = false;
            _lastTooltipBgMinX = float.NaN;
            _lastTooltipBgMaxX = float.NaN;
            _lastTooltipBgMinY = float.NaN;
            _lastTooltipBgMaxY = float.NaN;
        }
        private static RectTransform ToRect(Component comp)
        {
            if (comp == null) return null;
            RectTransform rt = comp as RectTransform;
            return rt != null ? rt : comp.GetComponent<RectTransform>();
        }
        private static RectTransform ToRect(GameObject go)
        {
            return go != null ? go.GetComponent<RectTransform>() : null;
        }
        // --- Shared geometry helpers ---
        private static void GetWorldRect(
            RectTransform rt, Vector3[] corners,
            out float minX, out float maxX, out float minY, out float maxY)
        {
            rt.GetWorldCorners(corners);
            minX = corners[0].x;
            maxX = corners[0].x;
            minY = corners[0].y;
            maxY = corners[0].y;
            for (int i = 1; i < 4; i++)
            {
                float x = corners[i].x;
                float y = corners[i].y;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        private static void GetCombinedWorldRect(
            RectTransform r1, RectTransform r2, RectTransform r3,
            out float minX, out float maxX, out float minY, out float maxY)
        {
            minX = float.MaxValue;
            maxX = float.MinValue;
            minY = float.MaxValue;
            maxY = float.MinValue;
            RectTransform[] arr = new RectTransform[] { r1, r2, r3 };
            for (int i = 0; i < arr.Length; i++)
            {
                RectTransform r = arr[i];
                if (r == null || !r.gameObject.activeInHierarchy) continue;
                float a, b, c, d;
                GetWorldRect(r, _tradeCornersC, out a, out b, out c, out d);
                if (a < minX) minX = a;
                if (b > maxX) maxX = b;
                if (c < minY) minY = c;
                if (d > maxY) maxY = d;
            }
        }
        private static RectTransform FindLowestCommonAncestor(Transform a, Transform b)
        {
            if (a == null || b == null) return null;
            Transform curA = a;
            while (curA != null)
            {
                Transform curB = b;
                while (curB != null)
                {
                    if (curA == curB)
                        return curA as RectTransform;
                    curB = curB.parent;
                }
                curA = curA.parent;
            }
            return null;
        }
        private static Transform FindDirectChildToward(Transform ancestor, Transform descendant)
        {
            if (ancestor == null || descendant == null || ancestor == descendant) return null;
            Transform cur = descendant;
            while (cur != null && cur.parent != null)
            {
                if (cur.parent == ancestor) return cur;
                cur = cur.parent;
            }
            return null;
        }
        private static bool ContainsAll(Transform container, Transform t1, Transform t2, Transform t3)
        {
            if (container == null) return false;
            if (t1 != null && t1 != container && !t1.IsChildOf(container)) return false;
            if (t2 != null && t2 != container && !t2.IsChildOf(container)) return false;
            if (t3 != null && t3 != container && !t3.IsChildOf(container)) return false;
            return true;
        }
        private static bool OverlapsHierarchy(Transform a, Transform b)
        {
            if (a == null || b == null) return false;
            return a == b || a.IsChildOf(b) || b.IsChildOf(a);
        }
        private static void AddUniqueTopTransform(List<Transform> list, Transform candidate)
        {
            if (candidate == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Transform existing = list[i];
                if (existing == candidate || candidate.IsChildOf(existing))
                    return;
                if (existing.IsChildOf(candidate))
                    list.RemoveAt(i);
            }
            list.Add(candidate);
        }
        // --- Crafting panel RTL mirroring: pin button (Info box) & ingredient preview circles (Materials box) ---
        private static RectTransform FindEnclosingBoxUnder(RectTransform panelRt, RectTransform targetRt)
        {
            if (panelRt == null || targetRt == null) return null;
            float tMinX, tMaxX, tMinY, tMaxY;
            GetWorldRect(targetRt, _tradeCornersC, out tMinX, out tMaxX, out tMinY, out tMaxY);
            float tW = tMaxX - tMinX;
            float pMinX, pMaxX, pMinY, pMaxY;
            GetWorldRect(panelRt, _tradeCornersC, out pMinX, out pMaxX, out pMinY, out pMaxY);
            float panelW = pMaxX - pMinX;
            RectTransform best = null;
            float bestArea = float.MaxValue;
            int count = panelRt.childCount;
            for (int i = 0; i < count; i++)
            {
                Transform ch = panelRt.GetChild(i);
                if (ch == null || ch == targetRt || !ch.gameObject.activeInHierarchy) continue;
                if (OverlapsHierarchy(ch, targetRt)) continue;
                Graphic g = ch.GetComponent<Graphic>();
                if (g == null || g is TMP_Text || g is Text) continue;
                RectTransform crt = ch as RectTransform;
                if (crt == null) continue;
                float rMinX, rMaxX, rMinY, rMaxY;
                GetWorldRect(crt, _tradeCornersC, out rMinX, out rMaxX, out rMinY, out rMaxY);
                float rw = rMaxX - rMinX;
                float rh = rMaxY - rMinY;
                if (rw <= tW * 2.5f || rh <= 12f) continue;
                if (panelW > 12f && (rw >= panelW * 0.75f || rw < panelW * 0.25f)) continue;
                if (rMinX > tMinX + 4f || rMaxX < tMaxX - 4f || rMinY > tMinY + 4f || rMaxY < tMaxY - 4f) continue;
                float area = rw * rh;
                if (area < bestArea)
                {
                    bestArea = area;
                    best = crt;
                }
            }
            return best;
        }
        private static RectTransform ResolveCraftingSubBox(RectTransform panelRt, RectTransform itemRt)
        {
            if (itemRt == null) return null;
            float iMinX, iMaxX, iMinY, iMaxY;
            GetWorldRect(itemRt, _tradeCornersC, out iMinX, out iMaxX, out iMinY, out iMaxY);
            float itemW = iMaxX - iMinX;
            float panelW = 0f;
            if (panelRt != null)
            {
                float pMinX, pMaxX, pMinY, pMaxY;
                GetWorldRect(panelRt, _tradeCornersC, out pMinX, out pMaxX, out pMinY, out pMaxY);
                panelW = pMaxX - pMinX;
            }
            Transform cur = itemRt.parent;
            while (cur != null && cur != panelRt)
            {
                RectTransform crt = cur as RectTransform;
                if (crt != null)
                {
                    float bMinX, bMaxX, bMinY, bMaxY;
                    GetWorldRect(crt, _tradeCornersC, out bMinX, out bMaxX, out bMinY, out bMaxY);
                    float bw = bMaxX - bMinX;
                    if (bw > itemW * 2.5f && (panelW <= 12f || bw >= panelW * 0.28f))
                        return crt;
                }
                cur = cur.parent;
            }
            return FindEnclosingBoxUnder(panelRt, itemRt);
        }
        private static bool HasTextChild(Transform tr)
        {
            if (tr == null) return false;
            return tr.GetComponentInChildren<TMP_Text>(false) != null
                || tr.GetComponentInChildren<Text>(false) != null;
        }
        private static TextAnchor FlipRightAnchorToLeft(TextAnchor a)
        {
            if (a == TextAnchor.UpperRight) return TextAnchor.UpperLeft;
            if (a == TextAnchor.MiddleRight) return TextAnchor.MiddleLeft;
            if (a == TextAnchor.LowerRight) return TextAnchor.LowerLeft;
            return a;
        }
        private static void MirrorPinButtonInInfoBox(PlayerCamera playerCam, RectTransform panelRt)
        {
            RectTransform pinImgRt = ToRect(playerCam.pinRecipeImage);
            if (pinImgRt == null || !pinImgRt.gameObject.activeInHierarchy) return;
            RectTransform pinMoveRt = pinImgRt;
            if (pinImgRt.GetComponent<Button>() == null && pinImgRt.parent != null)
            {
                Button parentBtn = pinImgRt.parent.GetComponent<Button>();
                if (parentBtn != null && parentBtn.gameObject != playerCam.craftingPanel)
                {
                    RectTransform pRt = parentBtn.GetComponent<RectTransform>();
                    if (pRt != null) pinMoveRt = pRt;
                }
            }
            RectTransform boxRt = ResolveCraftingSubBox(panelRt, pinMoveRt);
            if (boxRt == null) return;
            float boxMinX, boxMaxX, boxMinY, boxMaxY;
            GetWorldRect(boxRt, _tradeCornersB, out boxMinX, out boxMaxX, out boxMinY, out boxMaxY);
            if (boxMaxX - boxMinX <= 12f) return;
            float pinMinX, pinMaxX, pinMinY, pinMaxY;
            GetWorldRect(pinMoveRt, _tradeCornersA, out pinMinX, out pinMaxX, out pinMinY, out pinMaxY);
            float boxCenterX = (boxMinX + boxMaxX) * 0.5f;
            float pinCenterX = (pinMinX + pinMaxX) * 0.5f;
            if (pinCenterX <= boxCenterX) return;
            float newCenterX = boxMinX + (boxMaxX - pinCenterX);
            Vector3 pos = pinMoveRt.position;
            pos.x += (newCenterX - pinCenterX);
            pinMoveRt.position = pos;
        }
        private static void MirrorPreviewIconsInMaterialsBox(PlayerCamera playerCam, RectTransform panelRt)
        {
            if (_pcRecipePreviewsField == null) return;
            List<GameObject> previews = _pcRecipePreviewsField.GetValue(playerCam) as List<GameObject>;
            if (previews == null || previews.Count == 0) return;
            _previewEntries.Clear();
            for (int i = 0; i < previews.Count; i++)
            {
                GameObject go = previews[i];
                if (go == null || !go.activeInHierarchy) continue;
                RectTransform iconRt = ToRect(go);
                if (iconRt == null) continue;
                RectTransform boxRt = ResolveCraftingSubBox(panelRt, iconRt);
                if (boxRt == null) continue;
                float iMinX, iMaxX, iMinY, iMaxY;
                GetWorldRect(iconRt, _tradeCornersA, out iMinX, out iMaxX, out iMinY, out iMaxY);
                if (iMaxX - iMinX <= 1f || iMaxY - iMinY <= 1f) continue;
                PreviewEntry e = new PreviewEntry();
                e.IconRt = iconRt;
                e.BoxRt = boxRt;
                e.MinX = iMinX;
                e.MaxX = iMaxX;
                e.MinY = iMinY;
                e.MaxY = iMaxY;
                e.CenterY = (iMinY + iMaxY) * 0.5f;
                e.Grouped = false;
                _previewEntries.Add(e);
            }
            int total = _previewEntries.Count;
            if (total == 0)
            {
                _previewEntries.Clear();
                return;
            }
            List<int> row = new List<int>(8);
            for (int i = 0; i < total; i++)
            {
                PreviewEntry seed = _previewEntries[i];
                if (seed.Grouped) continue;
                seed.Grouped = true;
                _previewEntries[i] = seed;
                row.Clear();
                row.Add(i);
                float rowMinX = seed.MinX;
                float rowMaxX = seed.MaxX;
                float rowY = seed.CenterY;
                float rowTolY = Math.Max(8f, (seed.MaxY - seed.MinY) * 0.6f);
                for (int j = i + 1; j < total; j++)
                {
                    PreviewEntry cand = _previewEntries[j];
                    if (cand.Grouped || cand.BoxRt != seed.BoxRt) continue;
                    if (Math.Abs(cand.CenterY - rowY) > rowTolY) continue;
                    cand.Grouped = true;
                    _previewEntries[j] = cand;
                    row.Add(j);
                    if (cand.MinX < rowMinX) rowMinX = cand.MinX;
                    if (cand.MaxX > rowMaxX) rowMaxX = cand.MaxX;
                }
                float boxMinX, boxMaxX, boxMinY, boxMaxY;
                GetWorldRect(seed.BoxRt, _tradeCornersB, out boxMinX, out boxMaxX, out boxMinY, out boxMaxY);
                float boxW = boxMaxX - boxMinX;
                if (boxW <= 12f) continue;
                float boxCenterX = (boxMinX + boxMaxX) * 0.5f;
                float rowCenterX = (rowMinX + rowMaxX) * 0.5f;
                if (rowCenterX <= boxCenterX) continue;
                Transform sharedParent = seed.IconRt.parent;
                bool sameParent = sharedParent != null;
                for (int r = 1; r < row.Count && sameParent; r++)
                {
                    if (_previewEntries[row[r]].IconRt.parent != sharedParent)
                        sameParent = false;
                }
                HorizontalLayoutGroup hlg = sameParent ? sharedParent.GetComponent<HorizontalLayoutGroup>() : null;
                if (hlg != null)
                {
                    RectTransform parentRt = sharedParent as RectTransform;
                    if (parentRt != null)
                    {
                        float pMinX, pMaxX, pMinY, pMaxY;
                        GetWorldRect(parentRt, _tradeCornersC, out pMinX, out pMaxX, out pMinY, out pMaxY);
                        if (pMaxX - pMinX >= boxW * 0.7f)
                        {
                            TextAnchor flipped = FlipRightAnchorToLeft(hlg.childAlignment);
                            if (flipped != hlg.childAlignment)
                                hlg.childAlignment = flipped;
                            continue;
                        }
                        if (!HasTextChild(sharedParent))
                        {
                            float pCenterX = (pMinX + pMaxX) * 0.5f;
                            if (pCenterX > boxCenterX)
                            {
                                float newPCx = boxMinX + (boxMaxX - pCenterX);
                                Vector3 pp = parentRt.position;
                                pp.x += (newPCx - pCenterX);
                                parentRt.position = pp;
                            }
                            continue;
                        }
                    }
                }
                for (int r = 0; r < row.Count; r++)
                {
                    PreviewEntry item = _previewEntries[row[r]];
                    float icx = (item.MinX + item.MaxX) * 0.5f;
                    float newIcx = boxMinX + (boxMaxX - icx);
                    Vector3 ip = item.IconRt.position;
                    ip.x += (newIcx - icx);
                    item.IconRt.position = ip;
                }
            }
            _previewEntries.Clear();
        }
        private static void MirrorCraftingRightPanel(PlayerCamera playerCam)
        {
            try
            {
                if (playerCam == null) return;
                GameObject panelGo = playerCam.craftingPanel;
                if (panelGo == null || !panelGo.activeInHierarchy) return;
                RectTransform panelRt = ToRect(panelGo);
                if (panelRt == null) return;
                MirrorPinButtonInInfoBox(playerCam, panelRt);
                MirrorPreviewIconsInMaterialsBox(playerCam, panelRt);
            }
            catch { }
        }
        [HarmonyPatch(typeof(PlayerCamera), "RefreshCurrentlySelectedRecipe")]
        [HarmonyPostfix]
        public static void PlayerCameraRefreshSelectedRecipePostfix(PlayerCamera __instance)
        {
            MirrorCraftingRightPanel(__instance);
        }
        [HarmonyPatch(typeof(PlayerCamera), "OpenCraftScreen")]
        [HarmonyPostfix]
        public static void PlayerCameraOpenCraftScreenPostfix(PlayerCamera __instance)
        {
            MirrorCraftingRightPanel(__instance);
        }
        [HarmonyPatch(typeof(PlayerCamera), "PinRecipe")]
        [HarmonyPostfix]
        public static void PlayerCameraPinRecipePostfix(PlayerCamera __instance)
        {
            MirrorCraftingRightPanel(__instance);
        }
        private static void PinChildIfInside(Transform repBoxRt, Transform child)
        {
            if (child == null || child == repBoxRt || !child.IsChildOf(repBoxRt)) return;
            for (int i = 0; i < _pinnedBtns.Count; i++)
            {
                if (_pinnedBtns[i] == child) return;
            }
            _pinnedBtns.Add(child);
            _pinnedPos.Add(child.position);
            _pinnedScale.Add(child.localScale);
        }
        // --- Trade menu overlap fix: keep haggle button aligned above hug/threaten/sleep; move/fit entire rep panel group as a rigid body ---
        private static void FixTradePanelOverlap(PlayerCamera playerCam)
        {
            try
            {
                if (playerCam == null) return;
                GameObject tradeMenu = playerCam.tradeMenu;
                if (tradeMenu == null || !tradeMenu.activeInHierarchy) return;
                RectTransform btnRt = ToRect(playerCam.tradeHaggleButton);
                RectTransform haggleImgRt = ToRect(playerCam.traderHagglebutton);
                if (btnRt == null || !btnRt.gameObject.activeInHierarchy)
                    btnRt = haggleImgRt;
                if (btnRt == null || !btnRt.gameObject.activeInHierarchy) return;
                RectTransform repBarRt = ToRect(playerCam.traderRepBar);
                if (repBarRt == null || !repBarRt.gameObject.activeInHierarchy) return;
                RectTransform repTextRt = ToRect(playerCam.traderRepText);
                RectTransform valTextRt = ToRect(playerCam.traderValueText);
                RectTransform threatenRt = ToRect(playerCam.tradeThreatenButton);
                RectTransform sleepRt = ToRect(playerCam.tradeSleepButton);
                RectTransform hugRt = ToRect(playerCam.tradeHugButton);
                RectTransform playerInvRt = ToRect(playerCam.playerInventory);
                RectTransform traderInvRt = ToRect(playerCam.traderInventory);
                RectTransform giveObjRt = ToRect(playerCam.tradeGiveObject);
                RectTransform common = FindLowestCommonAncestor(btnRt, repBarRt);
                if (common == null) return;
                float bMinX, bMaxX, bMinY, bMaxY;
                GetWorldRect(btnRt, _tradeCornersA, out bMinX, out bMaxX, out bMinY, out bMaxY);
                if (haggleImgRt != null && haggleImgRt != btnRt && haggleImgRt.gameObject.activeInHierarchy &&
                    haggleImgRt.IsChildOf(btnRt))
                {
                    float imnX, imxX, imnY, imyY;
                    GetWorldRect(haggleImgRt, _tradeCornersC, out imnX, out imxX, out imnY, out imyY);
                    if (imnX < bMinX) bMinX = imnX;
                    if (imxX > bMaxX) bMaxX = imxX;
                    if (imnY < bMinY) bMinY = imnY;
                    if (imyY > bMaxY) bMaxY = imyY;
                }
                float bW = bMaxX - bMinX;
                if (bW <= 4f) return;
                float bCenterX = (bMinX + bMaxX) * 0.5f;
                Transform btnBranch = FindDirectChildToward(common, btnRt);
                RectTransform repBranch = FindDirectChildToward(common, repBarRt) as RectTransform;
                RectTransform repBoxRt = null;
                if (repBranch != null && repBranch != btnBranch &&
                    (btnBranch == null || !OverlapsHierarchy(repBranch, btnBranch)) &&
                    ContainsAll(repBranch, repBarRt, repTextRt, valTextRt))
                {
                    repBoxRt = repBranch;
                }
                else
                {
                    repBoxRt = FindEnclosingRepImage(common, btnBranch, repBarRt, repTextRt, valTextRt, bCenterX);
                    if (repBoxRt == null &&
                        common != tradeMenu.transform &&
                        ContainsAll(common, repBarRt, repTextRt, valTextRt))
                    {
                        float cMinX, cMaxX, cMinY, cMaxY;
                        GetWorldRect(common, _tradeCornersC, out cMinX, out cMaxX, out cMinY, out cMaxY);
                        if ((cMaxX - cMinX) < bW * 6f && (cMinX + cMaxX) * 0.5f > bCenterX)
                            repBoxRt = common;
                    }
                }
                if (repBoxRt == null) return;
                if (repBoxRt.parent != null && repBoxRt.parent.GetComponent<HorizontalLayoutGroup>() != null)
                {
                    if (_tradeFixLogCount < 2)
                    {
                        _tradeFixLogCount++;
                        FaRtlPlugin.Log.LogInfo("[TRADEFIX] skipped (HorizontalLayoutGroup on '" + repBoxRt.parent.name + "')");
                    }
                    return;
                }
                float rMinX, rMaxX, rMinY, rMaxY;
                GetWorldRect(repBoxRt, _tradeCornersB, out rMinX, out rMaxX, out rMinY, out rMaxY);
                float repW = rMaxX - rMinX;
                float repH = rMaxY - rMinY;
                if (repW <= 4f || repH <= 4f) return;
                if (bMaxY <= rMinY + 1f || bMinY >= rMaxY - 1f) return;
                if (bMinX >= rMinX) return;
                float gapWorld = 4f * Math.Max(0.5f, Math.Abs(repBoxRt.lossyScale.x));
                float targetMinX = bMaxX + gapWorld;
                if (rMinX >= targetMinX - 0.5f) return;
                Canvas canvas = repBoxRt.GetComponentInParent<Canvas>();
                Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) ? canvas.worldCamera : null;
                float rightLimitWorld = float.MaxValue;
                RectTransform rootRt = (canvas != null && canvas.rootCanvas != null)
                    ? (canvas.rootCanvas.transform as RectTransform)
                    : (canvas != null ? canvas.transform as RectTransform : null);
                if (rootRt != null)
                {
                    Vector2 scrRightLocal;
                    if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                            rootRt, new Vector2(Screen.width - 4f, Screen.height * 0.5f), cam, out scrRightLocal))
                    {
                        rightLimitWorld = rootRt.TransformPoint(scrRightLocal).x;
                    }
                }
                if (playerInvRt != null && playerInvRt.gameObject.activeInHierarchy &&
                    !OverlapsHierarchy(repBoxRt, playerInvRt))
                {
                    float pMinX, pMaxX, pMinY, pMaxY;
                    GetWorldRect(playerInvRt, _tradeCornersC, out pMinX, out pMaxX, out pMinY, out pMaxY);
                    if (pMaxX - pMinX > 40f && pMinX > targetMinX + repW * 0.65f && pMinX - gapWorld < rightLimitWorld)
                    {
                        rightLimitWorld = pMinX - gapWorld;
                    }
                }
                RectTransform nameTextRt = ToRect(playerCam.traderNameText);
                RectTransform nameBoxRt = PickNameBox(nameTextRt, common, repBoxRt, btnRt);
                float oldNameTopY = 0f;
                float oldNameGapY = 0f;
                if (nameBoxRt != null)
                {
                    float nnMinX, nnMaxX, nnMinY, nnMaxY;
                    GetWorldRect(nameBoxRt, _tradeCornersC, out nnMinX, out nnMaxX, out nnMinY, out nnMaxY);
                    oldNameTopY = nnMaxY;
                    oldNameGapY = rMinY - nnMaxY;
                }
                _repGroup.Clear();
                _pinnedBtns.Clear();
                _pinnedPos.Clear();
                _pinnedScale.Clear();
                AddUniqueTopTransform(_repGroup, repBoxRt);
                if (repBoxRt == common)
                {
                    PinChildIfInside(repBoxRt, btnRt);
                    PinChildIfInside(repBoxRt, threatenRt);
                    PinChildIfInside(repBoxRt, sleepRt);
                    PinChildIfInside(repBoxRt, hugRt);
                    PinChildIfInside(repBoxRt, playerInvRt);
                    PinChildIfInside(repBoxRt, traderInvRt);
                    PinChildIfInside(repBoxRt, giveObjRt);
                }
                else
                {
                    float padX = 4f * Math.Max(0.5f, Math.Abs(repBoxRt.lossyScale.x));
                    float padY = 4f * Math.Max(0.5f, Math.Abs(repBoxRt.lossyScale.y));
                    int cCount = common.childCount;
                    for (int i = 0; i < cCount; i++)
                    {
                        Transform ch = common.GetChild(i);
                        if (ch == null || ch == repBoxRt || ch == btnBranch || !ch.gameObject.activeInHierarchy) continue;
                        if (OverlapsHierarchy(ch, btnRt)) continue;
                        if (nameBoxRt != null && OverlapsHierarchy(ch, nameBoxRt)) continue;
                        if (threatenRt != null && OverlapsHierarchy(ch, threatenRt)) continue;
                        if (sleepRt != null && OverlapsHierarchy(ch, sleepRt)) continue;
                        if (hugRt != null && OverlapsHierarchy(ch, hugRt)) continue;
                        if (playerInvRt != null && OverlapsHierarchy(ch, playerInvRt)) continue;
                        if (traderInvRt != null && OverlapsHierarchy(ch, traderInvRt)) continue;
                        if (giveObjRt != null && OverlapsHierarchy(ch, giveObjRt)) continue;
                        RectTransform crt = ch as RectTransform;
                        if (crt == null) continue;
                        bool isKnownRepMember = OverlapsHierarchy(ch, repBarRt)
                            || (repTextRt != null && OverlapsHierarchy(ch, repTextRt))
                            || (valTextRt != null && OverlapsHierarchy(ch, valTextRt));
                        if (!isKnownRepMember)
                        {
                            float cmnX, cmxX, cmnY, cmyY;
                            GetWorldRect(crt, _tradeCornersC, out cmnX, out cmxX, out cmnY, out cmyY);
                            float cw = cmxX - cmnX;
                            float chh = cmyY - cmnY;
                            if (cw > repW * 1.15f || chh > repH * 1.15f) continue;
                            float ccx = (cmnX + cmxX) * 0.5f;
                            float ccy = (cmnY + cmyY) * 0.5f;
                            if (ccx < rMinX - padX || ccx > rMaxX + padX || ccy < rMinY - padY || ccy > rMaxY + padY) continue;
                        }
                        AddUniqueTopTransform(_repGroup, ch);
                    }
                }
                float availW = rightLimitWorld - targetMinX;
                float appliedScale = 1f;
                if (availW < repW && availW >= repW * 0.60f)
                {
                    appliedScale = Mathf.Clamp(availW / repW, 0.65f, 1f);
                }
                float oldTopY = rMaxY;
                float anchorX = rMinX;
                float anchorY = oldTopY;
                for (int i = 0; i < _repGroup.Count; i++)
                {
                    Transform tr = _repGroup[i];
                    Vector3 p = tr.position;
                    p.x = targetMinX + (p.x - anchorX) * appliedScale;
                    p.y = oldTopY + (p.y - anchorY) * appliedScale;
                    tr.position = p;
                    if (appliedScale < 0.999f)
                    {
                        Vector3 ls = tr.localScale;
                        ls.x *= appliedScale;
                        ls.y *= appliedScale;
                        tr.localScale = ls;
                    }
                }
                for (int i = 0; i < _pinnedBtns.Count; i++)
                {
                    Transform pTr = _pinnedBtns[i];
                    if (appliedScale < 0.999f)
                    {
                        Vector3 sc = _pinnedScale[i];
                        sc.x /= appliedScale;
                        sc.y /= appliedScale;
                        pTr.localScale = sc;
                    }
                    pTr.position = _pinnedPos[i];
                }
                float nrMinX, nrMaxX, nrMinY, nrMaxY;
                GetWorldRect(repBoxRt, _tradeCornersB, out nrMinX, out nrMaxX, out nrMinY, out nrMaxY);
                float fixDx = targetMinX - nrMinX;
                float fixDy = oldTopY - nrMaxY;
                if (Math.Abs(fixDx) > 0.25f || Math.Abs(fixDy) > 0.25f)
                {
                    for (int i = 0; i < _repGroup.Count; i++)
                    {
                        Transform tr = _repGroup[i];
                        Vector3 p = tr.position;
                        p.x += fixDx;
                        p.y += fixDy;
                        tr.position = p;
                    }
                    for (int i = 0; i < _pinnedBtns.Count; i++)
                        _pinnedBtns[i].position = _pinnedPos[i];
                    nrMinX += fixDx;
                    nrMaxX += fixDx;
                    nrMinY += fixDy;
                    nrMaxY += fixDy;
                }
                float finalRCenterX = (nrMinX + nrMaxX) * 0.5f;
                if (nameBoxRt != null)
                {
                    float nnMinX, nnMaxX, nnMinY, nnMaxY;
                    GetWorldRect(nameBoxRt, _tradeCornersC, out nnMinX, out nnMaxX, out nnMinY, out nnMaxY);
                    float nCenterX = (nnMinX + nnMaxX) * 0.5f;
                    float ndx = finalRCenterX - nCenterX;
                    if (nnMinX + ndx < targetMinX)
                        ndx = targetMinX - nnMinX;
                    float ndy = 0f;
                    if (appliedScale < 0.999f || Math.Abs(oldNameTopY - nnMaxY) > 0.5f)
                        ndy = (nrMinY - oldNameGapY) - nnMaxY;
                    Vector3 np = nameBoxRt.position;
                    np.x += ndx;
                    np.y += ndy;
                    nameBoxRt.position = np;
                }
                _repGroup.Clear();
                _pinnedBtns.Clear();
                _pinnedPos.Clear();
                _pinnedScale.Clear();
            }
            catch { }
        }
        private static RectTransform FindEnclosingRepImage(
            RectTransform common, Transform btnTr,
            RectTransform repBarRt, RectTransform repTextRt, RectTransform valTextRt,
            float btnCenterX)
        {
            float tMinX, tMaxX, tMinY, tMaxY;
            GetCombinedWorldRect(repBarRt, repTextRt, valTextRt, out tMinX, out tMaxX, out tMinY, out tMaxY);
            if (tMaxX <= tMinX) return null;
            float cMinX, cMaxX, cMinY, cMaxY;
            GetWorldRect(common, _tradeCornersC, out cMinX, out cMaxX, out cMinY, out cMaxY);
            float commonW = cMaxX - cMinX;
            RectTransform best = null;
            float bestArea = float.MaxValue;
            int count = common.childCount;
            for (int i = 0; i < count; i++)
            {
                Transform ch = common.GetChild(i);
                if (ch == null || ch == btnTr || !ch.gameObject.activeInHierarchy) continue;
                if (btnTr != null && OverlapsHierarchy(ch, btnTr)) continue;
                Graphic g = ch.GetComponent<Graphic>();
                if (g == null || g is TMP_Text || g is Text) continue;
                RectTransform crt = ch as RectTransform;
                if (crt == null) continue;
                float rMinX, rMaxX, rMinY, rMaxY;
                GetWorldRect(crt, _tradeCornersC, out rMinX, out rMaxX, out rMinY, out rMaxY);
                float rw = rMaxX - rMinX;
                float rh = rMaxY - rMinY;
                if (rw <= 12f || rh <= 12f) continue;
                if (commonW > 12f && rw >= commonW * 0.98f) continue;
                if (rMinX > tMinX + 2f || rMaxX < tMaxX - 2f || rMinY > tMinY + 2f || rMaxY < tMaxY - 2f) continue;
                if ((rMinX + rMaxX) * 0.5f <= btnCenterX) continue;
                float area = rw * rh;
                if (area < bestArea)
                {
                    bestArea = area;
                    best = crt;
                }
            }
            return best;
        }
        private static RectTransform PickNameBox(
            RectTransform nameTextRt, RectTransform common, RectTransform repBoxRt, RectTransform btnRt)
        {
            if (nameTextRt == null || !nameTextRt.gameObject.activeInHierarchy) return null;
            if (nameTextRt == repBoxRt || nameTextRt.IsChildOf(repBoxRt)) return null;
            float rMinX, rMaxX, rMinY, rMaxY;
            GetWorldRect(repBoxRt, _tradeCornersC, out rMinX, out rMaxX, out rMinY, out rMaxY);
            float repW = rMaxX - rMinX;
            RectTransform chosen = nameTextRt;
            Transform cur = nameTextRt.parent;
            while (cur != null && cur != common)
            {
                RectTransform crt = cur as RectTransform;
                if (crt == null) break;
                if (repBoxRt.IsChildOf(cur) || (btnRt != null && btnRt.IsChildOf(cur))) break;
                float cnMinX, cnMaxX, cnMinY, cnMaxY;
                GetWorldRect(crt, _tradeCornersC, out cnMinX, out cnMaxX, out cnMinY, out cnMaxY);
                float cw = cnMaxX - cnMinX;
                float ch = cnMaxY - cnMinY;
                if (repW > 12f && cw > repW * 1.15f) break;
                if (ch > (rMaxY - rMinY) * 1.5f) break;
                chosen = crt;
                cur = cur.parent;
            }
            return chosen;
        }
        [HarmonyPatch(typeof(PlayerCamera), "UpdateTradeTexts")]
        [HarmonyPostfix]
        public static void PlayerCameraUpdateTradeTextsPostfix(PlayerCamera __instance)
        {
            FixTradePanelOverlap(__instance);
        }
        [HarmonyPatch(typeof(PlayerCamera), "ToggleTradeMenu")]
        [HarmonyPostfix]
        public static void PlayerCameraToggleTradeMenuPostfix(PlayerCamera __instance)
        {
            FixTradePanelOverlap(__instance);
        }
        [HarmonyPatch(typeof(PlayerCamera), "RefreshTraderInventories")]
        [HarmonyPostfix]
        public static void PlayerCameraRefreshTraderInventoriesPostfix(PlayerCamera __instance)
        {
            FaRtl.MarginCacheVersion++;
            FixTradePanelOverlap(__instance);
        }
        private static bool TryGetDescBgLocalBoundsFull(
            TMP_Text desc,
            out float bgMinX, out float bgMaxX,
            out float bgMinY, out float bgMaxY)
        {
            bgMinX = 0f;
            bgMaxX = 0f;
            bgMinY = 0f;
            bgMaxY = 0f;
            if (desc == null || !object.ReferenceEquals(desc, _gdDescObj)) return false;
            if (_gdDescBgRt == null || !_gdDescBgRt.gameObject.activeInHierarchy) return false;
            RectTransform textRt = desc.rectTransform;
            if (textRt == null) return false;
            _gdDescBgRt.GetWorldCorners(_bgCorners);
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minY = float.MaxValue;
            float maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 local = textRt.InverseTransformPoint(_bgCorners[i]);
                if (local.x < minX) minX = local.x;
                if (local.x > maxX) maxX = local.x;
                if (local.y < minY) minY = local.y;
                if (local.y > maxY) maxY = local.y;
            }
            if (maxX - minX <= 12f || maxY - minY <= 12f) return false;
            bgMinX = minX;
            bgMaxX = maxX;
            bgMinY = minY;
            bgMaxY = maxY;
            return true;
        }
        internal static bool TryGetDescBgLocalBounds(TMP_Text desc, out float bgMinX, out float bgMaxX)
        {
            float bgMinY, bgMaxY;
            return TryGetDescBgLocalBoundsFull(desc, out bgMinX, out bgMaxX, out bgMinY, out bgMaxY);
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
                float bgMinX, bgMaxX, bgMinY, bgMaxY;
                if (!TryGetDescBgLocalBoundsFull(desc, out bgMinX, out bgMaxX, out bgMinY, out bgMaxY)) return;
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
            string number = value.Substring(numberStart, numberEnd - numberStart);
            return value.Substring(0, numberStart) + number + "\u00A0\u06A9\u0627\u0644\u0631\u06CC" + value.Substring(end);
        }
        private static void AlignCalorieValueRight(TMP_Text text)
        {
            if (text == null) return;
            int vertical = ((int)text.alignment) & 0xFF00;
            if (vertical == 0) vertical = 0x0100;
            TextAlignmentOptions target = (TextAlignmentOptions)(vertical | 4);
            if (text.alignment != target)
                text.alignment = target;
        }
        private static string PrepareIncomingText(TMP_Text instance, string value)
        {
            string localized = LocalizeCalorieUnit(value);
            if (!string.Equals(value, localized, StringComparison.Ordinal))
            {
                value = localized;
                AlignCalorieValueRight(instance);
            }
            bool fromTooltip = InHandleTooltip && HandleTooltipFrame == Time.frameCount;
            if (!fromTooltip && instance != null)
                MouseTooltipNames.Remove(instance);
            if (fromTooltip && instance != null && IsTooltipDescObj(instance) && FaRtl.ContainsArabic(value))
            {
                MouseTooltipNames.Remove(instance);
                if (!instance.enableWordWrapping) instance.enableWordWrapping = true;
                if (instance.alignment != TextAlignmentOptions.TopRight)
                    instance.alignment = TextAlignmentOptions.TopRight;
            }
            return FaRtl.ShapeFor(instance, value);
        }
        [HarmonyPatch(typeof(TMP_Text), "text", MethodType.Setter)]
        [HarmonyPrefix]
        public static void TmpSetTextPrefix(TMP_Text __instance, ref string value)
        {
            value = PrepareIncomingText(__instance, value);
        }
        [HarmonyPatch(typeof(TMP_Text), "text", MethodType.Setter)]
        [HarmonyPostfix]
        public static void TmpSetTextPostfix(TMP_Text __instance, string value)
        {
            if (__instance == null) return;
            if (!FaRtl.HasState(__instance) && !FaRtl.ContainsRtl(value)) return;
            FlipAlignment(__instance);
        }
        public static void TmpSetTextMethodPrefix(TMP_Text __instance, ref string sourceText)
        {
            sourceText = PrepareIncomingText(__instance, sourceText);
        }
        public static void TmpSetTextMethodPostfix(TMP_Text __instance, string sourceText)
        {
            if (__instance == null) return;
            if (!FaRtl.HasState(__instance) && !FaRtl.ContainsRtl(sourceText)) return;
            FlipAlignment(__instance);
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
            if (FaRtl.HasState(__instance) || FaRtl.ContainsRtl(__instance.text))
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
        // --- GenerateTextMesh Prefix: alignment + fontScale + cached margin ---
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
        // --- wrap-order, typewriter & hover box vertex alignment ---
        [HarmonyPatch(typeof(TextMeshProUGUI), "GenerateTextMesh")]
        [HarmonyPostfix]
        public static void UguiGeneratePostfix(TMP_Text __instance)
        {
            FaRtl.FixWrappedLineOrder(__instance);
        }
        [HarmonyPatch(typeof(TextMeshPro), "GenerateTextMesh")]
        [HarmonyPostfix]
        public static void WorldGeneratePostfix(TMP_Text __instance)
        {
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
        public static void GlobalDarkTooltipPrefix(GlobalDark __instance)
        {
            InHandleTooltip = true;
            HandleTooltipFrame = Time.frameCount;
            if (__instance == null) return;
            TMP_Text name = __instance.tooltipNameObj;
            TMP_Text desc = __instance.tooltipDescObj;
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
        [HarmonyPatch(typeof(GlobalDark), "HandleTooltip")]
        [HarmonyPostfix]
        public static void GlobalDarkTooltipPostfix(GlobalDark __instance)
        {
            try
            {
                if (__instance == null) return;
                TMP_Text name = __instance.tooltipNameObj;
                TMP_Text desc = __instance.tooltipDescObj;
                _gdDescBgRt = __instance.hoverDescriptionBackground;
                if (name != null)
                {
                    _gdNameObj = name;
                    MouseTooltipNames.Add(name);
                    string nameTxt = name.text;
                    if (FaRtl.ContainsRtl(nameTxt) && name.enableWordWrapping)
                        name.enableWordWrapping = false;
                    if (name.alignment != TextAlignmentOptions.TopLeft)
                        name.alignment = TextAlignmentOptions.TopLeft;
                }
                if (desc != null)
                {
                    _gdDescObj = desc;
                    string descText = desc.text;
                    if (string.IsNullOrEmpty(descText))
                    {
                        MouseTooltipNames.Remove(desc);
                        if (_origDescWrapCaptured && desc.enableWordWrapping != _origDescWrapValue)
                            desc.enableWordWrapping = _origDescWrapValue;
                        ResetTooltipCache();
                    }
                    else if (!FaRtl.ContainsRtl(descText))
                    {
                        MouseTooltipNames.Add(desc);
                        if (desc.enableWordWrapping) desc.enableWordWrapping = false;
                        if (desc.alignment != TextAlignmentOptions.TopLeft)
                            desc.alignment = TextAlignmentOptions.TopLeft;
                        ResetTooltipCache();
                    }
                    else
                    {
                        MouseTooltipNames.Remove(desc);
                        if (!desc.enableWordWrapping) desc.enableWordWrapping = true;
                        if (desc.alignment != TextAlignmentOptions.TopRight)
                            desc.alignment = TextAlignmentOptions.TopRight;
                        float descW = desc.rectTransform != null ? desc.rectTransform.rect.width : -1f;
                        float bgMinX, bgMaxX, bgMinY, bgMaxY;
                        bool hasBg = TryGetDescBgLocalBoundsFull(desc, out bgMinX, out bgMaxX, out bgMinY, out bgMaxY);
                        bool changed = !object.ReferenceEquals(desc, _lastTooltipDescRef)
                            || !string.Equals(descText, _lastTooltipDescText, StringComparison.Ordinal)
                            || float.IsNaN(_lastTooltipDescW)
                            || Math.Abs(descW - _lastTooltipDescW) > 0.5f
                            || hasBg != _lastTooltipHasBg
                            || (hasBg && (Math.Abs(bgMinX - _lastTooltipBgMinX) > 0.5f
                                       || Math.Abs(bgMaxX - _lastTooltipBgMaxX) > 0.5f
                                       || Math.Abs(bgMinY - _lastTooltipBgMinY) > 0.5f
                                       || Math.Abs(bgMaxY - _lastTooltipBgMaxY) > 0.5f));
                        if (!changed) return;
                        FaRtl.PreWrapBeforeRebuild(desc);
                        if (desc.rectTransform != null)
                            LayoutRebuilder.ForceRebuildLayoutImmediate(desc.rectTransform);
                        FaRtl.PreWrapBeforeRebuild(desc);
                        desc.SetLayoutDirty();
                        desc.SetVerticesDirty();
                        EnsureDescBgEnclosesText(desc);
                        hasBg = TryGetDescBgLocalBoundsFull(desc, out bgMinX, out bgMaxX, out bgMinY, out bgMaxY);
                        if (hasBg)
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
                        _lastTooltipDescRef = desc;
                        _lastTooltipDescText = desc.text;
                        _lastTooltipDescW = desc.rectTransform != null ? desc.rectTransform.rect.width : -1f;
                        _lastTooltipHasBg = hasBg;
                        _lastTooltipBgMinX = hasBg ? bgMinX : float.NaN;
                        _lastTooltipBgMaxX = hasBg ? bgMaxX : float.NaN;
                        _lastTooltipBgMinY = hasBg ? bgMinY : float.NaN;
                        _lastTooltipBgMaxY = hasBg ? bgMaxY : float.NaN;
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
                    if (t.alignment != TextAlignmentOptions.TopLeft)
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
        private static readonly char[] LineSplit = { '\n' };
        private static readonly char[] PunctChars =
        {
            '.', '!', '?', ',', ';', ':', '\u061F', '\u060C', '\u061B', '\u2026'
        };
        private static readonly Vector3[] _sibCorners = new Vector3[4];
        private static readonly List<Graphic> _tmpGraphics = new List<Graphic>(8);
        internal static int MarginCacheVersion = 0;
        // Reflection is used only for non-public TMP_Text internal fields/methods.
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
        private static MethodInfo FindTmpMethod(string name)
        {
            try
            {
                return typeof(TMP_Text).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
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
        private static readonly FieldInfo _fMarginWidth = FindTmpField("m_marginWidth");
        private static readonly FieldInfo _fMarginHeight = FindTmpField("m_marginHeight");
        private static readonly MethodInfo _mComputeMarginSize = FindTmpMethod("ComputeMarginSize");
        private static readonly FieldInfo _fHavePropsChanged = FindTmpField("m_havePropertiesChanged");
        private static readonly FieldInfo _fBackingStringDirty = FindTmpField("m_IsTextBackingStringDirty");
        private static readonly FieldInfo _fInputSource = FindTmpField("m_inputSource");
        private static readonly FieldInfo _fPrefWidthDirty = FindTmpField("m_isPreferredWidthDirty");
        private static readonly FieldInfo _fPrefHeightDirty = FindTmpField("m_isPreferredHeightDirty");
        private static readonly FieldInfo _fIsAutoSizeSet = FindTmpField("m_IsAutoSizePointSizeSet");
        private static readonly object _inputSourceTextStringVal = ResolveInputSourceTextString(_fInputSource);
        internal static bool HasState(TMP_Text t)
        {
            State st;
            return t != null && _states.TryGetValue(t, out st);
        }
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
        private static float WrapWidthTolerance(float w)
        {
            return w < 48f ? Math.Max(0.05f, w * 0.02f) : 2f;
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
                ApplyFontScale(target, existing, 1.0f);
                existing.NeedsFix = true;
                if (target != null && !existing.IsInputField && !target.enableAutoSizing &&
                    !Patches.IsCursorHint(target) && !Patches.IsTooltipNameObj(target) &&
                    !string.IsNullOrEmpty(existing.Logical) && !HasPresentationForms(existing.Logical))
                {
                    float curWrapW = GetWrapWidthIfEligible(target);
                    if (curWrapW > 0f &&
                        (Math.Abs(curWrapW - existing.WrappedForWidth) > WrapWidthTolerance(curWrapW) ||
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
                ApplyFontScale(target, st, 1.0f);
            }
            int[] paraStarts;
            float wrapW = -1f;
            string visual;
            if (target != null && !isInputField && !target.enableAutoSizing &&
                !Patches.IsCursorHint(target) && !Patches.IsTooltipNameObj(target))
            {
                wrapW = GetWrapWidthIfEligible(target);
            }
            if (wrapW > 0f && !HasPresentationForms(logicalNorm))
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
                st.WrappedForFontSize = wrapW > 0f ? st.AppliedFontSize : -1f;
                _states.Remove(target);
                _states.Add(target, st);
            }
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
            float minW = (t is TextMeshPro) ? 1f : 48f;
            if (availW <= minW) return -1f;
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
                if (_mComputeMarginSize != null)
                {
                    try { _mComputeMarginSize.Invoke(target, null); } catch { }
                }
                else if (target.rectTransform != null)
                {
                    Rect r = target.rectTransform.rect;
                    if (_fMarginWidth != null) _fMarginWidth.SetValue(target, r.width - margin.x - margin.z);
                    if (_fMarginHeight != null) _fMarginHeight.SetValue(target, r.height - margin.y - margin.w);
                }
                if (_fHavePropsChanged != null) _fHavePropsChanged.SetValue(target, true);
                if (_fPrefWidthDirty != null) _fPrefWidthDirty.SetValue(target, true);
                if (_fPrefHeightDirty != null) _fPrefHeightDirty.SetValue(target, true);
            }
            else
            {
                target.margin = margin;
            }
        }
        private static void ApplyAlignmentDirect(TMP_Text t, bool isKnownCursorHint)
        {
            if (t == null) return;
            TextAlignmentOptions targetAlign = isKnownCursorHint
                ? TextAlignmentOptions.TopLeft
                : FlipAlignmentOption(t.alignment);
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
            else if (!isKnownCursorHint && _fLineJustif != null)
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
            string clean = logicalLine;
            if (clean.IndexOfAny(PunctChars) >= 0)
                clean = SpaceBeforePunct.Replace(clean, "$1");
            clean = clean.TrimEnd();
            string processed = ProcessLine(clean);
            processed = PadSpriteTags(processed);
            if (processed.Length > 1 && IsStandalonePunct(processed[0]) &&
                (processed[1] == ' ' || processed[1] == '\t' || IsStandalonePunct(processed[1])))
            {
                processed = LeadPunctSpace.Replace(processed, "$1");
            }
            return processed;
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
            float maxLineW = availW > 54f ? Math.Min(availW - 4f, availW * 0.985f) : (availW * 0.98f);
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
            string clean = para;
            if (clean.IndexOfAny(PunctChars) >= 0)
                clean = SpaceBeforePunct.Replace(clean, "$1");
            clean = clean.TrimEnd();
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
            public float CachedMarginForWidth = -1f;
            public int CachedParentChildCount = -1;
            public int CachedGrandParentChildCount = -1;
            public float CachedRightMargin = -1f;
            public int CachedMarginVersion = -1;
            public int CachedMarginFrame = -1;
            public int CachedMarginRechecks = 0;
        }
        private static readonly ConditionalWeakTable<TMP_Text, State> _states = new ConditionalWeakTable<TMP_Text, State>();
        private static bool _wrapErrorLogged;
        private static int _marginLogCount;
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
                if (Patches.IsCursorHint(t))
                {
                    ApplyAlignmentDirect(t, true);
                    return;
                }
                State st;
                if (_states.TryGetValue(t, out st))
                {
                    ApplyAlignmentDirect(t, false);
                    if (!st.IsInputField &&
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
                        float neededRight = GetCachedRightSiblingIconMargin(t, st);
                        Vector4 targetMargin = new Vector4(st.OrigMargin.x, st.OrigMargin.y, neededRight, st.OrigMargin.w);
                        if ((t.margin - targetMargin).sqrMagnitude > 0.25f)
                        {
                            SetMarginDirect(t, targetMargin);
                            didMeasure = true;
                        }
                    }
                    SetFontScaleDirect(t, st, 1.0f);
                    if (!st.IsInputField &&
                        !t.enableAutoSizing &&
                        !Patches.IsTooltipNameObj(t) &&
                        !string.IsNullOrEmpty(st.Logical) &&
                        !HasPresentationForms(st.Logical))
                    {
                        float wrapW = GetWrapWidthIfEligible(t);
                        if (wrapW > 0f &&
                            (Math.Abs(wrapW - st.WrappedForWidth) > WrapWidthTolerance(wrapW) ||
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
                if (Patches.IsCursorHint(t))
                {
                    ApplyAlignmentDirect(t, true);
                    return;
                }
                State st;
                if (!_states.TryGetValue(t, out st))
                    return;
                ApplyAlignmentDirect(t, false);
                if (!st.IsInputField &&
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
                    float neededRight = GetCachedRightSiblingIconMargin(t, st);
                    Vector4 targetMargin = new Vector4(st.OrigMargin.x, st.OrigMargin.y, neededRight, st.OrigMargin.w);
                    if ((t.margin - targetMargin).sqrMagnitude > 0.25f)
                    {
                        SetMarginDirect(t, targetMargin);
                    }
                }
                SetFontScaleDirect(t, st, 1.0f);
            }
            catch { }
        }
        private static float GetCachedRightSiblingIconMargin(TMP_Text t, State st)
        {
            RectTransform textRt = t.rectTransform;
            if (textRt == null) return st.OrigMargin.z;
            float curW = textRt.rect.width;
            Transform parent = t.transform.parent;
            int pCount = parent != null ? parent.childCount : 0;
            int gpCount = (parent != null && parent.parent != null) ? parent.parent.childCount : 0;
            int curFrame = Time.frameCount;
            bool layoutChanged = st.CachedRightMargin < 0f
                || st.CachedMarginVersion != MarginCacheVersion
                || Math.Abs(curW - st.CachedMarginForWidth) > 1f
                || pCount != st.CachedParentChildCount
                || gpCount != st.CachedGrandParentChildCount;
            if (!layoutChanged)
            {
                if (st.CachedRightMargin <= st.OrigMargin.z + 0.5f &&
                    st.CachedMarginRechecks < 4 &&
                    st.CachedMarginFrame != curFrame)
                {
                    st.CachedMarginRechecks++;
                    st.CachedMarginFrame = curFrame;
                }
                else
                {
                    return st.CachedRightMargin;
                }
            }
            else
            {
                st.CachedMarginRechecks = 0;
                st.CachedMarginFrame = curFrame;
            }
            float needed = ComputeRightSiblingIconMargin(t, st.OrigMargin);
            st.CachedMarginForWidth = curW;
            st.CachedParentChildCount = pCount;
            st.CachedGrandParentChildCount = gpCount;
            st.CachedMarginVersion = MarginCacheVersion;
            st.CachedRightMargin = needed;
            if (needed > st.OrigMargin.z + 2f && _marginLogCount < 5)
            {
                _marginLogCount++;
                FaRtlPlugin.Log.LogInfo("[RTLmargin] '" + t.name + "' rightMargin=" + needed.ToString("F1")
                    + " rectW=" + curW.ToString("F0"));
            }
            return needed;
        }
        private static float ComputeRightSiblingIconMargin(TMP_Text t, Vector4 origMargin)
        {
            try
            {
                RectTransform textRt = t.rectTransform;
                if (textRt == null) return origMargin.z;
                Rect textRect = textRt.rect;
                if (textRect.width < 80f || textRect.height < 8f || textRect.height > 96f) return origMargin.z;
                float bestRight = origMargin.z;
                if (t.transform.childCount > 0)
                    CheckSiblingIcons(t.transform, null, null, textRt, textRect, _sibCorners, ref bestRight);
                Transform parent = t.transform.parent;
                if (parent != null)
                {
                    CheckSiblingIcons(parent, t.transform, null, textRt, textRect, _sibCorners, ref bestRight);
                    Transform grandParent = parent.parent;
                    if (grandParent != null)
                    {
                        RectTransform parentRt = parent as RectTransform;
                        if (parent.childCount <= 6 ||
                            (parentRt != null && Mathf.Abs(parentRt.rect.width - textRect.width) <= 48f))
                        {
                            CheckSiblingIcons(grandParent, parent, t.transform, textRt, textRect, _sibCorners, ref bestRight);
                        }
                    }
                }
                float maxAllow = Mathf.Min(96f, textRect.width * 0.45f);
                if (bestRight > maxAllow) bestRight = maxAllow;
                return Mathf.Max(origMargin.z, bestRight);
            }
            catch
            {
                return origMargin.z;
            }
        }
        private static bool IsCompactSymbolString(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string t = s.Trim();
            if (t.Length == 0 || t.Length > 2) return false;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                switch (c)
                {
                    case '?': case '>': case '<': case 'v': case 'V': case '^':
                    case '+': case '-': case '\u25B6': case '\u25BC': case '\u25BA':
                    case '\u25C0': case '\u25BE': case '\u25B2': case '\u25B8':
                    case '\u25C2': case '\u25B3': case '\u25BD':
                        break;
                    default:
                        return false;
                }
            }
            return true;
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
                if (sib.GetComponent<Scrollbar>() != null || sib.GetComponent<Mask>() != null || sib.GetComponent<RectMask2D>() != null) continue;
                TMP_Text sibTmp = sib.GetComponent<TMP_Text>();
                Text sibLeg = sib.GetComponent<Text>();
                bool hasBtn = sib.GetComponent<Button>() != null || sib.GetComponent<Toggle>() != null;
                bool isSymTmp = sibTmp != null && IsCompactSymbolString(sibTmp.text);
                bool isSymLeg = sibLeg != null && IsCompactSymbolString(sibLeg.text);
                if (sibTmp != null && !isSymTmp && !hasBtn) continue;
                if (sibLeg != null && !isSymLeg && !hasBtn) continue;
                if (!HasVisibleIconGraphic(sib, isSymTmp || isSymLeg)) continue;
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
                if (iconW < 8f || iconW > 96f || iconH < 8f || iconH > 96f) continue;
                if (iconW > textRect.width * 0.45f) continue;
                if (minX <= textRect.xMin + textRect.width * 0.45f) continue;
                if (minX >= textRect.xMax - 2f) continue;
                if (maxX < textRect.xMax - 64f) continue;
                float needed = (textRect.xMax - minX) + 4f;
                if (needed > bestRight) bestRight = needed;
            }
        }
        private static bool HasVisibleIconGraphic(Transform tr, bool allowSymbolText)
        {
            Button btn = tr.GetComponent<Button>();
            if (btn != null && btn.enabled) return true;
            Toggle tog = tr.GetComponent<Toggle>();
            if (tog != null && tog.enabled) return true;
            try
            {
                tr.GetComponentsInChildren<Graphic>(false, _tmpGraphics);
                int count = _tmpGraphics.Count;
                for (int i = 0; i < count; i++)
                {
                    Graphic g = _tmpGraphics[i];
                    if (g == null || !g.enabled || !g.gameObject.activeInHierarchy) continue;
                    if (!allowSymbolText && (g is TMP_Text || g is Text)) continue;
                    if (g.color.a > 0.05f) return true;
                }
            }
            finally
            {
                _tmpGraphics.Clear();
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
                State st;
                if (!_states.TryGetValue(t, out st)) return;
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
                if (dirtyVerts)
                {
                    t.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices);
                }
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
                    if (autoSizeDone && wrapW > 0f)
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
