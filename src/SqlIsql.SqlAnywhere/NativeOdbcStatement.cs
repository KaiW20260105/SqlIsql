using System.Data.Odbc;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SqlIsql.SqlAnywhere;

internal sealed class NativeOdbcException(string sqlState, int nativeError, string message) : Exception(message)
{
    public string SqlState { get; } = sqlState;
    public int NativeError { get; } = nativeError;
}

internal sealed record NativeColumn(int Index, string Name, string TypeName, short SqlType, int Size);

/// <summary>
/// Runs one statement on the session's existing ODBC connection (same transaction) using ODBC column-wise block fetching,
/// so many rows come back per round trip instead of one, like dbisql's block fetch.
/// </summary>
internal sealed class NativeOdbcStatement : IDisposable
{
    private const short SqlSuccess = 0, SqlSuccessWithInfo = 1, SqlNoData = 100;
    private const int AttrRowsFetchedPtr = 26, AttrRowArraySize = 27;
    private const short CWChar = -8, CBinary = -2;
    private const int MaxCharsPerCell = 32767, BlockBytes = 4 * 1024 * 1024;

    private IntPtr _stmt;
    private IntPtr _fetched;
    private readonly List<IntPtr> _buffers = [];

    public IntPtr Handle => _stmt;

    private NativeOdbcStatement(IntPtr stmt)
    {
        _stmt = stmt;
        _fetched = Marshal.AllocHGlobal(IntPtr.Size);
    }

    public static NativeOdbcStatement? TryCreate(OdbcConnection connection)
    {
        try
        {
            var prop = typeof(OdbcConnection).GetProperty("ConnectionHandle", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (prop?.GetValue(connection) is not SafeHandle sh || sh.IsInvalid || sh.IsClosed) return null;
            var rc = SQLAllocHandle(3, sh.DangerousGetHandle(), out var stmt);
            return rc is SqlSuccess or SqlSuccessWithInfo && stmt != IntPtr.Zero ? new NativeOdbcStatement(stmt) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or TargetInvocationException or NullReferenceException or InvalidCastException)
        {
            return null;
        }
    }

    public void Execute(string sql, Action<string> info)
    {
        var rc = SQLExecDirectW(_stmt, sql, -3);
        Check(rc, info);
    }

    public bool MoreResults(Action<string> info)
    {
        var rc = SQLMoreResults(_stmt);
        if (rc == SqlNoData) return false;
        Check(rc, info);
        return true;
    }

    public long RowCount() => SQLRowCount(_stmt, out var n) is SqlSuccess or SqlSuccessWithInfo ? n : -1;

    public void CloseCursor() => SQLCloseCursor(_stmt);

    public NativeColumn[] Describe()
    {
        SQLNumResultCols(_stmt, out var count);
        var cols = new NativeColumn[count];
        for (short i = 1; i <= count; i++)
        {
            var name = new StringBuilder(256);
            SQLDescribeColW(_stmt, (ushort)i, name, 256, out _, out var type, out var size, out _, out _);
            var typeName = new StringBuilder(128);
            string tn;
            tn = SQLColAttributeW(_stmt, (ushort)i, 14, typeName, 256, out _, out _) is SqlSuccess or SqlSuccessWithInfo ? typeName.ToString() : "unknown";
            cols[i - 1] = new NativeColumn(i - 1, name.Length == 0 ? $"Column{i}" : name.ToString(), tn, type, (int)Math.Min(size, int.MaxValue));
        }

        return cols;
    }

    private sealed class Bound
    {
        public IntPtr Data, Ind;
        public int Width; // bytes per row
        public bool Binary, Long;
    }

    private Bound[] _bound = [];
    private int _blockRows;

    /// <summary>Binds all columns for block fetching. <paramref name="maxRows"/> caps the block so a small row limit needs a single trip.</summary>
    public void Bind(NativeColumn[] columns, int maxRows)
    {
        Unbind();
        var longCols = columns.Select(IsLong).ToArray();
        var widths = columns.Select((c, i) => (Binary: IsBinary(c.SqlType), Bytes: longCols[i] ? 2 : CellBytes(c))).ToArray();
        var rowBytes = widths.Sum(w => w.Bytes + IntPtr.Size);
        // Chunked reads (SQLGetData) need a single-row rowset.
        _blockRows = longCols.Any(l => l) ? 1 : Math.Clamp(Math.Min(BlockBytes / Math.Max(rowBytes, 1), maxRows), 1, 1000);

        SQLSetStmtAttrW(_stmt, AttrRowArraySize, (IntPtr)_blockRows, 0);
        SQLSetStmtAttrW(_stmt, AttrRowsFetchedPtr, _fetched, 0);
        _bound = new Bound[columns.Length];
        for (var i = 0; i < columns.Length; i++)
        {
            var b = new Bound { Width = widths[i].Bytes, Binary = widths[i].Binary, Long = longCols[i] };
            b.Data = Marshal.AllocHGlobal(b.Width * _blockRows);
            b.Ind = Marshal.AllocHGlobal(IntPtr.Size * _blockRows);
            _buffers.Add(b.Data);
            _buffers.Add(b.Ind);
            _bound[i] = b;
            if (b.Long) continue;
            var rc = SQLBindCol(_stmt, (ushort)(i + 1), b.Binary ? CBinary : CWChar, b.Data, b.Width, b.Ind);
            Check(rc, _ => { });
        }
    }

    private void Unbind()
    {
        if (_bound.Length > 0) SQLFreeStmt(_stmt, 2);
        foreach (var p in _buffers) Marshal.FreeHGlobal(p);
        _buffers.Clear();
        _bound = [];
    }

    /// <summary>Fetches the next block; returns the number of rows available, or 0 at the end of the result set.</summary>
    public int FetchBlock(Action<string> info)
    {
        Marshal.WriteIntPtr(_fetched, IntPtr.Zero);
        var rc = SQLFetch(_stmt);
        if (rc == SqlNoData) return 0;
        Check(rc, info);
        return (int)Marshal.ReadIntPtr(_fetched);
    }

    public object? GetValue(NativeColumn col, int column, int row)
    {
        var b = _bound[column];
        if (b.Long) return GetLongValue(col, column);
        var len = (long)Marshal.ReadIntPtr(b.Ind, row * IntPtr.Size);
        if (len == -1) return null;
        var cell = b.Data + row * b.Width;
        if (b.Binary)
        {
            var n = (int)Math.Min(len, b.Width);
            var bytes = new byte[n];
            Marshal.Copy(cell, bytes, 0, n);
            return bytes;
        }

        var chars = (int)Math.Min(len < 0 ? b.Width : len, b.Width - 2) / 2;
        var s = Marshal.PtrToStringUni(cell, chars);
        return Convert(col.SqlType, s);
    }

    private static object Convert(short sqlType, string s)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (sqlType)
        {
            case -6 when byte.TryParse(s, NumberStyles.Integer, inv, out var u8): return u8;
            case 5 when short.TryParse(s, NumberStyles.Integer, inv, out var i16): return i16;
            case 4 when int.TryParse(s, NumberStyles.Integer, inv, out var i32): return i32;
            case -5 when long.TryParse(s, NumberStyles.Integer, inv, out var i64): return i64;
            case -7: return s is "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
            case 2 or 3 when decimal.TryParse(s, NumberStyles.Float, inv, out var dec): return dec;
            case 7 when float.TryParse(s, NumberStyles.Float, inv, out var f): return f;
            case 6 or 8 when double.TryParse(s, NumberStyles.Float, inv, out var d): return d;
            case 9 or 11 or 91 or 93 when DateTime.TryParse(s, inv, DateTimeStyles.None, out var dt): return dt;
            case 10 or 92 when TimeSpan.TryParse(s, inv, out var ts): return ts;
            default: return s;
        }
    }

    private static bool IsBinary(short t) => t is -2 or -3 or -4;

    /// <summary>Columns that can exceed the fixed bind buffer (long varchar / long binary, or huge declared sizes) are read in chunks with SQLGetData so nothing is cut off.</summary>
    private static bool IsLong(NativeColumn c) =>
        c.SqlType is -1 or -10 or -4
        || (IsBinary(c.SqlType) ? c.Size <= 0 || c.Size > 65535 : c.SqlType is 1 or 12 or -8 or -9 && (c.Size <= 0 || c.Size > MaxCharsPerCell));

    private object? GetLongValue(NativeColumn col, int column)
    {
        var binary = IsBinary(col.SqlType);
        const int chunk = 65536;
        var buf = Marshal.AllocHGlobal(chunk);
        var ind = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            using var all = new MemoryStream();
            var piece = new byte[chunk];
            var usable = binary ? chunk : chunk - 2;
            while (true)
            {
                var rc = SQLGetData(_stmt, (ushort)(column + 1), binary ? CBinary : CWChar, buf, chunk, ind);
                if (rc == SqlNoData) break;
                if (rc is not (SqlSuccess or SqlSuccessWithInfo)) Check(rc, _ => { });
                var len = (long)Marshal.ReadIntPtr(ind);
                if (len == -1 && all.Length == 0) return null;
                var truncated = rc == SqlSuccessWithInfo && (len == -4 || len > usable);
                var n = truncated ? usable : (int)Math.Clamp(len, 0, usable);
                Marshal.Copy(buf, piece, 0, n);
                all.Write(piece, 0, n);
                if (rc == SqlSuccess || !truncated) break;
            }

            if (binary) return all.ToArray();
            var s = Encoding.Unicode.GetString(all.GetBuffer(), 0, (int)all.Length);
            return Convert(col.SqlType, s);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
            Marshal.FreeHGlobal(ind);
        }
    }

    private static int CellBytes(NativeColumn c)
    {
        if (IsBinary(c.SqlType)) return Math.Clamp(c.Size <= 0 ? MaxCharsPerCell : c.Size, 1, 65535);
        var chars = c.SqlType is 1 or 12 or -1 or -8 or -9 or -10
            ? (c.Size <= 0 ? MaxCharsPerCell : Math.Min(c.Size, MaxCharsPerCell))
            : Math.Max(c.Size + 3, 40);
        return (chars + 1) * 2;
    }

    private void Check(short rc, Action<string> info)
    {
        if (rc == SqlSuccess) return;
        var errors = new List<(string State, int Native, string Message)>();
        for (short rec = 1; ; rec++)
        {
            var state = new StringBuilder(8);
            var msg = new StringBuilder(2048);
            if (SQLGetDiagRecW(3, _stmt, rec, state, out var native, msg, 2048, out _) is not (SqlSuccess or SqlSuccessWithInfo)) break;
            errors.Add((state.ToString(), native, msg.ToString()));
        }

        if (rc == SqlSuccessWithInfo)
        {
            foreach (var e in errors.Where(e => e.State != "01004")) info(e.Message);
            return;
        }

        var first = errors.Count > 0 ? errors[0] : ("HY000", 0, "ODBC call failed.");
        throw new NativeOdbcException(first.Item1, first.Item2, first.Item3);
    }

    public void Dispose()
    {
        Unbind();
        if (_fetched != IntPtr.Zero) { Marshal.FreeHGlobal(_fetched); _fetched = IntPtr.Zero; }
        if (_stmt != IntPtr.Zero) { SQLFreeHandle(3, _stmt); _stmt = IntPtr.Zero; }
    }

    public static void Cancel(IntPtr stmt) { if (stmt != IntPtr.Zero) SQLCancel(stmt); }

    private const string Lib = "odbc32.dll";

    [DllImport(Lib)] private static extern short SQLAllocHandle(short type, IntPtr input, out IntPtr output);
    [DllImport(Lib)] private static extern short SQLFreeHandle(short type, IntPtr handle);
    [DllImport(Lib)] private static extern short SQLFreeStmt(IntPtr stmt, ushort option);
    [DllImport(Lib)] private static extern short SQLCancel(IntPtr stmt);
    [DllImport(Lib)] private static extern short SQLCloseCursor(IntPtr stmt);
    [DllImport(Lib)] private static extern short SQLFetch(IntPtr stmt);
    [DllImport(Lib)] private static extern short SQLMoreResults(IntPtr stmt);
    [DllImport(Lib)] private static extern short SQLRowCount(IntPtr stmt, out nint count);
    [DllImport(Lib)] private static extern short SQLNumResultCols(IntPtr stmt, out short count);
    [DllImport(Lib)] private static extern short SQLBindCol(IntPtr stmt, ushort col, short cType, IntPtr target, nint bufLen, IntPtr ind);
    [DllImport(Lib)] private static extern short SQLGetData(IntPtr stmt, ushort col, short cType, IntPtr target, nint bufLen, IntPtr ind);
    [DllImport(Lib, CharSet = CharSet.Unicode)] private static extern short SQLExecDirectW(IntPtr stmt, string sql, int len);
    [DllImport(Lib)] private static extern short SQLSetStmtAttrW(IntPtr stmt, int attr, IntPtr value, int len);
    [DllImport(Lib, CharSet = CharSet.Unicode)] private static extern short SQLDescribeColW(IntPtr stmt, ushort col, StringBuilder name, short nameMax, out short nameLen, out short type, out nuint size, out short digits, out short nullable);
    [DllImport(Lib, CharSet = CharSet.Unicode)] private static extern short SQLColAttributeW(IntPtr stmt, ushort col, ushort field, StringBuilder chars, short max, out short len, out nint num);
    [DllImport(Lib, CharSet = CharSet.Unicode)] private static extern short SQLGetDiagRecW(short handleType, IntPtr handle, short rec, StringBuilder state, out int native, StringBuilder msg, short max, out short len);
}
