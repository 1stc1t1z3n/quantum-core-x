using System.Security.Cryptography;
using System.Text.Json;
using QuantumCore.Networking.Cipher;
using QuantumCore.Networking.Manifest;

namespace QuantumCore.ManifestTool;

public static class Program
{
    private const string Usage = """
        qc-manifest keygen <private-file> <public-file>
        qc-manifest pubkey <private-key-file>        (prints the "keys" entry for realms.json)
        qc-manifest create <folder> --version N --valid-days D --out manifest.json [--realms realms.json] [--next-key public-file]   (--valid-days up to 14)
        qc-manifest sign <manifest> --key <private-file> [--out manifest.json.sig]
        qc-manifest verify <manifest> --key <public-file> [--key <public-file>] [--sig file] [--folder dir] [--last-seen N]
        """;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    /// <summary>Runs one command; 0 is success. The private key is only ever read from, or written to, the file named; never printed</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            if (args.Length == 0) throw new ArgumentException("No command");
            var (positional, options) = Parse(args[1..]);
            switch (args[0])
            {
                case "keygen": return KeyGen(positional, output);
                case "pubkey": return PubKey(positional, output);
                case "create": return Create(positional, options, output, error);
                case "sign": return Sign(positional, options, output);
                case "verify": return Verify(positional, options, output, error);
                default: throw new ArgumentException("Unknown command " + args[0]);
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException or JsonException or CryptographicException
                                      or FormatException or OverflowException or UnauthorizedAccessException)
        {
            error.WriteLine(e.Message);
            error.WriteLine(Usage);
            return 2;
        }
    }

    private static (List<string> Positional, Dictionary<string, List<string>> Options) Parse(string[] args)
    {
        var positional = new List<string>();
        var options = new Dictionary<string, List<string>>();
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) positional.Add(args[i]);
            else if (i + 1 < args.Length)
            {
                var name = args[i][2..];
                if (!options.TryGetValue(name, out var values)) options[name] = values = [];
                values.Add(args[++i]);
            }
            else throw new ArgumentException("Missing value for " + args[i]);
        }

        return (positional, options);
    }

    private static string One(Dictionary<string, List<string>> o, string name) =>
        o.TryGetValue(name, out var v) && v.Count == 1 ? v[0] : throw new ArgumentException($"--{name} is needed, once");

    private static int KeyGen(List<string> p, TextWriter output)
    {
        if (p.Count != 2) throw new ArgumentException("keygen needs the two files");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // both with CreateNew: never over an existing file. The public one goes first; if the private one then fails, it is removed
        // (nothing is left half done without it being said)
        using (var f = new FileStream(p[1], FileMode.CreateNew, FileAccess.Write))
        using (var w = new StreamWriter(f, System.Text.Encoding.ASCII))
        {
            w.Write(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        }

        try
        {
            var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var f = new FileStream(p[0], fileOptions);
            using var w = new StreamWriter(f);
            w.Write(key.ExportPkcs8PrivateKeyPem());
        }
        catch
        {
            File.Delete(p[1]);
            throw;
        }

        output.WriteLine("fingerprint " + Convert.ToHexStringLower(CipherSigning.KeyFingerprint(key)));
        return 0;
    }

    private static int PubKey(List<string> p, TextWriter output)
    {
        if (p.Count != 1) throw new ArgumentException("pubkey needs the private key file");
        using var key = LoadPrivateKey(p[0]);
        output.WriteLine(JsonSerializer.Serialize(ManifestKey.For(key), Web));
        return 0;
    }

    private static ECDsa LoadPrivateKey(string file)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(File.ReadAllText(file));
            if (!ManifestSigning.IsP256(key)) throw new ArgumentException("The key is not ECDSA P-256");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static int Create(List<string> p, Dictionary<string, List<string>> o, TextWriter output, TextWriter error)
    {
        if (p.Count != 1) throw new ArgumentException("create needs the folder");
        var root = Path.GetFullPath(p[0]);
        var outFile = Path.GetFullPath(One(o, "out"));
        if (!long.TryParse(One(o, "version"), System.Globalization.CultureInfo.InvariantCulture, out var version) || version < 1)
            throw new ArgumentException("--version must be a whole number from 1");
        if (!double.TryParse(One(o, "valid-days"), System.Globalization.CultureInfo.InvariantCulture, out var days) ||
            !(days > 0 && days <= ManifestSigning.MaxValidity.TotalDays))
            throw new ArgumentException($"--valid-days must be above 0 and up to {ManifestSigning.MaxValidity.TotalDays}");
        // a version that does not go up is only a warning: the same manifest may be made again
        if (File.Exists(outFile) && TryReadVersion(outFile) is { } previous && version <= previous)
            error.WriteLine($"Warning: version {version} is not above the {previous} of the manifest that is there; clients refuse an older one");
        var files = new List<ManifestFile>();
        foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                 {
                     RecurseSubdirectories = true, AttributesToSkip = 0, ReturnSpecialDirectories = false,
                 }).Order(StringComparer.Ordinal))
        {
            // a link would make the manifest describe something that is not in the folder
            if (HasReparsePoint(file, root)) throw new ArgumentException("A link is not allowed in the folder: " + Path.GetRelativePath(root, file));
            if (Path.GetFullPath(file) == outFile || Path.GetFullPath(file) == outFile + ".sig") continue;
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!ManifestPath.IsSafe(relative)) throw new ArgumentException("Path not allowed in a manifest: " + relative);
            var bytes = File.ReadAllBytes(file);
            files.Add(new ManifestFile(relative, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length));
        }

        var realms = o.ContainsKey("realms")
            ? JsonSerializer.Deserialize<List<ManifestRealm>>(File.ReadAllBytes(One(o, "realms")), Web)
              ?? throw new ArgumentException("Empty realms file")
            : [];
        var now = DateTimeOffset.UtcNow;
        var manifest = new ReleaseManifest(ReleaseManifest.CurrentFormat, version, now, now.AddDays(days), files, realms,
            o.ContainsKey("next-key") ? File.ReadAllText(One(o, "next-key")).Trim() : null);
        File.WriteAllBytes(outFile, ManifestSigning.Serialize(manifest));
        output.WriteLine($"{files.Count} files, version {manifest.Version}, valid until {manifest.ExpiresAt:O}");
        return 0;
    }

    private static long? TryReadVersion(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            return doc.RootElement.TryGetProperty("version", out var v) && v.TryGetInt64(out var n) ? n : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool HasReparsePoint(string file, string root)
    {
        for (var path = file; path.Length > root.Length; path = Path.GetDirectoryName(path)!)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return true;
        }

        return false;
    }

    private static int Sign(List<string> p, Dictionary<string, List<string>> o, TextWriter output)
    {
        if (p.Count != 1) throw new ArgumentException("sign needs the manifest");
        using var key = LoadPrivateKey(One(o, "key"));
        var bytes = File.ReadAllBytes(p[0]);
        var sig = ManifestSigning.Sign(key, bytes);
        // what the reader would refuse is not signed (the version is not compared: the tool does not know the client's)
        var refused = ManifestSigning.TryOpen(bytes, sig, [key], DateTimeOffset.UtcNow, 0, null, out _);
        if (refused != ManifestError.None) throw new ArgumentException("The reader would refuse this manifest: " + refused);
        var outFile = o.ContainsKey("out") ? One(o, "out") : p[0] + ".sig";
        File.WriteAllBytes(outFile, sig);
        output.WriteLine("signed with " + Convert.ToHexStringLower(CipherSigning.KeyFingerprint(key)));
        return 0;
    }

    private static int Verify(List<string> p, Dictionary<string, List<string>> o, TextWriter output, TextWriter error)
    {
        if (p.Count != 1 || !o.TryGetValue("key", out var keyFiles)) throw new ArgumentException("verify needs the manifest and --key");
        var keys = keyFiles.Select(f => ManifestSigning.ImportPublicKey(File.ReadAllText(f).Trim())).ToList();
        try
        {
            var sigFile = o.ContainsKey("sig") ? One(o, "sig") : p[0] + ".sig";
            var lastSeen = o.ContainsKey("last-seen") && long.TryParse(One(o, "last-seen"), out var n) && n >= 0 ? n : o.ContainsKey("last-seen") ? throw new ArgumentException("--last-seen must be a whole number from 0") : 0;
            var err = ManifestSigning.TryOpen(File.ReadAllBytes(p[0]), File.ReadAllBytes(sigFile), keys, DateTimeOffset.UtcNow,
                lastSeen, null, out var verified);
            if (err != ManifestError.None)
            {
                error.WriteLine("Refused: " + err);
                return 1;
            }

            var m = verified!.Manifest;

            if (o.ContainsKey("folder"))
            {
                var root = One(o, "folder");
                foreach (var f in m.Files)
                {
                    var path = f.Resolve(root);
                    if (!File.Exists(path) || !f.Matches(File.ReadAllBytes(path)))
                    {
                        error.WriteLine("Does not match the manifest: " + f.Path);
                        return 1;
                    }
                }
            }

            output.WriteLine($"OK version {m.Version}, {m.Files.Count} files, {m.Realms.Count} realms");
            return 0;
        }
        finally
        {
            foreach (var k in keys) k.Dispose();
        }
    }
}
