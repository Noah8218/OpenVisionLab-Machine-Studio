using OpenVisionLab.Machine.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.ImageSets;

public sealed class ImageSetsModule : IMachineModule, IStudioImageSetsContribution
{
    public string Id => "openvisionlab.imagesets";
    public string DisplayNameKey => "Module.ImageSets.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry) => registry.Add<IStudioImageSetsContribution>(this);

    public IStudioImageSets Create(IStudioImageSetsContext context) => new ImageSets(context);
}
