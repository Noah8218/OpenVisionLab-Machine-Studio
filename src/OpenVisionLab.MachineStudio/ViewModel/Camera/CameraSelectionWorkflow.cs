using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns selected-camera state and the recipe-selection policy used by the
/// camera commissioning workspace.
/// </summary>
internal sealed class CameraSelectionWorkflow
{
    private const string SelectedCameraIdPropertyName = "SelectedCameraId";
    private const string SelectedVirtualCameraPropertyName = "SelectedVirtualCamera";
    private const string CurrentCameraRecipesPropertyName = "CurrentCameraRecipes";
    private const string SelectedCameraRecipePropertyName = "SelectedCameraRecipe";

    private readonly Func<MachineProjectDocument> _projectAccessor;
    private readonly Action<string?> _selectCameraInEditor;
    private readonly Action _refreshVisionEvidenceContext;
    private readonly Action _applyCurrentSnapshot;
    private readonly Action<string> _notifyPropertyChanged;
    private readonly Action _notifyCameraCommissioningChanged;
    private string? _selectedCameraId;
    private string? _selectedCameraRecipe;
    private bool _isSelecting;

    internal CameraSelectionWorkflow(
        Func<MachineProjectDocument> projectAccessor,
        Action<string?> selectCameraInEditor,
        Action refreshVisionEvidenceContext,
        Action applyCurrentSnapshot,
        Action<string> notifyPropertyChanged,
        Action notifyCameraCommissioningChanged)
    {
        ArgumentNullException.ThrowIfNull(projectAccessor);
        ArgumentNullException.ThrowIfNull(selectCameraInEditor);
        ArgumentNullException.ThrowIfNull(refreshVisionEvidenceContext);
        ArgumentNullException.ThrowIfNull(applyCurrentSnapshot);
        ArgumentNullException.ThrowIfNull(notifyPropertyChanged);
        ArgumentNullException.ThrowIfNull(notifyCameraCommissioningChanged);

        _projectAccessor = projectAccessor;
        _selectCameraInEditor = selectCameraInEditor;
        _refreshVisionEvidenceContext = refreshVisionEvidenceContext;
        _applyCurrentSnapshot = applyCurrentSnapshot;
        _notifyPropertyChanged = notifyPropertyChanged;
        _notifyCameraCommissioningChanged = notifyCameraCommissioningChanged;
    }

    internal DeviceDefinition? SelectedVirtualCamera =>
        _projectAccessor().Devices.FirstOrDefault(device =>
            device.Kind == DeviceKind.Camera
            && string.Equals(device.Id, _selectedCameraId, StringComparison.Ordinal));

    internal string? SelectedCameraId => _selectedCameraId;

    internal IReadOnlyList<string> CurrentCameraRecipes =>
        GetCameraRecipes(_projectAccessor(), _selectedCameraId);

    internal string? SelectedCameraRecipe => _selectedCameraRecipe;

    internal DeviceDefinition? GetSelectedDefinition(string? fallbackCameraId) =>
        _projectAccessor().Devices.FirstOrDefault(device =>
            device.Kind == DeviceKind.Camera
            && string.Equals(
                device.Id,
                _selectedCameraId ?? fallbackCameraId,
                StringComparison.Ordinal));

    internal void EnsureSelectionFor(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (!project.Devices.Any(device =>
                device.Kind == DeviceKind.Camera
                && string.Equals(device.Id, _selectedCameraId, StringComparison.Ordinal)))
        {
            _selectedCameraId = project.Devices.FirstOrDefault(device =>
                device.Kind == DeviceKind.Camera)?.Id;
        }

        EnsureSelectedCameraRecipe(project);
    }

    // 선택을 알리는 동안 뷰 바인딩이 되돌려 부르는 재진입 선택은 무시한다. 좌측 카메라 목록(InspectionCameraList)의 SelectionChanged가 알림 도중
    // 아직 이전 id인 명령 인자로 SelectCameraCommand를 다시 실행해 방금 고른 카메라를 이전 카메라로 덮어썼다.
    internal void SelectVirtualCamera(string? cameraId)
    {
        if (_isSelecting)
        {
            return;
        }

        _isSelecting = true;
        try
        {
            SelectVirtualCameraCore(cameraId);
        }
        finally
        {
            _isSelecting = false;
        }
    }

    private void SelectVirtualCameraCore(string? cameraId)
    {
        var project = _projectAccessor();
        if (cameraId is null && project.Devices.Any(device => device.Kind == DeviceKind.Camera))
        {
            return;
        }

        if (cameraId is not null && !project.Devices.Any(device =>
                device.Kind == DeviceKind.Camera
                && string.Equals(device.Id, cameraId, StringComparison.Ordinal)))
        {
            return;
        }

        if (string.Equals(_selectedCameraId, cameraId, StringComparison.Ordinal))
        {
            return;
        }

        _selectedCameraId = cameraId;
        EnsureSelectedCameraRecipe(project);
        _selectCameraInEditor(cameraId);
        _notifyPropertyChanged(SelectedCameraIdPropertyName);
        _notifyPropertyChanged(SelectedVirtualCameraPropertyName);
        _notifyPropertyChanged(CurrentCameraRecipesPropertyName);
        _refreshVisionEvidenceContext();
        _applyCurrentSnapshot();
    }

    internal void SelectCameraRecipe(string? recipe)
    {
        if (string.IsNullOrWhiteSpace(recipe) && CurrentCameraRecipes.Count > 0)
        {
            return;
        }

        if (string.Equals(_selectedCameraRecipe, recipe, StringComparison.Ordinal))
        {
            return;
        }

        _selectedCameraRecipe = recipe;
        _notifyPropertyChanged(SelectedCameraRecipePropertyName);
        _refreshVisionEvidenceContext();
        _notifyCameraCommissioningChanged();
    }

    /// <summary>선택 카메라의 레시피를 시퀀스 촬영 스텝에 있는 값으로 맞춘다. 바뀌었으면 true.</summary>
    internal bool EnsureSelectedCameraRecipe(MachineProjectDocument project)
    {
        var recipes = GetCameraRecipes(project, _selectedCameraId);
        var next = recipes.Contains(_selectedCameraRecipe, StringComparer.Ordinal)
            ? _selectedCameraRecipe
            : recipes.FirstOrDefault();
        if (string.Equals(_selectedCameraRecipe, next, StringComparison.Ordinal))
        {
            return false;
        }

        _selectedCameraRecipe = next;
        _notifyPropertyChanged(SelectedCameraRecipePropertyName);
        return true;
    }

    private static IReadOnlyList<string> GetCameraRecipes(
        MachineProjectDocument project,
        string? cameraId) =>
        string.IsNullOrWhiteSpace(cameraId)
            ? []
            : project.Sequences
                .SelectMany(sequence => sequence.Steps)
                .Where(step => step.Action == SequenceStepAction.TriggerCamera
                    && string.Equals(step.TargetId, cameraId, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(step.Parameter))
                .Select(step => step.Parameter.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(recipe => recipe, StringComparer.Ordinal)
                .ToArray();
}
