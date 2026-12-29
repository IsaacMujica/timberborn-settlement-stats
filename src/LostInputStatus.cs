using Timberborn.Automation;
using Timberborn.BaseComponentSystem;
using Timberborn.EntitySystem;
using Timberborn.Localization;
using Timberborn.StatusSystem;
using Timberborn.TemplateInstantiation;

namespace TimberbornAutomationOrganizer
{
    // A stock-style status on a building or logic part whose automation input was deleted.
    // Anchor: the game's AutomationLoopStatus (decorated on Automator, constructor ILoc, StatusToggle on the
    // StatusSubject). Shown and hidden from LostInputs.Mark/Clear and the input events: no per-tick work.
    public sealed class LostInputStatus : BaseComponent, IAwakableComponent, IInitializableEntity
    {
        private const string SpriteName = "AutomationLoop";
        private readonly ILoc _loc;
        private Automator _automator;
        private Automatable _automatable;
        private StatusToggle _toggle;

        public LostInputStatus(ILoc loc)
        {
            _loc = loc;
        }

        public void Awake()
        {
            _automator = GetComponent<Automator>();
            _automatable = GetComponent<Automatable>();
            _toggle = StatusToggle.CreatePriorityStatusWithAlertAndFloatingIcon(SpriteName,
                _loc.T("SettlementStats.StatusLostInput"), _loc.T("SettlementStats.StatusLostInputShort"));
        }

        public void InitializeEntity()
        {
            var subject = GetComponent<StatusSubject>();
            if (subject == null || _automator == null)
            {
                _toggle = null;
                return;
            }
            subject.RegisterStatus(_toggle);
            _automator.RelationsChanged += (sender, args) => OnInputMaybeBack();
            if (_automatable != null) _automatable.InputReconnected += (sender, args) => OnInputMaybeBack();
            if (LostInputs.TryGet(_automator, out _)) _toggle.Activate();
        }

        // Called by LostInputs when a mark is added or removed.
        internal static void Show(BaseComponent receiver, bool active)
        {
            if (!AutomationIndex.Alive(receiver)) return;
            var status = receiver.GetComponent<LostInputStatus>();
            if (status?._toggle != null) status._toggle.Toggle(active);
        }

        private void OnInputMaybeBack()
        {
            if (LostInputs.TryGet(_automator, out _) && AutomationIndex.InputBack(_automator)) LostInputs.Clear(_automator);
        }

        internal static TemplateModule Templates()
        {
            var builder = new TemplateModule.Builder();
            builder.AddDecorator<Automator, LostInputStatus>();
            return builder.Build();
        }
    }
}
