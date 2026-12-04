using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using System.IO;

namespace BIMassist.Core;

internal static partial class FamilyGeometryTools
{
    internal static bool CreateNewFamilyFromSelectedGeometry(UIApplication uiapp, Document target,
        IReadOnlyList<SelectedGeometryPart> parts, string familyName)
    {
        if (familyName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || familyName.EndsWith('.'))
            throw new InvalidOperationException("Bitte einen gültigen Familiennamen eingeben.");
        if (new FilteredElementCollector(target).OfClass(typeof(Family)).Cast<Family>()
            .Any(f => string.Equals(f.Name, familyName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Eine Familie mit diesem Namen existiert bereits. Sie wurde nicht ersetzt.");

        Document? familyDoc = OpenGeometryFamilyTemplate(uiapp);
        if (familyDoc == null)
            return false;
        string workingFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BIMassist", "Temp", Guid.NewGuid().ToString("N"));
        var forms = new List<(ElementId FormId, ElementId MaterialId)>();
        var meshShapes = new List<(ElementId ShapeId, ElementId ExpectedMaterialId, int ExpectedTriangleCount)>();
        var materialIds = new Dictionary<ElementId, ElementId>();
        int meshes = 0;
        int unsupportedMaterials = 0;
        bool closeAttempted = false;
        bool familyClosed = false;

        void CloseTemporaryFamily()
        {
            closeAttempted = true;
            string error = $"Die temporäre Familie konnte nicht geschlossen werden. Temporärer Ordner: {workingFolder}";
            try
            {
                familyClosed = !familyDoc.IsValidObject || familyDoc.Close(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(error, ex);
            }
            if (!familyClosed)
                throw new InvalidOperationException(error);
        }

        try
        {
            string typeName;
            using (var transaction = new Transaction(familyDoc, "Separate Volumenkörper erstellen"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Die Familientransaktion konnte nicht gestartet werden.");
                FamilyManager manager = familyDoc.FamilyManager;
                FamilyType type = manager.Types.Cast<FamilyType>().FirstOrDefault() ?? manager.NewType("Geometrie");
                manager.CurrentType = type;
                typeName = type.Name;

                foreach (SelectedGeometryPart part in parts)
                {
                    if (part.Geometry is Solid solid)
                    {
                        FreeFormElement form = FreeFormElement.Create(familyDoc, solid)
                            ?? throw new InvalidOperationException("Ein separater Volumenkörper konnte nicht erstellt werden.");
                        ElementId assignedMaterial = ElementId.InvalidElementId;
                        if (part.HasMixedMaterials || (part.SourceMaterialId != ElementId.InvalidElementId &&
                            !TrySetSelectedFormMaterial(target, familyDoc, form, part.SourceMaterialId, materialIds, out assignedMaterial)))
                            unsupportedMaterials++;
                        forms.Add((form.Id, assignedMaterial));
                    }
                    else if (part.Geometry is Mesh mesh)
                    {
                        ElementId localMaterialId = ElementId.InvalidElementId;
                        if (part.SourceMaterialId != ElementId.InvalidElementId &&
                            !TryGetOrCreateSelectedMaterial(target, familyDoc, part.SourceMaterialId, materialIds, out localMaterialId))
                            unsupportedMaterials++;
                        if (!TryCreateSelectedMeshShape(familyDoc, mesh, familyName + " Mesh-Fallback", localMaterialId,
                            out DirectShape? shape))
                            throw new InvalidOperationException("Ein Mesh konnte weder in separate Volumenkörper umgewandelt noch als DirectShape übernommen werden.");
                        meshShapes.Add((shape!.Id, localMaterialId, mesh.NumTriangles));
                        meshes++;
                    }
                }
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Die Geometrie wurde nicht in der Familie gespeichert.");
            }

            foreach (var (formId, materialId) in forms)
            {
                if (familyDoc.GetElement(formId) is not FreeFormElement { IsSolid: true } form)
                    throw new InvalidOperationException("Ein separater Volumenkörper fehlt nach dem Speichern der Geometrie.");
                if (materialId != ElementId.InvalidElementId &&
                    form.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM)?.AsElementId() != materialId)
                    unsupportedMaterials++;
            }
            foreach (var (shapeId, expectedMaterialId, expectedTriangleCount) in meshShapes)
            {
                if (familyDoc.GetElement(shapeId) is not DirectShape shape)
                    throw new InvalidOperationException("Ein Mesh-Fallback fehlt nach dem Speichern der Geometrie.");
                using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
                var storedMeshes = shape.get_Geometry(options)?.OfType<Mesh>().ToArray() ?? [];
                if (storedMeshes.Length == 0 || storedMeshes.Sum(mesh => mesh.NumTriangles) != expectedTriangleCount)
                    throw new InvalidOperationException("Das gespeicherte Mesh-Fallback enthält nicht alle ursprünglichen Dreiecke.");
                foreach (Mesh storedMesh in storedMeshes)
                {
                    ElementId actualMaterialId = storedMesh.MaterialElementId;
                    if (expectedMaterialId != ElementId.InvalidElementId && actualMaterialId != expectedMaterialId
                        || actualMaterialId != ElementId.InvalidElementId && familyDoc.GetElement(actualMaterialId) is not Material)
                        throw new InvalidOperationException("Das gespeicherte Mesh verweist auf ein Material außerhalb des Familiendokuments.");
                }
            }

            // Use the requested name before loading so a template's provisional name cannot replace another family.
            Directory.CreateDirectory(workingFolder);
            familyDoc.SaveAs(Path.Combine(workingFolder, familyName + ".rfa"));
            using (var group = new TransactionGroup(target, "Familie aus gewählten Geometrien erstellen"))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Die Projekttransaktionsgruppe konnte nicht gestartet werden.");
                try
                {
                    Family loaded = familyDoc.LoadFamily(target, new RefuseSelectedFamilyOverwrite())
                        ?? throw new InvalidOperationException("Die neue Familie konnte nicht geladen werden.");
                    if (!string.Equals(loaded.Name, familyName, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Die geladene Familie hat nicht den gewünschten Namen.");
                    if (!target.IsFamilyDocument)
                    {
                        using var placement = new Transaction(target, "Familie platzieren");
                        if (placement.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Die Platzierungstransaktion konnte nicht gestartet werden.");
                        FamilySymbol symbol = loaded.GetFamilySymbolIds().Select(target.GetElement).OfType<FamilySymbol>()
                            .FirstOrDefault(s => s.Name == typeName)
                            ?? throw new InvalidOperationException("Der erzeugte Familientyp konnte nicht geladen werden.");
                        if (!symbol.IsActive) symbol.Activate();
                        // Extracted solids already carry their model coordinates. A nonzero placement would shift all of them.
                        if (target.Create.NewFamilyInstance(XYZ.Zero, symbol, StructuralType.NonStructural) == null
                            || placement.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Die neue Familie konnte nicht platziert werden.");
                    }
                    CloseTemporaryFamily();
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Die neue Familie wurde nicht gespeichert.");
                }
                catch (Exception failure)
                {
                    try
                    {
                        if (group.GetStatus() == TransactionStatus.Started && group.RollBack() != TransactionStatus.RolledBack)
                            throw new InvalidOperationException("Revit hat die Rücknahme nicht bestätigt.");
                    }
                    catch (Exception rollbackFailure)
                    {
                        throw new AggregateException($"{failure.Message} Die Projektänderungen konnten nicht bestätigt zurückgenommen werden.",
                            failure, rollbackFailure);
                    }
                    throw;
                }
            }
        }
        catch (Exception failure) when (!closeAttempted)
        {
            // An earlier failure still owns the temporary document. Preserve both errors if cleanup also fails.
            try { CloseTemporaryFamily(); }
            catch (Exception closeFailure)
            {
                throw new AggregateException($"{failure.Message} {closeFailure.Message}", failure, closeFailure);
            }
            throw;
        }
        finally
        {
            if (familyClosed)
            {
                try { if (Directory.Exists(workingFolder)) Directory.Delete(workingFolder, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        var notes = new List<string>();
        if (meshes > 0)
            notes.Add($"{meshes} Mesh-Objekt(e) wurden als DirectShape übernommen und sind keine bearbeitbaren Volumenkörper.");
        if (unsupportedMaterials > 0)
            notes.Add($"Bei {unsupportedMaterials} Geometrieobjekt(en) konnte das Material nicht eindeutig im Familiendokument übernommen werden (z. B. unterschiedliche Flächenmaterialien oder nicht auflösbares Mesh-Material).");
        if (target.IsFamilyDocument)
            notes.Add("Die Familie wurde geladen, aber im Familien-Dokument nicht platziert.");
        if (notes.Count > 0)
            TaskDialog.Show("Neue Familie aus Geometrien", string.Join("\n", notes));
        return true;
    }

    private static bool TrySetSelectedFormMaterial(Document source, Document familyDoc, FreeFormElement form,
        ElementId sourceId, Dictionary<ElementId, ElementId> materialIds, out ElementId assignedId)
    {
        assignedId = ElementId.InvalidElementId;
        Parameter? parameter = form.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM);
        if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.ElementId)
            return false;
        if (!TryGetOrCreateSelectedMaterial(source, familyDoc, sourceId, materialIds, out ElementId localId))
            return false;
        parameter.Set(localId);
        if (parameter.AsElementId() != localId)
            return false;
        assignedId = localId;
        return true;
    }

    private static bool TryGetOrCreateSelectedMaterial(Document source, Document familyDoc, ElementId sourceId,
        Dictionary<ElementId, ElementId> materialIds, out ElementId localId)
    {
        localId = ElementId.InvalidElementId;
        if (materialIds.TryGetValue(sourceId, out ElementId cachedId))
            localId = cachedId;
        else
        {
            if (source.GetElement(sourceId) is not Material original)
                return false;
            Material local = new FilteredElementCollector(familyDoc).OfClass(typeof(Material)).Cast<Material>()
                .FirstOrDefault(material => string.Equals(material.Name, original.Name, StringComparison.OrdinalIgnoreCase))
                ?? (Material)familyDoc.GetElement(Material.Create(familyDoc, original.Name));
            // Element/asset IDs belong to their own documents. Keep the material name and basic graphics,
            // not foreign IDs or rendering/physical/thermal assets.
            local.Color = original.Color;
            local.Transparency = original.Transparency;
            local.Shininess = original.Shininess;
            local.Smoothness = original.Smoothness;
            local.UseRenderAppearanceForShading = false;
            materialIds.Add(sourceId, local.Id);
            localId = local.Id;
        }
        if (familyDoc.GetElement(localId) is not Material)
            return false;
        return true;
    }

    private static bool TryCreateSelectedMeshShape(Document familyDoc, Mesh sourceMesh, string name,
        ElementId localMaterialId, out DirectShape? directShape)
    {
        directShape = null;
        try
        {
            if (sourceMesh.NumTriangles <= 0 || localMaterialId != ElementId.InvalidElementId
                && familyDoc.GetElement(localMaterialId) is not Material)
                return false;
            var builder = new TessellatedShapeBuilder
            {
                Target = TessellatedShapeBuilderTarget.Mesh,
                Fallback = TessellatedShapeBuilderFallback.Salvage,
                GraphicsStyleId = ElementId.InvalidElementId
            };
            builder.OpenConnectedFaceSet(false);
            for (int i = 0; i < sourceMesh.NumTriangles; i++)
            {
                MeshTriangle triangle = sourceMesh.get_Triangle(i);
                var face = new TessellatedFace(new List<XYZ>
                {
                    triangle.get_Vertex(0), triangle.get_Vertex(1), triangle.get_Vertex(2)
                }, localMaterialId);
                if (!builder.DoesFaceHaveEnoughLoopsAndVertices(face))
                    return false;
                builder.AddFace(face);
            }
            builder.CloseConnectedFaceSet();
            builder.Build();
            var buildResult = builder.GetBuildResult();
            if (buildResult.HasInvalidData)
                return false;
            var geometry = buildResult.GetGeometricalObjects();
            var meshes = geometry.OfType<Mesh>().ToArray();
            if (meshes.Length == 0 || geometry.Count != meshes.Length
                || meshes.Sum(mesh => mesh.NumTriangles) != sourceMesh.NumTriangles
                || meshes.Any(mesh => mesh.MaterialElementId != ElementId.InvalidElementId
                    && familyDoc.GetElement(mesh.MaterialElementId) is not Material)
                || localMaterialId != ElementId.InvalidElementId && meshes.Any(mesh => mesh.MaterialElementId != localMaterialId))
                return false;

            directShape = DirectShape.CreateElement(familyDoc, new ElementId(BuiltInCategory.OST_GenericModel));
            directShape.Name = string.IsNullOrWhiteSpace(name) ? "BIMassist Mesh-Fallback" : name;
            directShape.ApplicationId = "BIMassist";
            directShape.ApplicationDataId = Guid.NewGuid().ToString();
            directShape.SetShape(meshes.Cast<GeometryObject>().ToList());
            return true;
        }
        catch
        {
            directShape = null;
            return false;
        }
    }

    private sealed class RefuseSelectedFamilyOverwrite : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = false;
            return false;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source,
            out bool overwriteParameterValues)
        {
            source = FamilySource.Project;
            overwriteParameterValues = false;
            return false;
        }
    }
}
