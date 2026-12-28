using System;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;

namespace TuyaSaber;

/// <summary>Unpacks the native part of the Rustuya library, as Windows can only load it from a file.</summary>
internal static class NativeLibrary
{
    private const string FileName = "rustuya_ffi.dll"; // The library imports it by this name.
    private static readonly string[] LicenseFiles = { "LICENSE.md", "THIRD-PARTY-NOTICES.txt" };

    /// <summary>Call this before anything else uses the library.</summary>
    public static void Load(string folder)
    {
        string path = Path.GetFullPath(Path.Combine(folder, FileName));
        Update(path, Unpack());
        // The licenses ask to come along with every copy, and the mod is only shared as a DLL.
        foreach (string name in LicenseFiles)
            Update(Path.Combine(folder, name), Read(name));
        // Windows then uses this loaded library for every import with the same name.
        if (LoadLibraryW(path) == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    /// <summary>Writes a file if it is missing, from another version of the mod, or damaged.</summary>
    private static void Update(string path, byte[] content)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(content))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, content);
    }

    private static byte[] Unpack()
    {
        using var zip = new GZipStream(new MemoryStream(Read(FileName + ".gz")), CompressionMode.Decompress);
        using var content = new MemoryStream();
        zip.CopyTo(content);
        return content.ToArray();
    }

    private static byte[] Read(string resource)
    {
        using var stream = typeof(NativeLibrary).Assembly.GetManifestResourceStream("TuyaSaber." + resource)
            ?? throw new FileNotFoundException("The mod was built without " + resource);
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);
}
