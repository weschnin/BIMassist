using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System.Globalization;

namespace BIMassist.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class CreatePipePlaceholdersFromLinesCommand : IExternalCommand
    {
        private const double MinSegmentLengthFeet = 1.0 / 304.8; // ca. 1 mm

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;

            try
            {
                PipePlaceholderOptions options = PipePlaceholderOptionsDialog.Ask(doc, uiapp);
                if (options == null)
                    return Result.Cancelled;

                List<LineSegment3D> rawSegments = CollectLineSegments(uidoc, doc, out string selectionInfo);
                if (rawSegments.Count == 0)
                {
                    TaskDialog.Show("BIMassist - Neue Leitung aus Linien erstellen",
                        "Es wurden keine verwertbaren Linien gefunden.\n\n" +
                        "Unterstützt werden Revit-Modelllinien/Detail-Linien sowie Linien/Polylinien aus importierten oder eingebetteten CAD-Dateien.");
                    return Result.Cancelled;
                }

                List<LineSegment3D> validSegments = rawSegments
                    .Where(s => s.Length > MinSegmentLengthFeet)
                    .ToList();

                if (validSegments.Count == 0)
                {
                    TaskDialog.Show("BIMassist - Neue Leitung aus Linien erstellen",
                        "Die gewählten Linien sind zu kurz, um Rohrplatzhalter zu erzeugen.");
                    return Result.Cancelled;
                }

                List<LineSegment3D> connectedSegments = BuildContinuousSegments(validSegments, options.MaxBridgeGapInternal, out int bridgeCount, out int skippedBridgeCount);

                int created = 0;
                int diameterSet = 0;
                int converted = 0;
                int failed = 0;
                var createdPlaceholderIds = new List<ElementId>();
                var failures = new List<string>();

                using (Transaction tx = new Transaction(doc, "Neue Leitung aus Linien erstellen"))
                {
                    tx.Start();

                    foreach (LineSegment3D segment in connectedSegments)
                    {
                        if (segment.Length <= MinSegmentLengthFeet)
                            continue;

                        try
                        {
                            Pipe pipe = Pipe.CreatePlaceholder(doc,
                                options.SystemTypeId,
                                options.PipeTypeId,
                                options.LevelId,
                                segment.Start,
                                segment.End);

                            if (pipe == null)
                            {
                                failed++;
                                failures.Add("Revit gab keinen Rohrplatzhalter zurück.");
                                continue;
                            }

                            created++;
                            createdPlaceholderIds.Add(pipe.Id);
                            if (TrySetPipeDiameter(pipe, options.DiameterInternal))
                                diameterSet++;
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            if (failures.Count < 6)
                                failures.Add(ex.Message);
                        }
                    }

                    if (created == 0)
                    {
                        tx.RollBack();
                        TaskDialog.Show("BIMassist - Neue Leitung aus Linien erstellen",
                            "Es konnte kein Rohrplatzhalter erzeugt werden.\n\n" +
                            string.Join("\n", failures.Distinct().Take(6)));
                        return Result.Failed;
                    }

                    if (options.ConvertPlaceholdersToPipes && createdPlaceholderIds.Count > 0)
                    {
                        try
                        {
                            ICollection<ElementId> convertedIds = PlumbingUtils.ConvertPipePlaceholders(doc, createdPlaceholderIds);
                            converted = convertedIds?.Count ?? 0;
                        }
                        catch (Exception ex)
                        {
                            failures.Add("Konvertierung in Rohrleitungssystem fehlgeschlagen: " + ex.Message);
                        }
                    }

                    tx.Commit();
                }

                string failureText = failed > 0
                    ? $"\nFehlgeschlagene Teilstrecken: {failed}\n" + string.Join("\n", failures.Distinct().Take(4))
                    : string.Empty;

                TaskDialog.Show("BIMassist - Neue Leitung aus Linien erstellen",
                    $"Rohrplatzhalter wurden erstellt.\n\n" +
                    $"Auswahl: {selectionInfo}\n" +
                    $"Gefundene Liniensegmente: {validSegments.Count}\n" +
                    $"Erzeugte Rohrplatzhalter: {created}\n" +
                    $"Davon mit gesetztem Durchmesser: {diameterSet}\n" +
                    $"In Rohrleitungssystem konvertiert: {(options.ConvertPlaceholdersToPipes ? converted.ToString(CultureInfo.InvariantCulture) : "Nein")}\n" +
                    $"Erzeugte Überbrückungen: {bridgeCount}\n" +
                    $"Nicht überbrückte Lücken wegen Grenzwert: {skippedBridgeCount}" +
                    failureText);

                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                TaskDialog.Show("BIMassist - Neue Leitung aus Linien erstellen", "Fehler:\n" + ex.Message);
                return Result.Failed;
            }
        }

        private static bool TrySetPipeDiameter(Pipe pipe, double diameterInternal)
        {
            BuiltInParameter[] candidates =
            {
                BuiltInParameter.RBS_PIPE_DIAMETER_PARAM,
                BuiltInParameter.RBS_CURVE_DIAMETER_PARAM,
                BuiltInParameter.RBS_PIPE_OUTER_DIAMETER
            };

            foreach (BuiltInParameter bip in candidates)
            {
                Parameter p = pipe.get_Parameter(bip);
                if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double)
                    continue;

                try
                {
                    p.Set(diameterInternal);
                    double readBack = p.AsDouble();
                    if (Math.Abs(readBack - diameterInternal) < 1e-9)
                        return true;
                }
                catch
                {
                    // nächster Durchmesserparameter
                }
            }

            return false;
        }

        private static List<LineSegment3D> CollectLineSegments(UIDocument uidoc, Document doc, out string selectionInfo)
        {
            var result = new List<LineSegment3D>();
            var selectedIds = uidoc.Selection.GetElementIds()?.ToList() ?? new List<ElementId>();

            if (selectedIds.Count > 0)
            {
                foreach (ElementId id in selectedIds)
                {
                    Element element = doc.GetElement(id);
                    CollectElementLineSegments(element, Transform.Identity, result);
                }

                selectionInfo = $"{selectedIds.Count} vorselektierte Elemente";
                return DeduplicateSegments(result);
            }

            IList<Reference> refs = uidoc.Selection.PickObjects(ObjectType.Element, new LineSourceSelectionFilter(),
                "Revit-Linien oder CAD-Importe auswählen. Bei CAD-Importen werden Linien/Polylinien aus dem gewählten Import gelesen.");

            foreach (Reference reference in refs)
            {
                Element element = doc.GetElement(reference.ElementId);
                if (element == null)
                    continue;

                GeometryObject referencedGeometry = null;
                try { referencedGeometry = element.GetGeometryObjectFromReference(reference); } catch { }

                if (referencedGeometry is Curve curveFromReference)
                    AddCurveSegments(curveFromReference, Transform.Identity, result);
                else
                    CollectElementLineSegments(element, Transform.Identity, result);
            }

            selectionInfo = $"{refs.Count} gewählte Elemente/Referenzen";
            return DeduplicateSegments(result);
        }

        private static void CollectElementLineSegments(Element element, Transform transform, List<LineSegment3D> result)
        {
            if (element == null)
                return;

            if (element is CurveElement curveElement)
            {
                AddCurveSegments(curveElement.GeometryCurve, transform, result);
                return;
            }

            Options options = new Options
            {
                ComputeReferences = true,
                IncludeNonVisibleObjects = false,
                DetailLevel = ViewDetailLevel.Fine
            };

            GeometryElement geometry = element.get_Geometry(options);
            if (geometry == null)
                return;

            CollectGeometryLineSegments(geometry, transform, result);
        }

        private static void CollectGeometryLineSegments(IEnumerable<GeometryObject> geometry, Transform transform, List<LineSegment3D> result)
        {
            foreach (GeometryObject obj in geometry)
            {
                if (obj is GeometryInstance instance)
                {
                    Transform nestedTransform = transform.Multiply(instance.Transform);
                    GeometryElement symbolGeometry = instance.GetSymbolGeometry();
                    if (symbolGeometry != null)
                        CollectGeometryLineSegments(symbolGeometry, nestedTransform, result);
                    continue;
                }

                if (obj is Curve curve)
                {
                    AddCurveSegments(curve, transform, result);
                    continue;
                }

                if (obj is PolyLine polyLine)
                {
                    IList<XYZ> points = polyLine.GetCoordinates();
                    for (int i = 0; i < points.Count - 1; i++)
                        AddSegment(transform.OfPoint(points[i]), transform.OfPoint(points[i + 1]), result);
                }
            }
        }

        private static void AddCurveSegments(Curve curve, Transform transform, List<LineSegment3D> result)
        {
            if (curve == null || !curve.IsBound)
                return;

            if (curve is Line line)
            {
                AddSegment(transform.OfPoint(line.GetEndPoint(0)), transform.OfPoint(line.GetEndPoint(1)), result);
                return;
            }

            // Rohrplatzhalter werden als gerade Teilstücke erzeugt. Nicht-lineare CAD-/Revit-Kurven werden
            // kontrolliert über Revit-Tessellierung in kurze gerade Rohrplatzhalter zerlegt.
            IList<XYZ> points = curve.Tessellate();
            for (int i = 0; i < points.Count - 1; i++)
                AddSegment(transform.OfPoint(points[i]), transform.OfPoint(points[i + 1]), result);
        }

        private static void AddSegment(XYZ start, XYZ end, List<LineSegment3D> result)
        {
            if (start == null || end == null || start.DistanceTo(end) <= MinSegmentLengthFeet)
                return;

            result.Add(new LineSegment3D(start, end, false));
        }

        private static List<LineSegment3D> DeduplicateSegments(List<LineSegment3D> segments)
        {
            var unique = new List<LineSegment3D>();
            var keys = new HashSet<string>();

            foreach (LineSegment3D segment in segments)
            {
                string a = PointKey(segment.Start);
                string b = PointKey(segment.End);
                string key = string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;
                if (keys.Add(key))
                    unique.Add(segment);
            }

            return unique;
        }

        private static string PointKey(XYZ p)
        {
            const double scale = 304.8; // Fuß -> mm
            return $"{Math.Round(p.X * scale, 3):0.###};{Math.Round(p.Y * scale, 3):0.###};{Math.Round(p.Z * scale, 3):0.###}";
        }

        private static List<LineSegment3D> BuildContinuousSegments(List<LineSegment3D> source, double maxBridgeGap, out int bridgeCount, out int skippedBridgeCount)
        {
            var remaining = new List<LineSegment3D>(source);
            var ordered = new List<LineSegment3D>();
            bridgeCount = 0;
            skippedBridgeCount = 0;

            if (remaining.Count == 0)
                return ordered;

            LineSegment3D current = remaining[0];
            remaining.RemoveAt(0);
            ordered.Add(current);
            XYZ currentEnd = current.End;

            while (remaining.Count > 0)
            {
                int bestIndex = -1;
                bool reverse = false;
                double bestDistance = double.MaxValue;

                for (int i = 0; i < remaining.Count; i++)
                {
                    double dStart = currentEnd.DistanceTo(remaining[i].Start);
                    if (dStart < bestDistance)
                    {
                        bestDistance = dStart;
                        bestIndex = i;
                        reverse = false;
                    }

                    double dEnd = currentEnd.DistanceTo(remaining[i].End);
                    if (dEnd < bestDistance)
                    {
                        bestDistance = dEnd;
                        bestIndex = i;
                        reverse = true;
                    }
                }

                if (bestIndex < 0)
                    break;

                LineSegment3D next = remaining[bestIndex];
                remaining.RemoveAt(bestIndex);
                if (reverse)
                    next = next.Reversed();

                if (bestDistance > MinSegmentLengthFeet)
                {
                    if (maxBridgeGap <= 0 || bestDistance <= maxBridgeGap)
                    {
                        ordered.Add(new LineSegment3D(currentEnd, next.Start, true));
                        bridgeCount++;
                    }
                    else
                    {
                        skippedBridgeCount++;
                    }
                }

                ordered.Add(next);
                currentEnd = next.End;
            }

            return ordered;
        }

        private class LineSourceSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem)
            {
                if (elem == null)
                    return false;

                if (elem is CurveElement || elem is ImportInstance)
                    return true;

                BuiltInCategory? bic = TryGetBuiltInCategory(elem.Category?.Id);
                return bic == BuiltInCategory.OST_Lines
                    || bic == BuiltInCategory.OST_SketchLines
                    || bic == BuiltInCategory.OST_ImportObjectStyles;
            }

            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        private static BuiltInCategory? TryGetBuiltInCategory(ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId)
                return null;

            long value = id.Value;
            return Enum.IsDefined(typeof(BuiltInCategory), (int)value) ? (BuiltInCategory)(int)value : null;
        }

        private readonly record struct LineSegment3D(XYZ Start, XYZ End, bool IsBridge)
        {
            public double Length => Start.DistanceTo(End);
            public LineSegment3D Reversed() => new LineSegment3D(End, Start, IsBridge);
        }

        private class PipePlaceholderOptions
        {
            public ElementId SystemTypeId { get; init; }
            public ElementId PipeTypeId { get; init; }
            public ElementId LevelId { get; init; }
            public double DiameterInternal { get; init; }
            public double MaxBridgeGapInternal { get; init; }
            public bool ConvertPlaceholdersToPipes { get; init; }
        }

        // Collection and unit conversion stay in the command's valid Revit callback.
        // The modal UI receives only scalar snapshots, never a document or live element.
        private static class PipePlaceholderOptionsDialog
        {
            public static PipePlaceholderOptions Ask(Document doc, UIApplication uiapp)
            {
                var systems = new FilteredElementCollector(doc)
                    .OfClass(typeof(PipingSystemType))
                    .Cast<PipingSystemType>()
                    .OrderBy(x => x.Name)
                    .Select(x => new BIMassist.UI.LegacyDialogs.PipePlaceholderChoice(x.Id.Value, x.Name ?? "<ohne Name>"))
                    .ToArray();
                var pipeTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(PipeType))
                    .Cast<PipeType>()
                    .OrderBy(x => x.Name)
                    .Select(x => new BIMassist.UI.LegacyDialogs.PipePlaceholderChoice(x.Id.Value, x.Name ?? "<ohne Name>"))
                    .ToArray();
                var levels = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .OrderBy(x => x.Elevation)
                    .Select(x => new BIMassist.UI.LegacyDialogs.PipePlaceholderChoice(x.Id.Value, x.Name ?? "<ohne Name>"))
                    .ToArray();

                if (systems.Length == 0 || pipeTypes.Length == 0 || levels.Length == 0)
                {
                    TaskDialog.Show("BIMassist - Neue Leitung aus Linien erstellen",
                        "Im Projekt fehlen Systemtyp, Rohrtyp oder Ebene für Rohrplatzhalter.");
                    return null;
                }

                var dialog = new BIMassist.UI.LegacyDialogs.PipePlaceholderOptionsWindow(
                    systems, pipeTypes, levels, uiapp.MainWindowHandle);
                if (dialog.ShowDialog() != true || dialog.Values is not { } values)
                    return null;

                return new PipePlaceholderOptions
                {
                    SystemTypeId = new ElementId(values.SystemTypeId),
                    PipeTypeId = new ElementId(values.PipeTypeId),
                    LevelId = new ElementId(values.LevelId),
                    DiameterInternal = UnitUtils.ConvertToInternalUnits((double)values.DiameterMillimeters, UnitTypeId.Millimeters),
                    MaxBridgeGapInternal = values.MaxBridgeGapCentimeters <= 0
                        ? 0
                        : UnitUtils.ConvertToInternalUnits((double)values.MaxBridgeGapCentimeters, UnitTypeId.Centimeters),
                    ConvertPlaceholdersToPipes = values.ConvertPlaceholdersToPipes
                };
            }
        }
    }
}
