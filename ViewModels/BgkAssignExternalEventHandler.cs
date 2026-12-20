using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Ava.Revit;
using BIMassist.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BIMassist
{
    public enum AssignMode
    {
        ProjectSelection,
        ActiveFamilyDoc
    }

    public class BgkAssignRequest
    {
        public AssignMode Mode { get; set; }
        public Document TargetDocument { get; set; }
        public List<ElementId> ElementIds { get; set; }
        public string BgkKey { get; set; }
        public string BgkDescription { get; set; }
        public string TypNummer { get; set; }
        public string Typbeschreibung { get; set; }
        public bool BestaetigungBGKZUweisung { get; set; }
        public bool FamilyAutoSave { get; set; }
        // AVA writes project types; the BGK Manager retains family editing.
        public bool AvaProjectTypeOnly { get; set; }
    }

    public class BgkAssignExternalEventHandler : IExternalEventHandler
    {
        private BgkAssignRequest _req;

        public Action<string>? Report { get; set; }
        internal Func<bool>? CanContinue { get; set; }
        internal bool HasPendingProjectWrite { get; private set; }

        public bool TrySetRequest(BgkAssignRequest req)
        {
            if (_req != null || HasPendingProjectWrite || (req.AvaProjectTypeOnly && AvaIdlingSubscription.IsStopping)) return false;
            _req = req;
            return true;
        }

        public void CancelRequest(BgkAssignRequest req)
        {
            if (ReferenceEquals(_req, req)) _req = null;
        }

        public string GetName() => "BIMassist – BGK zuweisen";

        public void Execute(UIApplication app)
        {
            if (_req == null) return;

            if (_req.AvaProjectTypeOnly && AvaIdlingSubscription.IsStopping) { CancelRequest(_req); return; }
            UIDocument uidoc = app.ActiveUIDocument;
            Document doc = uidoc?.Document;
            if (CanContinue?.Invoke() == false || doc == null || _req.TargetDocument == null || !_req.TargetDocument.IsValidObject
                || !_req.TargetDocument.Equals(doc))
            {
                Report?.Invoke("Das aktive Dokument wurde gewechselt. Keine BGK-Daten übertragen.");
                _req = null;
                return;
            }

            try
            {
                int assigned;
                if (_req.Mode == AssignMode.ActiveFamilyDoc && doc.IsFamilyDocument)
                {
                    AssignInActiveFamilyDoc(app, doc);
                    assigned = 1;
                }
                else if (_req.Mode == AssignMode.ProjectSelection && !doc.IsFamilyDocument)
                {
                    var ids = _req.ElementIds ?? new List<ElementId>();
                    if (ids.Count == 0)
                    {
                        ids = uidoc.Selection.GetElementIds().ToList();
                        if (ids.Count == 0)
                            ids = uidoc.Selection.PickObjects(Autodesk.Revit.UI.Selection.ObjectType.Element,
                                "Elemente für BGK-Übertragung wählen und mit ENTER bestätigen")
                                .Select(reference => reference.ElementId).Distinct().ToList();
                    }
                    if (_req.AvaProjectTypeOnly && AvaIdlingSubscription.IsStopping) return;
                    if (CanContinue?.Invoke() == false || !doc.IsValidObject || !doc.Equals(app.ActiveUIDocument?.Document))
                        throw new InvalidOperationException("Das aktive Revit-Projekt hat sich während der Auswahl geändert.");
                    if (_req.AvaProjectTypeOnly && ids.Count > 0)
                    {
                        AssignAvaProjectTypes(app, doc, ids);
                        return;
                    }
                    assigned = AssignInProjectSelection(doc, ids);
                }
                else throw new InvalidOperationException("BGK-Übertragung im aktuellen Dokumentmodus nicht möglich.");

                if (assigned == 0)
                    Report?.Invoke("Keine gültigen Elemente gefunden – keine BGK-Daten übertragen.");
                else
                {
                    Report?.Invoke(_req.Mode == AssignMode.ActiveFamilyDoc
                        ? "BGK-Familientypwerte gespeichert und geprüft."
                        : $"BGK-Daten auf {assigned} Element(e) übertragen.");
                    if (_req.BestaetigungBGKZUweisung)
                        TaskDialog.Show("BGK zuweisen", $"Die Zuweisung auf {assigned} Element(e) wurde durchgeführt.");
                }
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                Report?.Invoke("Auswahl abgebrochen – keine BGK-Daten übertragen.");
            }
            catch (Exception ex)
            {
                Report?.Invoke("BGK-Übertragung fehlgeschlagen (ggf. teilweise): " + ex.Message);
            }
            finally
            {
                _req = null; // Request consumed
            }
        }

        #region Implementation

        private void AssignAvaProjectTypes(UIApplication app, Document document, IList<ElementId> selection)
        {
            if (string.IsNullOrWhiteSpace(_req.BgkKey))
                throw new InvalidOperationException("Der BGK-Schlüssel ist leer; keine Zuweisung vorgenommen.");
            var values = new List<(BuiltInParameter Id, string Name, string Value)>
            {
                (BuiltInParameter.ASSEMBLY_CODE, "Baugruppencode", string.IsNullOrEmpty(_req.BgkDescription)
                    ? _req.BgkKey : $"{_req.BgkKey} {_req.BgkDescription}"),
                (BuiltInParameter.ALL_MODEL_TYPE_COMMENTS, "Typkommentare", _req.TypNummer ?? string.Empty)
            };
            var typeDescription = _req.Typbeschreibung;
            if (!string.IsNullOrWhiteSpace(typeDescription))
                values.Add((BuiltInParameter.ALL_MODEL_DESCRIPTION, "Beschreibung", typeDescription));
            var ids = selection.Distinct().ToArray();
            var types = new HashSet<ElementId>();
            foreach (var id in ids)
            {
                var element = document.GetElement(id)
                    ?? throw new InvalidOperationException($"Das ausgewählte Element {id} ist nicht mehr im Projekt vorhanden.");
                if ((element as FamilyInstance)?.Symbol?.Family?.IsInPlace == true)
                    throw new InvalidOperationException($"Projektfamilie (In-Place) {id}: BGK-Zuweisung über AVA wird nicht unterstützt.");
                var typeId = element.GetTypeId();
                if (types.Add(typeId))
                {
                    var type = GetType(typeId);
                    foreach (var (parameterId, name, _) in values)
                    {
                        var parameter = type.get_Parameter(parameterId);
                        if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String)
                            throw new InvalidOperationException($"Der Projekttypparameter '{name}' ist an Typ {typeId} nicht bearbeitbar.");
                    }
                }
            }

            var answer = new TaskDialog("AVA – BGK zuweisen")
            {
                MainInstruction = "BGK-Daten den ausgewählten Projekttypen zuweisen?",
                MainContent = $"Betroffene Projekttypen: {types.Count}\n\nDie Werte gelten für alle Instanzen dieser Typen.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No
            }.Show();
            if (AvaIdlingSubscription.IsStopping) return;
            if (answer != TaskDialogResult.Yes)
                throw new InvalidOperationException("BGK-Zuweisung abgebrochen. Keine Daten geändert.");
            if (CanContinue?.Invoke() == false || !document.IsValidObject
                || !document.Equals(app.ActiveUIDocument?.Document)
                || !_req.TargetDocument.Equals(app.ActiveUIDocument?.Document))
                throw new InvalidOperationException("Das aktive Revit-Projekt hat sich während der Bestätigung geändert.");

            Transaction? transaction = null;
            var terminal = TransactionStatus.Uninitialized;
            string? failure = null;
            var ready = false;
            // This delegate owns the local transaction even after AVA drops the handler.
            // Register before Start, so shutdown can detach and retain it without recovery.
            AvaIdlingSubscription? idling = null;
            idling = new AvaIdlingSubscription(app, OnIdling);
            HasPendingProjectWrite = true;
            try
            {
                transaction = new Transaction(document, "AVA – BGK zuweisen");
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit konnte die BGK-Transaktion nicht starten.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
                foreach (var typeId in types)
                {
                    var type = GetType(typeId);
                    foreach (var (parameterId, name, value) in values)
                        SetString(type.get_Parameter(parameterId), value, $"{name} (Typ {typeId})");
                }
                VerifyValues("vor dem Commit");
                transaction.Commit();
            }
            catch (Exception ex) { failure = ex.Message; }

            Complete();
            if (!AvaIdlingSubscription.IsStopping && HasPendingProjectWrite)
                Report?.Invoke("BGK-Zuweisung noch nicht bestätigt; Revit verarbeitet die Transaktion.");

            ElementType GetType(ElementId id) => document.GetElement(id) as ElementType
                ?? throw new InvalidOperationException($"Der Projekttyp {id} ist nicht mehr vorhanden.");

            void VerifyValues(string phase)
            {
                foreach (var id in types)
                {
                    var type = GetType(id);
                    foreach (var (parameterId, name, value) in values)
                    {
                        var parameter = type.get_Parameter(parameterId);
                        if (parameter == null || parameter.StorageType != StorageType.String
                            || !string.Equals(parameter.AsString() ?? string.Empty, value, StringComparison.Ordinal))
                            throw new InvalidOperationException($"Der Projekttypparameter '{name}' (Typ {id}) enthält {phase} nicht den zugewiesenen Wert.");
                    }
                }
            }

            void OnIdling(object? sender, IdlingEventArgs args) { if (ready) Complete(); }

            void Complete()
            {
                if (AvaIdlingSubscription.IsStopping) return;
                ready = false;
                try
                {
                    if (transaction is { } current)
                    {
                        var recovery = X31ReviewTransactionRecovery.Resolve(current.GetStatus, current.RollBack,
                            TransactionStatus.Started, TransactionStatus.Pending,
                            s => s is TransactionStatus.Uninitialized or TransactionStatus.Committed or TransactionStatus.RolledBack);
                        if (AvaIdlingSubscription.IsStopping || !recovery.CanDispose) return;
                        terminal = recovery.Status;
                        current.Dispose();
                        transaction = null;
                    }
                    if (AvaIdlingSubscription.IsStopping || idling?.TryDetach() != true) return;
                    HasPendingProjectWrite = false;
                    if (terminal != TransactionStatus.Committed)
                        Report?.Invoke("BGK-Typwerte nicht gespeichert: " + (failure ?? "Revit hat die Transaktion zurückgenommen."));
                    else
                    {
                        VerifyValues("nach dem Commit");
                        Report?.Invoke($"BGK-Daten für {ids.Length} Element(e) an {types.Count} Projekttyp(en) gespeichert und geprüft. Die Werte gelten für alle Instanzen dieser Typen.");
                    }
                }
                catch (Exception ex) { Report?.Invoke("BGK-Zuweisung nicht vollständig bestätigt: " + ex.Message); }
                finally { ready = HasPendingProjectWrite; }
            }
        }

        private int AssignInProjectSelection(Document doc, IList<ElementId> elementIds)
        {
            int assigned = 0;
            foreach (var id in elementIds.Distinct())
            {
                Element el = doc.GetElement(id);
                if (el == null) continue;

                // If family instance -> write in editable family
                var fam = (el as FamilyInstance)?.Symbol?.Family;
                if (fam != null && fam.IsEditable)
                {
                    WriteInEditableFamily(el, doc);
                    assigned++;
                }
                else
                {
                    if (WriteOnTypeParameters(el, doc)) assigned++;
                }
            }
            return assigned;
        }

        private bool WriteOnTypeParameters(Element selEl, Document dc)
        {
            var elTyp = dc.GetElement(selEl.GetTypeId()) as ElementType;
            if (elTyp == null) return false;

            var paramTypenmarkierung = elTyp.get_Parameter(BuiltInParameter.ASSEMBLY_CODE);
            var paramTypModell = elTyp.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS);
            var paramTypbeschreibung = elTyp.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);

            using (Transaction tx = new Transaction(dc, "BGK und Typenmarkierung zuweisen"))
            {
                tx.Start();

                SetString(paramTypenmarkierung, $"{_req.BgkKey} {_req.BgkDescription}", "Baugruppencode");
                SetString(paramTypModell, _req.TypNummer, "Typkommentare");
                SetString(paramTypbeschreibung, _req.Typbeschreibung, "Beschreibung");

                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit hat die BGK-Typwerte nicht gespeichert.");
            }
            return true;
        }

        private static void SetString(Parameter? parameter, string value, string name)
        {
            value ??= string.Empty;
            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String
                || (!string.Equals(parameter.AsString() ?? string.Empty, value, StringComparison.Ordinal)
                    && !parameter.Set(value)))
                throw new InvalidOperationException($"Der Typparameter '{name}' konnte nicht beschrieben werden.");
        }

        private static void SetFamilyString(FamilyManager manager, FamilyParameter parameter, string value, string name)
        {
            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String)
                throw new InvalidOperationException($"Der Familientypparameter '{name}' ist nicht bearbeitbar.");
            manager.Set(parameter, value ?? string.Empty);
        }

        private void WriteInEditableFamily(Element selectedElement, Document projectDoc)
        {
            var famIns = selectedElement as FamilyInstance;
            if (famIns == null) throw new InvalidOperationException("Das ausgewählte Element ist keine ladbare Familie.");

            Document famDoc = projectDoc.EditFamily(famIns.Symbol.Family);
            if (famDoc == null) throw new InvalidOperationException("Revit konnte die ausgewählte Familie nicht bearbeiten.");

            try
            {
                FamilyManager famManager = famDoc.FamilyManager;

                // activate matching FamilyType by name
                var elTyp = projectDoc.GetElement(selectedElement.GetTypeId()) as ElementType;
                if (elTyp == null) throw new InvalidOperationException("Der Familientyp wurde nicht gefunden.");

                using (Transaction tx = new Transaction(famDoc, "BGK-Parameter verifizieren und zuweisen"))
                {
                    tx.Start();

                    bool foundType = false;
                    foreach (FamilyType t in famManager.Types)
                        if (t.Name == elTyp.Name)
                        {
                            famManager.CurrentType = t;
                            foundType = true;
                            break;
                        }
                    if (!foundType)
                        throw new InvalidOperationException("Der gewählte Typ fehlt im Familiendokument.");

                    var parameterBGK = famManager.get_Parameter(BuiltInParameter.ASSEMBLY_CODE);
                    var paramTypnummer = famManager.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS);
                    var paramDesc = famManager.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);

                    SetFamilyString(famManager, parameterBGK, $"{_req.BgkKey} {_req.BgkDescription}", "Baugruppencode");
                    SetFamilyString(famManager, paramTypnummer, _req.TypNummer, "Typkommentare");
                    SetFamilyString(famManager, paramDesc, _req.Typbeschreibung, "Beschreibung");

                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit hat die BGK-Familientypwerte nicht gespeichert.");
                }

                if (_req.FamilyAutoSave && !string.IsNullOrEmpty(famDoc.PathName))
                    famDoc.Save();

                // reload family
                if (famDoc.LoadFamily(projectDoc, new JtFamilyLoadOptions()) == null)
                    throw new InvalidOperationException("Die Familie konnte nicht ins Projekt zurückgeladen werden.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("BGK-Übertragung in die Familie fehlgeschlagen: " + ex.Message, ex);
            }
            finally
            {
                famDoc.Close(false);
            }
        }

        private void AssignInActiveFamilyDoc(UIApplication app, Document famDoc)
        {
            FamilyManager famManager = famDoc.FamilyManager;
            if (famManager == null) throw new InvalidOperationException("Kein Familienmanager im aktiven Dokument.");

            FamilyType currentType = famManager.CurrentType
                ?? throw new InvalidOperationException("Kein aktueller Familientyp für die BGK-Daten vorhanden.");
            if (!famManager.Types.Cast<FamilyType>().Any(type => type.Equals(currentType)))
                throw new InvalidOperationException("Der aktuelle Familientyp ist nicht mehr in der Familie vorhanden.");

            var parameterBGK = famManager.get_Parameter(BuiltInParameter.ASSEMBLY_CODE);
            var paramTypnummer = famManager.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS);
            var paramDesc = famManager.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
            ValidateFamilyString(parameterBGK, "Baugruppencode");
            ValidateFamilyString(paramTypnummer, "Typkommentare");
            bool setDescription = !string.IsNullOrWhiteSpace(_req.Typbeschreibung);
            if (new TaskDialog("BGK-Familientyp zuweisen")
            {
                MainInstruction = "BGK-Daten dem aktuellen Familientyp zuweisen?",
                MainContent = $"Familientyp: {currentType.Name}\n\nBaugruppencode, Typnummer und eine angegebene Beschreibung werden geändert.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No
            }.Show() != TaskDialogResult.Yes)
                throw new InvalidOperationException("BGK-Zuweisung abgebrochen. Keine Daten geändert.");
            if (!famDoc.IsValidObject || !famDoc.Equals(app.ActiveUIDocument?.Document))
                throw new InvalidOperationException("Das aktive Dokument wurde während der Bestätigung gewechselt. Keine BGK-Daten geändert.");
            if (!famManager.CurrentType.Equals(currentType))
                throw new InvalidOperationException("Der aktuelle Familientyp hat sich während der Bestätigung geändert.");
            if (setDescription) ValidateFamilyString(paramDesc, "Beschreibung");

            using (Transaction tx = new Transaction(famDoc, "BGK-Parameter verifizieren und zuweisen"))
            {
                if (tx.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit konnte die BGK-Familientransaktion nicht starten.");
                if (!famDoc.IsValidObject || !famDoc.Equals(app.ActiveUIDocument?.Document))
                    throw new InvalidOperationException("Das aktive Dokument hat sich vor dem Schreiben geändert.");
                if (!ReferenceEquals(famManager.CurrentType, currentType) && !famManager.CurrentType.Equals(currentType))
                    throw new InvalidOperationException("Der aktuelle Familientyp hat sich geändert.");

                SetFamilyString(famManager, parameterBGK, $"{_req.BgkKey} {_req.BgkDescription}", "Baugruppencode");
                SetFamilyString(famManager, paramTypnummer, _req.TypNummer, "Typkommentare");
                if (setDescription)
                    SetFamilyString(famManager, paramDesc, _req.Typbeschreibung, "Beschreibung");
                VerifyFamilyString(currentType, parameterBGK, $"{_req.BgkKey} {_req.BgkDescription}", "Baugruppencode");
                VerifyFamilyString(currentType, paramTypnummer, _req.TypNummer, "Typkommentare");
                if (setDescription)
                    VerifyFamilyString(currentType, paramDesc, _req.Typbeschreibung, "Beschreibung");

                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit hat die BGK-Familientypwerte nicht gespeichert.");
                if (!currentType.Equals(famManager.CurrentType))
                    throw new InvalidOperationException("Der aktuelle Familientyp hat sich nach der Zuweisung geändert.");
                VerifyFamilyString(currentType, parameterBGK, $"{_req.BgkKey} {_req.BgkDescription}", "Baugruppencode");
                VerifyFamilyString(currentType, paramTypnummer, _req.TypNummer, "Typkommentare");
                if (setDescription)
                    VerifyFamilyString(currentType, paramDesc, _req.Typbeschreibung, "Beschreibung");
            }

            static void ValidateFamilyString(FamilyParameter parameter, string name)
            {
                if (parameter == null || parameter.IsReadOnly || parameter.IsDeterminedByFormula
                    || parameter.IsInstance || parameter.StorageType != StorageType.String)
                    throw new InvalidOperationException($"Der Familientypparameter '{name}' ist nicht bearbeitbar.");
            }

            static void VerifyFamilyString(FamilyType type, FamilyParameter parameter, string value, string name)
            {
                if (!string.Equals(type.AsString(parameter) ?? string.Empty, value ?? string.Empty, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Der Familientypparameter '{name}' enthält nach dem Schreiben nicht den erwarteten Wert.");
            }
        }

        #endregion
    }
}
