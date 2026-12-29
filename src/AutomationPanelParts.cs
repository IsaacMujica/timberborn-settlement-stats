using System;
using System.Collections.Generic;
using Bindito.Core;
using Timberborn.Automation;
using Timberborn.BaseComponentSystem;
using Timberborn.EntityPanelSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornAutomationOrganizer
{
    // Adds the category tags (under the header) to the game's building panel, through the game's
    // own panel extension point (no Harmony). Copying is the game's own duplicate button there.
    public sealed class AutomationPanelModuleProvider : IProvider<EntityPanelModule>
    {
        internal const int TagsOrder = -1000;
        private readonly AutomationTagsFragment _tags;

        public AutomationPanelModuleProvider(AutomationTagsFragment tags)
        {
            _tags = tags;
        }

        public EntityPanelModule Get()
        {
            var builder = new EntityPanelModule.Builder();
            builder.AddTopFragment(_tags, TagsOrder);
            return builder.Build();
        }
    }

    // Colored tags under the panel header: the automation's category (each input category for
    // logic), or for a building run by an automation, that automation's tags.
    public sealed class AutomationTagsFragment : IEntityPanelFragment
    {
        private readonly AutomationIndex _index;
        private VisualElement _root;
        private Label _caption;
        private VisualElement _chips;
        private BaseComponent _entity;
        private string _shown;
        private float _nextUpdate;

        public AutomationTagsFragment(AutomationIndex index) { _index = index; }

        public VisualElement InitializeFragment()
        {
            _root = new VisualElement();
            _root.style.flexDirection = FlexDirection.Row;
            _root.style.flexWrap = Wrap.Wrap;
            _root.style.alignItems = Align.Center;
            _root.style.paddingLeft = 10;
            _root.style.paddingRight = 10;
            _root.style.paddingTop = 6;
            _root.style.paddingBottom = 6;
            _root.style.backgroundColor = new Color(0f, 0f, 0f, 0.25f);
            _caption = new Label();
            _caption.style.fontSize = 12;
            _caption.style.color = new Color(0.80f, 0.76f, 0.66f);
            _caption.style.marginRight = 8;
            _root.Add(_caption);
            _chips = new VisualElement();
            _chips.style.flexDirection = FlexDirection.Row;
            _chips.style.flexWrap = Wrap.Wrap;
            _root.Add(_chips);
            _root.style.display = DisplayStyle.None;
            return _root;
        }

        public void ShowFragment(BaseComponent entity)
        {
            _entity = entity;
            _shown = null;
            _nextUpdate = 0f;
            UpdateFragment();
        }

        public void ClearFragment()
        {
            _entity = null;
            _shown = null;
            if (_root != null) _root.style.display = DisplayStyle.None;
        }

        public void UpdateFragment()
        {
            if (_root == null || Time.unscaledTime < _nextUpdate) return;
            _nextUpdate = Time.unscaledTime + 1f;
            try
            {
                Show(Read(out var caption), caption);
            }
            catch (Exception e)
            {
                _entity = null;
                _root.style.display = DisplayStyle.None;
                Debug.LogError(AutomationOrganizerTab.LogPrefix + "Panel tags failed; hidden until another building is selected. " + e);
            }
        }

        private List<string> Read(out string caption)
        {
            caption = null;
            if (_entity == null || !AutomationIndex.Alive(_entity)) return null;
            var automator = _entity.GetComponent<Automator>();
            if (automator != null && automator.IsTransmitter)
            {
                caption = TimberbornSettlementStats.UiParts.T("SettlementStats.UiGroupCaption");
                return _index.LineOf(automator)?.Tags;
            }
            var input = _entity.GetComponent<Automatable>()?.Input;
            if (input == null || !AutomationIndex.Alive(input)) return null;
            var line = _index.LineOf(input);
            if (line == null) return null;
            caption = TimberbornSettlementStats.UiParts.T("SettlementStats.UiRunBy", line.Sample.Name);
            return line.Tags;
        }

        private void Show(List<string> tags, string caption)
        {
            var key = tags == null ? string.Empty : caption + "|" + string.Join("|", tags);
            if (key == _shown) return;
            _shown = key;
            _chips.Clear();
            if (tags == null || tags.Count == 0)
            {
                _root.style.display = DisplayStyle.None;
                return;
            }
            _caption.text = caption;
            foreach (var tag in tags) _chips.Add(Chip(tag));
            _root.style.display = DisplayStyle.Flex;
        }

        internal static Label Chip(string text)
        {
            var color = CategoryColors.Of(text);
            var chip = new Label(text);
            chip.style.fontSize = 13;
            chip.style.unityFontStyleAndWeight = FontStyle.Bold;
            chip.style.color = CategoryColors.OnScreen(CategoryColors.TextOn(color));
            chip.style.backgroundColor = CategoryColors.OnScreen(color);
            chip.style.paddingLeft = 10;
            chip.style.paddingRight = 10;
            chip.style.paddingTop = 3;
            chip.style.paddingBottom = 3;
            chip.style.marginRight = 6;
            chip.style.marginTop = 2;
            chip.style.marginBottom = 2;
            chip.style.borderTopLeftRadius = 10;
            chip.style.borderTopRightRadius = 10;
            chip.style.borderBottomLeftRadius = 10;
            chip.style.borderBottomRightRadius = 10;
            return chip;
        }
    }

    // One color per category, used by the panel tags and the tab's section bars.
    internal static class CategoryColors
    {
        private static readonly Dictionary<string, Color> Known = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            { "Water", Hex(0x1F7FE0) },
            { "Badwater", Hex(0x7E951C) },
            { "Materials", Hex(0xC8862E) },
            { "Food", Hex(0xF07A1A) },
            { "Power", Hex(0xF2C200) },
            { "Science", Hex(0x9B4FE0) },
            { "Weather", Hex(0x3FA0B8) },
            { "Population", Hex(0xE0508F) },
            { "Time", Hex(0x1FA89A) },
            { "Levers", Hex(0xA8682A) },
            { "Resources", Hex(0xB57A3E) },
            { AutomationModel.Logic, Hex(0x6E7682) },
            { AutomationModel.MixedLogic, Hex(0x6E7682) },
            { AutomationModel.Other, Hex(0x5A5A5A) },
        };

        // Good groups from other factions or mods get a stable color from their name.
        internal static Color Of(string category)
        {
            if (string.IsNullOrEmpty(category)) return Known[AutomationModel.Other];
            if (Known.TryGetValue(category, out var c)) return c;
            int hash = 17;
            foreach (var ch in category) hash = hash * 31 + ch;
            return Color.HSVToRGB((hash & 0x7FFFFFFF) % 360 / 360f, 0.75f, 0.8f);
        }

        // The game's UI shows inline colors about 1.8x brighter than set (measured in screenshots:
        // #2F6FB0 showed as about #50BFFF), so set the color we want to see divided by that.
        internal const float UiGain = 1.8f;
        internal static Color OnScreen(Color seen) => new Color(seen.r / UiGain, seen.g / UiGain, seen.b / UiGain, seen.a);

        // Dark text on light colors (Power yellow), white otherwise.
        internal static Color TextOn(Color background) =>
            0.299f * background.r + 0.587f * background.g + 0.114f * background.b > 0.6f ? new Color(0.12f, 0.10f, 0.06f) : new Color(1f, 1f, 1f);

        private static Color Hex(int rgb) => new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
    }
}
