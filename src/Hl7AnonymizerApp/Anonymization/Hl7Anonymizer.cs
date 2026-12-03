using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bogus;

namespace Hl7AnonymizerApp.Anonymization;

public enum BinaryHandlingMode
{
    Keep,
    RemoveSegment,
    ReplacePlaceholder
}

public sealed record AnonymizeOptions(
    bool AnonymizeName = true,       // PID-5
    bool AnonymizeMaidenName = true, // PID-6
    bool AnonymizeBirthDate = true,  // PID-7
    bool AnonymizeAddress = true,    // PID-11
    bool AnonymizePhone = false,     // PID-13
    bool AnonymizeRequester = false, // ORC-10, ORC-12, OBR-16
    bool AnonymizeCopyTo = false,    // OBR-28 (Result Copies To)
    BinaryHandlingMode BinaryMode = BinaryHandlingMode.RemoveSegment
);

public sealed record ReplacementEntry(string Path, string RealValue, string FakeValue);

public sealed record BinarySegmentInfo(int LineIndex, string SegmentName, string ValueType, int ApproxBytes);

public sealed record AnonymizeResult(
    bool IsValidHl7,
    bool HasPid,
    int PidCount,
    bool HasBinary,
    int BinaryCount,
    string? MessageType,
    string? ControlId,
    string AnonymizedText,
    IReadOnlyList<ReplacementEntry> Entries,
    IReadOnlyList<BinarySegmentInfo> BinarySegments
);

/// <summary>Deterministic HL7 v2 anonymizer with PID inspection, optional PID-13 contact anonymization,
/// ordering/copy-to provider replacement, and binary/PDF OBX stripping.</summary>
public static partial class Hl7Anonymizer
{
    private enum FakeKind { XpnName, MaidenName, Address, Contact, XcnPerson }

    [GeneratedRegex(@"^[A-Za-z0-9+/=]{256,}$")]
    private static partial Regex LongBase64Regex();

    public static AnonymizeResult Anonymize(string rawHl7Text, AnonymizeOptions? options = null)
    {
        options ??= new AnonymizeOptions();

        if (!rawHl7Text.TrimStart().StartsWith("MSH|", StringComparison.Ordinal))
        {
            return new AnonymizeResult(false, false, 0, false, 0, null, null, rawHl7Text, [], []);
        }

        var parsed = Hl7PathReader.TryParse(rawHl7Text);
        if (parsed is null)
        {
            return new AnonymizeResult(false, false, 0, false, 0, null, null, rawHl7Text, [], []);
        }

        var pidSegments = parsed.Segments("PID");
        var pidCount = pidSegments?.Count ?? 0;
        var hasPid = pidCount > 0;

        string? msgType = null;
        string? controlId = null;
        try { msgType = parsed.GetValue("MSH.9"); } catch { }
        try { controlId = parsed.GetValue("MSH.10"); } catch { }

        // Detect binary/PDF segments (e.g. OBX|4|PDF|...||JVBERi... or ED|^Application^PDF^Base64^...)
        var binarySegments = DetectBinarySegments(rawHl7Text);

        var targets = new List<(string Segment, int Field, FakeKind Kind)>();
        if (hasPid)
        {
            if (options.AnonymizeName) targets.Add(("PID", 5, FakeKind.XpnName));
            if (options.AnonymizeMaidenName) targets.Add(("PID", 6, FakeKind.MaidenName));
            if (options.AnonymizeAddress) targets.Add(("PID", 11, FakeKind.Address));
            if (options.AnonymizePhone) targets.Add(("PID", 13, FakeKind.Contact));
        }
        if (options.AnonymizeRequester)
        {
            targets.Add(("ORC", 10, FakeKind.XcnPerson));
            targets.Add(("ORC", 12, FakeKind.XcnPerson));
            targets.Add(("OBR", 16, FakeKind.XcnPerson));
        }
        if (options.AnonymizeCopyTo)
        {
            targets.Add(("OBR", 28, FakeKind.XcnPerson));
        }

        var lines = Hl7PathReader.Render(parsed);
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = new List<ReplacementEntry>();

        foreach (var target in targets)
        {
            foreach (var line in lines)
            {
                var parts = line.Path.Split('.');
                var segBase = parts[0].Split('(')[0];
                if (parts.Length < 2 || segBase != target.Segment || parts[1].Split('(')[0] != target.Field.ToString())
                    continue;

                var component = parts.Length >= 3 && int.TryParse(parts[2], out var c) ? c : 1;

                if (string.IsNullOrWhiteSpace(line.Value) || line.Value.Length < 2) continue;

                // For PID-13 (XTN), skip telecommunication use/equipment codes like PRN, PH, CP, NET, Internet
                if (target.Kind == FakeKind.Contact && IsXtnCode(component, line.Value)) continue;

                // For XCN (ORC-10/12, OBR-16/28): component 1 is ID, 2=family, 3=given, 4=middle, 5+=suffix/prefix/degree
                if (target.Kind == FakeKind.XcnPerson && component is < 2 or > 4) continue;

                if (!replacements.TryGetValue(line.Value, out var fake))
                {
                    fake = FakeValueFor(line.Value, target.Kind, component);
                    replacements[line.Value] = fake;
                }
                entries.Add(new ReplacementEntry(line.Path, line.Value, fake));
            }
        }

        if (hasPid && options.AnonymizeBirthDate)
        {
            foreach (var line in lines)
            {
                var parts = line.Path.Split('.');
                var segBase = parts[0].Split('(')[0];
                if (parts.Length < 2 || segBase != "PID" || parts[1].Split('(')[0] != "7") continue;
                if (string.IsNullOrWhiteSpace(line.Value) || line.Value.Length < 2) continue;

                if (!replacements.TryGetValue(line.Value, out var fakeDob))
                {
                    fakeDob = FakeDateOfBirth(line.Value);
                    if (fakeDob is null) continue;
                    replacements[line.Value] = fakeDob;
                }
                entries.Add(new ReplacementEntry(line.Path, line.Value, fakeDob));
            }
        }

        // Longest-real-value-first to prevent substring clobbering
        var text = rawHl7Text;
        foreach (var (real, fake) in replacements.OrderByDescending(kv => kv.Key.Length))
            text = text.Replace(real, fake, StringComparison.Ordinal);

        // Handle binary/PDF segments according to BinaryMode
        if (binarySegments.Count > 0 && options.BinaryMode != BinaryHandlingMode.Keep)
        {
            text = ApplyBinaryHandling(text, binarySegments, options.BinaryMode, entries);
        }

        return new AnonymizeResult(
            true,
            hasPid,
            pidCount,
            binarySegments.Count > 0,
            binarySegments.Count,
            msgType,
            controlId,
            text,
            entries,
            binarySegments
        );
    }

    private static List<BinarySegmentInfo> DetectBinarySegments(string rawHl7Text)
    {
        var result = new List<BinarySegmentInfo>();
        var rawLines = SplitLinesPreservingEnding(rawHl7Text, out _);

        for (var i = 0; i < rawLines.Count; i++)
        {
            var line = rawLines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('|');
            var seg = fields[0].Trim();

            if (seg == "OBX" && fields.Length >= 6)
            {
                var valueType = fields[2].Trim();
                var val = fields[5];
                var isPdfOrEd = valueType.Equals("PDF", StringComparison.OrdinalIgnoreCase)
                    || valueType.Equals("ED", StringComparison.OrdinalIgnoreCase)
                    || valueType.Equals("AP", StringComparison.OrdinalIgnoreCase);
                var hasPdfMagic = val.Contains("JVBERi", StringComparison.Ordinal);
                var hasLongB64 = val.Split('^').Any(c => LongBase64Regex().IsMatch(c.Trim()));

                if ((isPdfOrEd && val.Length > 64) || hasPdfMagic || hasLongB64)
                {
                    result.Add(new BinarySegmentInfo(i, seg, string.IsNullOrEmpty(valueType) ? "BIN" : valueType, val.Length));
                }
            }
            else if (fields.Any(f => f.Contains("JVBERi", StringComparison.Ordinal) || LongBase64Regex().IsMatch(f.Trim())))
            {
                var maxLen = fields.Max(f => f.Length);
                result.Add(new BinarySegmentInfo(i, seg, "BIN", maxLen));
            }
        }

        return result;
    }

    private static string ApplyBinaryHandling(
        string text,
        List<BinarySegmentInfo> binarySegments,
        BinaryHandlingMode mode,
        List<ReplacementEntry> entries)
    {
        var lineIndices = binarySegments.Select(b => b.LineIndex).ToHashSet();
        var lines = SplitLinesPreservingEnding(text, out var lineEnding);
        var outLines = new List<string>(lines.Count);

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!lineIndices.Contains(i))
            {
                outLines.Add(line);
                continue;
            }

            var info = binarySegments.First(b => b.LineIndex == i);
            if (mode == BinaryHandlingMode.RemoveSegment)
            {
                entries.Add(new ReplacementEntry($"{info.SegmentName} (Line {i + 1})", $"[{info.ValueType} ~{info.ApproxBytes / 1024} KB]", "[Segment removed]"));
                continue;
            }

            // ReplacePlaceholder
            var fields = line.Split('|');
            if (info.SegmentName == "OBX" && fields.Length >= 6)
            {
                fields[5] = $"[BINARY_{info.ValueType}_REMOVED]";
                outLines.Add(string.Join('|', fields));
            }
            else
            {
                for (var f = 1; f < fields.Length; f++)
                {
                    if (fields[f].Length > 128)
                        fields[f] = "[BINARY_REMOVED]";
                }
                outLines.Add(string.Join('|', fields));
            }
            entries.Add(new ReplacementEntry($"{info.SegmentName}.5 (Line {i + 1})", $"[{info.ValueType} ~{info.ApproxBytes / 1024} KB]", $"[BINARY_{info.ValueType}_REMOVED]"));
        }

        return string.Join(lineEnding, outLines);
    }

    private static List<string> SplitLinesPreservingEnding(string text, out string lineEnding)
    {
        if (text.Contains("\r\n", StringComparison.Ordinal)) lineEnding = "\r\n";
        else if (text.Contains('\r')) lineEnding = "\r";
        else lineEnding = "\n";

        return text.Split(["\r\n", "\r", "\n"], StringSplitOptions.None).ToList();
    }

    private static bool IsXtnCode(int component, string value)
    {
        if (component is 2 or 3) return true; // PRN, WPN, PH, CP, NET, Internet
        return value is "PRN" or "WPN" or "ORN" or "EMR" or "NET" or "PH" or "CP" or "FX" or "Internet" or "X.400";
    }

    private static string FakeValueFor(string realValue, FakeKind kind, int component)
    {
        var faker = FakerSeededOn(realValue);

        return kind switch
        {
            FakeKind.XpnName => component switch
            {
                1 => faker.Name.LastName(),
                2 => faker.Name.FirstName(),
                3 => faker.Name.FirstName(),
                _ => faker.Name.FirstName(),
            },
            FakeKind.MaidenName => component switch
            {
                1 => faker.Name.LastName(),
                2 => faker.Name.FirstName(),
                3 => faker.Name.FirstName(),
                _ => faker.Name.FirstName(),
            },
            FakeKind.Address => component switch
            {
                1 => faker.Address.StreetAddress(),
                2 => faker.Address.SecondaryAddress(),
                3 => faker.Address.City(),
                4 => faker.Address.State(),
                5 => faker.Address.ZipCode(),
                _ => faker.Random.AlphaNumeric(Math.Max(realValue.Length, 4)),
            },
            FakeKind.Contact => realValue.Contains('@')
                ? faker.Internet.Email()
                : faker.Phone.PhoneNumber("0## ### ## ##"),
            FakeKind.XcnPerson => component switch
            {
                2 => faker.Name.LastName(),
                3 => faker.Name.FirstName(),
                4 => faker.Name.FirstName(),
                _ => faker.Name.LastName(),
            },
            _ => faker.Random.AlphaNumeric(Math.Max(realValue.Length, 4)),
        };
    }

    private static string? FakeDateOfBirth(string realValue)
    {
        if (!realValue.All(char.IsAsciiDigit)) return null;

        var faker = FakerSeededOn(realValue);
        var fakeDate = faker.Date.Between(new DateTime(1920, 1, 1), new DateTime(2015, 12, 31));
        var datePart = fakeDate.ToString("yyyyMMdd");

        return realValue.Length <= 8
            ? datePart[..realValue.Length]
            : datePart + new string('0', realValue.Length - 8);
    }

    private static Faker FakerSeededOn(string realValue)
    {
        var seedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(realValue));
        var seed = BitConverter.ToInt32(seedBytes, 0);
        return new Faker { Random = new Randomizer(seed) };
    }
}
