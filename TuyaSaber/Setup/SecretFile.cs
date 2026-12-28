using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace TuyaSaber.Setup;

/// <summary>A file that only the same Windows user on the same PC can read.</summary>
internal sealed class SecretFile<T>(string folder, string name, Action<string> warn) where T : class
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("TuyaSaber");

    private readonly string _path = Path.Combine(folder, name);

    public T? Read()
    {
        if (!File.Exists(_path))
            return null;
        try
        {
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(_path), Purpose, DataProtectionScope.CurrentUser);
            return JsonConvert.DeserializeObject<T>(Encoding.UTF8.GetString(data));
        }
        catch (Exception e)
        {
            // Not the message, as it could quote the content.
            warn($"{name} could not be read ({e.GetType().Name}). It only works for the Windows user who made it. "
                + "Connect to Tuya again in the menu.");
            return null;
        }
    }

    public void Write(T content)
    {
        byte[] data = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(content));
        byte[] secret = ProtectedData.Protect(data, Purpose, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(folder);
        // In two steps, so that a crash cannot leave half a file.
        string temporary = _path + ".new";
        File.WriteAllBytes(temporary, secret);
        File.Delete(_path);
        File.Move(temporary, _path);
    }

    public void Delete() => File.Delete(_path);
}
