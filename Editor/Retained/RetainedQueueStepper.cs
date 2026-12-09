using System;
using System.Linq;
using Thry.ThryEditor.Helpers;
using UnityEngine;
using UnityEngine.UIElements;

namespace Thry.ThryEditor
{
    // This is a card the Render Queue's value opens in the action row. The Queue in a number box between minus and plus buttons, below it being the Queue's name.
    // Like RetainedMenu, it covers the window, and a press outside the card, Escape, or focus moving to another control, closes it.
    internal sealed class RetainedQueueStepper : VisualElement
    {
        const int FromShader = -1, MaxQueue = 5000;

        readonly RetainedMaterialModel _model;
        readonly Func<int, string> _describe;
        readonly VisualElement _target, _panelRoot, _card;
        readonly Button _lower, _raise;
        readonly IntegerField _field;
        readonly Label _name;
        readonly Rect _anchor;
        bool _closed;

        internal static void Open(Rect anchor, VisualElement target, RetainedMaterialModel model, Func<int, string> describe)
        {
            if (target.panel == null || model.Shader.IsLockedMaterial) return;
            var panelRoot = RetainedMenu.PanelRootOf(target);
            var open = panelRoot.Q<RetainedQueueStepper>();
            // Enter can arrive as a key press and again as a submit; the second leaves the open card alone.
            if (open != null && open._target == target) return;
            open?.Close(true, false);
            var stepper = new RetainedQueueStepper(anchor, target, model, describe, panelRoot);
            panelRoot.Add(stepper);
            target.AddToClassList(RetainedMenu.OpenClass);
            // The number starts selected, so typing replaces it. Focus waits a tick: Space and Enter are followed by
            // their character, which would otherwise be typed over the number. The read-only box ignores it instead.
            stepper.schedule.Execute(() => { if (!stepper._closed && !stepper.HoldsFocus()) stepper._field.Focus(); });
        }

        RetainedQueueStepper(Rect anchor, VisualElement target, RetainedMaterialModel model, Func<int, string> describe, VisualElement panelRoot)
        {
            // Named like RetainedMenu's overlay: the inspector and search look for that name before handling keys
            // themselves, and this card holds focus the same way.
            name = "thry-dropdown-menu"; _anchor = anchor; _target = target; _model = model; _describe = describe; _panelRoot = panelRoot;
            AddToClassList("thry-dropdown-menu"); RetainedWindow.Style(this);
            RemoveFromClassList("thry-window"); RemoveFromClassList("thry-inspector"); RemoveFromClassList("thry-active");
            style.position = Position.Absolute; style.left = style.right = style.top = style.bottom = 0;

            _card = new VisualElement { name = "thry-queue-stepper" };
            _card.AddToClassList("thry-menu-card"); _card.AddToClassList("thry-queue-stepper");
            _card.style.position = Position.Absolute;
            // A first guess under the box; Place centers the card once it has a size.
            var local = panelRoot.WorldToLocal(anchor.position);
            _card.style.left = local.x; _card.style.top = local.y + anchor.height;
            var row = new VisualElement { pickingMode = PickingMode.Ignore }; row.AddToClassList("thry-queue-stepper-row");
            _lower = StepButton(-1); _raise = StepButton(1);
            _field = new IntegerField { name = "thry-queue-stepper-value", isDelayed = true };
            _field.AddToClassList("thry-queue-stepper-value");
            _field.RegisterValueChangedCallback(e => { if (!_closed) Apply(e.newValue); });
            row.Add(_lower); row.Add(_field); row.Add(_raise);
            _name = new Label { name = "thry-queue-stepper-name", pickingMode = PickingMode.Ignore };
            _name.AddToClassList("thry-queue-stepper-name");
            _card.Add(row); _card.Add(_name); Add(_card);
            Refresh();

            // A press outside the card closes it and goes no further, as with a menu. One on the card's own
            // surface keeps focus where it was, so the number box stays ready for typing.
            RegisterCallback<PointerDownEvent>(e => { if (e.target == this) Close(true, true); e.StopPropagation(); });
            _card.RegisterCallback<PointerDownEvent>(e => { if (e.target == _card) e.PreventDefaultHandling(); });
            RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Escape) Close(false, true);
                // Tab past either end leaves the card for the control after or before the queue box.
                else if (e.keyCode == KeyCode.Tab && Within(e.target as VisualElement, e.shiftKey ? _lower : _raise))
                {
                    Close(true, false);
                    RetainedMenu.TabFrom(_target, e.shiftKey);
                }
                else return;
                e.PreventDefaultHandling(); e.StopPropagation();
            }, TrickleDown.TrickleDown);
            RegisterCallback<NavigationCancelEvent>(e => { Close(false, true); e.PreventDefaultHandling(); e.StopPropagation(); }, TrickleDown.TrickleDown);
            // Focus moving elsewhere in the window closes the card. Focus leaving the window keeps it, as Unity gives
            // focus back on return; that covers the field's own context menu and a look at the Scene view.
            RegisterCallback<FocusOutEvent>(e => { if (e.relatedTarget is VisualElement next && !Contains(next)) Close(true, false); });
            _card.RegisterCallback<GeometryChangedEvent>(e => Place());
            panelRoot.RegisterCallback<GeometryChangedEvent>(OnPanelGeometry);
            target.RegisterCallback<DetachFromPanelEvent>(OnTargetDetached);
            model.Changed += Refresh;
            RegisterCallback<DetachFromPanelEvent>(e =>
            {
                if (e.target != this) return;
                _panelRoot.UnregisterCallback<GeometryChangedEvent>(OnPanelGeometry);
                _target.UnregisterCallback<DetachFromPanelEvent>(OnTargetDetached);
                _model.Changed -= Refresh;
                // A card removed with its window rather than through Close still unmarks its opener.
                if (!_closed)
                {
                    _closed = true;
                    _target.RemoveFromClassList(RetainedMenu.OpenClass);
                }
            });
        }

        string UndoName => RetainedText.Get(_model.Shader, "render_queue", "Render Queue");

        Button StepButton(int delta)
        {
            var button = new Button(() => Step(delta)) { name = delta < 0 ? "thry-queue-lower" : "thry-queue-raise" };
            button.AddToClassList("thry-queue-step");
            var icon = new VisualElement { pickingMode = PickingMode.Ignore }; icon.AddToClassList("thry-queue-step-icon");
            icon.generateVisualContent += context => DrawStep(context.painter2D, icon, delta > 0);
            button.Add(icon);
            return button;
        }

        // A minus, crossed into a plus for raising, in the button's text color. Two pixel strokes on the icon's middle row and column stay sharp at its size.
        static void DrawStep(Painter2D painter, VisualElement icon, bool plus)
        {
            var size = icon.contentRect.size;
            if (size.x <= 0 || size.y <= 0) return;
            painter.strokeColor = icon.resolvedStyle.color; painter.lineWidth = 2; painter.lineCap = LineCap.Butt;
            painter.BeginPath();
            painter.MoveTo(new Vector2(0, size.y / 2)); painter.LineTo(new Vector2(size.x, size.y / 2));
            if (plus)
            {
                painter.MoveTo(new Vector2(size.x / 2, 0));
                painter.LineTo(new Vector2(size.x / 2, size.y));
            }
            painter.Stroke();
        }

        void Refresh()
        {
            if (_model.Shader.IsLockedMaterial)
            {
                Close(false, false);
                return;
            }
            var materials = _model.Shader.Materials;
            int value = materials[0].renderQueue;
            bool mixed = materials.Skip(1).Any(m => m.renderQueue != value);
            RetainedFields.SynchronizeValue(_field, value, mixed);
            string text = mixed ? "—" : _describe(value);
            if (_name.text != text) _name.text = text;
        }

        // Each material steps from its own queue, so different queues keep their spacing.
        void Step(int delta)
        {
            if (_model.Shader.IsLockedMaterial) return;
            var queues = _model.Shader.Materials.Distinct().ToDictionary(m => m, m => Mathf.Clamp(m.renderQueue + delta, 0, MaxQueue));
            if (queues.All(pair => pair.Key.renderQueue == pair.Value)) return;
            _model.Mutate(UndoName, m => m.renderQueue = queues[m]);
        }

        void Apply(int queue)
        {
            if (_model.Shader.IsLockedMaterial) return;
            queue = Mathf.Clamp(queue, FromShader, MaxQueue);
            if (_model.Shader.Materials.Any(m => m.renderQueue != queue)) _model.Mutate(UndoName, m => m.renderQueue = queue);
            // A clamped or unchanged entry leaves the model as it was, so put the number back here.
            Refresh();
        }

        void Place()
        {
            if (_closed) return;
            float width = _card.layout.width, height = _card.layout.height;
            float panelWidth = _panelRoot.layout.width, panelHeight = _panelRoot.layout.height;
            if (float.IsNaN(width) || float.IsNaN(height) || float.IsNaN(panelWidth) || float.IsNaN(panelHeight)) return;
            var local = _panelRoot.WorldToLocal(_anchor.position);
            // Centered under the queue box, or above it when the window ends first.
            float left = Mathf.Clamp(local.x + (_anchor.width - width) / 2, 4, Mathf.Max(4, panelWidth - width - 4));
            bool below = panelHeight - local.y - _anchor.height >= height + 4;
            float top = Mathf.Clamp(below ? local.y + _anchor.height : local.y - height, 4, Mathf.Max(4, panelHeight - height - 4));
            // Only a real move restyles the card, so its own geometry change settles here.
            if (Mathf.Abs(_card.layout.x - left) >= .5f) _card.style.left = left;
            if (Mathf.Abs(_card.layout.y - top) >= .5f) _card.style.top = top;
        }

        bool HoldsFocus()
        {
            var focused = focusController?.focusedElement as VisualElement;
            return focused != null && Contains(focused);
        }

        static bool Within(VisualElement element, VisualElement container) => element != null && (element == container || container.Contains(element));

        void OnPanelGeometry(GeometryChangedEvent e)
        {
            if (e.oldRect.size != e.newRect.size) Close(true, false);
        }

        // The inspector rebuilt or closed under the card. Its model may already be gone, so nothing typed is kept.
        void OnTargetDetached(DetachFromPanelEvent e) => schedule.Execute(() => Close(false, false));

        void Close(bool commit, bool focus)
        {
            if (_closed) return;
            // Text typed without Enter counts when the card closes, as leaving a delayed field would, except on
            // Escape. The card is gone before the field's own blur could apply it, so it is read here.
            if (commit && ExpressionEvaluator.Evaluate(_field.text, out int typed) && (typed != _field.value || _field.showMixedValue)) Apply(typed);
            _closed = true; _target.RemoveFromClassList(RetainedMenu.OpenClass); RemoveFromHierarchy();
            if (focus && _target.panel != null) _target.Focus();
        }
    }
}
