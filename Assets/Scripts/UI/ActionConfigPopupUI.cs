using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections.Generic;
using System.Linq;
using Managers;

public class ActionConfigPopupUI : MonoBehaviour
{
    [Header("Ссылки на UI")]
    [SerializeField] private TextMeshProUGUI currentRoleText;
    [SerializeField] private Transform activeActionsContent;
    [SerializeField] private ScrollRect actionsScroll;
    [SerializeField] private StaffDutyRow rowTemplate;
    [SerializeField] private GameObject workstationLabel;
    [SerializeField] private Button saveButton;
    [SerializeField] private Button cancelButton;
    [SerializeField] private TMP_Dropdown workstationDropdown;
    [SerializeField] private TextMeshProUGUI activeActionsHeaderText;
    [SerializeField] private StaffSchedulePanelUI schedulePanel;

    private readonly List<StaffDutyRow> rows = new();
    private StaffController currentStaff;
    private List<RankData> Ranks => HiringManager.Instance != null
        ? HiringManager.Instance.rankDatabase : ExperienceManager.Instance?.rankDatabase;
    private int Capacity => currentStaff.currentRank != null ? currentStaff.currentRank.maxActions : 0;
    private int Free => Capacity - tempActiveActions.Count(a => !StaffDuties.IsRequired(currentStaff.currentRole, a));
    private readonly List<ServicePoint> workstationOptions = new();
    private MainUIManager pauseOwner;
    private List<StaffAction> tempActiveActions = new List<StaffAction>();

    private void Awake()
    {
        saveButton.onClick.AddListener(OnSave);
        cancelButton.onClick.AddListener(OnCancel);
    }

    public void OpenForStaff(StaffController staff)
    {
        if (staff == null) return;
        if (pauseOwner == null && MainUIManager.Instance != null)
        {
            pauseOwner = MainUIManager.Instance;
            pauseOwner.PushPause();
        }
        currentStaff = staff;
        tempActiveActions = StaffDuties.Select(staff.currentRank, Ranks, staff.activeActions);
        gameObject.SetActive(true);

        PopulateActionLists();
        RefreshHeader();
        PopulateWorkstationDropdown(staff.assignedWorkstation);
    }

    private void RefreshHeader()
    {
        currentRoleText.text = currentStaff.characterName + "  /  " + UI.StaffRoleNames.GetDisplayName(currentStaff.currentRole);
    }

    private void OnEnable() => UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocaleChanged += RefreshLocale;

    private void OnDisable()
    {
        UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocaleChanged -= RefreshLocale;
        if (pauseOwner != null) pauseOwner.PopPause();
        pauseOwner = null;
    }

    private ServicePoint SelectedWorkstation =>
        workstationDropdown != null && workstationDropdown.value > 0 && workstationDropdown.value <= workstationOptions.Count
            ? workstationOptions[workstationDropdown.value - 1] : null;

    private void RefreshLocale(UnityEngine.Localization.Locale locale)
    {
        if (currentStaff == null) return;
        RefreshHeader();
        foreach (var row in rows) row.RefreshLabels();
        PopulateWorkstationDropdown(SelectedWorkstation);
        UpdateUIState();
    }

    private void OnSave()
    {
        if (currentStaff == null) { OnCancel(); return; }
        currentStaff.activeActions = StaffDuties.Select(currentStaff.currentRank, Ranks, tempActiveActions);
        var assignments = AssignmentManager.Instance;
        if (workstationDropdown != null && workstationDropdown.gameObject.activeSelf && assignments != null &&
            currentStaff.assignedWorkstation != SelectedWorkstation)
        {
            if (SelectedWorkstation != null) assignments.AssignStaffToWorkstation(currentStaff, SelectedWorkstation);
            else assignments.UnassignStaff(currentStaff);
            currentStaff.ReturnToNewAssignment();
        }
        OnCancel();
        schedulePanel?.RefreshTable();
    }

    private void PopulateActionLists()
    {
        foreach (var row in rows)
        {
            row.gameObject.SetActive(false);
            Destroy(row.gameObject);
        }
        rows.Clear();
        var rank = currentStaff.currentRank;
        foreach (var option in StaffDuties.Options(rank, Ranks)
                     .OrderBy(o => o.level > rank.rankLevel)
                     .ThenByDescending(o => StaffDuties.IsRequired(currentStaff.currentRole, o.action)))
        {
            var row = Instantiate(rowTemplate, activeActionsContent);
            row.Bind(currentStaff, option.action, option.level, ChangeSelection, OnForceActionClicked);
            row.gameObject.SetActive(true);
            rows.Add(row);
        }
        UpdateUIState();
        actionsScroll.StopMovement();
        // The scrollbar can keep the previous staff member's offset until the new rows have a height.
        LayoutRebuilder.ForceRebuildLayoutImmediate(actionsScroll.content);
        actionsScroll.verticalNormalizedPosition = 1f;
    }

    private void UpdateUIState()
    {
        int free = Free;
        activeActionsHeaderText.text = rows.Count == 0 ? UI.GameText.Get("tactics.empty")
            : Capacity == 0 ? UI.GameText.Get("tactics.basic")
            : UI.GameText.Get("tactics.count", free, Capacity);
        foreach (var row in rows) row.Refresh(tempActiveActions.Contains(row.Action), free > 0);
    }

    private void ChangeSelection(StaffAction action, bool enabled)
    {
        if (StaffDuties.IsRequired(currentStaff.currentRole, action)) return;
        if (!enabled) tempActiveActions.Remove(action);
        else if (CanAddAction() && !tempActiveActions.Contains(action)) tempActiveActions.Add(action);
        UpdateUIState();
    }

    public bool CanAddAction() => currentStaff != null && Free > 0;

    public void OnActionDropped(StaffAction action, ActionDropZone.ZoneType zone)
    {
        if (currentStaff != null && StaffDuties.Options(currentStaff.currentRank, Ranks)
            .Any(o => o.action == action && o.level <= currentStaff.currentRank.rankLevel))
            ChangeSelection(action, zone == ActionDropZone.ZoneType.Active);
    }

    public void OnCancel()
    {
        gameObject.SetActive(false);
    }

    /// <summary>
    /// Обработчик нажатия на кнопку принуждения (ручной приказ)
    /// </summary>
    private void OnForceActionClicked(StaffAction action)
    {
        if (DirectorAvatarController.Instance != null && currentStaff != null && currentStaff.IsOnDuty() &&
            tempActiveActions.Contains(action) && action.CanBeOrdered(currentStaff))
        {
            DirectorAvatarController.Instance.GiveOrder(currentStaff, action);
        }
        OnCancel();
    }

    private void PopulateWorkstationDropdown(ServicePoint selected)
    {
        if (workstationDropdown == null) return;
        workstationOptions.Clear();
        workstationDropdown.ClearOptions();
        var registry = ScenePointsRegistry.Instance;
        if (registry != null)
            workstationOptions.AddRange(registry.allServicePoints.Where(p => p == currentStaff.assignedWorkstation && p != null || AssignmentManager.CanAssignTo(currentStaff, p)));
        workstationDropdown.gameObject.SetActive(workstationOptions.Count > 0);
        workstationLabel.SetActive(workstationOptions.Count > 0);
        var options = new List<string> { UI.GameText.Get("tactics.unassigned") };
        foreach (var point in workstationOptions)
        {
            string name = CharacterActivityOverlay.DeskName(point);
            var owner = AssignmentManager.Instance?.GetAssignedStaff(point);
            options.Add(owner != null && owner != currentStaff ? UI.GameText.Get("tactics.occupied", name, owner.characterName) : name);
        }
        workstationDropdown.AddOptions(options);
        workstationDropdown.SetValueWithoutNotify(workstationOptions.IndexOf(selected) + 1);
    }
}
