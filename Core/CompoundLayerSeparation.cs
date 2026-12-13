using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;

namespace BIMassist.Core;

internal static partial class CompoundLayerSeparation
{
    // Revit internal length units are feet. All geometry validation uses model coordinates.
    private const double LengthTolerance = 1e-6;
    private const double VolumeAbsoluteTolerance = 1e-9;
    private const double VolumeRelativeTolerance = 1e-8;

    internal sealed class Plan(int count, Action<string> execute)
    {
        public int Count => count;
        public void Execute(string title) => execute(title);
    }

    private sealed record Layer(int Number, Material Material, MaterialFunctionAssignment Function, LayerBand Band);
    private sealed record Candidate(HostObject Host, Action Verify);

    internal static Plan Prepare(HostObject source)
    {
        var doc = source.Document;
        Require(!doc.IsFamilyDocument && !doc.IsReadOnly && !doc.IsModifiable,
            "Die Schichten können nur in einem bearbeitbaren Projekt getrennt werden.");
        Require(source.GroupId == ElementId.InvalidElementId && source.DesignOption == null && !source.Pinned,
            "Gruppierte, fixierte oder in Entwurfsoptionen liegende Elemente werden nicht unterstützt.");
        Require(!PartUtils.HasAssociatedParts(doc, source.Id), "Das Original besitzt bereits Teile (Parts).");
        Require(source.GetMaterialIds(true).Count == 0, "Übermalte Flächen werden nicht unterstützt.");
        Require(source.FindInserts(true, true, true, true).Count == 0,
            "Elemente mit Einbauten oder eingesetzten Öffnungen werden nicht unterstützt.");
        CheckNoJoinsOrCuts(source);

        var sourceType = doc.GetElement(source.GetTypeId()) as HostObjAttributes;
        using var structure = sourceType?.GetCompoundStructure();
        Require(sourceType != null && structure != null && structure.IsVerticallyHomogeneous() && structure.LayerCount >= 2,
            "Nur mehrschichtige Typen mit durchgehend parallelen Schichten werden unterstützt.");
        var entries = structure!.GetLayers();
        var widths = entries.Select(x => x.Width).ToArray();
        Require(widths.All(x => double.IsFinite(x) && x > LengthTolerance),
            "Schichten ohne modellierbare Dicke (z. B. Membranen) werden nicht unterstützt.");
        Require(source is not Wall || structure.VariableLayerIndex == -1,
            "Wände mit variablen Schichten werden nicht unterstützt.");
        var layout = CompoundLayerLayout.Create(widths, structure.VariableLayerIndex);
        var layers = entries.Select((entry, i) =>
        {
            var material = doc.GetElement(entry.MaterialId) as Material;
            Require(material != null && entry.Function != MaterialFunctionAssignment.StructuralDeck,
                $"Schicht {i + 1}: Material nach Kategorie oder profiliertes Stahlblech wird nicht unterstützt.");
            return new Layer(i + 1, material!, entry.Function, layout[i]);
        }).ToArray();
        var original = SolidUtils.Clone(ReadSolid(source));
        Func<Layer, HostObjAttributes, Candidate> create = source switch
        {
            Wall wall => PrepareWall(wall, structure, layout, original),
            Floor floor => PrepareFloor(floor, layout, original),
            _ => throw new LayerSeparationException("Nur Wände und Geschossdecken werden unterstützt.")
        };
        return new Plan(layers.Length, title => Execute(source, sourceType!, original, layers, create, title));
    }

    private static void Execute(HostObject source, HostObjAttributes sourceType, Solid original, Layer[] layers,
        Func<Layer, HostObjAttributes, Candidate> create, string title)
    {
        var doc = source.Document;
        using var group = new TransactionGroup(doc, title);
        Require(group.Start() == TransactionStatus.Started, "Die Aktion konnte nicht gestartet werden.");
        try
        {
            var candidates = new List<Candidate>();
            var expectedNewIds = new List<long>();
            using (var tx = new Transaction(doc, title))
            {
                Require(tx.Start() == TransactionStatus.Started, "Die Revit-Transaktion konnte nicht gestartet werden.");
                var failures = new LayerFailures(source.Id);
                tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetForcedModalHandling(true)
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(failures));
                try
                {
                    var names = new HashSet<string>(new FilteredElementCollector(doc).OfClass(sourceType.GetType())
                        .Cast<ElementType>().Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
                    foreach (var layer in layers)
                    {
                        var type = CreateType(sourceType, layer, names);
                        var candidate = create(layer, type);
                        expectedNewIds.Add(type.Id.Value);
                        expectedNewIds.Add(candidate.Host.Id.Value);
                        failures.Created.Add(candidate.Host.Id);
                        SetPlacementContext(source, candidate.Host);
                        candidates.Add(candidate);
                    }
                    doc.Regenerate();
                    Verify(source, original, candidates);
                    CommitCreationsOnly(doc, tx, expectedNewIds, failures);
                }
                finally
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        Require(tx.RollBack() == TransactionStatus.RolledBack, "Revit konnte die Transaktion nicht zurücksetzen.");
                }
            }
            // Commit may regenerate again or apply failure processing. The group still allows full rollback here.
            Verify(source, original, candidates);
            Require(group.Assimilate() == TransactionStatus.Committed, "Revit hat die Aktion nicht bestätigt.");
        }
        finally
        {
            if (group.GetStatus() == TransactionStatus.Started)
                Require(group.RollBack() == TransactionStatus.RolledBack, "Revit konnte die Aktion nicht zurücksetzen.");
        }
    }

    private static void CommitCreationsOnly(Document doc, Transaction tx, IReadOnlyList<long> expected, LayerFailures failures)
    {
        var application = doc.Application;
        bool observed = false;
        var added = new HashSet<long>();
        var modified = new HashSet<long>();
        var deleted = new HashSet<long>();
        void Observe(object? sender, DocumentChangedEventArgs args)
        {
            if (!doc.Equals(args.GetDocument())) return;
            observed = true;
            added.UnionWith(args.GetAddedElementIds().Select(id => id.Value));
            modified.UnionWith(args.GetModifiedElementIds().Select(id => id.Value));
            deleted.UnionWith(args.GetDeletedElementIds().Select(id => id.Value));
        }

        application.DocumentChanged += Observe;
        TransactionStatus status;
        try { status = tx.Commit(); }
        finally { application.DocumentChanged -= Observe; }
        Require(status == TransactionStatus.Committed,
            failures.Reason ?? $"Revit hat die Transaktion nicht bestätigt ({status}).");
        Require(observed && LayerCommitPolicy.IsCreationOnly(added, expected, modified, deleted),
            "Die Revit-Transaktion enthielt unerwartete Änderungen oder konnte nicht vollständig geprüft werden.");
    }

    private static void Verify(HostObject source, Solid original, IReadOnlyList<Candidate> candidates)
    {
        CheckNoJoinsOrCuts(source);
        MatchSolid(original, ReadSolid(source), "Das Original hat sich bei der Regenerierung verändert.");
        var solids = new List<Solid>();
        double volume = 0;
        foreach (var candidate in candidates)
        {
            candidate.Verify();
            CheckNoJoinsOrCuts(candidate.Host);
            Require(candidate.Host.DesignOption == null && candidate.Host.CreatedPhaseId == source.CreatedPhaseId &&
                candidate.Host.DemolishedPhaseId == source.DemolishedPhaseId && candidate.Host.WorksetId == source.WorksetId &&
                ReadInt(candidate.Host, BuiltInParameter.WALL_ATTR_ROOM_BOUNDING) == 0,
                "Phase, Bearbeitungsbereich oder Raumbegrenzung der Einzelschicht stimmen nicht.");
            var solid = ReadSolid(candidate.Host);
            double inside = IntersectionVolume(original, solid);
            Require(SameVolume(solid.Volume, inside), "Eine Einzelschicht liegt außerhalb der Originalgeometrie.");
            foreach (var previous in solids)
                Require(IntersectionVolume(previous, solid) <= VolumeAbsoluteTolerance,
                    "Einzelschichten überschneiden sich.");
            solids.Add(solid);
            volume += solid.Volume;
        }
        Require(SameVolume(original.Volume, volume), "Die Einzelschichten füllen die Originalgeometrie nicht vollständig aus.");
        if (source is Floor floor)
            VerifyFloorInterfaces(floor, candidates.Select(x => (Floor)x.Host).ToArray());
    }

    private static HostObjAttributes CreateType(HostObjAttributes sourceType, Layer layer, HashSet<string> names)
    {
        var materialName = layer.Material.Name;
        if (!NamingUtils.IsValidName(materialName))
            materialName = string.Concat(materialName.Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '_'));
        // Include the source type and sequence so repeated materials are distinguishable.
        var prefix = $"{sourceType.Name} - Schicht {layer.Number:D2} - {materialName}";
        var name = prefix;
        for (int suffix = 2; !names.Add(name); suffix++) name = $"{prefix} ({suffix})";
        Require(NamingUtils.IsValidName(name), $"Der vorgeschlagene Typname für Schicht {layer.Number} ist unzulässig.");
        var type = (HostObjAttributes)sourceType.Duplicate(name);
        using var single = CompoundStructure.CreateSingleLayerCompoundStructure(layer.Function, layer.Band.Width, layer.Material.Id);
        if (sourceType is FloorType) single.EndCap = EndCapCondition.NoEndCap;
        if (layer.Band.Shape == LayerShape.Variable) single.VariableLayerIndex = 0;
        Require(single.IsValid(sourceType.Document, out _, out _), $"Schicht {layer.Number} ist kein gültiger Revit-Einzelschichttyp.");
        type.SetCompoundStructure(single);
        VerifyType(type, layer);
        return type;
    }

    private static void VerifyType(HostObjAttributes type, Layer layer)
    {
        using var actual = type.GetCompoundStructure();
        Require(actual != null && actual.LayerCount == 1 && actual.GetMaterialId(0) == layer.Material.Id &&
            actual.GetLayerFunction(0) == layer.Function && Nearly(actual.GetLayerWidth(0), layer.Band.Width) &&
            actual.VariableLayerIndex == (layer.Band.Shape == LayerShape.Variable ? 0 : -1) &&
            (type is not FloorType || actual.EndCap == EndCapCondition.NoEndCap),
            $"Schicht {layer.Number}: Material, Funktion oder Dicke wurde nicht exakt übernommen.");
    }

    private static void SetPlacementContext(HostObject source, HostObject candidate)
    {
        if (source.Document.IsWorkshared && source.WorksetId != candidate.WorksetId)
            SetInt(candidate, BuiltInParameter.ELEM_PARTITION_PARAM, source.WorksetId.IntegerValue);
        if (source.CreatedPhaseId != candidate.CreatedPhaseId || source.DemolishedPhaseId != candidate.DemolishedPhaseId)
        {
            Require(candidate.ArePhasesModifiable(), "Die Phasen der Einzelschicht können nicht übernommen werden.");
            candidate.DemolishedPhaseId = ElementId.InvalidElementId;
            candidate.CreatedPhaseId = source.CreatedPhaseId;
            candidate.DemolishedPhaseId = source.DemolishedPhaseId;
        }
        SetInt(candidate, BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, 0);
    }

    private static void CheckNoJoinsOrCuts(HostObject host)
    {
        Require(JoinGeometryUtils.GetJoinedElements(host.Document, host).Count == 0 &&
            (!InstanceVoidCutUtils.CanBeCutWithVoid(host) || InstanceVoidCutUtils.GetCuttingVoidInstances(host).Count == 0) &&
            (!SolidSolidCutUtils.IsAllowedForSolidCut(host) || SolidSolidCutUtils.GetCuttingSolids(host).Count == 0),
            "Verbundene oder durch Fremdgeometrie geschnittene Elemente werden nicht unterstützt.");
        if (host is Wall { Location: LocationCurve location })
            for (int end = 0; end < 2; end++)
                Require(location.get_ElementsAtJoin(end).Cast<Element>().All(other => other.Id == host.Id),
                    "Wände mit verbundenen Enden werden nicht unterstützt.");
    }

    private static Solid ReadSolid(Element element)
    {
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
        var geometry = element.get_Geometry(options);
        var solids = geometry?.OfType<Solid>().Where(x => x.Faces.Size > 0 && x.Volume > VolumeAbsoluteTolerance).ToArray();
        Require(geometry != null && solids is { Length: 1 } && !geometry.Any(x => x is GeometryInstance or Mesh),
            $"Element {element.Id.Value}: kein eindeutig prüfbarer Revit-Volumenkörper.");
        return solids![0];
    }

    private static double IntersectionVolume(Solid a, Solid b)
    {
        using var common = BooleanOperationsUtils.ExecuteBooleanOperation(a, b, BooleanOperationsType.Intersect);
        return Math.Abs(common.Volume);
    }

    private static void MatchSolid(Solid expected, Solid actual, string reason)
    {
        Require(SameVolume(expected.Volume, actual.Volume), reason);
        var common = IntersectionVolume(expected, actual);
        Require(SameVolume(expected.Volume, common) && SameVolume(actual.Volume, common), reason);
    }

    private static bool Nearly(double x, double y) => Math.Abs(x - y) <= LengthTolerance;
    private static bool SameVolume(double x, double y) =>
        Math.Abs(x - y) <= Math.Max(VolumeAbsoluteTolerance, Math.Max(Math.Abs(x), Math.Abs(y)) * VolumeRelativeTolerance);
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new LayerSeparationException(reason);
    }

    private static Parameter ParameterOf(Element element, BuiltInParameter name, StorageType storage) =>
        element.get_Parameter(name) is { } p && p.StorageType == storage ? p :
            throw new LayerSeparationException($"Parameter {name} fehlt oder hat einen unerwarteten Typ.");
    private static double ReadDouble(Element e, BuiltInParameter p) => ParameterOf(e, p, StorageType.Double).AsDouble();
    private static int ReadInt(Element e, BuiltInParameter p) => ParameterOf(e, p, StorageType.Integer).AsInteger();
    private static ElementId ReadId(Element e, BuiltInParameter p) => ParameterOf(e, p, StorageType.ElementId).AsElementId();
    private static void SetInt(Element e, BuiltInParameter name, int value)
    {
        var p = ParameterOf(e, name, StorageType.Integer);
        Require(p.AsInteger() == value || (!p.IsReadOnly && p.Set(value)), $"Parameter {name} wurde nicht übernommen.");
    }
    private static void SetDouble(Element e, BuiltInParameter name, double value)
    {
        var p = ParameterOf(e, name, StorageType.Double);
        Require(Nearly(p.AsDouble(), value) || (!p.IsReadOnly && p.Set(value)), $"Parameter {name} wurde nicht übernommen.");
    }
    private static void SetId(Element e, BuiltInParameter name, ElementId value)
    {
        var p = ParameterOf(e, name, StorageType.ElementId);
        Require(p.AsElementId() == value || (!p.IsReadOnly && p.Set(value)), $"Parameter {name} wurde nicht übernommen.");
    }

    private sealed class LayerFailures(ElementId source) : IFailuresPreprocessor
    {
        public HashSet<ElementId> Created { get; } = [];
        public string? Reason { get; private set; }
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (var failure in accessor.GetFailureMessages())
            {
                var id = failure.GetFailureDefinitionId();
                var involved = failure.GetFailingElementIds().Concat(failure.GetAdditionalElementIds()).Distinct().ToArray();
                // The user explicitly accepted the original/created overlap, not overlaps involving other elements.
                if (failure.GetSeverity() == FailureSeverity.Warning &&
                    (id == BuiltInFailures.OverlapFailures.WallsOverlap || id == BuiltInFailures.OverlapFailures.FloorsOverlap) &&
                    involved.Contains(source) && involved.Any(Created.Contains) && involved.All(x => x == source || Created.Contains(x)))
                {
                    accessor.DeleteWarning(failure);
                    continue;
                }
                Reason = failure.GetDescriptionText();
                return FailureProcessingResult.ProceedWithRollBack;
            }
            return FailureProcessingResult.Continue;
        }
    }
}
