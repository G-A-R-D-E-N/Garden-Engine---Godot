using Godot;
using GArray = Godot.Collections.Array;

namespace OpenCommonwealth.Services.Audio;

public interface IShapeTarget
{
    Vector3[] Build(int surface, int shape, Vector3[] vertices);
}

public static class JawShapeMesh
{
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
                var flags = source.SurfaceGetFormat(s) & ~PresenceMask;
                result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(s), arrays, shapes, null, flags);
                if (result.GetSurfaceCount() != s + 1) { result.Dispose(); return null; }
                result.SurfaceSetMaterial(s, source.SurfaceGetMaterial(s));
                result.SurfaceSetName(s, source.SurfaceGetName(s));
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }
}
