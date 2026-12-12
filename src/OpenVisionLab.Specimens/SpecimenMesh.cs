namespace OpenVisionLab.Specimens;

/// <summary>A vertex in display coordinates with a texture coordinate measured from the top left.</summary>
public readonly record struct SpecimenVertex(double X, double Y, double Z, double U, double V);

/// <summary>A textured display mesh sampled from the active area of a specimen's height raster.</summary>
public sealed record SpecimenMesh(IReadOnlyList<SpecimenVertex> Vertices, IReadOnlyList<int> TriangleIndices)
{
    /// <summary>Creates a mesh using the full raster dimensions, or returns null when no valid triangle exists.</summary>
    public static SpecimenMesh? Create(IndustrialSampleData sample, int rasterWidth, int rasterHeight,
        CancellationToken cancellationToken = default)
    {
        if (rasterWidth * rasterHeight != sample.Heights.Length) throw new InvalidDataException();

        // Use the original samples at the mesh vertices. Only try a finer grid when the valid region is too small for the coarse grid.
        int step = 4;
        SpecimenMesh mesh = BuildMesh(sample, rasterWidth, rasterHeight, step, cancellationToken);
        while (mesh.TriangleIndices.Count == 0 && step > 1)
        {
            step /= 2;
            mesh = BuildMesh(sample, rasterWidth, rasterHeight, step, cancellationToken);
        }
        return mesh.TriangleIndices.Count == 0 ? null : mesh;
    }

    private static SpecimenMesh BuildMesh(IndustrialSampleData sample, int rasterWidth, int rasterHeight, int step,
        CancellationToken cancellationToken)
    {
        int columns = (sample.Width - 1 + step - 1) / step + 1;
        int rows = (sample.Height - 1 + step - 1) / step + 1;
        int count = columns * rows;
        var levels = new float[count];
        var vertices = new SpecimenVertex[count];
        float minimum = float.PositiveInfinity;
        float maximum = float.NegativeInfinity;
        int index = 0;
        for (int row = 0; row < rows; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int y = sample.Y + Math.Min(row * step, sample.Height - 1);
            for (int column = 0; column < columns; column++)
            {
                int x = sample.X + Math.Min(column * step, sample.Width - 1);
                float height = sample.Heights[y * rasterWidth + x];
                levels[index] = height;
                vertices[index++] = new SpecimenVertex(0, 0, 0, (x + 0.5) / rasterWidth, (y + 0.5) / rasterHeight);
                if (!float.IsFinite(height)) continue;
                minimum = Math.Min(minimum, height);
                maximum = Math.Max(maximum, height);
            }
        }

        // Display the camera raster with its aspect ratio and normalize relief to a visible range.
        double scale = 2d / Math.Max(sample.Width, sample.Height);
        double heightRange = (double)maximum - minimum;
        double centerX = sample.X + sample.Width * 0.5;
        double centerY = sample.Y + sample.Height * 0.5;
        for (int i = 0; i < count; i++)
        {
            SpecimenVertex vertex = vertices[i];
            double x = (vertex.U * rasterWidth - centerX) * scale;
            double y = (centerY - vertex.V * rasterHeight) * scale;
            double z = float.IsFinite(levels[i]) && heightRange > 0 ? ((levels[i] - (double)minimum) / heightRange - 0.5) * 0.45 : 0;
            vertices[i] = new SpecimenVertex(x, y, z, vertex.U, vertex.V);
        }

        var triangles = new List<int>();
        for (int row = 0; row < rows - 1; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int column = 0; column < columns - 1; column++)
            {
                int topLeft = row * columns + column;
                int topRight = topLeft + 1;
                int bottomLeft = topLeft + columns;
                int bottomRight = bottomLeft + 1;
                if (!float.IsFinite(levels[topRight]) || !float.IsFinite(levels[bottomLeft]))
                {
                    AddTriangle(topLeft, bottomLeft, bottomRight);
                    AddTriangle(topLeft, bottomRight, topRight);
                }
                else
                {
                    AddTriangle(topLeft, bottomLeft, topRight);
                    AddTriangle(topRight, bottomLeft, bottomRight);
                }
            }
        }

        return new SpecimenMesh(vertices, triangles);

        void AddTriangle(int a, int b, int c)
        {
            if (!float.IsFinite(levels[a]) || !float.IsFinite(levels[b]) || !float.IsFinite(levels[c])) return;
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }
    }
}
