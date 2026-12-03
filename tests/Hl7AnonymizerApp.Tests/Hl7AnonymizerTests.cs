using Hl7AnonymizerApp.Anonymization;
using Xunit;

namespace Hl7AnonymizerApp.Tests;

public sealed class Hl7AnonymizerTests
{
    private const string SampleMessage =
        "MSH|^~\\&|DEMO_HIS|DEMO_HOSP|DEMO_LIS|DEMO_LAB|20261125101500||OML^O21|MSG0001|P|2.5\r" +
        "PID|1||10023456^^^DEMO_HIS^MR||Muster^Anna^Maria|Meier|19780412|F|||Bahnhofstrasse 42^Apt 3^Bern^BE^3011^CH||031 555 12 34^PRN^PH~anna.muster@example.org^NET^Internet\r" +
        "PV1|1|O|GYN-AMB||||12345^Keller^Hans^Dr. med.\r" +
        "ORC|NW|ORD-2026-8812|||CM||||20261125101400|9999^Bucher^Eva||12345^Keller^Hans\r" +
        "OBR|1|ORD-2026-8812||HIST^Histology Biopsy^L|||20261125101000|||||||||12345^Keller^Hans||||||||||||5555^Weber^Lukas";

    [Fact]
    public void Anonymize_DefaultOptions_AnonymizesPidFieldsAndKeepsOptionalFields()
    {
        var result = Hl7Anonymizer.Anonymize(SampleMessage);

        Assert.True(result.IsValidHl7);
        Assert.True(result.HasPid);
        Assert.Equal(1, result.PidCount);
        Assert.False(result.HasBinary);
        Assert.Equal(0, result.BinaryCount);
        Assert.Equal("OML^O21", result.MessageType);
        Assert.Equal("MSG0001", result.ControlId);

        // PID-5, PID-6, PID-7, PID-11 replaced
        Assert.DoesNotContain("Muster", result.AnonymizedText);
        Assert.DoesNotContain("Anna", result.AnonymizedText);
        Assert.DoesNotContain("Maria", result.AnonymizedText);
        Assert.DoesNotContain("Meier", result.AnonymizedText);
        Assert.DoesNotContain("19780412", result.AnonymizedText);
        Assert.DoesNotContain("Bahnhofstrasse 42", result.AnonymizedText);
        Assert.DoesNotContain("Bern", result.AnonymizedText);
        Assert.DoesNotContain("3011", result.AnonymizedText);

        // Default options leave PID-13, ORC-10/12, OBR-16, OBR-28 untouched
        Assert.Contains("031 555 12 34", result.AnonymizedText);
        Assert.Contains("anna.muster@example.org", result.AnonymizedText);
        Assert.Contains("Bucher^Eva", result.AnonymizedText);
        Assert.Contains("Keller^Hans", result.AnonymizedText);
        Assert.Contains("Weber^Lukas", result.AnonymizedText);
    }

    [Fact]
    public void Anonymize_IsDeterministicAcrossCallsAndIdenticalValues()
    {
        var first = Hl7Anonymizer.Anonymize(SampleMessage, new AnonymizeOptions(
            AnonymizePhone: true,
            AnonymizeRequester: true,
            AnonymizeCopyTo: true));

        var second = Hl7Anonymizer.Anonymize(SampleMessage, new AnonymizeOptions(
            AnonymizePhone: true,
            AnonymizeRequester: true,
            AnonymizeCopyTo: true));

        Assert.Equal(first.AnonymizedText, second.AnonymizedText);
        Assert.Equal(first.Entries, second.Entries);

        // Same real value in ORC-12 and OBR-16 ("Keller" / "Hans") produces identical fake value
        var orc12Family = first.Entries.Single(e => e.Path == "ORC.12.2").FakeValue;
        var obr16Family = first.Entries.Single(e => e.Path == "OBR.16.2").FakeValue;
        Assert.Equal(orc12Family, obr16Family);
    }

    [Fact]
    public void Anonymize_AllTogglesOff_LeavesAllFieldsIntact()
    {
        var opts = new AnonymizeOptions(
            AnonymizeName: false,
            AnonymizeMaidenName: false,
            AnonymizeBirthDate: false,
            AnonymizeAddress: false,
            AnonymizePhone: false,
            AnonymizeRequester: false,
            AnonymizeCopyTo: false,
            BinaryMode: BinaryHandlingMode.Keep);

        var result = Hl7Anonymizer.Anonymize(SampleMessage, opts);

        Assert.True(result.IsValidHl7);
        Assert.Empty(result.Entries);
        Assert.Equal(SampleMessage, result.AnonymizedText);
    }

    [Fact]
    public void Anonymize_OptionalTogglesEnabled_AnonymizesPhoneEmailRequesterAndCopyTo()
    {
        var opts = new AnonymizeOptions(
            AnonymizeName: false,
            AnonymizeMaidenName: false,
            AnonymizeBirthDate: false,
            AnonymizeAddress: false,
            AnonymizePhone: true,
            AnonymizeRequester: true,
            AnonymizeCopyTo: true);

        var result = Hl7Anonymizer.Anonymize(SampleMessage, opts);

        // PID kept when toggled off
        Assert.Contains("Muster^Anna^Maria", result.AnonymizedText);
        Assert.Contains("19780412", result.AnonymizedText);
        Assert.Contains("Bahnhofstrasse 42", result.AnonymizedText);

        // Phone, email, requester, copy-to anonymized
        Assert.DoesNotContain("031 555 12 34", result.AnonymizedText);
        Assert.DoesNotContain("anna.muster@example.org", result.AnonymizedText);
        Assert.DoesNotContain("Bucher", result.AnonymizedText);
        Assert.DoesNotContain("Keller", result.AnonymizedText);
        Assert.DoesNotContain("Weber", result.AnonymizedText);

        // XTN codes and XCN numeric IDs remain intact
        Assert.Contains("^PRN^PH", result.AnonymizedText);
        Assert.Contains("^NET^Internet", result.AnonymizedText);
        Assert.Contains("9999^", result.AnonymizedText);
        Assert.Contains("12345^", result.AnonymizedText);
        Assert.Contains("5555^", result.AnonymizedText);
    }

    [Fact]
    public void Anonymize_BinaryObxModes_RemovePlaceholderAndKeep()
    {
        var pdfPayload = "JVBERi0xLjQK" + new string('A', 260);
        var msgWithBinary =
            "MSH|^~\\&|DEMO_HIS|DEMO_HOSP|DEMO_LIS|DEMO_LAB|20261125101500||ORU^R01|MSG0002|P|2.5\r" +
            "PID|1||10023456^^^DEMO_HIS^MR||Muster^Anna||19780412|F\r" +
            $"OBX|1|PDF|REPORT^Report PDF^L||{pdfPayload}||||||F";

        var removed = Hl7Anonymizer.Anonymize(msgWithBinary, new AnonymizeOptions(BinaryMode: BinaryHandlingMode.RemoveSegment));
        Assert.True(removed.HasBinary);
        Assert.Equal(1, removed.BinaryCount);
        Assert.DoesNotContain("OBX|1|PDF|", removed.AnonymizedText);
        Assert.DoesNotContain("JVBERi0xLjQK", removed.AnonymizedText);
        Assert.Contains(removed.Entries, e => e.FakeValue == "[Segment removed]");

        var placeholder = Hl7Anonymizer.Anonymize(msgWithBinary, new AnonymizeOptions(BinaryMode: BinaryHandlingMode.ReplacePlaceholder));
        Assert.Contains("OBX|1|PDF|REPORT^Report PDF^L||[BINARY_PDF_REMOVED]||||||F", placeholder.AnonymizedText);
        Assert.DoesNotContain("JVBERi0xLjQK", placeholder.AnonymizedText);
        Assert.Contains(placeholder.Entries, e => e.FakeValue == "[BINARY_PDF_REMOVED]");

        var kept = Hl7Anonymizer.Anonymize(msgWithBinary, new AnonymizeOptions(BinaryMode: BinaryHandlingMode.Keep));
        Assert.Contains(pdfPayload, kept.AnonymizedText);
        Assert.DoesNotContain("Muster", kept.AnonymizedText);
    }

    [Fact]
    public void Anonymize_InvalidOrNonHl7Input_ReturnsInvalidResultUnchanged()
    {
        var plainText = "This is not an HL7 message.";
        var res1 = Hl7Anonymizer.Anonymize(plainText);
        Assert.False(res1.IsValidHl7);
        Assert.False(res1.HasPid);
        Assert.Empty(res1.Entries);
        Assert.Equal(plainText, res1.AnonymizedText);

        var emptyRes = Hl7Anonymizer.Anonymize("   ");
        Assert.False(emptyRes.IsValidHl7);
        Assert.Empty(emptyRes.Entries);

        var brokenMsh = "MSH|broken";
        var res3 = Hl7Anonymizer.Anonymize(brokenMsh);
        Assert.False(res3.IsValidHl7);
        Assert.Equal(brokenMsh, res3.AnonymizedText);
    }
}
