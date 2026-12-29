using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // Code-built UI Toolkit elements. Inline styles keep them readable even where the game's
    // stylesheets do not match; "text-field" is the class the game's own text fields use.
    internal static class UiParts
    {
        internal static readonly Color Text = new Color(0.93f, 0.89f, 0.78f);
        internal static readonly Color Muted = new Color(0.70f, 0.66f, 0.56f);
        internal static readonly Color Track = new Color(0f, 0f, 0f, 0.35f);
        internal static readonly Color StoreBar = new Color(0.86f, 0.70f, 0.30f);
        internal static readonly Color ConsumeBar = new Color(0.82f, 0.36f, 0.30f);
        internal static readonly Color SupplyBar = new Color(0.46f, 0.70f, 0.34f);
        // Seen in game (Power Stats 0.2.0.0): a pale blue read as white on the panel; this one is clearly blue.
        internal static readonly Color Link = new Color(0.30f, 0.68f, 1f);
        internal static readonly Color Hover = new Color(1f, 1f, 1f, 0.10f);
        internal static readonly Color ChipOn = new Color(0.30f, 0.42f, 0.24f);
        private static readonly Color ChipOff = new Color(0.20f, 0.18f, 0.15f);

        // Localized text; {0}-style args when given. Key itself when no game is loaded.
        internal static string T(string key, params object[] args)
        {
            var text = SettlementStatsServices.Instance?.T(key) ?? key;
            return args == null || args.Length == 0 ? text : string.Format(text, args);
        }

        internal static VisualElement Row()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            return row;
        }

        internal static TextField TextField(string value, string tooltip)
        {
            var field = new TextField { value = value ?? string.Empty, tooltip = tooltip };
            field.AddToClassList("text-field");
            field.style.minWidth = 180;
            field.style.height = ButtonHeight;
            // Seen in game: unstyled, the field was invisible on the dark panel.
            field.style.backgroundColor = new Color(0.08f, 0.12f, 0.10f, 0.95f);
            field.style.color = Text;
            SetBorder(field, new Color(0.80f, 0.68f, 0.40f));
            field.style.paddingLeft = 4;
            foreach (var input in field.Query(className: "unity-base-text-field__input").ToList())
            {
                input.style.backgroundColor = Color.clear;
                input.style.color = Text;
            }
            return field;
        }

        // Gray hint shown while the field is empty and not focused (no placeholder API used, so it
        // works on any UI Toolkit version).
        internal static void AddPlaceholder(TextField field, string text)
        {
            var hint = Label(text, Muted);
            hint.pickingMode = PickingMode.Ignore;
            hint.style.position = Position.Absolute;
            hint.style.left = 8;
            hint.style.top = 0;
            hint.style.bottom = 0;
            hint.style.unityTextAlign = TextAnchor.MiddleLeft;
            field.Add(hint);
            bool focused = false;
            System.Action update = () => hint.style.display = !focused && string.IsNullOrEmpty(field.value) ? DisplayStyle.Flex : DisplayStyle.None;
            field.RegisterValueChangedCallback(_ => update());
            field.RegisterCallback<FocusInEvent>(_ => { focused = true; update(); });
            field.RegisterCallback<FocusOutEvent>(_ => { focused = false; update(); });
            update();
        }

        internal static Label Label(string text, Color color, int fontSize = 13)
        {
            var label = new Label(text);
            label.style.color = color;
            label.style.fontSize = fontSize;
            return label;
        }

        private static void SetBorder(VisualElement element, Color color)
        {
            element.style.borderTopWidth = 1;
            element.style.borderBottomWidth = 1;
            element.style.borderLeftWidth = 1;
            element.style.borderRightWidth = 1;
            element.style.borderTopColor = color;
            element.style.borderBottomColor = color;
            element.style.borderLeftColor = color;
            element.style.borderRightColor = color;
        }

        // Every filter, sort and action button of every tab has this one shape, padding and margin. Action buttons (asc/desc,
        // expand/collapse all, reset filters, move...) share ActionWidth; filter chips size to text.
        internal const float ButtonHeight = 24;
        internal const float ButtonGap = 6;
        internal const float ActionWidth = 96;
        internal const int ButtonFontSize = 12;
        internal static readonly Color ActiveWarm = new Color(0.42f, 0.30f, 0.16f);
        private static readonly Color ButtonBorder = new Color(0.80f, 0.68f, 0.40f, 0.45f);

        internal static Button StyleButton(Button button, float minWidth = 0)
        {
            button.style.minWidth = minWidth;
            button.style.height = ButtonHeight;
            button.style.fontSize = ButtonFontSize;
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            button.style.marginLeft = ButtonGap;
            button.style.marginRight = 0;
            button.style.marginTop = 2;
            button.style.marginBottom = 2;
            button.style.paddingLeft = 8;
            button.style.paddingRight = 8;
            button.style.paddingTop = 0;
            button.style.paddingBottom = 0;
            SetBorder(button, ButtonBorder);
            button.style.borderTopLeftRadius = 3;
            button.style.borderTopRightRadius = 3;
            button.style.borderBottomLeftRadius = 3;
            button.style.borderBottomRightRadius = 3;
            SetChipState(button, true);
            return button;
        }

        internal static Button ActionButton(string text, System.Action click) =>
            StyleButton(click == null ? new Button { text = text } : new Button(click) { text = text }, ActionWidth);

        internal static Button ChipButton(string text) => StyleButton(new Button { text = text });

        // Colors only, so a state change never undoes a button's own size.
        internal static void SetChipState(Button chip, bool on)
        {
            chip.style.backgroundColor = on ? ChipOn : ChipOff;
            chip.style.color = on ? Text : Muted;
        }

        // Horizontal bar: filled share of a dark track, width in percent of the track.
        internal static VisualElement Bar(float percent, Color fill, float trackWidth)
        {
            var track = new VisualElement();
            track.style.width = trackWidth;
            track.style.height = 10;
            track.style.backgroundColor = Track;
            track.style.marginLeft = 6;
            track.style.marginRight = 6;
            var bar = new VisualElement();
            bar.style.width = Length.Percent(percent);
            bar.style.height = Length.Percent(100);
            bar.style.backgroundColor = fill;
            track.Add(bar);
            return track;
        }
    }
}
