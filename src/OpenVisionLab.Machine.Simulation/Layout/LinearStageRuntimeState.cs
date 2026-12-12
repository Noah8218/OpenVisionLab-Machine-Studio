namespace OpenVisionLab.Machine.Simulation.Layout;

internal sealed class LinearStageRuntimeState : AxisBoundStageRuntimeState
{
    public LinearStageRuntimeState(LinearStageRuntimeConfiguration configuration)
        : base(configuration)
    {
    }

    protected override void ApplyAxisDelta(double axisDelta)
    {
        // 이동 방향은 스테이지 회전(0°=+X, 90°=+Y)을 따른다. 부모 스테이지 이동은 UpdateStagePositions가 더한다.
        var direction = LayoutMountResolver.StageDirection(Configuration.BaseTransform.RotationDegrees);
        double worldX = Configuration.BaseTransform.X + axisDelta * direction.X;
        double worldY = Configuration.BaseTransform.Y + axisDelta * direction.Y;
        if (!double.IsFinite(worldX) || !double.IsFinite(worldY))
        {
            throw new InvalidOperationException(
                $"Layout stage '{Configuration.Id}' world position is not finite.");
        }

        X = worldX;
        Y = worldY;
    }
}
