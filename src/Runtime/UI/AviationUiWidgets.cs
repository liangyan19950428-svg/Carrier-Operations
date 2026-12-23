using System;
using System.Collections.Generic;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.UI
{
    // Native uGUI/TMP controls. Selection uses geometry, never a font-dependent glyph.
    internal static class AviationUiWidgets
    {
        internal static readonly Color Normal = new Color(.16f, .27f, .32f, 1);
        internal static readonly Color Selected = new Color(.20f, .43f, .51f, 1);
        private static RectTransform Rect(Transform parent, string name, float x, float y, float w, float h)
        {
            GameObject go = new GameObject(name, typeof(RectTransform)); go.transform.SetParent(parent, false);
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(x, y); rect.sizeDelta = new Vector2(w, h); return rect;
        }
        private static void Stretch(RectTransform rect, float left, float right, float bottom, float top)
        {
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom); rect.offsetMax = new Vector2(-right, -top);
        }
        private static TMP_Text Label(Transform parent, string name, float w, float h)
        {
            RectTransform rect = Rect(parent, name, 0, 0, w, h);
            TMP_Text label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            label.font = Loc.CurrentBodyFont; label.fontSize = 18; label.color = Color.white;
            label.alignment = TextAlignmentOptions.MidlineLeft; label.raycastTarget = false;
            label.textWrappingMode = TextWrappingModes.NoWrap; label.overflowMode = TextOverflowModes.Ellipsis;
            AviationText.TrackFont(label); return label;
        }
        private static Image Solid(RectTransform rect, Color color)
        { Image image = rect.gameObject.AddComponent<Image>(); image.color = color; return image; }
        private static void Check(Transform parent, float x, float y)
        {
            RectTransform small = Rect(parent, "CheckShort", x, y, 8, 3);
            Solid(small, Color.white).raycastTarget = false; small.localEulerAngles = new Vector3(0,0,-45);
            RectTransform large = Rect(parent, "CheckLong", x + 5, y - 4, 15, 3);
            Solid(large, Color.white).raycastTarget = false; large.localEulerAngles = new Vector3(0,0,45);
        }
        internal static TMP_Dropdown Dropdown(Transform parent, string name, float x, float y,
            float width, float height, UnityAction<int> changed)
        {
            RectTransform root = Rect(parent, name, x, y, width, height);
            Image image = Solid(root, Normal);
            TMP_Dropdown dropdown = root.gameObject.AddComponent<TMP_Dropdown>(); dropdown.targetGraphic = image;
            dropdown.captionText = Label(root, "Caption", width, height); Stretch(dropdown.captionText.rectTransform, 12, 35, 0, 0);
            // Two small bars form the arrow without requiring additional image assets.
            RectTransform arrow = Rect(root, "Arrow", width - 24, -height / 2 + 2, 8, 2);
            Solid(arrow, Color.white).raycastTarget = false; arrow.localEulerAngles = new Vector3(0,0,-45);
            arrow = Rect(root, "ArrowOther", width - 19, -height / 2 - 3, 8, 2);
            Solid(arrow, Color.white).raycastTarget = false; arrow.localEulerAngles = new Vector3(0,0,45);
            RectTransform template = Rect(root, "Template", 0, -height, width, 228);
            template.anchorMin = template.anchorMax = new Vector2(0,0); template.anchoredPosition = new Vector2(0,-2);
            Solid(template, new Color(.055f,.10f,.13f,1));
            ScrollRect scroll = template.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false; scroll.vertical = true; scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 28;
            RectTransform viewport = Rect(template, "Viewport", 0, 0, width, 228); Stretch(viewport, 2, 14, 2, 2);
            viewport.gameObject.AddComponent<RectMask2D>();
            RectTransform content = Rect(viewport, "Content", 0, 0, width - 16, 38);
            content.anchorMax = new Vector2(1,1); content.sizeDelta = new Vector2(0,38);
            RectTransform item = Rect(content, "Item", 0, 0, width - 16, 38);
            item.anchorMax = new Vector2(1,1); item.sizeDelta = new Vector2(0,38);
            Image background = Solid(item, Normal);
            Toggle toggle = item.gameObject.AddComponent<Toggle>(); toggle.targetGraphic = background;
            ColorBlock colors = toggle.colors; colors.normalColor = Color.white;
            colors.highlightedColor = new Color(.6f,.9f,1,1); colors.selectedColor = colors.highlightedColor; toggle.colors = colors;
            RectTransform check = Rect(item, "Check", 7, -10, 22, 20);
            Image checkImage = Solid(check, new Color(.25f,.58f,.67f,1)); checkImage.raycastTarget = false;
            Check(check, 3, -8); toggle.graphic = checkImage;
            // TMP controls only graphic alpha; its children must follow it too.
            check.gameObject.AddComponent<AviationCheckVisibility>().Owner = checkImage;
            dropdown.itemText = Label(item, "ItemLabel", width - 16, 38); Stretch(dropdown.itemText.rectTransform, 36, 8, 0, 0);
            scroll.viewport = viewport; scroll.content = content;
            RectTransform rail = Rect(template, "Scrollbar", width - 11, -2, 9, 224);
            rail.anchorMin = new Vector2(1,0); rail.anchorMax = new Vector2(1,1); rail.pivot = new Vector2(1,1);
            rail.offsetMin = new Vector2(-11,2); rail.offsetMax = new Vector2(-2,-2);
            Solid(rail, new Color(.08f,.15f,.18f,1));
            Scrollbar scrollbar = rail.gameObject.AddComponent<Scrollbar>(); scrollbar.direction = Scrollbar.Direction.BottomToTop;
            RectTransform handle = Rect(rail, "Handle", 0,0,9,35); Stretch(handle,0,0,0,0);
            scrollbar.handleRect = handle; scrollbar.targetGraphic = Solid(handle,new Color(.42f,.65f,.71f,1));
            scroll.verticalScrollbar = scrollbar;
            dropdown.template = template; dropdown.onValueChanged.AddListener(changed);
            dropdown.alphaFadeSpeed = 0; template.gameObject.SetActive(false); return dropdown;
        }
        internal static void Options(TMP_Dropdown dropdown, IList<string> labels, int selected)
        {
            bool different = dropdown.options.Count != labels.Count;
            if (!different) for (int i=0;i<labels.Count;i++) if (dropdown.options[i].text != labels[i]) { different=true; break; }
            if (different) { dropdown.Hide(); dropdown.ClearOptions(); dropdown.AddOptions(new List<string>(labels)); }
            int value = Math.Max(0, Math.Min(selected, labels.Count - 1));
            if (dropdown.value != value) dropdown.SetValueWithoutNotify(value);
            dropdown.RefreshShownValue(); dropdown.interactable = labels.Count > 0;
        }
        internal static void Selection(Button button, bool selected, bool interactable)
        {
            button.interactable = interactable;
            if (button.targetGraphic != null) button.targetGraphic.color = Color.white;
            AviationSelection style = button.GetComponent<AviationSelection>();
            if (style == null)
            {
                style = button.gameObject.AddComponent<AviationSelection>();
                RectTransform border = Rect(button.transform, "SelectionBorder",0,0,4,20); Stretch(border,0,0,0,0);
                Image image = Solid(border,new Color(.65f,.94f,1,1)); image.raycastTarget=false;
                // A left rule remains distinct from hover, including for keyboard navigation.
                border.anchorMax = new Vector2(0,1); border.offsetMin=Vector2.zero; border.offsetMax=new Vector2(4,0);
                RectTransform check = Rect(button.transform,"SelectionCheck",10,-9,22,22);
                Solid(check,new Color(.10f,.22f,.27f,1)).raycastTarget=false; Check(check,3,-8);
                style.Border=border.gameObject; style.Check=check.gameObject;
                TMP_Text label=button.GetComponentInChildren<TMP_Text>();
                if(label!=null) Stretch(label.rectTransform,40,8,0,0);
            }
            style.Border.SetActive(selected); style.Check.SetActive(selected);
            ColorBlock colors=button.colors; colors.normalColor=selected?Selected:Normal;
            colors.highlightedColor=selected?new Color(.27f,.53f,.61f,1):new Color(.24f,.36f,.42f,1);
            colors.selectedColor=colors.normalColor; colors.disabledColor=new Color(.12f,.18f,.21f,.7f); button.colors=colors;
        }
    }
    internal sealed class AviationSelection : MonoBehaviour { internal GameObject Border, Check; }
    internal sealed class AviationCheckVisibility : MonoBehaviour
    {
        internal Image Owner;
        // TMP clones its inactive template. Resolve this instance's Image after
        // cloning instead of relying on a nonserialized reference to the template.
        private void Awake() { Owner = GetComponent<Image>(); }
        private void OnEnable() { Owner = GetComponent<Image>(); }
        private void LateUpdate()
        {
            if(Owner==null)return;
            float alpha=Owner.canvasRenderer.GetAlpha();
            for(int i=0;i<transform.childCount;i++)
            { Image image=transform.GetChild(i).GetComponent<Image>(); if(image!=null) image.canvasRenderer.SetAlpha(alpha); }
        }
    }
}
