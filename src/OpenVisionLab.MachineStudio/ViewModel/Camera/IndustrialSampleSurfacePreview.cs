using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class IndustrialSampleSurfacePreview
{
    internal static GeometryModel3D? Create(IndustrialSampleData sample, BitmapSource texture, CancellationToken cancellationToken)
    {
        SpecimenMesh? surface = SpecimenMesh.Create(sample, texture.PixelWidth, texture.PixelHeight, cancellationToken);
        if (surface is null) return null;

        var positions = new Point3DCollection(surface.Vertices.Count);
        var textureCoordinates = new PointCollection(surface.Vertices.Count);
        foreach (SpecimenVertex vertex in surface.Vertices)
        {
            positions.Add(new Point3D(vertex.X, vertex.Y, vertex.Z));
            textureCoordinates.Add(new Point(vertex.U, vertex.V));
        }
        var mesh = new MeshGeometry3D
        {
            Positions = positions,
            TextureCoordinates = textureCoordinates,
            TriangleIndices = new Int32Collection(surface.TriangleIndices),
        };

        var material = new DiffuseMaterial(new ImageBrush(texture) { Stretch = Stretch.Fill });
        var model = new GeometryModel3D(mesh, material);
        model.Freeze();
        return model;
    }
}
