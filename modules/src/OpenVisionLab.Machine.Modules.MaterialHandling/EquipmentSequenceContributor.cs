using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using static OpenVisionLab.Machine.Sequence.Authoring.UnitSequenceGenerator;

namespace OpenVisionLab.Machine.Modules.MaterialHandling;

internal sealed class EquipmentSequenceContributor : IEquipmentSequenceContributor
{
    public UnitSequenceGenerationStage Stage => UnitSequenceGenerationStage.LayoutRules;
    public int Order => 100;

    public Builder CreateBuilder(MachineProjectDocument project, MachineUnitDefinition unit, List<LayoutComponentDefinition> parts,
        IReadOnlyCollection<string>? declined, Func<string, string, string>? stepName) =>
        new EquipmentBuilder(project, unit, parts, declined, stepName);

    public UnitSequenceGenerationResult? TryGenerate(UnitSequenceGenerationContext context)
    {
        if (context.LayoutRules is not EquipmentBuilder builder) return null;
        return builder.FixedJigRobot() is { } setup ? builder.BuildFixedJigRobot(setup) : builder.TryBuildIndexTable();
    }

    private sealed class EquipmentBuilder : Builder
    {
        public EquipmentBuilder(MachineProjectDocument project, MachineUnitDefinition unit,
            List<LayoutComponentDefinition> parts, IReadOnlyCollection<string>? declined, Func<string, string, string>? stepName)
            : base(project, unit, parts, declined, stepName) { }

        /// <summary>컨베이어가 없고 이 유닛 RotaryStage 부품에 IndexTable 장치가 묶였으면 테이블 규칙으로 만든다. 아니면 null.</summary>
        public UnitSequenceGenerationResult? TryBuildIndexTable() =>
            _conveyor is null && _parts.Where(part => part.Kind == LayoutComponentKind.RotaryStage)
                    .Select(part => (Stage: part, Definition: _project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id)?.IndexTable))
                    .FirstOrDefault(item => item.Definition is not null) is { Stage: not null, Definition: { } tableDefinition } found
                ? BuildIndexTable(found.Stage, tableDefinition)
                : null;

        public override FixedJigRobotSetup? FixedJigRobot()
        {
            if (!_project.MaterialFlow.Enabled || _unit.FixedJigEnabled != true || _upstreamId is not null
                || _parts.Any(part => part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage
                    or LayoutComponentKind.LinearStage or LayoutComponentKind.FeedPosition)
                || _project.Stations.SelectMany(station => station.Units).Any(unit => unit.ReceiveFromUnitId == _unit.Id)
                || PlanRobotTail(branch: false, onTable: false) is not { } robot
                || robot.Definition.PlaceTable is { Length: > 0 }) return null;
            var camera = _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Camera && part.MountedOnComponentId is null
                && Device(part)?.Camera is { NumericalInput.InputKind: NumericalCameraInputKind.Image2D, ScanLength: null } definition
                && (definition.Geometry?.AxisId ?? definition.NumericalInput.AxisId) is null or ""
                && definition.Inspection?.Provider is null or CameraInspectionProvider.BuiltIn);
            if (camera is null) return null;
            var (productX, productY) = FixedProductSpot();
            var (cameraX, cameraY) = FieldCenter(camera);
            return new(robot.Robot, camera, productX, productY, cameraX, cameraY);
        }

        public UnitSequenceGenerationResult? BuildFixedJigRobot(FixedJigRobotSetup setup)
        {
            var definition = Device(setup.Robot)!.Robot!;
            if (definition.Points.Count < 4 || !ChannelIs(definition.Points[2].MoveCommandChannelId, ChannelKind.DigitalOutput)
                || !ChannelIs(definition.Points[3].MoveCommandChannelId, ChannelKind.DigitalOutput)) return null;
            var exits = _parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToList();
            LayoutComponentDefinition? Placement(string route, RobotPointDefinition point) => exits.FirstOrDefault(exit =>
                exit.MaterialRoute == route && Math.Abs(exit.Transform.X - point.X) <= exit.Size.Width / 2
                && Math.Abs(exit.Transform.Y - point.Y) <= exit.Size.Height / 2);
            var ok = Placement("OK", definition.Points[1]);
            var ng = Placement("NG", definition.Points[2]);
            if (ok is null || ng is null) return null;

            var steps = new List<SequenceStepDefinition> { FirstStep() };
            AddFixedProductSensorWaits(steps);
            var notes = new List<UnitSequenceGenerationNote>();
            var p1 = definition.Points[0];
            if (Math.Sqrt(Math.Pow(p1.X - setup.ProductX, 2) + Math.Pow(p1.Y - setup.ProductY, 2)) > 60)
                notes.Add(new("SequenceGeneration.FixedJigRobotPickupOutside", [setup.Robot.Name]));
            _usedParts.Add(setup.Robot.Id);
            _usedExits.Add(ok.Id);
            _usedExits.Add(ng.Id);
            _idRule = true;
            AddRobotPick(steps, setup.Robot, definition);
            AddRobotMove(steps, setup.Robot, definition, definition.Points[3], "p4", null);
            AddCapture(steps, setup.Camera, [LightChannelOf(setup.Camera)], 0);
            var complete = Step("auto.complete", "complete", _unit.Name, SequenceStepAction.Complete, "");
            var tail = AddRobotVerdictTail(steps, setup.Robot, definition, ok, ng);
            LinkRobotTail(steps, complete, tail);
            FailThroughToNext(steps);
            steps.Add(complete);
            return new(steps, Unused(exits, [], []), [], [], _warnings, notes);
        }

        // 회전 인덱스 테이블 유닛: 투입 → 칸마다(회전 묶음 → 센서 감지 → 촬영 · 판정) → 배출 칸까지 회전 → 배출 → 칸 0 복귀 회전 → 완료. 실린더 · 축 스텝은 만들지 않는다. 카메라 · OK 배출 · NG 배출 위치가 모두 있으면 판정 뒤 분기해 NG는 NG 칸까지 돌려 배출한다(R223).
        // 칸 = 테이블 중심 기준 각도(반시계 양)에서 투입 위치 각도를 뺀 값 ÷ (360 ÷ 칸 수). 런타임도 투입 위치 각도에서 투입해 테이블과 같이 돈다.
        private UnitSequenceGenerationResult BuildIndexTable(LayoutComponentDefinition stage, IndexTableDefinition table)
        {
            _table = stage;
            _usedParts.Add(stage.Id);
            int count = table.StationCount;
            double Angle(LayoutComponentDefinition part) => Math.Atan2(part.Transform.Y - stage.Transform.Y, part.Transform.X - stage.Transform.X) * 180d / Math.PI;
            double feedAngle = _feed is null ? 0 : Angle(_feed);
            int StationAt(double x, double y) => ((int)Math.Round((Math.Atan2(y - stage.Transform.Y, x - stage.Transform.X) * 180d / Math.PI - feedAngle) / (360d / count), MidpointRounding.AwayFromZero) % count + count) % count;
            int StationOf(LayoutComponentDefinition part) => StationAt(part.Transform.X, part.Transform.Y);

            var exits = _parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToList();
            (_exits, _idRule) = (exits, exits.GroupBy(RouteOf).Any(group => group.Count() > 1));
            var exit = PickOkExit(exits) ?? exits.FirstOrDefault();
            var plan = PlanFeedSlot(stage, table, feedAngle, exit);
            // R5ZR0 ②: 로봇이 테이블에 올리는 흐름에서는 카메라의 칸을 몸체가 아니라 시야 중심(고정 장착이면 X = 카메라 X, Y = 보는 점 Y)으로 센다.
            int StationOfCamera(LayoutComponentDefinition part) => plan is not null && Device(part)?.Camera?.Geometry is { AxisId: null or "" } look ? StationAt(part.Transform.X, look.CenterY) : StationOf(part);
            var allSensors = _parts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor && Device(part)?.Sensor?.DetectAllProducts == true).Select(part => (Part: part, Station: StationAt(part.Transform.X, Device(part)!.Sensor!.DetectionCenterY ?? part.Transform.Y))).ToList(); // R5K2: 센서 칸은 감지 영역 가운데 기준
            var allCameras = _parts.Where(part => part.Kind == LayoutComponentKind.Camera && Device(part)?.Camera is not null && !LineScanWithoutConveyor(part)).Select(part => (Part: part, Station: StationOfCamera(part))).ToList();
            // 배출 칸이 0이면 한 바퀴 뒤 배출한다. 배출 위치가 없으면 장치가 있는 마지막 칸(장치가 없으면 한 칸)에서 배출한다.
            int exitStation = exit is not null ? StationOf(exit) : allCameras.Select(item => item.Station).DefaultIfEmpty(0).Max();
            int ejectAt = exitStation == 0 ? count : exitStation;
            var cameras = allCameras.Where(item => item.Station <= ejectAt).OrderBy(item => item.Station).ToList();
            var downstreamCameras = allCameras.Where(item => item.Station > ejectAt).Select(item => item.Part.Id).ToHashSet(StringComparer.Ordinal);
            var lights = cameras.Select(item => LightChannelOf(item.Part)).ToList();
            _lightOrder = lights.OfType<string>().Distinct().ToList();

            var steps = new List<SequenceStepDefinition> { FirstStep() };
            var notes = new List<UnitSequenceGenerationNote>();
            var pointEdits = new List<UnitSequenceRobotPointEdit>();
            var moves = new List<UnitSequenceComponentMove>();
            AddRobotFeedSlotLoad(plan, steps, notes, pointEdits, moves);
            var ngExitPart = exits.FirstOrDefault(part => part.MaterialRoute == "NG");
            // R5ZR0: 로봇 흐름에 카메라 · OK 배출 위치 · NG 배출 위치가 있으면 판정 분기로 OK · NG를 나눈다(NG는 푸셔 전진 · 후진 뒤 배출). R223: 로봇 투입 흐름이 아닌 일반 테이블(plan 없음)도 같은 조건이면 분기하고 NG 칸까지 돌려 배출한다.
            bool branchFlow = (plan?.Source is not null || plan is null) && cameras.Count > 0 && ngExitPart is not null && PickOkExit(exits) is not null;
            if (plan?.Source is not null && plan.Pusher is not null && !branchFlow) notes.Add(new("R5ZB0.NoBranch", []));
            // R5ZB0: 로봇이 있는데 투입 칸 흐름이 아닌 테이블 유닛은 기존대로 카메라 칸에서 꺼내고, 올리는 흐름을 고를 곳을 알린다.
            if (plan is null && _parts.Any(part => part.Kind == LayoutComponentKind.Robot && Device(part)?.Robot is { PlaceTable: not null } robotDefinition && robotDefinition.PlaceTable != stage.Id || part.Kind == LayoutComponentKind.Robot && Device(part)?.Robot is { PlaceTable: null }))
                notes.Add(new("R5ZB0.Choose", []));
            int station = 0, turns = 0;
            void TurnTo(int target)
            {
                for (; station < target; station++) AddIndexTurn(steps, stage, table, ++turns);
            }

            // R5Z80: 로봇 놓는 자리가 투입 칸이 아닌 테이블 유닛은 마지막 판정 카메라 칸까지만 돌고, 그 뒤(칸 돌리기 · 배출 칸 이동 · 배출)를 로봇 스텝으로 바꾼다. 분기는 만들지 않는다(OK 하나).
            var judging = cameras.Where(item => Inspects(Device(item.Part)!)).ToList();
            var robotTail = plan is null && IndexTableCount() == 1 && judging.Count > 0 ? PlanRobotTail(branch: false, onTable: true) : null;
            int lastStation = robotTail is not null ? judging[^1].Station : ejectAt;
            foreach (int target in allCameras.Concat(allSensors).Select(item => item.Station).Where(item => item <= lastStation).Distinct().Order())
            {
                TurnTo(target);
                // 회전 묶음(위치 도달 대기) 뒤에 기다린다: 센서 겹침이 축 정렬 사각형이라 도착 직전에 먼저 ON이 될 수 있다.
                foreach (var (sensor, _) in allSensors.Where(item => item.Station == target))
                {
                    _usedParts.Add(sensor.Id);
                    steps.Add(Step($"auto.{sensor.Id}.detect", "detect", sensor.Name, SequenceStepAction.WaitSignal, Device(sensor)!.Sensor!.OutputChannelId, "true", FeedTimeoutMs));
                }

                for (int index = 0; index < cameras.Count; index++)
                    if (cameras[index].Station == target) AddCapture(steps, cameras[index].Part, lights, index);
            }

            if (robotTail is not null)
            {
                // shortcut: 테이블을 칸 0으로 돌리지 않는다(명세 R5Z80 대신 정한 것) — 사이클을 반복하면 칸이 이어서 돈다, 복귀가 필요해지면 TurnTo(count)를 더한다
                var (lookX, lookY) = FieldCenter(judging[^1].Part);
                var tailDone = Step("auto.complete", "complete", _unit.Name, SequenceStepAction.Complete, "");
                var tail = AddRobotTail(steps, robotTail, (lookX, lookY, judging[^1].Part.Id), exit, null, notes, pointEdits);
                LinkRobotTail(steps, tailDone, tail);
                FailThroughToNext(steps);
                steps.Add(tailDone);
                return new UnitSequenceGenerationResult(steps, Unused(exits, [], downstreamCameras), [], [], [], notes, pointEdits);
            }

            TurnTo(ejectAt);
            SequenceStepDefinition? branch = null;
            List<SequenceStepDefinition> okPath = [], ngPath = [];
            List<UnitSequenceComponentProposal> proposals = [];
            if (branchFlow)
            {
                var okExit = PickOkExit(exits)!;
                _usedExits.Add(okExit.Id);
                _usedExits.Add(ngExitPart!.Id);
                branch = Step("auto.branch", "branch", _unit.Name, SequenceStepAction.BranchInspection, _unit.Id);
                AddLamps(okPath, "auto.ok.", on: false);
                okPath.Add(Eject("auto.ok.eject", "eject-ok", "OK", okExit));
                // R223: 갈래마다 자기 복귀 회전을 가진다. 회전 번호는 분기 직전 turns(t0) 뒤로 OK 복귀 → NG 이동 → NG 복귀 순으로 이어 붙인다(스텝 ID 중복 방지).
                int ngTurn = turns;
                if (plan is null)
                    for (int back = count - ejectAt; back > 0; back--) AddIndexTurn(okPath, stage, table, ++ngTurn);
                AddLamps(ngPath, "auto.ng.", on: true);
                int ngTarget = ejectAt;
                if (plan is null)
                {
                    // NG 칸 = ejectAt에서 앞으로 도는 칸 수(delta)만큼 더 간 칸. 칸 0 복귀는 다음 count의 배수까지 돌린다.
                    ngTarget += ((StationOf(ngExitPart!) - ejectAt) % count + count) % count;
                    for (int move = ngTarget - ejectAt; move > 0; move--) AddIndexTurn(ngPath, stage, table, ++ngTurn);
                }

                if (plan?.Pusher is { } ngPusher)
                {
                    AddCylinder(ngPath, ngPusher, "auto.ng.");
                    AlignPusherToNgExit(ngPusher, ngExitPart!, moves, notes);
                }
                // R6E1: 카메라가 둘 이상이면 "(CAM-02 갈래)"만 붙인다(테이블은 NG 박스 이름 없이 같은 배출 위치를 쓴다).
                ngPath.Add(WithNgBranch(Eject("auto.ng.eject", "eject-ng", "NG", ngExitPart), (judging.Count > 0 ? judging[^1] : cameras[^1]).Part, null, cameras.Count));
                if (plan is null)
                    for (int back = (ngTarget + count - 1) / count * count - ngTarget; back > 0; back--) AddIndexTurn(ngPath, stage, table, ++ngTurn);
                steps.Add(branch);
                steps.AddRange(okPath);
                steps.AddRange(ngPath);
            }
            else
            {
                if (exit is not null) _usedExits.Add(exit.Id);
                steps.Add(Eject("auto.eject", "eject", "auto", exit));
                // R223: NG 배출 위치가 없으면 빈 칸(투입 · 카메라 · 센서 · 배출 위치가 없는 칸 중 OK 배출 칸 다음 첫 칸)에 NG 배출 위치를 제안한다. 제안을 넣고 다시 생성하면 분기가 생긴다.
                if (plan is null && _unit.TableNgSlot != -1 && cameras.Count > 0 && ngExitPart is null && PickOkExit(exits) is { } okRef)
                {
                    var occupied = new HashSet<int> { 0 };
                    occupied.UnionWith(allCameras.Select(item => item.Station));
                    occupied.UnionWith(allSensors.Select(item => item.Station));
                    occupied.UnionWith(exits.Select(StationOf));
                    int free = Enumerable.Range(1, count - 1).Select(k => (ejectAt + k) % count).FirstOrDefault(s => !occupied.Contains(s), -1);
                    if (free < 0) notes.Add(new("Layout.Library.C3TableNoBranch", []));
                    else
                    {
                        double radius = Math.Sqrt(Math.Pow(okRef.Transform.X - stage.Transform.X, 2) + Math.Pow(okRef.Transform.Y - stage.Transform.Y, 2));
                        double radians = (feedAngle + free * 360d / count) * Math.PI / 180d;
                        proposals.Add(new($"ng-exit:{stage.Id}", new LayoutComponentDefinition
                        {
                            Kind = LayoutComponentKind.ExitPosition,
                            UnitId = _unit.Id,
                            MaterialConveyorId = stage.Id, // 테이블 배출 위치는 컨베이어 칸에 테이블 ID를 둔다(컴파일 검사가 비면 막는다)
                            MaterialRoute = "NG",
                            Transform = new Transform2D { X = stage.Transform.X + radius * Math.Cos(radians), Y = stage.Transform.Y + radius * Math.Sin(radians) },
                            Size = new Size2D { Width = 80, Height = 40 }
                        }));
                    }
                }
            }

            // shortcut: 테이블 제품 슬롯이 1개라 사이클마다 한 바퀴를 채워 칸 0으로 돌아온다, 칸마다 제품을 두는 런타임이 생기면 뺀다
            int tailStart = steps.Count;
            bool ownTails = branch is not null && plan is null; // R223: 이 경우 복귀 회전은 각 갈래가 이미 가졌다
            if (!ownTails) TurnTo(count);

            var complete = Step("auto.complete", "complete", _unit.Name, SequenceStepAction.Complete, "");
            Link(steps, complete);
            if (branch is not null)
            {
                var tail = ownTails || tailStart >= steps.Count ? complete.Id : steps[tailStart].Id;
                branch.NextStepId = okPath[0].Id;
                branch.FailureStepId = ngPath[0].Id;
                okPath[^1].NextStepId = tail;
                ngPath[^1].NextStepId = tail;
            }

            FailThroughToNext(steps);
            steps.Add(complete);
            return new UnitSequenceGenerationResult(steps, Unused(exits, [],downstreamCameras), proposals, [], [], notes, pointEdits, moves);
        }

        // R5ZJ1 · R5ZR0: 로봇 놓는 자리 = 테이블 투입 칸이면 투입 뒤 · 첫 회전 앞에 로봇 집기 → 투입 칸 놓기를 끼운다(판정 분기 · 카메라 수와 무관).
        // 저장값이 없으면(null) 테이블 1 · 축 0 · 푸셔가 있을 때 투입 칸으로 정한다. ""(직접 좌표)는 다시 바꾸지 않는다.
        // Source = 집을 자리인 테이블 밖 투입 위치(R5ZB0, 원판 가장자리 + 40 mm 밖). null이면 집을 자리가 없어 로봇 스텝을 만들지 않는다.
        // R5ZG4: 투입 위치가 테이블 안(원판 가장자리 + 40 mm 이내)이면 같은 방향으로 원판 가장자리 + 120 mm 밖 트레이 자리를 집을 자리로 쓰고(TrayMoved), 부품을 옮길 값은 ComponentMoves로 돌려준다.
        // shortcut: 푸셔는 첫 1개, 고정 제품(fixture)은 모델에 없어 집을 자리로 보지 않는다, 트레이 자리로 부품을 실제로 옮기는 일은 호출자 몫이다(생성기는 프로젝트를 바꾸지 않는다).
        private sealed record FeedSlotPlan(LayoutComponentDefinition Robot, RobotDefinition Definition, bool Defaulted, LayoutComponentDefinition? Pusher, (double X, double Y, string Id)? Source, bool TrayMoved, double P2X, double P2Y);

        private const double TrayGap = 120;        // R5ZG4: 원판 가장자리에서 트레이 자리까지(시안 값)
        private const double PusherMaxBehind = 130; // R5ZR2: 푸셔가 NG 배출 위치보다 뒤로 물러나는 최대 거리

        private int IndexTableCount() =>
            _parts.Count(part => part.Kind == LayoutComponentKind.RotaryStage && _project.Devices.Any(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id));

        private FeedSlotPlan? PlanFeedSlot(LayoutComponentDefinition stage, IndexTableDefinition table, double feedAngle, LayoutComponentDefinition? okExit)
        {
            var robot = _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot && Device(part)?.Robot is not null);
            if (IndexTableCount() != 1 || robot is null || _parts.Any(part => part.Kind == LayoutComponentKind.LinearStage)) return null;
            var definition = Device(robot)!.Robot!;
            bool defaulted = definition.PlaceTable is null;
            var pusher = _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.PneumaticCylinder && part.Preset == "pusher" && Device(part)?.Cylinder is not null);
            if (defaulted ? pusher is null : definition.PlaceTable != stage.Id) return null;
            if (definition.Points.Count < 2 || !RobotChannelsValid(definition)) return null;
            double Distance(LayoutComponentDefinition part) => Math.Sqrt(Math.Pow(part.Transform.X - stage.Transform.X, 2) + Math.Pow(part.Transform.Y - stage.Transform.Y, 2));
            double radius = table.Radius;
            double angle = feedAngle * Math.PI / 180d;
            bool inside = _feed is not null && Distance(_feed) <= radius + IndexTableDefinition.DiscMarginMm;
            (double X, double Y, string Id)? source = _feed is null ? null
                : inside ? (Math.Round(stage.Transform.X + (radius + TrayGap) * Math.Cos(angle), 1), Math.Round(stage.Transform.Y + (radius + TrayGap) * Math.Sin(angle), 1), _feed.Id)
                : (_feed.Transform.X, _feed.Transform.Y, _feed.Id);
            // 투입 칸 반지름: OK 배출 위치가 원판 안이면 그 거리, 아니면 max(반지름 × 0.5, 반지름 − 60)(시안 genTR).
            double slotRadius = okExit is not null && Distance(okExit) <= radius + IndexTableDefinition.DiscMarginMm && Distance(okExit) > 0 ? Distance(okExit) : Math.Max(radius * .5, radius - 60);
            return new FeedSlotPlan(robot, definition, defaulted, pusher, source, inside, Math.Round(stage.Transform.X + slotRadius * Math.Cos(angle), 1), Math.Round(stage.Transform.Y + slotRadius * Math.Sin(angle), 1));
        }

        private void AddRobotFeedSlotLoad(FeedSlotPlan? plan, List<SequenceStepDefinition> steps, List<UnitSequenceGenerationNote> notes, List<UnitSequenceRobotPointEdit> pointEdits, List<UnitSequenceComponentMove> moves)
        {
            if (plan is null) return;
            var (robot, definition) = (plan.Robot, plan.Definition);
            if (plan.Defaulted) notes.Add(new("R5ZR0.DefaultPlaceTable", [robot.Id, _table!.Id]));
            if (plan.Source is not { } source)
            {
                notes.Add(new("R5ZB0.NoSource", []));
                return;
            }

            var deviceId = Device(robot)!.Id;
            if (plan.TrayMoved)
            {
                moves.Add(new(source.Id, source.X, source.Y));
                notes.Add(new("R5ZG4.TrayMoved", [source.Id, Format(source.X), Format(source.Y)]));
            }

            MatchRobotPoint(deviceId, definition.Points[0], Math.Round(source.X, 1), Math.Round(source.Y, 1), "R5ZB0.P1Matched", source.Id, notes, pointEdits);
            MatchRobotPoint(deviceId, definition.Points[1], plan.P2X, plan.P2Y, "R5ZB0.P2Matched", _table!.Id, notes, pointEdits);
            AddRobotPickPlace(steps, robot, definition, null);
            _usedParts.Add(robot.Id);
        }

        // R5ZR2: 엔진은 푸셔 앞쪽(+Y) 제품만 밀고 X가 같아야 닿으므로 푸셔 X를 NG 배출 위치 X로, Y를 그보다 뒤(최대 130 mm)로 맞춘다. 이미 뒤 130 mm 이내면 Y는 그대로 둔다.
        private static void AlignPusherToNgExit(LayoutComponentDefinition pusher, LayoutComponentDefinition ngExit, List<UnitSequenceComponentMove> moves, List<UnitSequenceGenerationNote> notes)
        {
            double behind = ngExit.Transform.Y - pusher.Transform.Y;
            double x = Math.Round(ngExit.Transform.X, 1), y = behind > 0 && behind <= PusherMaxBehind ? Math.Round(pusher.Transform.Y, 1) : Math.Round(ngExit.Transform.Y - PusherMaxBehind, 1);
            if (Math.Abs(pusher.Transform.X - x) <= .5 && Math.Abs(pusher.Transform.Y - y) <= .5) return;
            moves.Add(new(pusher.Id, x, y));
            notes.Add(new("R5ZR2.PusherMoved", [pusher.Id, Format(x), Format(y), ngExit.Id]));
        }

        // 이동 → (도달) → 집기 → 감지 → 이동 → (도달) → 놓기. 이재 · 투입 칸 흐름이 같이 쓴다.
        private void AddRobotPickPlace(List<SequenceStepDefinition> steps, LayoutComponentDefinition robot, RobotDefinition definition, LayoutComponentDefinition? b)
        {
            AddRobotPick(steps, robot, definition);
            AddRobotPlace(steps, robot, definition, definition.Points[1], "p2", "release", b);
        }

        // P1 이동 → 도달 → 이동 해제 → 집기 ON → 집기 감지 대기.
        private void AddRobotPick(List<SequenceStepDefinition> steps, LayoutComponentDefinition robot, RobotDefinition definition, string idPrefix = "auto.")
        {
            var p1 = definition.Points[0];
            string prefix = $"{idPrefix}{robot.Id}.", first = $"{robot.Name} {p1.Name}";
            steps.Add(Step($"{prefix}p1.on", "robot-move", first, SequenceStepAction.SetSignal, p1.MoveCommandChannelId, "true"));
            steps.Add(Step($"{prefix}p1.wait", "robot-arrive", first, SequenceStepAction.WaitSignal, definition.InPositionChannelId, "true", FeedTimeoutMs));
            steps.Add(Step($"{prefix}p1.off", "robot-move-off", first, SequenceStepAction.SetSignal, p1.MoveCommandChannelId, "false"));
            steps.Add(Step($"{prefix}grip", definition.IsVacuum ? "robot-vacuum-on" : "robot-grip", robot.Name, SequenceStepAction.SetSignal, definition.GripCommandChannelId, "true"));
            steps.Add(Step($"{prefix}gripped", definition.IsVacuum ? "robot-vacuum-confirm" : "robot-gripped", robot.Name, SequenceStepAction.WaitSignal, definition.GrippedChannelId, "true", MotionTimeoutMs));
        }

        // 점으로 이동 → 도달 → 이동 해제 → 놓기. key = 스텝 ID의 점 구분("p2" · "p3"), releaseId = 놓기 스텝 ID 끝(OK · NG 갈래가 같은 ID를 쓰지 않게 다르게 준다).
        private void AddRobotPlace(List<SequenceStepDefinition> steps, LayoutComponentDefinition robot, RobotDefinition definition, RobotPointDefinition point, string key, string releaseId, LayoutComponentDefinition? b)
        {
            AddRobotMove(steps, robot, definition, point, key, b);
            steps.Add(Step($"auto.{robot.Id}.{releaseId}", definition.IsVacuum ? "robot-vacuum-off" : "robot-release", robot.Name, SequenceStepAction.SetSignal, definition.GripCommandChannelId, "false"));
        }

        private void AddRobotMove(List<SequenceStepDefinition> steps, LayoutComponentDefinition robot, RobotDefinition definition, RobotPointDefinition point, string key, LayoutComponentDefinition? b)
        {
            string prefix = $"auto.{robot.Id}.", target = $"{robot.Name} {point.Name}";
            steps.Add(WithRobotB(Step($"{prefix}{key}.on", "robot-move", target, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "true"), "R6A5.OnConveyor2", b));
            steps.Add(Step($"{prefix}{key}.wait", "robot-arrive", target, SequenceStepAction.WaitSignal, definition.InPositionChannelId, "true", FeedTimeoutMs));
            steps.Add(Step($"{prefix}{key}.off", "robot-move-off", target, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "false"));
        }

        private sealed record RobotTailPlan(LayoutComponentDefinition Robot, RobotDefinition Definition, bool Branch);

        // 만든 꼬리의 분기 연결용: 분기가 없으면 모두 null.
        private sealed record RobotTail(SequenceStepDefinition? Branch, SequenceStepDefinition? OkFirst, SequenceStepDefinition? NgFirst);

        // R5Y1: 컨베이어 정확히 1개(회전 0) · 회전 테이블 · 축 없음 · 보내는 유닛 아님, 검사하는 카메라 정확히 1대(고정 장착 · 라인스캔 아님)의 시야 중심이 그 컨베이어 위이고
        // 첫 로봇이 티칭 점 2개 이상 · 채널 유효이면 그 카메라를 돌려준다(아니면 null). P3 · 배출 위치 유무는 보지 않는다(호출 쪽이 채운다).
        protected override LayoutComponentDefinition? RobotInspectCamera()
        {
            if (_conveyor is null || _sendTo is not null || _conveyor.Transform.RotationDegrees != 0) return null;
            if (_parts.Count(part => part.Kind == LayoutComponentKind.Conveyor) != 1 || _parts.Any(part => part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage)) return null;
            var found = _parts.Where(part => part.Kind == LayoutComponentKind.Camera && Device(part)?.Camera is not null && !LineScanWithoutConveyor(part)).ToList();
            if (found.Count != 1) return null;
            var (camera, device) = (found[0], Device(found[0])!);
            if (!Inspects(device) || device.Camera!.ScanLength > 0 || MountedStage(camera) is not null) return null;
            var (x, y) = FieldCenter(camera);
            return Contains(_conveyor, x, y) && PlanRobotTail(branch: false, onTable: false) is not null ? camera : null;
        }

        // R5Z80: 컨베이어 없는 회전 테이블 · 축 유닛에서 첫 로봇(티칭 점 2개 이상 · 채널 유효)으로 마지막 판정 뒤를 바꿀 수 있는지 본다. 만들 수 없으면 null(기존 결과를 둔다).
        // 판정 분기가 있었으면 NG 놓기 점 P3가 있어야 한다. P3 · 놓기 자리를 새로 만드는 일은 생성기가 프로젝트를 바꾸지 않으므로 하지 않는다(호출 쪽 몫).
        // 테이블 유닛은 놓는 자리가 비었거나 ""(직접 좌표)일 때만 쓴다(테이블 투입 칸은 R5ZR0 흐름이 맡는다).
        private RobotTailPlan? PlanRobotTail(bool branch, bool onTable)
        {
            var robot = _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot && Device(part)?.Robot is not null);
            if (robot is null) return null;
            var definition = Device(robot)!.Robot!;
            if (definition.Points.Count < 2 || !RobotChannelsValid(definition) || onTable && definition.PlaceTable is { Length: > 0 }) return null;
            if (branch && (definition.Points.Count < 3 || !ChannelIs(definition.Points[2].MoveCommandChannelId, ChannelKind.DigitalOutput))) return null;
            return new RobotTailPlan(robot, definition, branch);
        }

        // R5Z80 꼬리: P1 자리 맞춤 → P1 이동 · 집기 ON · 감지 대기 → [분기: OK P2 놓기 · OK 배출 / NG P3 놓기 · NG 배출] (분기가 없으면 P2 놓기 · 배출 하나).
        // 배출은 배출 위치로 테이블 · 컨베이어를 옮기지 않는다. 배출 위치는 ID 규칙(route 겹침)일 때만 대상으로 쓰여 쓰인 것으로 센다.
        private RobotTail AddRobotTail(List<SequenceStepDefinition> steps, RobotTailPlan tail, (double X, double Y, string Id) pick, LayoutComponentDefinition? okExit, LayoutComponentDefinition? ngExit,
            List<UnitSequenceGenerationNote> notes, List<UnitSequenceRobotPointEdit> pointEdits, string p1Key = "R5ZB0.P1Matched")
        {
            var (robot, definition) = (tail.Robot, tail.Definition);
            MatchRobotPoint(Device(robot)!.Id, definition.Points[0], Math.Round(pick.X, 1), Math.Round(pick.Y, 1), p1Key, pick.Id, notes, pointEdits);
            _usedParts.Add(robot.Id);
            AddRobotPick(steps, robot, definition);
            if (!tail.Branch)
            {
                AddRobotPlace(steps, robot, definition, definition.Points[1], "p2", "release", null);
                steps.Add(Eject("auto.eject", "eject", "auto", okExit));
                return new RobotTail(null, null, null);
            }

            return AddRobotVerdictTail(steps, robot, definition, okExit, ngExit);
        }

        private RobotTail AddRobotVerdictTail(List<SequenceStepDefinition> steps, LayoutComponentDefinition robot, RobotDefinition definition,
            LayoutComponentDefinition? okExit, LayoutComponentDefinition? ngExit)
        {
            var branch = Step("auto.branch", "branch", _unit.Name, SequenceStepAction.BranchInspection, _unit.Id);
            steps.Add(branch);
            int okStart = steps.Count;
            AddLamps(steps, "auto.ok.", on: false);
            AddRobotPlace(steps, robot, definition, definition.Points[1], "p2", "release", null);
            steps.Add(Eject("auto.ok.eject", "eject-ok", _upstreamId is null ? "OK" : "auto", okExit));
            int ngStart = steps.Count;
            AddLamps(steps, "auto.ng.", on: true);
            AddRobotPlace(steps, robot, definition, definition.Points[2], "p3", "p3.release", null);
            steps.Add(Eject("auto.ng.eject", "eject-ng", "NG", ngExit));
            return new RobotTail(branch, steps[okStart], steps[ngStart]);
        }

        // 꼬리까지 한 줄로 잇고, 분기가 있으면 OK · NG 갈래를 가른다(OK 갈래 끝은 완료로, NG 갈래가 맨 뒤).
        private static void LinkRobotTail(List<SequenceStepDefinition> steps, SequenceStepDefinition complete, RobotTail tail)
        {
            Link(steps, complete);
            if (tail.Branch is null) return;
            tail.Branch.NextStepId = tail.OkFirst!.Id;
            tail.Branch.FailureStepId = tail.NgFirst!.Id;
            steps[steps.IndexOf(tail.NgFirst) - 1].NextStepId = complete.Id;
        }

        private static void MatchRobotPoint(string deviceId, RobotPointDefinition point, double x, double y, string key, string target, List<UnitSequenceGenerationNote> notes, List<UnitSequenceRobotPointEdit> pointEdits)
        {
            if (Math.Abs(point.X - x) <= .5 && Math.Abs(point.Y - y) <= .5) return;
            pointEdits.Add(new(deviceId, point.Id, x, y));
            notes.Add(new(key, [point.Id, point.Name, target]));
        }

        // 회전 명령 ON → 위치 도달 ON 대기 → 회전 명령 OFF. 런타임은 명령의 OFF→ON 에지마다 한 칸 돌므로 OFF가 있어야 다음 회전이 된다.
        private void AddIndexTurn(List<SequenceStepDefinition> steps, LayoutComponentDefinition stage, IndexTableDefinition table, int turn)
        {
            string prefix = $"auto.{stage.Id}.index-{turn}";
            steps.Add(Step($"{prefix}.on", "table-index", stage.Name, SequenceStepAction.SetSignal, table.IndexCommandChannelId, "true"));
            steps.Add(Step($"{prefix}.wait", "table-in-position", stage.Name, SequenceStepAction.WaitSignal, table.InPositionChannelId, "true", FeedTimeoutMs));
            steps.Add(Step($"{prefix}.off", "table-index-off", stage.Name, SequenceStepAction.SetSignal, table.IndexCommandChannelId, "false"));
        }

        protected override bool TryBuildRobotTransfer(List<SequenceStepDefinition> steps)
        {
            var a = _conveyor!;
            double carrierY = _feed?.Transform.Y ?? a.Transform.Y;
            _robotReasons.Clear();
            foreach (var robot in _parts.Where(part => part.Kind == LayoutComponentKind.Robot))
            {
                if (RobotTransferShortfall(robot, a, carrierY, out var b) is { } shortfall)
                {
                    _robotReasons[robot.Id] = shortfall;
                    continue;
                }

                var definition = Device(robot)!.Robot!;
                var p2 = definition.Points[1];
                var aSensors = UsableSensors(_lastStopX, (a, carrierY));

                // 이재를 만들었으면 앞서 맞지 않은 다른 로봇도 이유 없이 쓰이지 않은 것으로 둔다(NotGenerated).
                _robotReasons.Clear();
                // R5ZR7①: A 위 고정 라인스캔 카메라는 이송 중 촬영 · 판정이 끝난 뒤에 A를 세운다(시안: 라인스캔은 이송 중에만 촬영). 판정이 NG여도 이어서 집는다(분기는 로봇 꼬리 몫).
                // shortcut: 조명 채널 스텝은 만들지 않는다 — B 카메라 조명 스텝 ID와 겹치므로, 조명 켜기 · 끄기가 필요해지면 접두를 구분해 넣는다.
                var scanCameras = _parts.Where(part => part.Kind == LayoutComponentKind.Camera && Device(part)?.Camera is { ScanLength: > 0 } && MountedStage(part) is null && OwnerConveyor(part) == a && !LineScanWithoutConveyor(part))
                    .OrderBy(LocalX).ToList();
                RunConveyor(steps, "auto.", aSensors[0].Part, aSensors[^1].Part, aSensors, timerX: null, tolerance: 0, stop: scanCameras.Count == 0);
                if (scanCameras.Count > 0)
                {
                    var noLights = scanCameras.Select(_ => (string?)null).ToList();
                    for (int i = 0; i < scanCameras.Count; i++) AddCapture(steps, scanCameras[i], noLights, i);
                    AddConveyorSignal(steps, $"auto.{aSensors[^1].Part.Id}.conveyor-stop", on: false);
                    _conveyorOn = false;
                }

                _usedParts.Add(robot.Id);
                TryAddRobotPickInspection(steps, a, robot, definition);
                AddRobotPickPlace(steps, robot, definition, b);

                UseConveyor(b);
                _robotB = b;
                (_stage, _carrierY, _conveyorOn, _lastStopX) = (b, p2.Y, false, LocalXOn(p2.X, p2.Y, b!));
                return true;
            }

            return false;
        }

        private void TryAddRobotPickInspection(List<SequenceStepDefinition> steps, LayoutComponentDefinition a,
            LayoutComponentDefinition robot, RobotDefinition definition)
        {
            if (_unit.SequenceGeneration?.InspectBeforeRobotPick != true || _sendTo is not null
                || _parts.Count(part => part.Kind == LayoutComponentKind.Conveyor) != 2
                || _parts.Count(part => part.Kind == LayoutComponentKind.Robot) != 1
                || _parts.Any(part => part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage)
                || _parts.Where(part => part.Kind == LayoutComponentKind.Camera).ToArray() is not [var camera]
                || Device(camera) is not { Camera: { } cameraSettings } cameraDevice || !Inspects(cameraDevice)
                || cameraSettings.ScanLength > 0 || MountedStage(camera) is not null
                || definition.Points.FirstOrDefault(point => point.Id == "p3") is not { } drop
                || !ChannelIs(drop.MoveCommandChannelId, ChannelKind.DigitalOutput)) return;

            var (centerX, centerY) = FieldCenter(camera);
            var pick = definition.Points[0];
            if (!Contains(a, centerX, centerY) || !FieldContains(camera, (pick.X, pick.Y))) return;
            if (_parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG"
                && part.MaterialConveyorId == a.Id && Math.Abs(part.Transform.X - drop.X) <= part.Size.Width / 2
                && Math.Abs(part.Transform.Y - drop.Y) <= part.Size.Height / 2).ToArray() is not [var ngExit]) return;

            AddCapture(steps, camera, [LightChannelOf(camera)], 0);
            var branch = Step("auto.robot-pick.branch", "branch", _unit.Name, SequenceStepAction.BranchInspection, _unit.Id);
            steps.Add(branch);
            var ng = new List<SequenceStepDefinition>();
            AddRobotPick(ng, robot, definition, "auto.ng.");
            AddRobotPlace(ng, robot, definition, drop, "p3", "p3.release", null);
            ng.Add(Step("auto.robot-pick.ng.eject", "eject-ng", ngExit.Name, SequenceStepAction.EjectUnitWorkpiece, ngExit.Id, "NG"));
            _usedExits.Add(ngExit.Id);
            _robotPickInspection = (branch, ng);
        }

        // 로봇 이재 조건 판정(이재 생성과 쓰이지 않은 이유가 같은 식을 쓴다). null = 조건 충족. 채널 · 점 수 미달은 NotGenerated.
        private UnitSequenceUnusedReason? RobotTransferShortfall(LayoutComponentDefinition robot, LayoutComponentDefinition a, double carrierY, out LayoutComponentDefinition? b)
        {
            b = null;
            if (Device(robot)?.Robot is not { Points.Count: >= 2 } definition || !RobotChannelsValid(definition)) return UnitSequenceUnusedReason.NotGenerated;
            var conveyors = _parts.Where(part => part.Kind == LayoutComponentKind.Conveyor && Device(part)?.Conveyor is not null && part.Transform.RotationDegrees == 0).ToList();
            if (conveyors.Count < 2) return UnitSequenceUnusedReason.RobotNeedsTwoConveyors;
            var (p1, p2) = (definition.Points[0], definition.Points[1]);
            b = conveyors.FirstOrDefault(part => part != a && Contains(part, p2.X, p2.Y));
            if (b is null || !Contains(a, p1.X, p1.Y)) return UnitSequenceUnusedReason.RobotPointOffConveyor;
            return UsableSensors(_lastStopX, (a, carrierY)).Count == 0 || UsableSensors(LocalXOn(p2.X, p2.Y, b), (b, p2.Y)).Count == 0
                ? UnitSequenceUnusedReason.RobotNeedsConveyorSensors : null;
        }

        // 이동 · 그리퍼는 프로젝트의 디지털 출력, 위치 도달 · 그리퍼 감지는 디지털 입력일 때만 쓴다(검증은 바인딩 검증기 몫).
        private bool RobotChannelsValid(RobotDefinition robot) =>
            robot.Points.Take(2).Select(point => point.MoveCommandChannelId).Append(robot.GripCommandChannelId).All(id => ChannelIs(id, ChannelKind.DigitalOutput))
            && ChannelIs(robot.InPositionChannelId, ChannelKind.DigitalInput) && ChannelIs(robot.GrippedChannelId, ChannelKind.DigitalInput);

        protected override UnitSequenceGenerationResult? FinishEquipmentInspection(
            LayoutComponentDefinition? inspectCamera, List<LayoutComponentDefinition> ngExits, LayoutComponentDefinition? okExit,
            LayoutComponentDefinition? autoExit, LayoutComponentDefinition? ngExit, List<LayoutComponentDefinition> exits,
            List<(LayoutComponentDefinition Part, LayoutComponentDefinition? Stage, double StopX)> cameras,
            HashSet<string> downstreamCameras, List<SequenceStepDefinition> main, int captureEnd, SequenceStepDefinition complete,
            List<UnitSequenceComponentProposal> proposals, int segmentCount, bool hasBranch)
        {
            // R5Y1: 카메라 판정(inspect)까지는 기존 결과를 두고 그 뒤를 로봇 꼬리(P1 집기 → 판정 분기 → OK P2 / NG P3 놓기 · 배출)로 바꾼다. P3 · 배출 위치가 없으면(호출 쪽이 만들 때까지) 기존 결과를 둔다.
            // 벨트를 다시 돌리지 않고 로봇이 집어 간다. P1은 제품이 멈춘 자리(센서가 있으면 그 센서에서 멈춘 제품 중심, 없으면 시야 중심 X · 컨베이어 Y)로 맞춘다.
            if (inspectCamera is not null && PlanRobotTail(branch: true, onTable: false) is { } inspectTail && okExit is not null)
            {
                var p3 = inspectTail.Definition.Points[2];
                var nearNg = ngExits.Where(part => Math.Abs(part.Transform.X - p3.X) <= part.Size.Width / 2 && Math.Abs(part.Transform.Y - p3.Y) <= 100)
                    .OrderBy(part => Math.Abs(part.Transform.X - p3.X) + Math.Abs(part.Transform.Y - p3.Y)).FirstOrDefault();
                var tailNg = nearNg ?? ngExits.FirstOrDefault();
                if (tailNg is not null)
                {
                    var inspectNotes = new List<UnitSequenceGenerationNote>();
                    var inspectEdits = new List<UnitSequenceRobotPointEdit>();
                    var inspectSteps = main.Take(captureEnd).ToList();
                    // 알림 인자는 부품 ID다(다른 티칭 점 알림과 같음). Studio가 화면 글에서 "이름 · 태그"로 바꾼다(사용자 지시 2026-12-03).
                    var tail = AddRobotTail(inspectSteps, inspectTail, (_conveyor!.Transform.X + _lastStopX, _conveyor.Transform.Y, inspectCamera.Id), okExit, tailNg, inspectNotes, inspectEdits, "R5Y1.P1Matched");
                    // 근처에 없고 사용자가 넣은 NG 배출 위치가 있으면 P3를 그 자리로 맞춘다.
                    if (nearNg is null) MatchRobotPoint(Device(inspectTail.Robot)!.Id, p3, Math.Round(tailNg.Transform.X, 1), Math.Round(tailNg.Transform.Y, 1), "R5Y1.P3Matched", tailNg.Id, inspectNotes, inspectEdits);
                    LinkRobotTail(inspectSteps, complete, tail);
                    FailThroughToNext(inspectSteps);
                    inspectSteps.Add(complete);
                    return new UnitSequenceGenerationResult(inspectSteps, Unused(exits, cameras.Select(item => item.Stage), downstreamCameras), [], [], _warnings, WithHold(inspectNotes), inspectEdits);
                }
            }

            // R5Z80: 컨베이어 · 회전 테이블이 없고 축이 있는 유닛에 로봇과 카메라 판정이 있으면 마지막 판정 뒤를 로봇 스텝으로 바꾼다.
            // 앞쪽 카메라에 판정 분기가 남는 경우(카메라 여럿 + 분기, 구간 NG 갈래)는 만들지 않고 기존 결과를 둔다(로봇은 쓰이지 않은 장치로 남는다).
            var axisRobotTail = _conveyor is null && _table is null && segmentCount == 0
                && _parts.Any(part => part.Kind == LayoutComponentKind.LinearStage) && cameras.Any(item => Inspects(Device(item.Part)!))
                ? PlanRobotTail(hasBranch, onTable: false) : null;
            if (axisRobotTail is { } blockedTail && cameras.Count > 1 && hasBranch)
                _robotReasons[blockedTail.Robot.Id] = UnitSequenceUnusedReason.EarlierInspectionBranch;
            else if (axisRobotTail is { } robotTail)
            {
                var judge = cameras.Last(item => Inspects(Device(item.Part)!)).Part;
                // P1 자리: 고정 제품 자리(모델에 없음, 건너뜀) → 투입 위치 → 카메라 시야 가운데.
                var (lookX, lookY) = FieldCenter(judge);
                var pick = _feed is not null ? (_feed.Transform.X, _feed.Transform.Y, _feed.Id) : (lookX, lookY, judge.Id);
                var tailNotes = new List<UnitSequenceGenerationNote>();
                var tailEdits = new List<UnitSequenceRobotPointEdit>();
                var tailSteps = main.Take(captureEnd).ToList();
                var tail = AddRobotTail(tailSteps, robotTail, pick, hasBranch ? okExit : autoExit ?? okExit ?? exits.FirstOrDefault(), ngExit, tailNotes, tailEdits);
                LinkRobotTail(tailSteps, complete, tail);
                FailThroughToNext(tailSteps);
                tailSteps.Add(complete);
                return new UnitSequenceGenerationResult(tailSteps, Unused(exits, cameras.Select(item => item.Stage), downstreamCameras), proposals, [], _warnings, WithHold(tailNotes), tailEdits);
            }

            return null;
        }
    }
}
