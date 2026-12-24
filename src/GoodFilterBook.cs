using System;
using System.Collections.Generic;

namespace TimberbornSettlementStats
{
    // Plain-data bookkeeping for the goods-tab filter, generic over the UI element type so it can be
    // checked offline. Each item is keyed to the good id captured when the game created it; nothing
    // is matched by position or text. Entries are only dropped by Reset (when the game rebuilds the
    // tab), never because an element is not attached yet: the game attaches rows lazily.
    public sealed class GoodFilterBook<TElement> where TElement : class
    {
        private sealed class Item
        {
            public TElement Element;
            public object Owner;
            public string GoodId;
            public string GroupId;
            public string DisplayName;
            public Func<bool> IsIdle;
            public bool Visible;
        }

        private sealed class Group
        {
            public TElement Element;
            public object Owner;
            public string GroupId;
        }

        private readonly List<Item> _items = new List<Item>();
        private readonly List<Group> _groups = new List<Group>();

        public string Text { get; private set; } = string.Empty;
        public bool HideIdle { get; private set; }
        public int ItemCount => _items.Count;
        public int GroupCount => _groups.Count;
        // The one group the player picked, or null for all groups. A group button used to hide
        // its group, so pressing "Food" left Logs and Planks on screen; it now shows only that group.
        public string SelectedGroup { get; private set; }
        public bool IsGroupHidden(string groupId) => SelectedGroup != null && !string.Equals(groupId, SelectedGroup, StringComparison.Ordinal);

        public void SetText(string text) => Text = text ?? string.Empty;
        public void SetHideIdle(bool value) => HideIdle = value;

        // Pressing the selected group again shows all groups.
        public void SelectGroup(string groupId)
        {
            SelectedGroup = string.Equals(groupId, SelectedGroup, StringComparison.Ordinal) ? null : groupId;
        }

        // Called when the game rebuilds the tab content: old elements are gone, filter choices stay.
        public void ClearElements()
        {
            _items.Clear();
            _groups.Clear();
        }

        // Filter choices only; registered elements stay.
        public void ResetFilters()
        {
            SelectedGroup = null;
            Text = string.Empty;
            HideIdle = false;
        }

        public int VisibleItemCount { get; private set; }

        public void ResetAll()
        {
            ClearElements();
            SelectedGroup = null;
            Text = string.Empty;
            HideIdle = false;
        }

        // owner: the container the item was added to; a group with the same owner contains it.
        public void AddItem(TElement element, object owner, string goodId, string groupId, string displayName, Func<bool> isIdle)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            _items.Add(new Item { Element = element, Owner = owner, GoodId = goodId, GroupId = groupId, DisplayName = displayName, IsIdle = isIdle });
        }

        public void AddGroup(TElement element, object owner, string groupId)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            _groups.Add(new Group { Element = element, Owner = owner, GroupId = groupId });
        }

        public bool IsItemVisible(string goodId, string groupId, string displayName, bool idle)
        {
            return GoodFlowAggregator.MatchesFilter(Text, goodId, displayName)
                && !IsGroupHidden(groupId)
                && !(HideIdle && idle);
        }

        // Applies the current filter to every registered element through setVisible. ownerOf, when
        // given, reads an item's container at apply time: the game adds an item to its group only
        // after the factory returns, so the container is unknown when the item is registered.
        public void Apply(Action<TElement, bool> setVisible, Func<TElement, object> ownerOf = null)
        {
            VisibleItemCount = 0;
            foreach (var item in _items)
            {
                if (ownerOf != null) item.Owner = ownerOf(item.Element) ?? item.Owner;
                item.Visible = IsItemVisible(item.GoodId, item.GroupId, item.DisplayName, item.IsIdle != null && item.IsIdle());
                setVisible(item.Element, item.Visible);
                if (item.Visible) VisibleItemCount++;
            }
            foreach (var group in _groups)
            {
                bool owns = false, any = false;
                foreach (var item in _items)
                {
                    if (!ReferenceEquals(item.Owner, group.Owner)) continue;
                    owns = true;
                    if (item.Visible) { any = true; break; }
                }
                // Fail-safe: a group whose items we cannot match stays visible rather than vanishing.
                setVisible(group.Element, (any || !owns) && !IsGroupHidden(group.GroupId));
            }
        }
    }
}
