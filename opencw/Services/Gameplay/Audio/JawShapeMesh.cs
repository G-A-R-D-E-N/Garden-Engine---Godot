using Godot;
using GArray = Godot.Collections.Array;

namespace OpenCommonwealth.Services.Audio;

public interface IShapeTarget
{
    Vector3[] Build(int surface, int shape, Vector3[] vertices);
}

public static class JawShapeMesh
{
    private const string UnsculptedMeta = "unsculpted_mesh";

    public static ArrayMesh Unsculpted(ArrayMesh mesh) =>
        mesh.HasMeta(UnsculptedMeta) ? mesh.GetMeta(UnsculptedMeta).As<ArrayMesh>() : mesh;

    private const Mesh.ArrayFormat PresenceMask = (Mesh.ArrayFormat)((1 << (int)Mesh.ArrayType.Max) - 1);

    public static ArrayMesh? Build(ArrayMesh source, string shapeName, IShapeTarget target) =>
        Build(source, [shapeName], target);

    public static ArrayMesh? Build(ArrayMesh source, string[] shapeNames, IShapeTarget target)
    {
        var result = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized };
        try
        {
            foreach (var name in shapeNames) result.AddBlendShape(name);
            for (int s = 0; s < source.GetSurfaceCount(); s++)
            {
                var arrays = source.SurfaceGetArrays(s);
                var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var shapes = new Godot.Collections.Array<GArray>();
                for (int m = 0; m < shapeNames.Length; m++)
                {
                    var shape = new GArray();
                    shape.Resize((int)Mesh.ArrayType.Max);
                    shape[(int)Mesh.ArrayType.Vertex] = target.Build(s, m, vertices);
                    foreach (var type in new[] { Mesh.ArrayType.Normal, Mesh.ArrayType.Tangent })
                        if (arrays[(int)type].VariantType != Variant.Type.Nil) shape[(int)type] = arrays[(int)type];
                    shapes.Add(shape);
                }
                if (!CopySurface(source, result, s, arrays, shapes)) { result.Dispose(); return null; }
            }
            if (source.HasMeta(UnsculptedMeta)) result.SetMeta(UnsculptedMeta, source.GetMeta(UnsculptedMeta));
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public static ArrayMesh? Bake(ArrayMesh source, IShapeTarget target)
    {
        var result = new ArrayMesh { BlendShapeMode = source.BlendShapeMode };
        try
        {
            for (int m = 0; m < source.GetBlendShapeCount(); m++) result.AddBlendShape(source.GetBlendShapeName(m));
            for (int s = 0; s < source.GetSurfaceCount(); s++)
            {
                var arrays = source.SurfaceGetArrays(s);
                var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var moved = target.Build(s, 0, vertices);
                var shapes = source.SurfaceGetBlendShapeArrays(s);
                if (source.BlendShapeMode == Mesh.BlendShapeMode.Normalized)
                    foreach (var shape in shapes)
                        shape[(int)Mesh.ArrayType.Vertex] = Offset(shape[(int)Mesh.ArrayType.Vertex].AsVector3Array(), vertices, moved);
                arrays[(int)Mesh.ArrayType.Vertex] = moved;
                if (!CopySurface(source, result, s, arrays, shapes)) { result.Dispose(); return null; }
            }
            result.SetMeta(UnsculptedMeta, Unsculpted(source));
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Vector3[] Offset(Vector3[] shape, Vector3[] from, Vector3[] to)
    {
        for (int v = 0; v < shape.Length && v < from.Length; v++) shape[v] += to[v] - from[v];
        return shape;
    }

    private static bool CopySurface(ArrayMesh source, ArrayMesh result, int s, GArray arrays, Godot.Collections.Array<GArray> shapes)
    {
        var flags = source.SurfaceGetFormat(s) & ~PresenceMask;
        result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(s), arrays, shapes, null, flags);
        if (result.GetSurfaceCount() != s + 1) return false;
        result.SurfaceSetMaterial(s, source.SurfaceGetMaterial(s));
        result.SurfaceSetName(s, source.SurfaceGetName(s));
        return true;
    }
}
