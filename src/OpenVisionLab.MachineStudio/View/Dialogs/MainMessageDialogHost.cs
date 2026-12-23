using System.Globalization;
using System.Windows;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Wpf.MessageDialogs;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// Owns shell workflow message dialogs and their WPF owner boundary.
/// </summary>
internal sealed class MainMessageDialogHost
{
    internal bool ConfirmSequenceGeneration(UnitSequenceGenerationPreview preview)
    {
        var message = LayoutAuthoringWorkspace.FormatSequenceGenerationConfirm(preview);
        if (preview.ValueReview is { } review)
        {
            review.ConfirmationText = message;
            var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
            return new SequenceValueReviewDialog(review) { Owner = owner }.ShowDialog() == true;
        }
        return Show(new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.T("Seq.GenConfirmTitle"),
            Message = message,
            Kind = WpfMessageDialogKind.Question,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = OpenVisionLanguageService.T("Seq.GenReplace"),
            SecondaryButtonText = OpenVisionLanguageService.T("Project.Cancel")
        }) == WpfMessageDialogResult.Yes;
    }

    // 시안 v21: 기본(강조) 단추는 지우지 않는 [지금 순서에 붙이기]다. [다시 만들기…]는 손댄 스텝을 지우므로 지워질 수를 보여 주는 확인을 한 번 더 거치고,
    // 그 확인을 취소하면 [닫기]와 같다(장치만 넣고 스텝은 넣지 않음). 단추 순서: [닫기] · [다시 만들기…] · [지금 순서에 붙이기](오른쪽, 강조).
    internal TouchedSequenceChoice ChooseTouchedSequence(TouchedSequencePrompt prompt)
    {
        var choice = Show(new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.T("Layout.Duplicate.Touched.Title"),
            Message = LayoutAuthoringWorkspace.BuildTouchedSequenceMessage(prompt),
            Kind = WpfMessageDialogKind.Question,
            DefaultResult = WpfMessageDialogResult.Yes,
            PrimaryButtonText = OpenVisionLanguageService.T("Layout.Duplicate.Touched.Append"),
            SecondaryButtonText = OpenVisionLanguageService.T("Layout.Duplicate.Touched.RegenerateAsk"),
            TertiaryButtonText = OpenVisionLanguageService.T("Layout.Duplicate.Touched.Close")
        });
        if (choice == WpfMessageDialogResult.Yes) return TouchedSequenceChoice.AppendSteps;
        if (choice != WpfMessageDialogResult.No) return TouchedSequenceChoice.Close;
        return Show(new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.T("Layout.Duplicate.Touched.RegenerateConfirm.Title"),
            Message = LayoutAuthoringWorkspace.BuildRegenerateConfirmMessage(prompt),
            Kind = WpfMessageDialogKind.Warning,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = OpenVisionLanguageService.T("Layout.Duplicate.Touched.Regenerate"),
            SecondaryButtonText = OpenVisionLanguageService.T("Project.Cancel"),
            PrimaryIsDestructive = true
        }) == WpfMessageDialogResult.Yes ? TouchedSequenceChoice.Regenerate : TouchedSequenceChoice.Close;
    }

    internal UnsavedProjectDecision ShowUnsavedProjectPrompt()
    {
        var result = Show(CreateUnsavedProjectDialogOptions());
        return result switch
        {
            WpfMessageDialogResult.Yes => UnsavedProjectDecision.Save,
            WpfMessageDialogResult.No => UnsavedProjectDecision.Discard,
            _ => UnsavedProjectDecision.Cancel
        };
    }

    internal PlacementDecision ChoosePlacement(PlacementReview review) =>
        ChoosePlacement(review, "Equipment.PlacementDraftApply", "Layout.Suggest.Next");

    internal PlacementDecision ChooseReplacement(PlacementReview review) =>
        ChoosePlacement(review, "Layout.Replace.Apply", "Layout.Replace.Next");

    private PlacementDecision ChoosePlacement(PlacementReview review, string applyKey, string nextKey)
    {
        var result = Show(new WpfMessageDialogOptions
        {
            Title = review.Title,
            Message = review.Message,
            Kind = review.Count > 0 ? WpfMessageDialogKind.Question : WpfMessageDialogKind.Info,
            DefaultResult = review.Count > 0 ? WpfMessageDialogResult.Cancel : WpfMessageDialogResult.OK,
            PrimaryButtonText = OpenVisionLanguageService.T(review.Count > 0 ? applyKey : "MessageBox.OK"),
            SecondaryButtonText = review.Count > 1 ? OpenVisionLanguageService.T(nextKey) : string.Empty,
            TertiaryButtonText = review.Count > 0 ? OpenVisionLanguageService.T("MessageBox.Cancel") : string.Empty
        });
        return result switch
        {
            WpfMessageDialogResult.Yes when review.Count > 0 => PlacementDecision.Apply,
            WpfMessageDialogResult.No when review.Count > 1 => PlacementDecision.Next,
            _ => PlacementDecision.Cancel
        };
    }

    internal bool ConfirmAlignment(LayoutAlignmentReview review) => Show(new WpfMessageDialogOptions
    {
        Title = review.Title,
        Message = review.Message,
        Kind = review.CanApply ? WpfMessageDialogKind.Question : WpfMessageDialogKind.Info,
        DefaultResult = review.CanApply ? WpfMessageDialogResult.Cancel : WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T(review.CanApply ? "Equipment.PlacementDraftApply" : "MessageBox.OK"),
        TertiaryButtonText = review.CanApply ? OpenVisionLanguageService.T("MessageBox.Cancel") : string.Empty
    }) == WpfMessageDialogResult.Yes;

    internal int ChooseEquipmentStep(string device, IReadOnlyList<string> rows)
    {
        var options = new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.T("Layout.Impact.StepTitle"),
            Message = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Impact.Choose"), device),
            Kind = WpfMessageDialogKind.Info,
            StepRows = rows,
            StepRowButtonText = OpenVisionLanguageService.T("Layout.Impact.Go"),
            DefaultResult = WpfMessageDialogResult.OK,
            PrimaryButtonText = OpenVisionLanguageService.T("R24.Close")
        };
        Show(options);
        return options.PressedStepRowIndex;
    }

    internal void ShowPlacementImpact(string message) => Show(new WpfMessageDialogOptions
    {
        Title = OpenVisionLanguageService.T("Layout.Impact.Menu"),
        Message = message,
        Kind = WpfMessageDialogKind.Info,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T("R24.Close")
    });

    internal void ShowLayoutClearance(string message) => Show(new WpfMessageDialogOptions
    {
        Title = OpenVisionLanguageService.T("Layout.Clearance.Title"),
        Message = message,
        Kind = WpfMessageDialogKind.Info,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T("MessageBox.OK")
    });

    internal void ShowConveyorTransfer(string message, bool transferred) => Show(new WpfMessageDialogOptions
    {
        Title = OpenVisionLanguageService.T(transferred ? "Layout.Transfer.Success" : "Layout.Transfer.Unconfirmed"),
        Message = message,
        Kind = transferred ? WpfMessageDialogKind.Info : WpfMessageDialogKind.Warning,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T("MessageBox.OK")
    });

    internal void ShowSimulationReadinessResult(string status, string details, bool passed) =>
        Show(CreateSimulationReadinessDialogOptions(status, details, passed));

    internal static WpfMessageDialogOptions CreateSimulationReadinessDialogOptions(string status, string details, bool passed) => new()
    {
        Title = OpenVisionLanguageService.T("R24.Readiness"),
        Message = status + Environment.NewLine + Environment.NewLine + details,
        Kind = passed ? WpfMessageDialogKind.Info : WpfMessageDialogKind.Warning,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T("MessageBox.OK", "확인", "OK")
    };

    internal void ShowProjectOpenFailure(string details) => Show(CreateProjectOpenFailureDialogOptions(details));

    internal void ShowProjectSaveFailure(string details) => Show(CreateProjectSaveFailureDialogOptions(details));

    internal PlacementDraftDecision ShowPlacementDraftPrompt() => ShowPlacementDraftPrompt([]);

    /// <param name="changes">바뀐 칸 "항목: 이전 → 초안" 줄(시안 V9-b). 비어 있으면 안내 문장만 보인다.</param>
    internal PlacementDraftDecision ShowPlacementDraftPrompt(IReadOnlyList<string> changes) => Show(CreatePlacementDraftDialogOptions(changes)) switch
    {
        WpfMessageDialogResult.Yes => PlacementDraftDecision.Apply,
        WpfMessageDialogResult.No => PlacementDraftDecision.Discard,
        _ => PlacementDraftDecision.Cancel
    };

    internal static WpfMessageDialogOptions CreatePlacementDraftDialogOptions() => CreatePlacementDraftDialogOptions([]);

    internal static WpfMessageDialogOptions CreatePlacementDraftDialogOptions(IReadOnlyList<string> changes) => new()
    {
        Title = OpenVisionLanguageService.T("Equipment.InspectorDraftTitle", "적용하지 않은 설정 변경", "Unapplied settings changes"),
        Message = (changes.Count == 0 ? string.Empty : string.Join(Environment.NewLine, changes) + Environment.NewLine + Environment.NewLine)
            + OpenVisionLanguageService.T(
            "Equipment.InspectorDraftLeaveMessage",
            "적용 후 계속하면 변경 내용을 반영합니다. 적용 안 함을 선택하면 변경 내용을 버리고 계속합니다. 취소하면 현재 화면에서 편집을 계속합니다.",
            "Apply or discard settings changes before continuing. Cancel keeps this editor open."),
        Kind = WpfMessageDialogKind.Question,
        DefaultResult = WpfMessageDialogResult.Cancel,
        PrimaryButtonText = OpenVisionLanguageService.T("Equipment.InspectorDraftApplyAndContinue", "적용 후 계속", "Apply changes"),
        SecondaryButtonText = OpenVisionLanguageService.T("Equipment.PlacementDraftDiscard", "적용 안 함", "Discard changes"),
        TertiaryButtonText = OpenVisionLanguageService.T("Project.Cancel", "취소", "Cancel")
    };

    internal bool ConfirmConveyorSnap(ConveyorSnapCandidate plan) =>
        Show(CreateConveyorSnapDialogOptions(plan)) == WpfMessageDialogResult.Yes;

    internal static WpfMessageDialogOptions CreateConveyorSnapDialogOptions(ConveyorSnapCandidate plan)
    {
        string title = plan.AlignsEnds ? "LineTitle" : plan.AxisId is not null ? "MountTitle" : plan.Anchor is not null ? "RailTitle" : "FreeTitle";
        // Match the conveyor start coordinate in DraftEquipmentXText. The layout stores the center.
        double xOffset = plan.AlignsEnds ? plan.Item.Width / 2 : 0;
        string position = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.ConveyorSnap.Position"),
            plan.Item.Name, plan.StartX - xOffset, plan.X - xOffset, plan.StartY, plan.Y).Replace("\\n", Environment.NewLine);
        string? anchor = plan.Anchor is null ? null : string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(plan.AlignsEnds ? "Layout.ConveyorSnap.LineAnchor" :
                plan.AxisId is null ? "Layout.ConveyorSnap.RailAnchor" : "Layout.ConveyorSnap.MountAnchor"),
            plan.Anchor.Name, plan.RailOffset);
        string hint = OpenVisionLanguageService.T(plan.AlignsEnds ? "Layout.ConveyorSnap.LineHint" : "Layout.ConveyorSnap.ApplyHint");
        return new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.T("Layout.ConveyorSnap." + title),
            Message = string.Join(Environment.NewLine + Environment.NewLine, new[] { position, anchor, hint }.OfType<string>()),
            Kind = WpfMessageDialogKind.Question,
            DefaultResult = WpfMessageDialogResult.Cancel,
            PrimaryButtonText = OpenVisionLanguageService.T("Equipment.PlacementDraftApply"),
            TertiaryButtonText = OpenVisionLanguageService.T("MessageBox.Cancel")
        };
    }

    internal bool ConfirmLayoutComponentRemoval(
        IReadOnlyList<LayoutComponentDefinition> components,
        IReadOnlyList<LayoutComponentRemovalImpact> impacts)
    {
        var options = CreateLayoutRemovalDialogOptions(components, impacts);
        var confirmed = Show(options) == WpfMessageDialogResult.Yes;

        // [스텝으로 이동]으로 닫힌 경우: 삭제하지 않고(취소와 같음) 호출 쪽이 그 스텝을 고르게 한다.
        if (options.PressedStepRowIndex >= 0 && impacts is RemovalImpactList { OpenStep: { } open })
        {
            var steps = GroupRemovalSteps(impacts);
            if (options.PressedStepRowIndex < steps.Length)
            {
                open(steps[options.PressedStepRowIndex].SequenceId, steps[options.PressedStepRowIndex].StepId);
            }

            return false;
        }

        return confirmed;
    }

    internal bool ConfirmStepRange(string message) => Show(new WpfMessageDialogOptions
    {
        Title = OpenVisionLanguageService.T("Sequence.Range.Title"),
        Message = message,
        Kind = WpfMessageDialogKind.Question,
        DefaultResult = WpfMessageDialogResult.No,
        PrimaryButtonText = OpenVisionLanguageService.T("Sequence.Range.Start"),
        SecondaryButtonText = OpenVisionLanguageService.T("MessageBox.Cancel")
    }) == WpfMessageDialogResult.Yes;

    internal void ShowStepRangeResult(string message) => Show(new WpfMessageDialogOptions
    {
        Title = OpenVisionLanguageService.T("Sequence.Range.Result"),
        Message = message,
        Kind = WpfMessageDialogKind.Info,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T("MessageBox.OK")
    });

    internal bool ConfirmStepDelete(StepDeletePrompt prompt) =>
        Show(CreateStepDeleteDialogOptions(prompt)) == WpfMessageDialogResult.Yes;

    // 기본 단추는 취소(Esc도 취소)로 둔다. 참조를 비우는 안내는 경고 색 문단(WarningMessage)으로 따로 보인다.
    // 마지막 제품 투입 스텝을 지우면(StopsFeed) 투입이 멈춘다는 문장을 앞에 두고, 이 스텝으로 이어지는 연결이 있을 때만 연결 안내를 뒤에 붙인다.
    internal static WpfMessageDialogOptions CreateStepDeleteDialogOptions(StepDeletePrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        string? warning = prompt.ErrorReferrerNames.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.DeleteDialog.ErrorNotice"), string.Join(", ", prompt.ErrorReferrerNames))
            : null;
        string links = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.DeleteDialog.Body"), prompt.NextLinks);
        string message = !prompt.StopsFeed ? links
            : OpenVisionLanguageService.T(prompt.Count > 1 ? "Seq.DeleteDialog.FeedNoticeMany" : "Seq.DeleteDialog.FeedNotice")
                + (prompt.NextLinks > 0 ? Environment.NewLine + Environment.NewLine + links : string.Empty);

        return new WpfMessageDialogOptions
        {
            Title = prompt.Count > 1
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.MultiDeleteTitle"), prompt.Count)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.DeleteDialog.Title"), prompt.StepName),
            Message = message,
            WarningMessage = warning,
            Kind = WpfMessageDialogKind.Warning,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = OpenVisionLanguageService.T("Shell.Delete", "삭제", "Delete"),
            SecondaryButtonText = OpenVisionLanguageService.T("Project.Cancel", "취소", "Cancel")
        };
    }

    internal bool ConfirmEquipmentUnitRemoval(MachineStationDefinition station, MachineUnitDefinition unit) =>
        Show(CreateEquipmentUnitRemovalDialogOptions(station, unit)) == WpfMessageDialogResult.Yes;

    internal void ShowEquipmentUnitRemovalBlocked(string details) => Show(CreateEquipmentUnitRemovalBlockedDialogOptions(details));

    internal static WpfMessageDialogOptions CreateEquipmentUnitRemovalBlockedDialogOptions(string details) => new()
    {
        Title = OpenVisionLanguageService.T("Equipment.UnitRemovalBlockedTitle"),
        Message = details,
        Kind = WpfMessageDialogKind.Warning,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T("MessageBox.OK", "확인", "OK")
    };

    internal RunStartChoice ConfirmRunStart(RunStartRequest request)
    {
        var owner = Application.Current?.MainWindow;
        var viewModel = new RunStartDialogViewModel(request);
        var dialog = new RunStartDialogView(viewModel, owner is null ? 1 : ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight))
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };
        dialog.ShowDialog();
        return viewModel.Choice;
    }

    internal bool ConfirmEquipmentStationRemoval(MachineStationDefinition station) =>
        Show(CreateEquipmentStationRemovalDialogOptions(station)) == WpfMessageDialogResult.Yes;

    internal static WpfMessageDialogOptions CreateEquipmentUnitRemovalDialogOptions(
        MachineStationDefinition station,
        MachineUnitDefinition unit)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(unit);

        return new WpfMessageDialogOptions
        {
            Title = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Equipment.UnitRemovalTitle"), unit.Name)),
            Message = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Equipment.UnitRemovalMessage"), station.Name, unit.Name)),
            Kind = WpfMessageDialogKind.Warning,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = OpenVisionLanguageService.T("Shell.Delete", "삭제", "Delete"),
            SecondaryButtonText = OpenVisionLanguageService.T("Project.Cancel", "취소", "Cancel")
        };
    }

    internal static WpfMessageDialogOptions CreateEquipmentStationRemovalDialogOptions(
        MachineStationDefinition station)
    {
        ArgumentNullException.ThrowIfNull(station);

        return new WpfMessageDialogOptions
        {
            Title = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Equipment.StationRemovalTitle"), station.Name)),
            Message = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Equipment.StationRemovalMessage"), station.Name)),
            Kind = WpfMessageDialogKind.Warning,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = OpenVisionLanguageService.T("Shell.Delete", "삭제", "Delete"),
            SecondaryButtonText = OpenVisionLanguageService.T("Project.Cancel", "취소", "Cancel")
        };
    }

    internal static WpfMessageDialogOptions CreateLayoutRemovalDialogOptions(
        IReadOnlyList<LayoutComponentDefinition> components,
        IReadOnlyList<LayoutComponentRemovalImpact> impacts)
    {
        ArgumentNullException.ThrowIfNull(components);
        ArgumentNullException.ThrowIfNull(impacts);

        // 스텝 참조는 스텝 하나를 한 줄로(대상 · 제품 · 기대 대상이 겹쳐도 한 번), 장착·소속 장치는 영향 줄로 보여 준다.
        // 스텝 줄은 본문 대신 StepRows로 보내 줄마다 [스텝으로 이동] 단추를 단다. 머리글만 본문에 남긴다.
        var steps = GroupRemovalSteps(impacts);
        var blockers = impacts.Where(impact => impact.ReferenceKind is LayoutComponentRemovalReferenceKind.SensorDependency
                or LayoutComponentRemovalReferenceKind.WorkpieceDependency)
            .Select(impact => impact.DependentComponentName).Distinct().ToArray();
        if (blockers.Length > 0)
        {
            return new WpfMessageDialogOptions
            {
                Title = OpenVisionLanguageService.T("Layout.RemovalBlocked"),
                Message = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalFirst"),
                    string.Join(Environment.NewLine, blockers)),
                Kind = WpfMessageDialogKind.Warning,
                DefaultResult = WpfMessageDialogResult.OK,
                PrimaryButtonText = OpenVisionLanguageService.T("Layout.RemovalDialogClose"),
                StepRows = steps.Select(step => $"{step.SequenceName} · {step.StepNumber}. {step.StepName}").ToArray(),
                StepRowButtonText = OpenVisionLanguageService.T("Layout.RemovalDialogGoStep", "스텝으로 이동", "Go to step")
            };
        }

        var sections = new List<string>();
        if (steps.Length > 0)
        {
            sections.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalDialogSteps"), steps.Length));
        }

        var effects = impacts.Select(impact => impact.ReferenceKind switch
        {
            LayoutComponentRemovalReferenceKind.MountedDevice => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalDialogMountedEffect"), impact.DependentComponentName),
            LayoutComponentRemovalReferenceKind.OwnedDevice => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalDialogOwnedEffect"), impact.DependentComponentName),
            LayoutComponentRemovalReferenceKind.UnitGoal => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalDialogUnitGoal", "{0} 완료 목표가 \"공통\"으로 바뀝니다.", "{0} completion goal changes to \"Common\"."), impact.DependentComponentName),
            LayoutComponentRemovalReferenceKind.CameraTrigger => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalDialogCameraTrigger", "{0} 트리거 입력이 비워집니다.", "{0} trigger input will be cleared."), impact.DependentComponentName),
            LayoutComponentRemovalReferenceKind.PusherExit => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalPusherExit"), impact.DependentComponentName),
            LayoutComponentRemovalReferenceKind.CameraLight => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalDialogCameraLight", "{0} 조명 연결이 비워집니다.", "{0} light connection will be cleared."), impact.DependentComponentName),
            _ => null
        }).OfType<string>().ToArray();
        if (effects.Length > 0) sections.Add(string.Join(Environment.NewLine, effects));
        if ((impacts as RemovalImpactList)?.StepCountLine is { } stepCountLine) sections.Add(stepCountLine);
        sections.Add(OpenVisionLanguageService.T("Layout.RemovalDialogUndoHint"));

        return new WpfMessageDialogOptions
        {
            Title = components.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalDialogTitle"), components[0].Name)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.RemovalTitle", "선택 장치 {0}개를 삭제할까요?", "Delete {0} selected components?"), components.Count),
            Message = string.Join(Environment.NewLine + Environment.NewLine, sections),
            StepRows = steps.Select(step => $"{step.SequenceName} · {step.StepNumber}. {step.StepName}").ToArray(),
            StepRowButtonText = OpenVisionLanguageService.T("Layout.RemovalDialogGoStep", "스텝으로 이동", "Go to step"),
            Kind = WpfMessageDialogKind.Warning,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = steps.Length > 0
                ? OpenVisionLanguageService.T("Layout.RemovalDialogDeleteWithSteps")
                : OpenVisionLanguageService.T("Shell.Delete", "삭제", "Delete"),
            SecondaryButtonText = OpenVisionLanguageService.T("Layout.RemovalDialogClose")
        };
    }

    // 스텝 참조는 스텝 하나를 한 줄로(대상 · 제품 · 기대 대상이 겹쳐도 한 번). 옵션 생성과 [스텝으로 이동] 처리가 같은 순서를 쓴다.
    private static LayoutComponentRemovalImpact[] GroupRemovalSteps(IReadOnlyList<LayoutComponentRemovalImpact> impacts) =>
        impacts.Where(impact => impact.ReferenceKind <= LayoutComponentRemovalReferenceKind.ExpectedTarget)
            .GroupBy(impact => (impact.SequenceId, impact.StepId)).Select(group => group.First()).ToArray();

    internal static WpfMessageDialogOptions CreateUnsavedProjectDialogOptions() => new()
    {
        Title = OpenVisionLanguageService.T(
            "Project.UnsavedTitle",
            "저장하지 않은 프로젝트",
            "Unsaved project"),
        Message = OpenVisionLanguageService.T(
            "Project.UnsavedMessage",
            "현재 프로젝트의 변경 내용을 저장하시겠습니까?",
            "Save changes to the current project?"),
        Kind = WpfMessageDialogKind.Question,
        DefaultResult = WpfMessageDialogResult.Yes,
        PrimaryButtonText = OpenVisionLanguageService.T("Project.Save", "저장", "Save"),
        SecondaryButtonText = OpenVisionLanguageService.T(
            "Project.DontSave",
            "저장 안 함",
            "Don't save"),
        TertiaryButtonText = OpenVisionLanguageService.T("Project.Cancel", "취소", "Cancel")
    };

    internal static WpfMessageDialogOptions CreateProjectOpenFailureDialogOptions(string details) => new()
    {
        Title = OpenVisionLanguageService.T(
            "Project.OpenFailedTitle",
            "프로젝트 열기 실패",
            "Project open failed"),
        Message = string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(
                "Project.OpenFailedMessage",
                "프로젝트 파일을 열지 못했습니다. 현재 프로젝트는 그대로 유지됩니다.{0}{0}{1}",
                "The project file could not be opened. The current project remains unchanged.{0}{0}{1}"),
            Environment.NewLine,
            details),
        Kind = WpfMessageDialogKind.Warning,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T(
            "MessageBox.OK",
            "확인",
            "OK")
    };

    internal static WpfMessageDialogOptions CreateProjectSaveFailureDialogOptions(string details) => new()
    {
        Title = OpenVisionLanguageService.T(
            "Project.SaveFailedTitle",
            "프로젝트 저장 실패",
            "Project save failed"),
        Message = string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(
                "Project.SaveFailedMessage",
                "프로젝트 파일을 안전하게 저장하지 못했습니다.{0}{0}{1}",
                "The project file could not be saved safely.{0}{0}{1}"),
            Environment.NewLine,
            details),
        Kind = WpfMessageDialogKind.Warning,
        DefaultResult = WpfMessageDialogResult.OK,
        PrimaryButtonText = OpenVisionLanguageService.T(
            "MessageBox.OK",
            "확인",
            "OK")
    };

    // 역할 실습 R2(2026-12-06) 결함 1: 실행 전 확인 창 · 알람 띠의 고칠 단추가 시퀀스를 다시 만들어 기존 스텝을 지우게 되면 먼저 묻는다.
    // 실행 전 확인 창 위에서 열리므로 지금 활성 창을 주인으로 둔다(없으면 주 창). 기본 단추는 [취소]다.
    internal bool ConfirmRunCheckFixRegeneration(string message) =>
        WpfMessageDialog.Show(Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow,
            CreateRunCheckFixRegenerationDialogOptions(message)) == WpfMessageDialogResult.Yes;

    internal static WpfMessageDialogOptions CreateRunCheckFixRegenerationDialogOptions(string message) => new()
    {
        Title = OpenVisionLanguageService.T("RunCheck.FixRegenerateTitle"),
        Message = message,
        Kind = WpfMessageDialogKind.Warning,
        DefaultResult = WpfMessageDialogResult.No,
        PrimaryButtonText = OpenVisionLanguageService.T("RunCheck.FixRegenerateApply"),
        SecondaryButtonText = OpenVisionLanguageService.T("Project.Cancel")
    };

    private static WpfMessageDialogResult Show(WpfMessageDialogOptions options) =>
        WpfMessageDialog.Show(Application.Current?.MainWindow, options);
}
