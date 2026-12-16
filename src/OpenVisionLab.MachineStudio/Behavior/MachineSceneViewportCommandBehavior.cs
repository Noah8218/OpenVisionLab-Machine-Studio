using System.Windows;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Behavior;

public sealed class MachineSceneViewportCommandBehavior : Behavior<FrameworkElement>
{
    public static readonly DependencyProperty SelectionRequestedCommandProperty = RegisterCommand(
        nameof(SelectionRequestedCommand));

    // 옮기기 · 변형 명령은 연결한 뷰에서만 이벤트를 구독한다. 뷰포트는 구독자 유무로 장치 끌어 옮기기를 할지 정하므로
    // (MachineSceneViewport.CanMovePlacement, MachineScene3DViewport.TryPressPart), 명령이 없는 장면(시퀀스 편집 · 검증 조건)에서는 장치 위 끌기가 시점 조작이 된다.
    public static readonly DependencyProperty MoveRequestedCommandProperty = RegisterCommand(
        nameof(MoveRequestedCommand), OnEditCommandChanged);

    public static readonly DependencyProperty MarqueeSelectionRequestedCommandProperty = RegisterCommand(
        nameof(MarqueeSelectionRequestedCommand));

    public static readonly DependencyProperty TransformRequestedCommandProperty = RegisterCommand(
        nameof(TransformRequestedCommand), OnEditCommandChanged);

    private bool _moveSubscribed;
    private bool _transformSubscribed;

    public static readonly DependencyProperty LibraryComponentDropRequestedCommandProperty = RegisterCommand(
        nameof(LibraryComponentDropRequestedCommand));

    public ICommand? SelectionRequestedCommand
    {
        get => (ICommand?)GetValue(SelectionRequestedCommandProperty);
        set => SetValue(SelectionRequestedCommandProperty, value);
    }

    public ICommand? MoveRequestedCommand
    {
        get => (ICommand?)GetValue(MoveRequestedCommandProperty);
        set => SetValue(MoveRequestedCommandProperty, value);
    }

    public ICommand? MarqueeSelectionRequestedCommand
    {
        get => (ICommand?)GetValue(MarqueeSelectionRequestedCommandProperty);
        set => SetValue(MarqueeSelectionRequestedCommandProperty, value);
    }

    public ICommand? TransformRequestedCommand
    {
        get => (ICommand?)GetValue(TransformRequestedCommandProperty);
        set => SetValue(TransformRequestedCommandProperty, value);
    }

    public ICommand? LibraryComponentDropRequestedCommand
    {
        get => (ICommand?)GetValue(LibraryComponentDropRequestedCommandProperty);
        set => SetValue(LibraryComponentDropRequestedCommandProperty, value);
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        if (AssociatedObject is not IMachineSceneEditingSurface surface)
        {
            throw new InvalidOperationException("MachineSceneViewportCommandBehavior는 IMachineSceneEditingSurface를 구현한 뷰포트에만 붙일 수 있습니다.");
        }

        surface.SelectionRequested += OnSelectionRequested;
        surface.MarqueeSelectionRequested += OnMarqueeSelectionRequested;
        surface.LibraryComponentDropRequested += OnLibraryComponentDropRequested;
        SyncEditSubscriptions(surface, attached: true);
    }

    protected override void OnDetaching()
    {
        if (AssociatedObject is IMachineSceneEditingSurface surface)
        {
            surface.SelectionRequested -= OnSelectionRequested;
            surface.MarqueeSelectionRequested -= OnMarqueeSelectionRequested;
            surface.LibraryComponentDropRequested -= OnLibraryComponentDropRequested;
            SyncEditSubscriptions(surface, attached: false);
        }

        base.OnDetaching();
    }

    private static void OnEditCommandChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        var behavior = (MachineSceneViewportCommandBehavior)owner;
        if (behavior.AssociatedObject is IMachineSceneEditingSurface surface) behavior.SyncEditSubscriptions(surface, attached: true);
    }

    private void SyncEditSubscriptions(IMachineSceneEditingSurface surface, bool attached)
    {
        bool move = attached && MoveRequestedCommand is not null;
        if (move != _moveSubscribed)
        {
            if (move) surface.MoveRequested += OnMoveRequested;
            else surface.MoveRequested -= OnMoveRequested;
            _moveSubscribed = move;
        }
        bool transform = attached && TransformRequestedCommand is not null;
        if (transform != _transformSubscribed)
        {
            if (transform) surface.TransformRequested += OnTransformRequested;
            else surface.TransformRequested -= OnTransformRequested;
            _transformSubscribed = transform;
        }
    }

    private void OnSelectionRequested(
        object? sender,
        MachineSceneSelectionRequestedEventArgs args) =>
        Execute(
            SelectionRequestedCommand,
            new SceneSelectionRequest(
                args.Item,
                args.Modifiers.HasFlag(ModifierKeys.Control),
                args.Modifiers.HasFlag(ModifierKeys.Alt)));

    private void OnMoveRequested(
        object? sender,
        MachineSceneMoveRequestedEventArgs args)
    {
        if (MapAction(args.Action) is not { } action)
        {
            return;
        }

        Execute(
            MoveRequestedCommand,
            new SceneMoveRequest(action, (args.Delta.X, args.Delta.Y)));
    }

    private void OnMarqueeSelectionRequested(
        object? sender,
        MachineSceneMarqueeSelectionRequestedEventArgs args)
    {
        var equipment = sender is MachineScene3DViewport { UseEquipmentPresentation: true }
            or MachineSceneViewport { UseEquipmentPresentation: true };
        var mode = args.Modifiers.HasFlag(ModifierKeys.Control)
            ? equipment ? LayoutSelectionMode.Add : LayoutSelectionMode.Toggle
            : args.Modifiers.HasFlag(ModifierKeys.Shift)
                ? LayoutSelectionMode.Add
                : LayoutSelectionMode.Replace;
        Execute(
            MarqueeSelectionRequestedCommand,
            new SceneMarqueeSelectionRequest(args.Items, mode));
    }

    private void OnTransformRequested(
        object? sender,
        MachineSceneTransformRequestedEventArgs args)
    {
        if (MapAction(args.Action) is not { } action)
        {
            return;
        }

        Execute(
            TransformRequestedCommand,
            new SceneTransformRequest(
                action,
                args.Handle,
                (args.WorldPoint.X, args.WorldPoint.Y),
                args.Modifiers.HasFlag(ModifierKeys.Shift)));
    }

    private void OnLibraryComponentDropRequested(
        object? sender,
        MachineSceneLibraryComponentDropRequestedEventArgs args) =>
        Execute(
            LibraryComponentDropRequestedCommand,
            new SceneLibraryComponentDropRequest(args.Kind, (args.WorldPoint.X, args.WorldPoint.Y), args.Card));

    private static DependencyProperty RegisterCommand(string name, PropertyChangedCallback? changed = null) =>
        DependencyProperty.Register(
            name,
            typeof(ICommand),
            typeof(MachineSceneViewportCommandBehavior),
            new PropertyMetadata(null, changed));

    private static SceneViewportMoveAction? MapAction(MachineSceneMoveAction action) =>
        action switch
        {
            MachineSceneMoveAction.Begin => SceneViewportMoveAction.Begin,
            MachineSceneMoveAction.Update => SceneViewportMoveAction.Update,
            MachineSceneMoveAction.Commit => SceneViewportMoveAction.Commit,
            MachineSceneMoveAction.Cancel => SceneViewportMoveAction.Cancel,
            MachineSceneMoveAction.MoveBy => SceneViewportMoveAction.MoveBy,
            MachineSceneMoveAction.NextLineAnchor => SceneViewportMoveAction.NextLineAnchor,
            MachineSceneMoveAction.PreviousLineAnchor => SceneViewportMoveAction.PreviousLineAnchor,
            _ => null
        };

    private static void Execute(ICommand? command, object parameter)
    {
        if (command?.CanExecute(parameter) == true)
        {
            command.Execute(parameter);
        }
    }
}
