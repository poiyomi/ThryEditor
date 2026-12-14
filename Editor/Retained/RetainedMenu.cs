using System;
using System.Collections.Generic;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    internal sealed class RetainedMenu : VisualElement
    {
        // Set on the control that opened a dropdown menu until the menu closes, so a theme can show it pressed.
        // Context menus, which open at a point rather than under a control, leave their target unmarked.
        internal const string OpenClass = "thry-menu-open";

        internal sealed class Item
        {
            internal string Text;
            internal bool Checked;
            internal Action Action;
            internal bool Separator;
            internal List<Item> Children;
            internal Action<Painter2D, VisualElement> IconDraw;
            internal Texture2D Image;
            internal string ClassName;
        }
        readonly List<VisualElement> _rows = new List<VisualElement>();
        readonly List<Label> _captions = new List<Label>();
        readonly Stack<Item[]> _parents = new Stack<Item[]>();
        Item[] _items;
        readonly VisualElement _target, _panelRoot;
        readonly ScrollView _scroll;
        readonly Rect _anchor;
        int _selected = -1;
        bool _closed, _populating, _pressedInside, _dragged;
        Vector2? _firstMove;
        string _typed = "";
        double _typedAt;

        sealed class ContextHandler { internal Action<Vector2> Open; }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, ContextHandler> ContextHandlers
            = new System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, ContextHandler>();

        // Resolve ownership before native inputs consume the gesture or change focus.
        // Nested controls register here too, so their parent cannot steal the click.
        internal static void RegisterContext(VisualElement element, Action<Vector2> open)
        {
            if (ContextHandlers.TryGetValue(element, out var existing)) { existing.Open = open; return; }
            var handler = new ContextHandler { Open = open };
            ContextHandlers.Add(element, handler);
            element.RegisterCallback<PointerDownEvent>(e => {
                if (e.button != 1) return;
                for (var owner = e.target as VisualElement; owner != null; owner = owner.parent)
                {
                    if (!ContextHandlers.TryGetValue(owner, out _)) continue;
                    if (owner != element) return;
                    e.PreventDefaultHandling(); e.StopImmediatePropagation();
                    handler.Open(e.position);
                    return;
                }
            }, TrickleDown.TrickleDown);
        }

        internal static void OpenContext(Vector2 position, VisualElement target, IEnumerable<Item> items) => Open(new Rect(position, Vector2.zero), target, items);

        // Overlays cover the window holding the target rather than the whole panel, which can host several.
        internal static VisualElement PanelRootOf(VisualElement target)
        {
            var window = Resources.FindObjectsOfTypeAll<EditorWindow>().FirstOrDefault(candidate => candidate.rootVisualElement.panel == target.panel && candidate.rootVisualElement.Contains(target));
            return window == null ? target.panel.visualTree : window.rootVisualElement;
        }
        internal static void Open(Rect anchor, VisualElement target, IEnumerable<Item> items)
        {
            if (target.panel == null) return;
            var panelRoot = PanelRootOf(target);
            panelRoot.Q<RetainedMenu>()?.Close(false);
            var menu = new RetainedMenu(anchor, target, BuildHierarchy(items), panelRoot);
            panelRoot.Add(menu);
            if (!menu._closed && (anchor.width > 0 || anchor.height > 0)) target.AddToClassList(OpenClass);
            menu._scroll.contentContainer.Focus();
            menu.schedule.Execute(() => { if (!menu._closed && menu._selected >= 0) menu._scroll.ScrollTo(menu._rows[menu._selected]); });
        }
        // Drops separators that open or close the list or repeat, which optional groups leave behind.
        internal static void TrimSeparators(List<Item> items)
        {
            bool Plain(Item item) => item.Separator && string.IsNullOrEmpty(item.Text);
            for (int i = items.Count - 1; i >= 0; i--)
                if (Plain(items[i]) && (i == 0 || i == items.Count - 1 || Plain(items[i - 1]))) items.RemoveAt(i);
        }
        internal static Action<Painter2D, VisualElement> IconFor(string key)
        {
            switch (key)
            {
                case ShaderPart.MenuIconReset: return DrawResetIcon;
                case ShaderPart.MenuIconCopy: return DrawCopyIcon;
                case ShaderPart.MenuIconPaste: return DrawPasteIcon;
                case ShaderPart.MenuIconTrash: return DrawTrashIcon;
                case ShaderPart.MenuIconFavorite: return DrawFavoriteIcon;
                case ShaderPart.MenuIconAnimated: return DrawAnimatedIcon;
                case ShaderPart.MenuIconRenamed: return DrawRenamedIcon;
                default: return null;
            }
        }
        static void Stroke(Painter2D painter, VisualElement icon) => Stroke(painter, icon.resolvedStyle.color);
        static void Stroke(Painter2D painter, Color color)
        {
            painter.strokeColor = color;
            painter.lineWidth = 1.5f; painter.lineCap = LineCap.Round; painter.lineJoin = LineJoin.Round;
        }
        static void DrawResetIcon(Painter2D painter, VisualElement icon)
        {
            Stroke(painter, icon);
            var center = new Vector2(9, 9); const float radius = 5.5f, head = 3f;
            var exit = center + new Vector2(1, -1) * (radius * Mathf.Sqrt(.5f));
            var corner = exit + new Vector2(1, 1) * 1.6f;
            painter.BeginPath(); painter.Arc(center, radius, 15, 315); painter.LineTo(corner); painter.Stroke();
            painter.BeginPath(); painter.MoveTo(corner + new Vector2(0, -head)); painter.LineTo(corner); painter.LineTo(corner + new Vector2(-head, 0)); painter.Stroke();
        }
        static void DrawCopyIcon(Painter2D painter, VisualElement icon)
        {
            Stroke(painter, icon);
            painter.BeginPath(); painter.MoveTo(new Vector2(7, 7)); painter.LineTo(new Vector2(14.5f, 7)); painter.LineTo(new Vector2(14.5f, 14.5f)); painter.LineTo(new Vector2(7, 14.5f)); painter.ClosePath(); painter.Stroke();
            painter.BeginPath(); painter.MoveTo(new Vector2(4.5f, 11)); painter.LineTo(new Vector2(3.5f, 11)); painter.LineTo(new Vector2(3.5f, 3.5f)); painter.LineTo(new Vector2(11, 3.5f)); painter.LineTo(new Vector2(11, 4.5f)); painter.Stroke();
        }
        static void DrawPasteIcon(Painter2D painter, VisualElement icon)
        {
            Stroke(painter, icon);
            painter.BeginPath(); painter.MoveTo(new Vector2(6.5f, 4.5f)); painter.LineTo(new Vector2(4.5f, 4.5f)); painter.LineTo(new Vector2(4.5f, 15)); painter.LineTo(new Vector2(13.5f, 15)); painter.LineTo(new Vector2(13.5f, 4.5f)); painter.LineTo(new Vector2(11.5f, 4.5f)); painter.Stroke();
            painter.BeginPath(); painter.MoveTo(new Vector2(6.5f, 3)); painter.LineTo(new Vector2(11.5f, 3)); painter.LineTo(new Vector2(11.5f, 6)); painter.LineTo(new Vector2(6.5f, 6)); painter.ClosePath(); painter.Stroke();
        }
        // The texture slot's clear glyph (ThryToolbar/texture-clear, Phosphor trash-simple-fill),
        // traced from its 256-unit path so it stays sharp at the menu's icon size.
        static void DrawTrashIcon(Painter2D painter, VisualElement icon)
        {
            const float scale = 11.5f / 208;
            Vector2 P(float x, float y) => new Vector2(9 + (x - 128) * scale, 9 + (y - 120) * scale);
            painter.fillColor = icon.resolvedStyle.color;
            painter.BeginPath();
            painter.MoveTo(P(208, 64)); painter.LineTo(P(208, 208)); painter.Arc(P(192, 208), 16 * scale, 0, 90);
            painter.LineTo(P(64, 224)); painter.Arc(P(64, 208), 16 * scale, 90, 180);
            painter.LineTo(P(48, 64)); painter.LineTo(P(40, 64)); painter.Arc(P(40, 56), 8 * scale, 90, 270);
            painter.LineTo(P(216, 48)); painter.Arc(P(216, 56), 8 * scale, -90, 90);
            painter.ClosePath(); painter.Fill();
            painter.BeginPath();
            painter.MoveTo(P(88, 16)); painter.LineTo(P(168, 16)); painter.Arc(P(168, 24), 8 * scale, -90, 90);
            painter.LineTo(P(88, 32)); painter.Arc(P(88, 24), 8 * scale, 90, 270);
            painter.ClosePath(); painter.Fill();
        }
        static void DrawFavoriteIcon(Painter2D painter, VisualElement icon)
        {
            Stroke(painter, icon);
            // Centered on its bounds: the lower points sit closer to the middle than the top one.
            var center = new Vector2(9, 9.6f); const float outer = 6.4f, inner = 2.7f;
            painter.BeginPath();
            for (int i = 0; i < 10; i++)
            {
                float angle = (-90 + i * 36) * Mathf.Deg2Rad, radius = i % 2 == 0 ? outer : inner;
                var point = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                if (i == 0) painter.MoveTo(point); else painter.LineTo(point);
            }
            painter.ClosePath(); painter.Stroke();
        }
        // Both marks share a keyframe on a timeline track, in the color the inspector tags them with.
        static void DrawAnimatedIcon(Painter2D painter, VisualElement icon) => DrawKeyframeIcon(painter, Styles.AnimatedColor);
        static void DrawRenamedIcon(Painter2D painter, VisualElement icon) => DrawKeyframeIcon(painter, Styles.AnimatedRenamedColor);
        static void DrawKeyframeIcon(Painter2D painter, Color color)
        {
            Stroke(painter, color);
            painter.BeginPath(); painter.MoveTo(new Vector2(9, 4.5f)); painter.LineTo(new Vector2(13.5f, 9)); painter.LineTo(new Vector2(9, 13.5f)); painter.LineTo(new Vector2(4.5f, 9)); painter.ClosePath(); painter.Stroke();
            painter.BeginPath(); painter.MoveTo(new Vector2(2, 9)); painter.LineTo(new Vector2(4.5f, 9)); painter.Stroke();
            painter.BeginPath(); painter.MoveTo(new Vector2(13.5f, 9)); painter.LineTo(new Vector2(16, 9)); painter.Stroke();
        }
        // Mirrors --thry-menu-item-height in ThryTheme.uss.
        static int RowHeight => Mathf.Clamp(InspectorAppearancePreferences.Shared.Get(Config.Instance).inspectorPropertyHeight, 18, 22) + 4;
        static bool Enabled(Item item) => !item.Separator && (item.Action != null || item.Children != null);
        internal static Item[] BuildHierarchy(IEnumerable<Item> source)
        {
            var root = new List<Item>();
            foreach (var original in source)
            {
                var path = (original.Text ?? "").Split('/'); var level = root;
                for (int i = 0; i < path.Length - 1; i++)
                {
                    if (string.IsNullOrEmpty(path[i])) continue;
                    var branch = level.FirstOrDefault(item => item.Text == path[i] && item.Children != null);
                    if (branch == null) { branch = new Item { Text = path[i], Children = new List<Item>() }; level.Add(branch); }
                    branch.Checked |= original.Checked;
                    level = branch.Children;
                }
                level.Add(new Item { Text = path[path.Length - 1], Action = original.Action, Checked = original.Checked,
                    Separator = original.Separator, Children = original.Children, IconDraw = original.IconDraw, Image = original.Image, ClassName = original.ClassName });
            }
            return root.ToArray();
        }
        RetainedMenu(Rect anchor, VisualElement target, Item[] items, VisualElement panelRoot)
        {
            name = "thry-dropdown-menu"; _items = items; _target = target; _panelRoot = panelRoot; _anchor = anchor;
            AddToClassList("thry-dropdown-menu"); RetainedWindow.Style(this);
            RemoveFromClassList("thry-window"); RemoveFromClassList("thry-inspector"); RemoveFromClassList("thry-active");
            style.position = Position.Absolute; style.left = style.right = style.top = style.bottom = 0;
            float width = Mathf.Min(Mathf.Max(anchor.width, 220), Mathf.Max(0, panelRoot.layout.width - 8));
            _scroll = new ScrollView(); _scroll.AddToClassList("thry-menu-card");
            _scroll.style.position = Position.Absolute;
            _scroll.style.left = Left(width);
            _scroll.style.width = width;
            _scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _scroll.contentContainer.focusable = true; Add(_scroll); Populate();
            RegisterCallback<PointerDownEvent>(e => { if (e.target == this) Close(); else _pressedInside = true; e.StopPropagation(); });
            RegisterCallback<NavigationMoveEvent>(e => {
                if (e.direction == NavigationMoveEvent.Direction.Right) { if (_selected >= 0 && _items[_selected].Children != null) Commit(_selected); }
                else if (e.direction == NavigationMoveEvent.Direction.Left) Back();
                else if (e.direction == NavigationMoveEvent.Direction.Down || e.direction == NavigationMoveEvent.Direction.Up)
                    Move(e.direction == NavigationMoveEvent.Direction.Down ? 1 : -1);
                else return;
                e.PreventDefaultHandling(); e.StopPropagation();
            });
            RegisterCallback<NavigationSubmitEvent>(e => { if (e.target is Button) return; Commit(_selected); e.PreventDefaultHandling(); e.StopPropagation(); });
            RegisterCallback<NavigationCancelEvent>(e => { Close(); e.PreventDefaultHandling(); e.StopPropagation(); });
            RegisterCallback<KeyDownEvent>(e => {
                if (e.keyCode == KeyCode.Home || e.keyCode == KeyCode.End)
                {
                    int index = e.keyCode == KeyCode.Home ? Array.FindIndex(_items, Enabled) : Array.FindLastIndex(_items, Enabled);
                    if (index >= 0) Select(index);
                }
                else if (e.keyCode == KeyCode.Escape) Close();
                else if (e.keyCode == KeyCode.Tab) CloseAndTraverse(e.shiftKey);
                else if (e.keyCode == KeyCode.LeftArrow || e.keyCode == KeyCode.Backspace) Back();
                else if (!e.ctrlKey && !e.commandKey && !e.altKey && !char.IsControl(e.character)) FindTyped(e.character);
                else return;
                e.PreventDefaultHandling(); e.StopPropagation();
            });
            RegisterCallback<FocusOutEvent>(e => { var next = e.relatedTarget as VisualElement; if (!_populating && (next == null || !Contains(next))) Close(false); });
            panelRoot.RegisterCallback<GeometryChangedEvent>(OnPanelGeometry);
            RegisterCallback<DetachFromPanelEvent>(e => {
                if (e.target != this) return;
                panelRoot.UnregisterCallback<GeometryChangedEvent>(OnPanelGeometry);
                // A menu removed with its window rather than through Close still unmarks its opener.
                if (!_closed) { _closed = true; _target.RemoveFromClassList(OpenClass); }
            });
        }
        void Populate()
        {
            _populating = true;
            _scroll.Clear(); _rows.Clear(); _captions.Clear(); _selected = -1; _typed = "";
            if (_parents.Count > 0)
            {
                var back = new Button(Back) { text = "\u2039 " + RetainedText.Get("back", "Back"), name = "thry-menu-back" };
                back.AddToClassList("thry-menu-back"); _scroll.Add(back);
            }
            bool icons = _items.Any(item => item.IconDraw != null || item.Image != null);
            for (int i = 0; i < _items.Length; i++)
            {
                int index = i; var item = _items[i]; var row = new VisualElement();
                row.AddToClassList(item.Separator ? "thry-menu-separator" : "thry-menu-item");
                if (item.ClassName != null) row.AddToClassList(item.ClassName);
                if (!item.Separator)
                {
                    var check = new Label(item.Checked ? "\u2713" : ""); check.AddToClassList("thry-menu-check"); row.Add(check);
                    if (icons)
                    {
                        var icon = new VisualElement { pickingMode = PickingMode.Ignore };
                        icon.AddToClassList("thry-menu-icon");
                        if (item.IconDraw != null) icon.generateVisualContent += context => item.IconDraw(context.painter2D, icon);
                        if (item.Image != null) icon.style.backgroundImage = item.Image;
                        row.Add(icon);
                    }
                    var caption = new Label(item.Text) { tooltip = item.Text }; caption.style.flexGrow = 1; row.Add(caption); _captions.Add(caption);
                    if (item.Children != null) row.Add(new Label("\u203a"));
                    row.EnableInClassList("thry-menu-disabled", !Enabled(item));
                    row.RegisterCallback<PointerMoveEvent>(e => { Track(e.position); Select(index); });
                    // A tall menu can open under the pointer; the release of the opening press must not pick a row.
                    row.RegisterCallback<PointerUpEvent>(e => { if (e.button != 0 || !Enabled(item) || !_pressedInside && !_dragged) return; e.StopPropagation(); Commit(index); });
                }
                _rows.Add(row); _scroll.Add(row);
            }
            int rowHeight = RowHeight;
            float height = Mathf.Min(_items.Sum(item => item.Separator ? 9 : rowHeight) + 12 + (_parents.Count > 0 ? rowHeight : 0), Mathf.Max(0, _panelRoot.layout.height - 8));
            _scroll.style.height = height;
            var point = _panelRoot.WorldToLocal(_anchor.position);
            bool below = _panelRoot.layout.height - point.y - _anchor.height >= height;
            _scroll.style.top = Mathf.Clamp(below ? point.y + _anchor.height : point.y - height, 4, Mathf.Max(4, _panelRoot.layout.height - height - 4));
            int selected = Array.FindIndex(_items, item => item.Checked && Enabled(item));
            if (selected < 0) selected = Array.FindIndex(_items, Enabled);
            if (selected >= 0) Select(selected, false);
            _scroll.contentContainer.Focus(); _populating = false;
            // A scheduled fit can run before the new rows have a layout, and would then never widen
            // the card. A row's first layout always reports a geometry change, as does each resize.
            if (_captions.Count > 0) _captions[0].RegisterCallback<GeometryChangedEvent>(e => FitWidth());
        }
        // Rows start at the minimum width; once laid out, widen the card so no label needs an ellipsis.
        void FitWidth()
        {
            if (_closed || _captions.Count == 0 || _captions[0].panel == null) return;
            float row = 0;
            foreach (var caption in _captions)
            {
                // Everything in this row besides its text: check, icon, submenu arrow, paddings and margins.
                // It is added up piece by piece, not taken as the row's width less the caption's: a caption
                // longer than its row keeps its full width and overflows, which made that difference come out
                // short by the overflow. The card then grew only 4px per layout pass, and a long label took
                // more passes than Unity allows ("Layout update is struggling to process current layout").
                var parent = caption.parent;
                float trailing = parent.resolvedStyle.paddingRight + parent.resolvedStyle.borderRightWidth + caption.resolvedStyle.marginRight;
                for (int i = parent.IndexOf(caption) + 1; i < parent.childCount; i++)
                    trailing += parent[i].layout.width + parent[i].resolvedStyle.marginLeft + parent[i].resolvedStyle.marginRight;
                float chrome = caption.layout.x + (caption.layout.width - caption.contentRect.width) + trailing;
                float text = caption.MeasureTextSize(caption.text, 0, MeasureMode.Undefined, 0, MeasureMode.Undefined).x;
                if (float.IsNaN(chrome) || float.IsNaN(text)) return;
                row = Mathf.Max(row, text + chrome);
            }
            float card = _scroll.layout.width - _captions[0].parent.layout.width;
            if (float.IsNaN(card)) return;
            float width = Mathf.Min(Mathf.Max(Mathf.Max(_anchor.width, 220), Mathf.Ceil(row + card + 4)), Mathf.Max(0, _panelRoot.layout.width - 8));
            if (Mathf.Abs(width - _scroll.layout.width) < 1) return;
            _scroll.style.width = width;
            _scroll.style.left = Left(width);
        }
        // A card too wide to open rightwards from its opener hangs from the opener's right edge instead.
        float Left(float width)
        {
            float x = _panelRoot.WorldToLocal(_anchor.position).x;
            float limit = Mathf.Max(4, _panelRoot.layout.width - width - 4);
            if (x > limit && _anchor.width > 0) x += _anchor.width - width;
            return Mathf.Clamp(x, 4, limit);
        }
        void Track(Vector2 position)
        {
            if (_firstMove == null) _firstMove = position;
            else if ((position - _firstMove.Value).sqrMagnitude > 16) _dragged = true;
        }
        void Back() { if (_parents.Count == 0) return; _items = _parents.Pop(); Populate(); }
        void FindTyped(char character)
        {
            double now = EditorApplication.timeSinceStartup;
            _typed = now - _typedAt > .8 ? character.ToString() : _typed + character; _typedAt = now;
            int index = Array.FindIndex(_items, item => Enabled(item) && item.Text.StartsWith(_typed, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) Select(index);
        }
        void OnPanelGeometry(GeometryChangedEvent e) { if (e.oldRect.size != e.newRect.size) Close(); }
        void Move(int direction)
        {
            int index = _selected; if (index < 0 && direction < 0) index = _items.Length;
            do { index += direction; } while (index >= 0 && index < _items.Length && !Enabled(_items[index]));
            if (index >= 0 && index < _items.Length) Select(index);
        }
        void Select(int index, bool reveal = true)
        {
            if (!Enabled(_items[index])) return;
            if (_selected == index) return;
            if (_selected >= 0 && _selected < _rows.Count) _rows[_selected].RemoveFromClassList("thry-menu-selected");
            _selected = index; _rows[index].AddToClassList("thry-menu-selected");
            if (reveal) _scroll.ScrollTo(_rows[index]);
        }
        void Commit(int index)
        {
            if (index < 0 || index >= _items.Length || !Enabled(_items[index])) return;
            if (_items[index].Children != null) { _parents.Push(_items); _items = _items[index].Children.ToArray(); Populate(); return; }
            var action = _items[index].Action; Close(); action();
        }
        void Close(bool focus = true)
        {
            if (_closed) return; _closed = true; _target.RemoveFromClassList(OpenClass); RemoveFromHierarchy();
            if (focus && _target.panel != null) _target.Focus();
        }
        void CloseAndTraverse(bool backwards)
        {
            Close(false);
            TabFrom(_target, backwards);
        }

        // Moves focus on from the control an overlay opened under, as Tab would have from it.
        internal static void TabFrom(VisualElement target, bool backwards)
        {
            if (target.panel == null) return;
            // Use the panel's normal Tab handling, including composite native fields and
            // their delegated focus targets. A new focus ring can return the opener itself.
            target.Focus();
            using (var key = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.Tab,
                character = '\t', modifiers = backwards ? EventModifiers.Shift : EventModifiers.None }))
            { key.target = target; target.SendEvent(key); }
        }
    }
}
