using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using BIMassist.Core;

namespace BIMassist.Services;

/// <summary>API-context only. A dedicated immutable schema; IDs are 64-bit scalar values, not API handles.</summary>
internal sealed class TemporaryViewSnapshotStore
{
    internal static readonly Guid SchemaId = new("91f5ddaa-a38b-4ded-a33a-927eac0f6c28");
    private const string SchemaName = "BIMassist_TemporaryVisibleElements_V1";
    private static readonly string[] Fields = { "Name", "Revision", "ElementIdsJson" };

    private static Schema? GetSchema(bool create)
    {
        var schema = Schema.Lookup(SchemaId);
        if (schema == null && create)
        {
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName(SchemaName);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            foreach (var field in Fields) builder.AddSimpleField(field, typeof(string));
            schema = builder.Finish();
        }
        if (schema != null && (schema.SchemaName != SchemaName || schema.ListFields().Count != Fields.Length
            || Fields.Any(name => schema.GetField(name) is not { ValueType: var type, ContainerType: ContainerType.Simple } || type != typeof(string))))
            throw new InvalidDataException("Das Schema der temporären Ansichten ist inkompatibel.");
        return schema;
    }

    internal IReadOnlyList<TemporaryViewSnapshot> Load(Document document)
    {
        var schema = GetSchema(false);
        if (schema == null) return Array.Empty<TemporaryViewSnapshot>();
        using var collector = new FilteredElementCollector(document).OfClass(typeof(DataStorage));
        var rows = new List<TemporaryViewSnapshot>();
        foreach (var storage in collector.Cast<DataStorage>())
        {
            if (!storage.GetEntitySchemaGuids().Contains(SchemaId)) continue;
            var entity = storage.GetEntity(schema);
            if (!entity.IsValid()) throw new InvalidDataException("Ein Snapshot ist beschädigt. Keine Änderung ausgeführt.");
            var name = entity.Get<string>("Name");
            var revision = entity.Get<string>("Revision");
            var ids = JsonSerializer.Deserialize<long[]>(entity.Get<string>("ElementIdsJson"));
            if (string.IsNullOrWhiteSpace(name) || !Guid.TryParse(revision, out _) || ids == null || ids.Any(id => id <= 0))
                throw new InvalidDataException("Ein Snapshot enthält ungültige Daten. Keine Änderung ausgeführt.");
            rows.Add(new TemporaryViewSnapshot(storage.Id.Value, storage.UniqueId, revision, name, ids));
        }
        if (rows.GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new InvalidDataException("Mehrdeutige Snapshot-Namen. Keine Änderung ausgeführt.");
        return rows;
    }

    internal TemporaryViewSnapshot Resolve(Document document, TemporaryViewSnapshot expected)
    {
        var row = Load(document).SingleOrDefault(item => item.StorageId == expected.StorageId && item.StorageUniqueId == expected.StorageUniqueId);
        if (row == null || row.Revision != expected.Revision)
            throw new InvalidOperationException("Der Eintrag wurde gelöscht oder geändert. Bitte Liste aktualisieren.");
        return row;
    }

    internal View ActiveView(Document document)
    {
        var view = document.ActiveView;
        if (view == null || view.IsTemplate || !view.CanUseTemporaryVisibilityModes()
            || !FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            throw new InvalidOperationException("Bitte eine grafische Ansicht mit temporärer Sichtbarkeit aktivieren (keine Vorlage, Liste oder Planansicht). ");
        return view;
    }

    internal long[] Capture(Document document)
    {
        var view = ActiveView(document);
        using var collector = new FilteredElementCollector(document, view.Id).WhereElementIsNotElementType();
        bool temporary = view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
        return collector.ToElementIds()
            .Where(id => id.Value > 0 && (!temporary || view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, id)))
            .Select(id => id.Value).Distinct().OrderBy(id => id).ToArray();
    }

    internal TemporaryViewSnapshot Save(Document document, string name, IEnumerable<long> ids, TemporaryViewSnapshot? replace)
    {
        RequireTransaction(document);
        name = name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Bitte einen Namen eingeben.");
        var values = ids.Distinct().OrderBy(id => id).ToArray();
        if (values.Length == 0 || values.Any(id => id <= 0))
            throw new InvalidOperationException("Keine sichtbaren Elemente gefunden. Ein leerer Snapshot wird nicht gespeichert oder überschrieben.");
        var rows = Load(document);
        if (replace != null) Resolve(document, replace);
        if (rows.Any(row => row.StorageId != replace?.StorageId && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Dieser Name existiert bereits. Bitte explizit Überschreiben verwenden.");
        var schema = GetSchema(true)!;
        var storage = replace == null ? DataStorage.Create(document) : document.GetElement(new ElementId(replace.StorageId)) as DataStorage ?? throw new InvalidOperationException("Snapshot-Speicher fehlt.");
        var entity = new Entity(schema);
        var revision = Guid.NewGuid().ToString("D");
        entity.Set("Name", name); entity.Set("Revision", revision);
        entity.Set("ElementIdsJson", JsonSerializer.Serialize(values));
        storage.SetEntity(entity);
        var result = new TemporaryViewSnapshot(storage.Id.Value, storage.UniqueId, revision, name, values);
        Verify(document, result);
        return result;
    }

    internal TemporaryViewSnapshot Rename(Document document, TemporaryViewSnapshot expected, string name)
    {
        RequireTransaction(document);
        var current = Resolve(document, expected);
        // Unlike Replace, rename must also work for a legacy empty snapshot.
        name = name.Trim();
        if (name.Length == 0 || Load(document).Any(row => row.StorageId != current.StorageId && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Der Name ist leer oder bereits vergeben.");
        var storage = document.GetElement(new ElementId(current.StorageId)) as DataStorage ?? throw new InvalidOperationException("Snapshot-Speicher fehlt.");
        var entity = storage.GetEntity(GetSchema(false)!);
        var revision = Guid.NewGuid().ToString("D");
        entity.Set("Name", name); entity.Set("Revision", revision); storage.SetEntity(entity);
        var result = new TemporaryViewSnapshot(current.StorageId, current.StorageUniqueId, revision, name, current.ElementIds);
        Verify(document, result); return result;
    }

    internal void Delete(Document document, TemporaryViewSnapshot expected)
    {
        RequireTransaction(document); Resolve(document, expected);
        document.Delete(new ElementId(expected.StorageId));
        VerifyDeleted(document, expected);
    }

    internal void Verify(Document document, TemporaryViewSnapshot expected)
    {
        var actual = Resolve(document, expected);
        if (actual.Name != expected.Name || !actual.ElementIds.SequenceEqual(expected.ElementIds))
            throw new InvalidDataException("Snapshot-Rückleseprüfung fehlgeschlagen.");
    }
    internal void VerifyDeleted(Document document, TemporaryViewSnapshot expected)
    {
        if (Load(document).Any(row => row.StorageUniqueId == expected.StorageUniqueId))
            throw new InvalidDataException("Löschung nicht bestätigt.");
    }
    private static void RequireTransaction(Document document)
    {
        if (!document.IsModifiable) throw new InvalidOperationException("Keine aktive Revit-Transaktion.");
    }
}
