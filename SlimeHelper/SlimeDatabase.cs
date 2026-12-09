using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    /// <summary>
    /// Thin, zero-dependency, thread-safe SQLite wrapper targeting Windows' built-in
    /// <c>winsqlite3.dll</c> (SQLite 3.53+ with WAL mode and FTS5).
    /// Supports parameterized UTF-8 queries, binary BLOBs, and ACID transactions.
    /// </summary>
    public sealed class SlimeDatabase : IDisposable
    {
        private const int SQLITE_OK = 0;
        private const int SQLITE_ROW = 100;
        private const int SQLITE_DONE = 101;
        private const int SQLITE_NULL = 5;

        private const int SQLITE_OPEN_READWRITE = 0x00000002;
        private const int SQLITE_OPEN_CREATE = 0x00000004;
        private const int SQLITE_OPEN_FULLMUTEX = 0x00010000;

        private static readonly IntPtr SQLITE_TRANSIENT = new(-1);

        private readonly object _dbLock = new();
        private IntPtr _db;
        private bool _disposed;

        public string DatabasePath { get; }
        public bool SupportsFts5 { get; }

        public static string DefaultDatabasePath
        {
            get
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(localAppData, "SlimeHelper", "SlimeBrain", "slime.db");
            }
        }

        public static string SqliteVersion
        {
            get
            {
                IntPtr ptr = Native.sqlite3_libversion();
                return ptr == IntPtr.Zero ? "unknown" : (Marshal.PtrToStringUTF8(ptr) ?? "unknown");
            }
        }

        public SlimeDatabase(string? databasePathOverride = null)
        {
            DatabasePath = string.IsNullOrWhiteSpace(databasePathOverride)
                ? DefaultDatabasePath
                : databasePathOverride;

            string? dir = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            byte[] pathBytes = ToNullTerminatedUtf8(DatabasePath);
            int rc = Native.sqlite3_open_v2(
                pathBytes,
                out _db,
                SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_FULLMUTEX,
                IntPtr.Zero);

            if (rc != SQLITE_OK || _db == IntPtr.Zero)
            {
                string err = _db != IntPtr.Zero ? GetLastError(_db) : $"rc={rc}";
                if (_db != IntPtr.Zero)
                {
                    Native.sqlite3_close_v2(_db);
                    _db = IntPtr.Zero;
                }
                throw new InvalidOperationException($"Failed to open SQLite database '{DatabasePath}': {err}");
            }

            Native.sqlite3_busy_timeout(_db, 5000);
            SupportsFts5 = Native.sqlite3_compileoption_used(ToNullTerminatedUtf8("ENABLE_FTS5")) != 0;

            ExecuteScript(
                "PRAGMA journal_mode=WAL;" +
                "PRAGMA synchronous=NORMAL;" +
                "PRAGMA foreign_keys=ON;" +
                "PRAGMA temp_store=MEMORY;");
        }

        public void ExecuteScript(string sql)
        {
            lock (_dbLock)
            {
                EnsureOpen();
                int rc = Native.sqlite3_exec(_db, ToNullTerminatedUtf8(sql), IntPtr.Zero, IntPtr.Zero, out IntPtr errPtr);
                if (rc != SQLITE_OK)
                {
                    string err = errPtr != IntPtr.Zero ? (Marshal.PtrToStringUTF8(errPtr) ?? $"rc={rc}") : GetLastError(_db);
                    if (errPtr != IntPtr.Zero) Native.sqlite3_free(errPtr);
                    throw new InvalidOperationException($"SQLite script failed ({rc}): {err}");
                }
            }
        }

        public int ExecuteNonQuery(string sql, params object?[] parameters)
        {
            lock (_dbLock)
            {
                EnsureOpen();
                IntPtr stmt = PrepareAndBind(sql, parameters);
                try
                {
                    int rc = Native.sqlite3_step(stmt);
                    if (rc != SQLITE_DONE && rc != SQLITE_ROW)
                    {
                        throw new InvalidOperationException($"SQLite ExecuteNonQuery failed ({rc}): {GetLastError(_db)}");
                    }
                    return Native.sqlite3_changes(_db);
                }
                finally
                {
                    Native.sqlite3_finalize(stmt);
                }
            }
        }

        public long ExecuteInsertReturningRowId(string sql, params object?[] parameters)
        {
            lock (_dbLock)
            {
                EnsureOpen();
                IntPtr stmt = PrepareAndBind(sql, parameters);
                try
                {
                    int rc = Native.sqlite3_step(stmt);
                    if (rc != SQLITE_DONE && rc != SQLITE_ROW)
                    {
                        throw new InvalidOperationException($"SQLite insert failed ({rc}): {GetLastError(_db)}");
                    }
                    return Native.sqlite3_last_insert_rowid(_db);
                }
                finally
                {
                    Native.sqlite3_finalize(stmt);
                }
            }
        }

        public long ExecuteScalarInt64(string sql, params object?[] parameters)
        {
            lock (_dbLock)
            {
                EnsureOpen();
                IntPtr stmt = PrepareAndBind(sql, parameters);
                try
                {
                    int rc = Native.sqlite3_step(stmt);
                    if (rc == SQLITE_ROW)
                    {
                        return Native.sqlite3_column_int64(stmt, 0);
                    }
                    if (rc == SQLITE_DONE) return 0;
                    throw new InvalidOperationException($"SQLite scalar failed ({rc}): {GetLastError(_db)}");
                }
                finally
                {
                    Native.sqlite3_finalize(stmt);
                }
            }
        }

        public string? ExecuteScalarString(string sql, params object?[] parameters)
        {
            lock (_dbLock)
            {
                EnsureOpen();
                IntPtr stmt = PrepareAndBind(sql, parameters);
                try
                {
                    int rc = Native.sqlite3_step(stmt);
                    if (rc == SQLITE_ROW)
                    {
                        return ReadUtf8Column(stmt, 0);
                    }
                    if (rc == SQLITE_DONE) return null;
                    throw new InvalidOperationException($"SQLite scalar failed ({rc}): {GetLastError(_db)}");
                }
                finally
                {
                    Native.sqlite3_finalize(stmt);
                }
            }
        }

        public List<T> Query<T>(string sql, Func<SlimeDbRow, T> map, params object?[] parameters)
        {
            var results = new List<T>();
            lock (_dbLock)
            {
                EnsureOpen();
                IntPtr stmt = PrepareAndBind(sql, parameters);
                try
                {
                    var row = new SlimeDbRow(stmt);
                    while (true)
                    {
                        int rc = Native.sqlite3_step(stmt);
                        if (rc == SQLITE_ROW)
                        {
                            results.Add(map(row));
                        }
                        else if (rc == SQLITE_DONE)
                        {
                            break;
                        }
                        else
                        {
                            throw new InvalidOperationException($"SQLite query failed ({rc}): {GetLastError(_db)}");
                        }
                    }
                }
                finally
                {
                    Native.sqlite3_finalize(stmt);
                }
            }
            return results;
        }

        public void RunInTransaction(Action<SlimeDatabase> work)
        {
            lock (_dbLock)
            {
                EnsureOpen();
                ExecuteScript("BEGIN IMMEDIATE;");
                try
                {
                    work(this);
                    ExecuteScript("COMMIT;");
                }
                catch
                {
                    try { ExecuteScript("ROLLBACK;"); } catch { }
                    throw;
                }
            }
        }

        /// <summary>
        /// Converts arbitrary user text into a safe FTS5 MATCH expression (OR-joined quoted tokens
        /// with prefix matching) so punctuation or FTS operators never cause syntax errors.
        /// </summary>
        public static string BuildSafeFts5Query(string? rawQuery)
        {
            if (string.IsNullOrWhiteSpace(rawQuery)) return "";
            var tokens = Regex.Matches(rawQuery, @"[\p{L}\p{N}_]{2,}")
                .Select(m => m.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();
            if (tokens.Count == 0) return "";
            return string.Join(" OR ", tokens.Select(t => $"\"{t.Replace("\"", "")}\"*"));
        }

        public static byte[] FloatsToBlob(float[]? values)
        {
            if (values == null || values.Length == 0) return [];
            var bytes = new byte[values.Length * sizeof(float)];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        public static float[] BlobToFloats(byte[]? bytes)
        {
            if (bytes == null || bytes.Length < sizeof(float)) return [];
            int count = bytes.Length / sizeof(float);
            var floats = new float[count];
            Buffer.BlockCopy(bytes, 0, floats, 0, count * sizeof(float));
            return floats;
        }

        private IntPtr PrepareAndBind(string sql, object?[] parameters)
        {
            byte[] sqlBytes = Encoding.UTF8.GetBytes(sql);
            int rc = Native.sqlite3_prepare_v2(_db, sqlBytes, sqlBytes.Length, out IntPtr stmt, out _);
            if (rc != SQLITE_OK || stmt == IntPtr.Zero)
            {
                throw new InvalidOperationException($"SQLite prepare failed ({rc}): {GetLastError(_db)} | SQL: {sql}");
            }

            try
            {
                for (int i = 0; i < parameters.Length; i++)
                {
                    int idx = i + 1;
                    object? val = parameters[i];
                    int bindRc = val switch
                    {
                        null => Native.sqlite3_bind_null(stmt, idx),
                        int iv => Native.sqlite3_bind_int64(stmt, idx, iv),
                        long lv => Native.sqlite3_bind_int64(stmt, idx, lv),
                        bool bv => Native.sqlite3_bind_int64(stmt, idx, bv ? 1 : 0),
                        double dv => Native.sqlite3_bind_double(stmt, idx, dv),
                        float fv => Native.sqlite3_bind_double(stmt, idx, fv),
                        string sv => BindUtf8Text(stmt, idx, sv),
                        byte[] blob => BindBlob(stmt, idx, blob),
                        _ => BindUtf8Text(stmt, idx, val.ToString() ?? "")
                    };
                    if (bindRc != SQLITE_OK)
                    {
                        throw new InvalidOperationException($"SQLite bind param #{idx} failed ({bindRc}): {GetLastError(_db)}");
                    }
                }
                return stmt;
            }
            catch
            {
                Native.sqlite3_finalize(stmt);
                throw;
            }
        }

        private static int BindUtf8Text(IntPtr stmt, int idx, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length == 0)
            {
                return Native.sqlite3_bind_text(stmt, idx, Array.Empty<byte>(), 0, SQLITE_TRANSIENT);
            }
            return Native.sqlite3_bind_text(stmt, idx, bytes, bytes.Length, SQLITE_TRANSIENT);
        }

        private static int BindBlob(IntPtr stmt, int idx, byte[] bytes)
        {
            if (bytes.Length == 0)
            {
                return Native.sqlite3_bind_blob(stmt, idx, Array.Empty<byte>(), 0, SQLITE_TRANSIENT);
            }
            return Native.sqlite3_bind_blob(stmt, idx, bytes, bytes.Length, SQLITE_TRANSIENT);
        }

        internal static string? ReadUtf8Column(IntPtr stmt, int col)
        {
            if (Native.sqlite3_column_type(stmt, col) == SQLITE_NULL) return null;
            IntPtr ptr = Native.sqlite3_column_text(stmt, col);
            int len = Native.sqlite3_column_bytes(stmt, col);
            if (ptr == IntPtr.Zero || len <= 0) return "";
            var buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        internal static byte[] ReadBlobColumn(IntPtr stmt, int col)
        {
            if (Native.sqlite3_column_type(stmt, col) == SQLITE_NULL) return [];
            IntPtr ptr = Native.sqlite3_column_blob(stmt, col);
            int len = Native.sqlite3_column_bytes(stmt, col);
            if (ptr == IntPtr.Zero || len <= 0) return [];
            var buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return buf;
        }

        private static byte[] ToNullTerminatedUtf8(string text)
        {
            int count = Encoding.UTF8.GetByteCount(text);
            var buf = new byte[count + 1];
            Encoding.UTF8.GetBytes(text, 0, text.Length, buf, 0);
            buf[count] = 0;
            return buf;
        }

        private static string GetLastError(IntPtr db)
        {
            IntPtr ptr = Native.sqlite3_errmsg(db);
            return ptr == IntPtr.Zero ? "unknown error" : (Marshal.PtrToStringUTF8(ptr) ?? "unknown error");
        }

        private void EnsureOpen()
        {
            if (_disposed || _db == IntPtr.Zero)
            {
                throw new ObjectDisposedException(nameof(SlimeDatabase));
            }
        }

        public void Dispose()
        {
            lock (_dbLock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_db != IntPtr.Zero)
                {
                    Native.sqlite3_close_v2(_db);
                    _db = IntPtr.Zero;
                }
            }
        }

        public readonly struct SlimeDbRow
        {
            private readonly IntPtr _stmt;
            internal SlimeDbRow(IntPtr stmt) => _stmt = stmt;

            public bool IsNull(int col) => Native.sqlite3_column_type(_stmt, col) == SQLITE_NULL;
            public long GetInt64(int col) => Native.sqlite3_column_int64(_stmt, col);
            public int GetInt32(int col) => (int)Native.sqlite3_column_int64(_stmt, col);
            public double GetDouble(int col) => Native.sqlite3_column_double(_stmt, col);
            public string GetString(int col) => ReadUtf8Column(_stmt, col) ?? "";
            public byte[] GetBlob(int col) => ReadBlobColumn(_stmt, col);
        }

        private static class Native
        {
            private const string Dll = "winsqlite3.dll";

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr sqlite3_libversion();

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_compileoption_used(byte[] optName);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_open_v2(byte[] filename, out IntPtr ppDb, int flags, IntPtr zVfs);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_close_v2(IntPtr db);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_busy_timeout(IntPtr db, int ms);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr errMsg);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void sqlite3_free(IntPtr ptr);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSql, int nByte, out IntPtr ppStmt, out IntPtr pzTail);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_step(IntPtr stmt);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_finalize(IntPtr stmt);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_bind_null(IntPtr stmt, int idx);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_bind_int64(IntPtr stmt, int idx, long value);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_bind_double(IntPtr stmt, int idx, double value);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_bind_text(IntPtr stmt, int idx, byte[] value, int nBytes, IntPtr destructor);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_bind_blob(IntPtr stmt, int idx, byte[] value, int nBytes, IntPtr destructor);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_column_type(IntPtr stmt, int col);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern long sqlite3_column_int64(IntPtr stmt, int col);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern double sqlite3_column_double(IntPtr stmt, int col);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_column_bytes(IntPtr stmt, int col);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr sqlite3_errmsg(IntPtr db);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern long sqlite3_last_insert_rowid(IntPtr db);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int sqlite3_changes(IntPtr db);
        }
    }
}
