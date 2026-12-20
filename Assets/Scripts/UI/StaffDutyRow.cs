using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class StaffDutyRow : MonoBehaviour
{
    [SerializeField] private Toggle checkbox;
    [SerializeField] private Image background;
    [SerializeField] private TextMeshProUGUI title;
    [SerializeField] private TextMeshProUGUI description;
    [SerializeField] private TextMeshProUGUI status;
    [SerializeField] private Button order;
    [SerializeField] private TextMeshProUGUI orderLabel;

    public StaffAction Action { get; private set; }
    private int level;
    private bool required;
    private bool locked;
    private bool canOrder;

    public void Bind(StaffController staff, StaffAction action, int unlockLevel,
        System.Action<StaffAction, bool> change, System.Action<StaffAction> issue)
    {
        Action = action;
        level = unlockLevel;
        required = StaffDuties.IsRequired(staff.currentRole, action);
        locked = staff.currentRank == null || level > staff.currentRank.rankLevel;
        canOrder = !locked && staff.isActiveAndEnabled && staff.IsOnDuty() &&
                   DirectorAvatarController.Instance != null && action.GetExecutorType() != null &&
                   action.CanBeOrdered(staff);
        checkbox.onValueChanged.AddListener(value => change(action, value));
        order.onClick.AddListener(() => issue(action));
        RefreshLabels();
    }

    public void RefreshLabels()
    {
        title.text = Action.LocalizedDisplayName;
        description.text = UI.GameText.GetAssetText("tactics.help." + Action.name, Action.description);
        orderLabel.text = UI.GameText.Get("tactics.order");
    }

    public void Refresh(bool selected, bool hasSpace)
    {
        checkbox.SetIsOnWithoutNotify(selected);
        checkbox.interactable = !locked && !required && (selected || hasSpace);
        background.color = selected ? new Color(.75f, .84f, .70f, .72f) : new Color(1f, 1f, 1f, .48f);
        title.alpha = description.alpha = locked ? .58f : 1f;
        status.text = locked ? UI.GameText.Get("tactics.rank", level + 1)
            : required ? UI.GameText.Get("tactics.always")
            : !selected && !hasSpace ? UI.GameText.Get("tactics.full") : "";
        order.gameObject.SetActive(selected && canOrder);
    }
}
