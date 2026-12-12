using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>한 번의 재실행을 위해 만든 세트만 관리한다. 실행 요청에 넘기기 전에 중단되면 이번에 만든 폴더를 정리한다.</summary>
internal sealed partial class RunReplayImport : IDisposable
{
    private readonly string _root;
    private readonly MachineProjectDocument _project;
    private readonly string _label;
    private readonly List<RunReplayCameraSet> _created = [];
    private bool _published;

    internal RunReplayImport(string projectPath, MachineProjectDocument project, string label)
    {
        _root = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        _project = project;
        _label = label;
    }

    internal async Task<string?> ImportAsync(IReadOnlyList<RunReplayCamera> cameras)
    {
        DeleteStaleReplaySets(_root, _project);
        foreach (var camera in cameras)
        {
            if (await ImportCameraFramesAsync(camera) is { } error) return error;
        }

        return null;
    }

    internal RunReplayInput Publish(object? executionOptions)
    {
        var input = new RunReplayInput(_label, _created, executionOptions);
        _published = true;
        return input;
    }

    public void Dispose()
    {
        if (_published) return;
        foreach (var item in _created) DeleteReplaySetFolder(_root, item.Set.Folder);
        _created.Clear();
    }

    // 한 카메라의 프레임을 임시 폴더에 순번 이름(0001.pgm …)으로 쓰고 가져온다. 가져온 수가 다르면 실패로 보고 만든 폴더를 지운다.
    // 정답(Truth)은 원 촬영의 값을 그대로 옮긴다(NG 샘플 투입이 NG 항목을 고를 수 있게).
    private async Task<string?> ImportCameraFramesAsync(RunReplayCamera camera)
    {
        var setId = CreateReplaySetId();
        var name = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Replay.SetName"), _label, camera.CameraName);
        if (name.Length > 80) name = name[..80];
        var temporary = Path.Combine(Path.GetTempPath(), "ovl-replay-" + Guid.NewGuid().ToString("N"));
        ImageSetImportResult result;
        try
        {
            Directory.CreateDirectory(temporary);
            var files = new List<string>();
            for (var index = 0; index < camera.Frames.Count; index++)
            {
                var file = Path.Combine(temporary, (index + 1).ToString("D4", CultureInfo.InvariantCulture) + camera.Frames[index].Extension);
                await File.WriteAllBytesAsync(file, camera.Frames[index].Bytes);
                files.Add(file);
            }

            result = await ImageSetImporter.ImportFilesAsync(_root, files, setId, name);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Replay.ImportFailed"), camera.CameraName, exception.Message);
        }
        finally
        {
            try { Directory.Delete(temporary, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        if (result.Failure != ImageSetImportFailure.None || result.Set is not { } imported || imported.Items.Count != camera.Frames.Count)
        {
            if (result.Set is { } partial) DeleteReplaySetFolder(_root, partial.Folder);
            var detail = result.Failure != ImageSetImportFailure.None ? OpenVisionLanguageService.T("Camera.ImageSet.Failure." + result.Failure)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Replay.CountMismatch"), result.Set?.Items.Count ?? 0, camera.Frames.Count);
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Replay.ImportFailed"), camera.CameraName, detail);
        }

        // 이 폴더가 저장 이미지 재실행 전용(레시피에 넣지 않음)임을 표시한다. 다음 재실행이 이 표식이 있는 폴더만 정리한다.
        try { await File.WriteAllTextAsync(Path.Combine(_root, imported.Folder, ReplayMarkerFile), _label); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }

        var definition = new ImageSetDefinition
        {
            Id = imported.Id,
            Name = imported.Name,
            Folder = imported.Folder,
            Origin = ImageSetOrigin.Captured,
            Items = imported.Items.Select((item, index) => new ImageSetItemDefinition
            {
                File = item.File, Sha256 = item.Sha256, Length = item.Length,
                Width = item.Width, Height = item.Height, PixelFormat = item.PixelFormat,
                Truth = camera.Frames[index].Capture.Truth is "OK" or "NG" ? camera.Frames[index].Capture.Truth : item.Truth?.ToString()
            }).ToList()
        };
        _created.Add(new(camera.CameraId, definition));
        return null;
    }

    private string CreateReplaySetId()
    {
        for (var number = 1; ; number++)
        {
            var candidate = "RUN-REPLAY-" + number.ToString(CultureInfo.InvariantCulture);
            if (_project.ImageSets?.Any(set => string.Equals(set?.Id, candidate, StringComparison.Ordinal)) != true
                && !_created.Any(item => string.Equals(item.Set.Id, candidate, StringComparison.Ordinal))
                && !Directory.Exists(Path.Combine(_root, "assets", "image-sets", candidate)))
                return candidate;
        }
    }

    private const string ReplayMarkerFile = ".run-replay";

    // 앞선 저장 이미지 재실행이 남긴 폴더(RUN-REPLAY-n, 재실행 표식 있음) 중 이 레시피가 쓰지 않는 것을 지운다. 실행 기록은 끝날 때 이미지 바이트를 함께 보관하므로
    // 다음 재실행 때 지워도 기록은 남는다. 레시피의 이미지 세트로 등록된 폴더와 표식이 없는 폴더(같은 폴더의 다른 레시피가 쓸 수 있음)는 건드리지 않는다.
    private static void DeleteStaleReplaySets(string root, MachineProjectDocument project)
    {
        var imageSets = Path.Combine(root, "assets", "image-sets");
        if (!Directory.Exists(imageSets)) return;
        var used = (project.ImageSets ?? []).Where(set => set is not null)
            .SelectMany(set => new[] { set.Id, Path.GetFileName(set.Folder.TrimEnd('/', '\\')) }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(imageSets, "RUN-REPLAY-*"))
            {
                var name = Path.GetFileName(folder);
                if (ReplayFolderName().IsMatch(name) && !used.Contains(name) && File.Exists(Path.Combine(folder, ReplayMarkerFile)))
                    DeleteReplaySetFolder(root, "assets/image-sets/" + name);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex("^RUN-REPLAY-[0-9]+$")]
    private static partial Regex ReplayFolderName();

    // 이번 호출이 만든 assets/image-sets 아래 폴더만 지운다.
    private static void DeleteReplaySetFolder(string root, string folder)
    {
        try
        {
            var imageSets = Path.GetFullPath(Path.Combine(root, "assets", "image-sets")) + Path.DirectorySeparatorChar;
            var target = Path.GetFullPath(Path.Combine(root, folder));
            if (target.StartsWith(imageSets, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target)) Directory.Delete(target, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { }
    }
}
