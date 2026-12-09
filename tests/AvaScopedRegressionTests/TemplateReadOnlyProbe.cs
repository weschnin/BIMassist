using System.IO;
using System.Security.Cryptography;
using BIMassist.Ava.Core;

// Optional local-only probe: no proprietary fixture is copied into the repository.
internal static class TemplateReadOnlyProbe
{
    internal static void RunIfRequested()
    {
        if (Environment.GetEnvironmentVariable("BIMASSIST_AVA_DIAGNOSTIC_PROBE") is not { Length: > 0 } path) return;
        var bytes = File.ReadAllBytes(path);
        var hash = SHA256.HashData(bytes);
        var template = TemplateJson.Deserialize(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'));
        var rules = template.Mappings.Where(r => r.BgkKey == "13-05" && r.TypeNumber == "110").ToArray();
        var overlaps = TemplateValidator.Validate(template).Where(d => d.Code == "MULTIPLE_RULES" && d.Path == "(13-05, 110)").ToArray();
        Console.WriteLine($"PROBE 13-05 / 110 rules={rules.Length} overlapping_pairs={overlaps.Length}");
        foreach (var diagnostic in overlaps) Console.WriteLine(diagnostic);
        OverlapDiagnosticsTests.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Read-only probe changed source bytes");
        Console.WriteLine("PROBE source_unchanged=true SHA256=" + Convert.ToHexString(hash));
    }
}
