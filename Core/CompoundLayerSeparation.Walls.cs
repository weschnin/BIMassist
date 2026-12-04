using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace BIMassist.Core;

internal static partial class CompoundLayerSeparation
{
    private static Func<Layer, HostObjAttributes, Candidate> PrepareWall(Wall source, CompoundStructure structure,
        CompoundLayerLayout layout, Solid original)
    {
        var doc = source.Document;
        Require(source.WallType.Kind == WallKind.Basic && !source.IsStackedWallMember &&
            source.CrossSection == WallCrossSection.Vertical && source.Location is LocationCurve { Curve: Line },
            "Nur gerade, senkrechte Basiswände werden unterstützt.");
        Require(ReadInt(source, BuiltInParameter.WALL_BOTTOM_IS_ATTACHED) == 0 &&
            ReadInt(source, BuiltInParameter.WALL_TOP_IS_ATTACHED) == 0,
            "Oben oder unten angeheftete Wände werden nicht unterstützt.");
        Require(structure.GetWallSweepsInfo(WallSweepType.Sweep).Count == 0 &&
            structure.GetWallSweepsInfo(WallSweepType.Reveal).Count == 0 &&
            !source.GetDependentElements(new ElementClassFilter(typeof(WallSweep))).Any(),
            "Wände mit Profilierungen oder Fugen werden nicht unterstützt.");
        Require(structure.EndCap is EndCapCondition.None or EndCapCondition.NoEndCap &&
            (!structure.IsVerticallyCompound || (structure.GetExtendableRegionIds(true).Count == 0 &&
                structure.GetExtendableRegionIds(false).Count == 0)),
            "Wände mit Schichtumhüllung oder erweiterbaren Schichtbereichen werden nicht unterstützt.");

        var line = (Line)((LocationCurve)source.Location).Curve;
        var baseId = ReadId(source, BuiltInParameter.WALL_BASE_CONSTRAINT);
        var topId = ReadId(source, BuiltInParameter.WALL_HEIGHT_TYPE);
        var baseOffset = ReadDouble(source, BuiltInParameter.WALL_BASE_OFFSET);
        var topOffset = topId == ElementId.InvalidElementId ? 0 : ReadDouble(source, BuiltInParameter.WALL_TOP_OFFSET);
        var baseLevel = doc.GetElement(baseId) as Level ?? throw new LayerSeparationException("Untere Wandebene fehlt.");
        var baseZ = baseLevel.ProjectElevation + baseOffset;
        double height = topId == ElementId.InvalidElementId
            ? ReadDouble(source, BuiltInParameter.WALL_USER_HEIGHT_PARAM)
            : (doc.GetElement(topId) as Level ?? throw new LayerSeparationException("Obere Wandebene fehlt."))
                .ProjectElevation + topOffset - baseZ;
        Require(height > LengthTolerance && Nearly(line.Direction.Z, 0), "Die Wandbasis oder -höhe ist nicht prüfbar.");
        var outward = source.Orientation.Normalize();
        var exteriorRefs = HostObjectUtils.GetSideFaces(source, ShellLayerType.Exterior);
        var exterior = exteriorRefs.Count == 1 ? source.GetGeometryObjectFromReference(exteriorRefs[0]) as PlanarFace : null;
        Require(exterior != null && exterior.FaceNormal.DistanceTo(outward) <= LengthTolerance && Nearly(outward.Z, 0),
            "Die äußere Wandprofilfläche ist nicht eindeutig.");

        var profile = exterior!.GetEdgesAsCurveLoops();
        bool editedProfile = source.SketchId != ElementId.InvalidElementId;
        var use = source.StructuralUsage;
        // Unlike the wall location curve, the actual exterior face is independent of the source location-line setting.
        var outer = outward.DotProduct(exterior.Origin);
        MatchSolid(Extrude(profile, outward.Negate(), layout.TotalWidth), original,
            "Das Wandprofil läuft nicht unverändert durch alle Schichten.");
        if (editedProfile)
        {
            var sketchProfile = ReadProfile(doc, source.SketchId);
            // Straight-segment profiles only; do not silently reproduce a cut as an editable sketch.
            var delta = outward.Multiply(outer - outward.DotProduct(sketchProfile[0].First().GetEndPoint(0)));
            Require(MatchLineLoops(Translate(sketchProfile, delta), profile),
                "Das bearbeitete Wandprofil entspricht nicht der sichtbaren Profilfläche oder enthält Kurven.");
        }

        return (layer, type) =>
        {
            var band = layer.Band;
            var centerShift = outward.Multiply(outer - band.CenterDepth - outward.DotProduct(line.GetEndPoint(0)));
            XYZ AtBaseLevel(XYZ p) => new(p.X + centerShift.X, p.Y + centerShift.Y, baseLevel.ProjectElevation);
            var axis = Line.CreateBound(AtBaseLevel(line.GetEndPoint(0)), AtBaseLevel(line.GetEndPoint(1)));
            bool structural = use != StructuralWallUsage.NonBearing;
            Wall result;
            if (editedProfile)
            {
                var centered = Translate(profile, outward.Multiply(-band.CenterDepth));
                result = Wall.Create(doc, centered.SelectMany(loop => loop).ToList(), type.Id, baseId, structural, outward);
            }
            else
                result = Wall.Create(doc, axis, type.Id, baseId, height, baseOffset, source.Flipped, structural);

            WallUtils.DisallowWallJoinAtEnd(result, 0);
            WallUtils.DisallowWallJoinAtEnd(result, 1);
            if (result.Orientation.DotProduct(outward) < 0) result.Flip();
            SetInt(result, BuiltInParameter.WALL_KEY_REF_PARAM, (int)WallLocationLine.WallCenterline);
            SetId(result, BuiltInParameter.WALL_BASE_CONSTRAINT, baseId);
            SetDouble(result, BuiltInParameter.WALL_BASE_OFFSET, baseOffset);
            SetId(result, BuiltInParameter.WALL_HEIGHT_TYPE, topId);
            if (topId == ElementId.InvalidElementId)
                SetDouble(result, BuiltInParameter.WALL_USER_HEIGHT_PARAM, height);
            else
                SetDouble(result, BuiltInParameter.WALL_TOP_OFFSET, topOffset);
            if (result.StructuralUsage != use) result.StructuralUsage = use;

            var expected = Extrude(Translate(profile, outward.Multiply(-band.Depth)), outward.Negate(), band.Width);
            return new Candidate(result, () =>
            {
                VerifyType((HostObjAttributes)doc.GetElement(result.GetTypeId()), layer);
                Require(result.IsValidObject && result.CrossSection == WallCrossSection.Vertical && result.StructuralUsage == use &&
                    result.Orientation.DistanceTo(outward) <= LengthTolerance &&
                    ReadInt(result, BuiltInParameter.WALL_KEY_REF_PARAM) == (int)WallLocationLine.WallCenterline &&
                    ReadId(result, BuiltInParameter.WALL_BASE_CONSTRAINT) == baseId &&
                    ReadId(result, BuiltInParameter.WALL_HEIGHT_TYPE) == topId &&
                    Nearly(ReadDouble(result, BuiltInParameter.WALL_BASE_OFFSET), baseOffset) &&
                    (topId == ElementId.InvalidElementId ? Nearly(ReadDouble(result, BuiltInParameter.WALL_USER_HEIGHT_PARAM), height) :
                        Nearly(ReadDouble(result, BuiltInParameter.WALL_TOP_OFFSET), topOffset)) &&
                    (result.SketchId != ElementId.InvalidElementId) == editedProfile &&
                    !WallUtils.IsWallJoinAllowedAtEnd(result, 0) && !WallUtils.IsWallJoinAllowedAtEnd(result, 1),
                    $"Schicht {layer.Number}: Wandprofil, Ausrichtung oder Höhenabhängigkeiten stimmen nicht.");
                if (editedProfile)
                {
                    var actual = ReadProfile(doc, result.SketchId);
                    var expectedCenter = outer - band.CenterDepth;
                    var toCenter = outward.Multiply(expectedCenter - outward.DotProduct(actual[0].First().GetEndPoint(0)));
                    Require(MatchLineLoops(Translate(actual, toCenter), Translate(profile, outward.Multiply(-band.CenterDepth))),
                        $"Schicht {layer.Number}: Die bearbeitbare Wandprofilskizze stimmt nicht.");
                }
                MatchSolid(expected, ReadSolid(result), $"Schicht {layer.Number}: Das erzeugte Wandvolumen stimmt nicht.");
            });
        };
    }
}
