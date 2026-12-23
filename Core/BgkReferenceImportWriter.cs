using Autodesk.Revit.DB;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;

namespace BIMassist.Core;

internal sealed class BgkReferenceImportWriter
{
    private Transaction? transaction;
    private Document? target;
    private (ElementId Id, BgkFieldUpdate Update)[] expected = [];
    private bool commitAccepted, checkedOutcome;
    internal bool IsBusy => transaction != null;
    internal Action? Committed { get; set; }
    internal Action<string>? Unconfirmed { get; set; }
    internal Action<string>? Report { get; set; }
    internal string? LastError { get; private set; }

    internal static (string FamilyName, string TypeName) Key(ElementType type) =>
        ((type as FamilySymbol)?.Family?.Name ?? type.FamilyName, type.Name);

    internal static Parameter? TextParameter(ElementType type, BgkTypeField field)
    {
        var id = field switch
        {
            BgkTypeField.Code => BuiltInParameter.ASSEMBLY_CODE,
            BgkTypeField.TypeNumber => BuiltInParameter.ALL_MODEL_TYPE_COMMENTS,
            BgkTypeField.TypeDescription => BuiltInParameter.ALL_MODEL_DESCRIPTION,
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
        var parameter = type.get_Parameter(id);
        return parameter is { StorageType: StorageType.String }
            && parameter.Definition.GetDataType().Equals(SpecTypeId.String.Text) ? parameter : null;
    }

    internal static string FieldName(BgkTypeField field) => field switch
    {
        BgkTypeField.Code => "Baugruppencode",
        BgkTypeField.TypeNumber => "Typnummer (Typkommentare)",
        BgkTypeField.TypeDescription => "Beschreibung",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal bool Write(Document target, IReadOnlyList<ElementType> types, IReadOnlyList<BgkTransferDecision> plan)
    {
        if (IsBusy) throw new InvalidOperationException("Die vorherige BGK-Transaktion ist noch nicht abgeschlossen.");
        if (!target.IsValidObject || target.IsFamilyDocument || target.IsReadOnly || target.IsModifiable)
            throw new InvalidOperationException("Die BGK-Übernahme benötigt ein gültiges, beschreibbares Revit-Projekt ohne laufende Transaktion.");
        this.target = target;
        LastError = null; commitAccepted = false; checkedOutcome = false;
        var targetTypes = types.ToLookup(Key);
        expected = plan.Where(x => x.Status == BgkTransferStatus.Copy).SelectMany(decision =>
        {
            var type = targetTypes[(decision.Target.FamilyName, decision.Target.TypeName)].Single();
            return decision.Updates.Select(update => (type.Id, update));
        }).ToArray();
        transaction = new Transaction(target, "BGK aus Referenzprojekt übernehmen");
        try
        {
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Die BGK-Transaktion konnte nicht gestartet werden.");
            transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
            foreach (var entry in expected)
            {
                var field = FieldName(entry.Update.Field);
                var parameter = target.GetElement(entry.Id) is ElementType type ? TextParameter(type, entry.Update.Field) : null;
                if (parameter is not { IsReadOnly: false })
                    throw new InvalidOperationException($"{field} am Typ {entry.Id.Value} ist nicht mehr beschreibbar.");
                if (!parameter.Set(entry.Update.Value))
                    throw new InvalidOperationException($"{field} am Typ {entry.Id.Value} konnte nicht gesetzt werden.");
            }
            var status = transaction.Commit();
            commitAccepted = status is TransactionStatus.Committed or TransactionStatus.Pending;
            if (!commitAccepted) throw new InvalidOperationException("Revit hat die BGK-Transaktion nicht übernommen.");
        }
        finally { Resolve(); }
        if (LastError != null) throw new InvalidOperationException(LastError);
        return !IsBusy;
    }

    /// <summary>Called only from Execute/Idling; reuse the existing tested terminal-recovery policy.</summary>
    internal void Resolve()
    {
        var current = transaction;
        if (AvaIdlingSubscription.IsStopping || current == null) return;
        var recovery = X31ReviewTransactionRecovery.Resolve(current.GetStatus, current.RollBack,
            TransactionStatus.Started, TransactionStatus.Pending,
            status => status is TransactionStatus.Committed or TransactionStatus.RolledBack or TransactionStatus.Uninitialized);
        if (AvaIdlingSubscription.IsStopping) return;
        if (!recovery.CanDispose)
        {
            Notify("BGK-Transaktion noch nicht bestätigt; die Sitzung bleibt zur Wiederherstellung erhalten."
                + (recovery.Error == null ? "" : " " + recovery.Error.Message));
            return;
        }
        if (!checkedOutcome)
        {
            checkedOutcome = true;
            try
            {
                if (recovery.Status != TransactionStatus.Committed || !commitAccepted)
                    throw new InvalidOperationException("Revit hat die BGK-Transaktion nicht übernommen.");
                foreach (var entry in expected)
                {
                    var readback = target!.GetElement(entry.Id) is ElementType type ? TextParameter(type, entry.Update.Field)?.AsString() : null;
                    if (!string.Equals(readback, entry.Update.Value, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Rückleseprüfung nach Commit fehlgeschlagen: {FieldName(entry.Update.Field)}, Typ {entry.Id.Value}.");
                }
                Notify("BGK-Übernahme abgeschlossen; geänderte Typwerte nach Commit geprüft.");
                if (AvaIdlingSubscription.IsStopping) return;
                var callback = Committed; Committed = null;
                try { callback?.Invoke(); }
                catch (Exception ex) { Notify("BGK-Übernahme bestätigt; Ergebnisanzeige/Bericht fehlgeschlagen: " + ex.Message); }
            }
            catch (Exception ex)
            {
                LastError = ex.Message; Committed = null;
                Notify("BGK-Übernahme nicht bestätigt: " + ex.Message);
                if (!AvaIdlingSubscription.IsStopping)
                {
                    try { Unconfirmed?.Invoke(ex.Message); }
                    catch (Exception reportError) { Notify("BGK-Ergebnisbericht konnte nicht angezeigt werden: " + reportError.Message); }
                }
            }
            Unconfirmed = null;
        }
        // The confirmation/report UI can pump a nested shutdown after readback.
        if (AvaIdlingSubscription.IsStopping) return;
        try { current.Dispose(); }
        catch (Exception ex) { Notify("Transaktionsbereinigung noch nicht bestätigt: " + ex.Message); return; }
        transaction = null; target = null; expected = []; Committed = null; Unconfirmed = null;
    }

    private void Notify(string message) { if (AvaIdlingSubscription.IsStopping) return; try { Report?.Invoke(message); } catch { } }
}