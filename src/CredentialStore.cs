using System;
using System.Collections.Generic;
using System.IO;

internal sealed class CredentialStore
{
    private const int FormatVersion = 1;
    private const int MaximumAccounts = 1000;
    private readonly ProtectedSettingsFile file;

    internal CredentialStore(string path)
    {
        file = new ProtectedSettingsFile(path, "MCC.MultiAccount.Credentials.v1");
    }

    internal Dictionary<string, string> Load()
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        file.Read(delegate(BinaryReader reader) {
            if (reader.ReadInt32() != FormatVersion) throw new InvalidDataException();
            int count = reader.ReadInt32();
            if (count < 0 || count > MaximumAccounts) throw new InvalidDataException();
            for (int i = 0; i < count; i++)
            {
                string name = reader.ReadString();
                string password = reader.ReadString();
                if (!AccountManager.IsValidUsername(name) || !AccountManager.IsValidPassword(password) ||
                    entries.ContainsKey(name))
                    throw new InvalidDataException();
                entries.Add(name, password);
            }
        });
        return entries;
    }

    internal void Save(Dictionary<string, string> entries)
    {
        if (entries.Count > MaximumAccounts) throw new InvalidDataException();
        file.Write(delegate(BinaryWriter writer) {
            writer.Write(FormatVersion);
            writer.Write(entries.Count);
            foreach (var entry in entries)
            {
                writer.Write(entry.Key);
                writer.Write(entry.Value);
            }
        });
    }
}
