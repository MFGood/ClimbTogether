using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Game.Players;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    internal static class CharactersTab
    {
        private const float CardWidth = 200f, CardHeight = 270f, NameHeight = 36f;
        private const int TexWidth = 160, TexHeight = 192;

        private sealed class Card
        {
            public string Id;
            public Button Button;
            public RawImage Preview;
            public TMP_Text Name;
        }

        private static readonly List<Card> _cards = new List<Card>();
        private static RectTransform _grid;
        private static ScrollRect _scroll;
        private static string _builtFor;
        private static bool _visible;

        internal static void Build(Transform page)
        {
            _cards.Clear();
            _builtFor = null;
            var col = GameUi.Box(page, true, 8f, "Characters");
            GameUi.Stretch(col);

            var scrollGo = new GameObject("CT_CharacterScroll", typeof(RectTransform));
            scrollGo.transform.SetParent(col, false);
            var le = scrollGo.AddComponent<LayoutElement>();
            le.flexibleHeight = 1f;
            le.flexibleWidth = 1f;
            _scroll = scrollGo.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 40f;
            _scroll.inertia = false;

            var viewport = new GameObject("CT_Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            viewport.transform.SetParent(scrollGo.transform, false);
            var vrt = (RectTransform)viewport.transform;
            GameUi.Stretch(vrt);
            vrt.offsetMax = new Vector2(-18f, 0f);
            viewport.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            _scroll.viewport = vrt;

            var grid = new GameObject("CT_Grid", typeof(RectTransform));
            grid.transform.SetParent(vrt, false);
            _grid = (RectTransform)grid.transform;
            _grid.anchorMin = new Vector2(0f, 1f);
            _grid.anchorMax = new Vector2(1f, 1f);
            _grid.pivot = new Vector2(0.5f, 1f);
            _grid.offsetMin = _grid.offsetMax = Vector2.zero;
            var gl = grid.AddComponent<GridLayoutGroup>();
            gl.cellSize = new Vector2(CardWidth, CardHeight);
            gl.spacing = new Vector2(18f, 18f);
            gl.padding = new RectOffset(4, 4, 4, 4);
            gl.childAlignment = TextAnchor.UpperLeft;
            var fit = grid.AddComponent<ContentSizeFitter>();
            fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll.content = _grid;
            _scroll.verticalScrollbar = Scrollbar(scrollGo.transform);
            _scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        }

        private static Scrollbar Scrollbar(Transform parent)
        {
            var go = new GameObject("CT_Scrollbar", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(1f, 0.5f);
            rt.sizeDelta = new Vector2(10f, 0f);
            rt.anchoredPosition = Vector2.zero;
            go.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.12f, 1f);
            var area = new GameObject("Sliding Area", typeof(RectTransform));
            area.transform.SetParent(go.transform, false);
            GameUi.Stretch((RectTransform)area.transform);
            var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(area.transform, false);
            GameUi.Stretch((RectTransform)handle.transform);
            var img = handle.GetComponent<Image>();
            img.color = GameUi.SmallClosed;
            var sb = go.AddComponent<Scrollbar>();
            sb.handleRect = (RectTransform)handle.transform;
            sb.targetGraphic = img;
            sb.direction = UnityEngine.UI.Scrollbar.Direction.BottomToTop;
            return sb;
        }

        private static IEnumerable<string> Choices() => new[] { "" }.Concat(CharacterLibrary.Ids.Where(i => !string.Equals(i, CharacterLibrary.DefaultId, System.StringComparison.OrdinalIgnoreCase)).OrderBy(i => i, System.StringComparer.OrdinalIgnoreCase));

        private static void Rebuild()
        {
            var ids = Choices().ToList();
            string key = string.Join("|", ids);
            if (key == _builtFor) return;
            _builtFor = key;
            foreach (var c in _cards) if (c.Button != null) Object.Destroy(c.Button.gameObject);
            _cards.Clear();
            foreach (var id in ids) _cards.Add(BuildCard(id));
        }

        private static Card BuildCard(string id)
        {
            var card = new Card { Id = id };
            var go = new GameObject("CT_Card", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(_grid, false);
            var bg = go.GetComponent<Image>();
            bg.sprite = GameUi.Kit.FieldSprite;
            bg.type = Image.Type.Sliced;
            bg.pixelsPerUnitMultiplier = 3f;
            card.Button = go.AddComponent<Button>();
            card.Button.targetGraphic = bg;
            card.Button.onClick.AddListener(() => Pick(id));
            var colors = card.Button.colors;
            colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
            colors.pressedColor = new Color(1.4f, 1.4f, 1.4f, 1f);
            colors.colorMultiplier = 1.4f;
            card.Button.colors = colors;

            var pv = new GameObject("CT_Preview", typeof(RectTransform), typeof(RawImage));
            pv.transform.SetParent(go.transform, false);
            var prt = (RectTransform)pv.transform;
            GameUi.Stretch(prt);
            prt.offsetMin = new Vector2(8f, NameHeight + 4f);
            prt.offsetMax = new Vector2(-8f, -8f);
            card.Preview = pv.GetComponent<RawImage>();
            card.Preview.raycastTarget = false;
            card.Preview.color = new Color(0.07f, 0.07f, 0.07f, 1f);

            var asset = CharacterLibrary.Get(id.Length > 0 ? id : CharacterLibrary.DefaultId);
            string name = asset != null ? asset.DisplayName : id.Length == 0 ? "Default" : id;
            card.Name = GameUi.Text(go.transform, UiStyle.Sanitize(name, 24), 21f, GameUi.White, TextAlignmentOptions.Center);
            var nrt = card.Name.rectTransform;
            nrt.anchorMin = Vector2.zero;
            nrt.anchorMax = new Vector2(1f, 0f);
            nrt.pivot = new Vector2(0.5f, 0f);
            nrt.sizeDelta = new Vector2(-12f, NameHeight);
            nrt.anchoredPosition = new Vector2(0f, 4f);

            if (asset == null)
            {
                var note = GameUi.Text(pv.transform, id.Length == 0 ? "Default avatar" : "Failed to load", 17f, GameUi.Dim, TextAlignmentOptions.Center);
                GameUi.Stretch(note.rectTransform);
            }
            return card;
        }

        private static void Pick(string id)
        {
            if (CharacterChoice.Local == null) return;
            if (CharacterChoice.Local.Value != id) CharacterChoice.Local.Value = id;
            CharacterChoice.ForceResend();
            Refresh();
        }

        internal static void SetVisible(bool on)
        {
            _visible = on;
            if (on) Rebuild();
            CharacterPreview.SetActive(on);
        }

        internal static void Refresh()
        {
            if (!_visible) return;
            CharacterPreview.Tick();
            string current = CharacterChoice.LocalId;
            foreach (var c in _cards)
            {
                if (c.Preview.texture == null)
                {
                    var tex = CharacterPreview.Get(c.Id.Length > 0 ? c.Id : CharacterLibrary.DefaultId, TexWidth, TexHeight);
                    if (tex != null) { c.Preview.texture = tex; c.Preview.color = Color.white; }
                }
                bool picked = string.Equals(c.Id, current, System.StringComparison.OrdinalIgnoreCase);
                var want = picked ? GameUi.Open : new Color(0.16f, 0.16f, 0.16f, 1f);
                var img = (Image)c.Button.targetGraphic;
                if (img.color != want) img.color = want;
                GameUi.Set(c.Name, c.Name.text, picked ? GameUi.Accent : GameUi.White);
            }
        }

        internal static string Describe() =>
            $"visible={_visible} cards={_cards.Count} [{string.Join(", ", _cards.Select(c => (c.Id.Length > 0 ? c.Id : "default") + (c.Preview.texture != null ? "+tex" : "")))}] current='{CharacterChoice.LocalId}' {CharacterPreview.Describe()}";
    }
}
