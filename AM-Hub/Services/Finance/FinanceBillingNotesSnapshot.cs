namespace AMHub.Services.Finance;

// Read model for the selected catalog labels shown in invoice tables.
public sealed record FinanceBillingNote(string LocationNumber, string Text, long Revision, string ChangedBy, string ChangedByName, DateTimeOffset ChangedAt);
public sealed record FinanceBillingNotesSnapshot(string Scope, long Version, IReadOnlyDictionary<string, FinanceBillingNote> Notes);
public sealed class FinanceBillingNoteConflictException() : Exception("Een collega heeft deze afspraak ondertussen gewijzigd. Je selectie is behouden. Laad de actuele afspraken voordat je verdergaat.");
