using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal sealed class ProtectedSettingsFile
{
    private const int ReplaceExisting = 1;
    private const int WriteThrough = 8;
    private readonly string path;
    private readonly byte[] purpose;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string source, string destination, int flags);

    internal ProtectedSettingsFile(string path, string purpose)
    {
        this.path = path;
        this.purpose = Encoding.UTF8.GetBytes(purpose);
    }

    internal bool Read(Action<BinaryReader> deserialize)
    {
        byte[] encrypted;
        try
        {
            using (var file = File.OpenRead(path))
            {
                if (file.Length > 4 * 1024 * 1024) throw new InvalidDataException();
                using (var buffer = new MemoryStream())
                {
                    file.CopyTo(buffer);
                    encrypted = buffer.ToArray();
                }
            }
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }

        byte[] clear = ProtectedData.Unprotect(encrypted, purpose, DataProtectionScope.CurrentUser);
        try
        {
            using (var reader = new BinaryReader(new MemoryStream(clear, false), Encoding.UTF8))
            {
                deserialize(reader);
                if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException();
            }
        }
        finally { Array.Clear(clear, 0, clear.Length); }
        return true;
    }

    internal void Write(Action<BinaryWriter> serialize)
    {
        byte[] encrypted;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        {
            serialize(writer);
            writer.Flush();
            byte[] buffer = stream.GetBuffer();
            byte[] clear = stream.ToArray();
            try { encrypted = ProtectedData.Protect(clear, purpose, DataProtectionScope.CurrentUser); }
            finally
            {
                Array.Clear(clear, 0, clear.Length);
                Array.Clear(buffer, 0, buffer.Length);
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted, 0, encrypted.Length);
                file.Flush(true);
            }
            if (!MoveFileExW(temporary, path, ReplaceExisting | WriteThrough))
                throw new IOException("无法更新本地加密设置。", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
