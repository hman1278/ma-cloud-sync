using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace MACloudSync.Core;

/// <summary>
/// An update that only installed apps can open: the new app, compressed and encrypted (AES-GCM) with a key that is
/// built into the app but is not in the source code. A file that was changed or made with another key is refused.
/// </summary>
public static class UpdateFile
{
    public const string Extension = ".macsupdate";
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("MACSUPD1");
    const int Nonce = 12, Tag = 16;

    public static void Write(string exe, string update, byte[] key)
    {
        using var packed = new MemoryStream();
        using (var z = new BrotliStream(packed, CompressionLevel.Fastest, true)) using (var from = File.OpenRead(exe)) from.CopyTo(z);
        var plain = packed.ToArray();
        byte[] nonce = RandomNumberGenerator.GetBytes(Nonce), tag = new byte[Tag], secret = new byte[plain.Length];
        using (var aes = new AesGcm(key, Tag)) aes.Encrypt(nonce, plain, secret, tag, Magic);
        using var to = File.Create(update);
        foreach (var part in new[] { Magic, nonce, tag, secret }) to.Write(part);
    }

    public static void Extract(string update, string exe, byte[]? key)
    {
        if (key == null) throw new IOException("This copy of the app was built without an update key, so it cannot open update files.");
        if (new FileInfo(update).Length > 1L << 30) throw new IOException("That is not an update file for MA Cloud Sync.");
        ReadOnlySpan<byte> all = File.ReadAllBytes(update);
        if (all.Length < Magic.Length + Nonce + Tag || !all.StartsWith(Magic)) throw new IOException("That is not an update file for MA Cloud Sync.");
        var rest = all[Magic.Length..];
        var plain = new byte[rest.Length - Nonce - Tag];
        try { using var aes = new AesGcm(key, Tag); aes.Decrypt(rest[..Nonce], rest[(Nonce + Tag)..], rest.Slice(Nonce, Tag), plain, Magic); }
        catch (CryptographicException) { throw new IOException("This update file is damaged or was not made for this app, so it was not installed."); }
        using var z = new BrotliStream(new MemoryStream(plain), CompressionMode.Decompress);
        using var to = File.Create(exe);
        z.CopyTo(to);
    }
}
