namespace Sak.Storage;

/// <summary>Время в базе — UTC в тиках .NET.</summary>
internal static class DbTime
{
    public static long ToDb(DateTime utc) =>
        utc.Kind == DateTimeKind.Utc ? utc.Ticks : throw new ArgumentException("Время в базе хранится в UTC.", nameof(utc));

    public static object ToDb(DateTime? utc) => utc is { } value ? ToDb(value) : DBNull.Value;

    public static DateTime FromDb(long ticks) => new(ticks, DateTimeKind.Utc);

    public static DateTime? FromDb(object? value) => value is long ticks ? FromDb(ticks) : null;

    public static object Null(object? value) => value ?? DBNull.Value;
}
