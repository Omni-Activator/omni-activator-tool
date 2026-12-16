using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VeronicaUnlocker.Devices.A5A6;

/// <summary>
/// Builds the fake media-download database with the SQLite engine that ships
/// with Windows. The SQL template is the same one used by the working
/// Bookra1n A5/A6 tool.
/// </summary>
internal static class A5A6PayloadBuilder
{
    private const int SqliteOpenReadWrite = 0x00000002;
    private const int SqliteOpenCreate = 0x00000004;

    internal static byte[] Build(string sqlPath, string backendUrl, string targetPath, string workDirectory)
    {
        if (!File.Exists(sqlPath)) throw new FileNotFoundException("The A5/A6 payload template is missing.", sqlPath);
        if (!Uri.TryCreate(backendUrl, UriKind.Absolute, out Uri? backend) ||
            backend.Scheme != Uri.UriSchemeHttp || backendUrl.IndexOf('\'') >= 0)
            throw new InvalidDataException("The A5/A6 backend URL is invalid: " + backendUrl);
        if (string.IsNullOrWhiteSpace(targetPath) || !targetPath.StartsWith("/private/", StringComparison.Ordinal) ||
            targetPath.IndexOf('\'') >= 0)
            throw new InvalidDataException("The A5/A6 target path is invalid.");

        string sql = File.ReadAllText(sqlPath, Encoding.UTF8);
        if (!sql.Contains("BACKEND_URL", StringComparison.Ordinal) ||
            !sql.Contains("TARGET_PATH", StringComparison.Ordinal))
            throw new InvalidDataException("The A5/A6 payload template does not contain its URL and target placeholders.");

        sql = sql.Replace("BACKEND_URL", backendUrl, StringComparison.Ordinal)
                 .Replace("TARGET_PATH", targetPath, StringComparison.Ordinal);

        Directory.CreateDirectory(workDirectory);
        string databasePath = Path.Combine(workDirectory, "downloads-" + Guid.NewGuid().ToString("N") + ".sqlitedb");
        try
        {
            ExecuteSql(databasePath, sql);
            byte[] payload = File.ReadAllBytes(databasePath);
            if (payload.Length < 1024)
                throw new InvalidDataException("The generated A5/A6 payload database is unexpectedly small.");
            return payload;
        }
        finally
        {
            DeleteIfPresent(databasePath);
            DeleteIfPresent(databasePath + "-journal");
            DeleteIfPresent(databasePath + "-wal");
            DeleteIfPresent(databasePath + "-shm");
        }
    }

    private static void ExecuteSql(string databasePath, string sql)
    {
        IntPtr database = IntPtr.Zero;
        IntPtr errorMessage = IntPtr.Zero;
        try
        {
            int result = sqlite3_open_v2(databasePath, out database, SqliteOpenReadWrite | SqliteOpenCreate, IntPtr.Zero);
            if (result != 0 || database == IntPtr.Zero)
                throw new IOException("SQLite could not open the A5/A6 payload database (code " + result + ").");

            byte[] statement = new UTF8Encoding(false).GetBytes(sql + "\0");
            result = sqlite3_exec(database, statement, IntPtr.Zero, IntPtr.Zero, out errorMessage);
            if (result != 0)
            {
                string detail = errorMessage != IntPtr.Zero
                    ? Marshal.PtrToStringUTF8(errorMessage) ?? "unknown SQLite error"
                    : "unknown SQLite error";
                throw new InvalidDataException("The A5/A6 payload SQL failed (code " + result + "): " + detail);
            }
        }
        finally
        {
            if (errorMessage != IntPtr.Zero) sqlite3_free(errorMessage);
            if (database != IntPtr.Zero)
            {
                int closeResult = sqlite3_close(database);
                if (closeResult != 0) A5A6Log.Write("SQLite close returned " + closeResult + ".");
            }
        }
    }

    private static void DeleteIfPresent(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        out IntPtr database,
        int flags,
        IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(
        IntPtr database,
        byte[] sql,
        IntPtr callback,
        IntPtr callbackArgument,
        out IntPtr errorMessage);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr database);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr memory);
}
