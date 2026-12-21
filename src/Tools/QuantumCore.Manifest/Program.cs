using System.Security.Cryptography;
using System.Text.Json;
using QuantumCore.Networking.Cipher;
using QuantumCore.Networking.Manifest;

namespace QuantumCore.ManifestTool;

public static class Program
{
    private const string Usage = """
        qc-manifest keygen <private-file> <public-file>
        qc-manifest create <folder> --version N --valid-days D --out manifest.json [--realms realms.json] [--next-key public-file]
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
                case "create": return Create(positional, options, output);
                case "sign": return Sign(positional, options, output);
                case "verify": return Verify(positional, options, output, error);
                default: throw new ArgumentException("Unknown command " + args[0]);
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException or JsonException or CryptographicException
                                      or FormatException or UnauthorizedAccessException)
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
        // CreateNew: never over an existing key
        var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var f = new FileStream(p[0], fileOptions))
        using (var w = new StreamWriter(f))
        {
            w.Write(key.ExportPkcs8PrivateKeyPem());
        }

        File.WriteAllText(p[1], Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), System.Text.Encoding.ASCII);
        output.WriteLine("fingerprint " + Convert.ToHexStringLower(CipherSigning.KeyFingerprint(key)));
        return 0;
    }

    private static int Create(List<string> p, Dictionary<string, List<string>> o, TextWriter output)
    {
        if (p.Count != 1) throw new ArgumentException("create needs the folder");
        var root = Path.GetFullPath(p[0]);
        var outFile = Path.GetFullPath(One(o, "out"));
        var files = new List<ManifestFile>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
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
        var manifest = new ReleaseManifest(ReleaseManifest.CurrentFormat, long.Parse(One(o, "version")), now,
            now.AddDays(double.Parse(One(o, "valid-days"), System.Globalization.CultureInfo.InvariantCulture)), files, realms,
            o.ContainsKey("next-key") ? File.ReadAllText(One(o, "next-key")).Trim() : null);
        File.WriteAllBytes(outFile, ManifestSigning.Serialize(manifest));
        output.WriteLine($"{files.Count} files, version {manifest.Version}, valid until {manifest.ExpiresAt:O}");
        return 0;
    }

    private static int Sign(List<string> p, Dictionary<string, List<string>> o, TextWriter output)
    {
        if (p.Count != 1) throw new ArgumentException("sign needs the manifest");
        using var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(One(o, "key")));
        var sig = ManifestSigning.Sign(key, File.ReadAllBytes(p[0]));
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
            var lastSeen = o.ContainsKey("last-seen") ? long.Parse(One(o, "last-seen")) : 0;
            var err = ManifestSigning.TryOpen(File.ReadAllBytes(p[0]), File.ReadAllBytes(sigFile), keys, DateTimeOffset.UtcNow,
                lastSeen, out var m);
            if (err != ManifestError.None)
            {
                error.WriteLine("Refused: " + err);
                return 1;
            }

            if (o.ContainsKey("folder"))
            {
                var root = One(o, "folder");
                foreach (var f in m!.Files)
                {
                    var path = f.Resolve(root);
                    if (!File.Exists(path) || !f.Matches(File.ReadAllBytes(path)))
                    {
                        error.WriteLine("Does not match the manifest: " + f.Path);
                        return 1;
                    }
                }
            }

            output.WriteLine($"OK version {m!.Version}, {m.Files.Count} files, {m.Realms.Count} realms");
            return 0;
        }
        finally
        {
            foreach (var k in keys) k.Dispose();
        }
    }
}
