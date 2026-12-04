using Autodesk.Revit.DB;

namespace BIMassist.Core;

internal sealed record SelectedGeometryPart(GeometryObject Geometry, ElementId SourceMaterialId, bool HasMixedMaterials = false)
{
    internal static IReadOnlyList<SelectedGeometryPart> FromSolidVolumes(Solid solid, ElementId sourceId)
    {
        // The extracted bodies are already in model coordinates. Split without any further transform.
        IList<Solid> volumes = SolidUtils.SplitVolumes(solid);
        if (volumes.Count == 0 || volumes.Any(body => !HasPositiveVolume(body)))
            throw new InvalidOperationException($"Die Volumenkörper von Element {sourceId} konnten nicht getrennt übernommen werden.");
        SelectedGeometryPart original = FromSolid(solid);
        if (volumes.Count == 1)
            return [original];

        return volumes.Select(body =>
        {
            SelectedGeometryPart part = FromSolid(body);
            if (part.SourceMaterialId == ElementId.InvalidElementId && !part.HasMixedMaterials)
            {
                // If Revit omitted per-face material data during the split, use only a known
                // uniform source material. Otherwise report the missing/mixed assignment.
                part = part with { SourceMaterialId = original.SourceMaterialId, HasMixedMaterials = original.HasMixedMaterials };
            }
            return part;
        }).ToArray();
    }

    internal static bool HasPositiveVolume(Solid solid)
    {
        double volume = solid.Volume;
        return volume > 0 && double.IsFinite(volume);
    }

    private static SelectedGeometryPart FromSolid(Solid solid)
    {
        // A form has one material parameter. Do not select an arbitrary face material for a mixed body.
        ElementId[] materials = solid.Faces.Cast<Face>().Select(face => face.MaterialElementId)
            .Distinct().Take(2).ToArray();
        return new SelectedGeometryPart(solid,
            materials.Length == 1 ? materials[0] : ElementId.InvalidElementId, materials.Length > 1);
    }
}
