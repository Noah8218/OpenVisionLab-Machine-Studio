namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 예제 팩 하나. RootFolder 안의 *.ovmachine을 예제 목록이 코어 예제와 함께 보인다. 레시피가 쓰는 자산은 같은 폴더 기준 상대 경로로 둔다.
/// 코드 없는 팩은 module.json의 examples만 적으면 로더가 이 형식으로 등록한다. 코드 모듈도 Register에서 직접 등록할 수 있다.
/// </summary>
public sealed record RecipeExamplePack(string ModuleId, string? DisplayNameKey, string RootFolder);

/// <summary>모듈이 싣는 문구 표(TSV: Key · Korean · English 머리 줄 포함). 코어 카탈로그와 키가 겹치면 코어 문구를 쓴다.</summary>
public sealed record ModuleCatalogText(string ModuleId, string Tsv);
