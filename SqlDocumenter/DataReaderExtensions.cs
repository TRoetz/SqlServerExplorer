using System.Data.Common;
namespace SqlDocumenter;
public static class DataReaderExtensions
{
    public static string GetStringOr(this DbDataReader r, string col, string fallback = "")
        => r.IsDBNull(r.GetOrdinal(col)) ? fallback : Convert.ToString(r.GetValue(r.GetOrdinal(col))) ?? fallback;
    public static string? GetStringOrNull(this DbDataReader r, string col)
        => r.IsDBNull(r.GetOrdinal(col)) ? null : Convert.ToString(r.GetValue(r.GetOrdinal(col)));
    public static int GetInt32Or(this DbDataReader r, string col, int fallback = 0)
        => r.IsDBNull(r.GetOrdinal(col)) ? fallback : Convert.ToInt32(r.GetValue(r.GetOrdinal(col)));
    public static long? GetInt64OrNull(this DbDataReader r, string col)
        => r.IsDBNull(r.GetOrdinal(col)) ? null : Convert.ToInt64(r.GetValue(r.GetOrdinal(col)));
    public static short GetInt16Or(this DbDataReader r, string col, short fallback = 0)
        => r.IsDBNull(r.GetOrdinal(col)) ? fallback : Convert.ToInt16(r.GetValue(r.GetOrdinal(col)));
    public static byte GetByteOr(this DbDataReader r, string col, byte fallback = 0)
        => r.IsDBNull(r.GetOrdinal(col)) ? fallback : Convert.ToByte(r.GetValue(r.GetOrdinal(col)));
    public static bool GetBoolOr(this DbDataReader r, string col, bool fallback = false)
        => r.IsDBNull(r.GetOrdinal(col)) ? fallback : Convert.ToBoolean(r.GetValue(r.GetOrdinal(col)));
    public static decimal? GetDecimalOrNull(this DbDataReader r, string col)
        => r.IsDBNull(r.GetOrdinal(col)) ? null : Convert.ToDecimal(r.GetValue(r.GetOrdinal(col)));
    public static DateTime? GetDateTimeOrNull(this DbDataReader r, string col)
    {
        if (r.IsDBNull(r.GetOrdinal(col))) return null;
        var val = r.GetValue(r.GetOrdinal(col));
        return val switch
        {
            DateTime dt => dt,
            DateTimeOffset dto => dto.DateTime,
            _ => Convert.ToDateTime(val)
        };
    }
    public static object? GetValueOrNull(this DbDataReader r, string col)
        => r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetValue(r.GetOrdinal(col));
}
