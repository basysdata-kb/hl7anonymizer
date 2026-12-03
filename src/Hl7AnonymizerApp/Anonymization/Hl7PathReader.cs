using Efferent.HL7.V2;

namespace Hl7AnonymizerApp.Anonymization;

/// <summary>One populated field/component of a parsed message, addressed by its structural path
/// (e.g. "PID.5.1") the same way <c>Efferent.HL7.V2.Message.GetValue</c> would.</summary>
public sealed record Hl7RenderedLine(string Path, string Value);

public static class Hl7PathReader
{
    public static Message? TryParse(string raw)
    {
        try
        {
            var message = new Message(raw);
            return message.ParseMessage() ? message : null;
        }
        catch (HL7Exception)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    public static IReadOnlyList<Hl7RenderedLine> Render(Message message)
    {
        var lines = new List<Hl7RenderedLine>();
        var occurrenceBySegmentName = new Dictionary<string, int>();

        foreach (var segment in message.Segments())
        {
            occurrenceBySegmentName.TryGetValue(segment.Name, out var priorCount);
            var occurrence = priorCount + 1;
            occurrenceBySegmentName[segment.Name] = occurrence;

            var segmentPrefix = occurrence == 1 ? segment.Name : $"{segment.Name}({occurrence})";

            var fields = segment.GetAllFields();
            for (var fieldIndex = 0; fieldIndex < fields.Count; fieldIndex++)
                RenderField(lines, segmentPrefix, fieldIndex + 1, fields[fieldIndex]);
        }

        return lines;
    }

    private static void RenderField(List<Hl7RenderedLine> lines, string segmentPrefix, int fieldNumber, Field field)
    {
        if (field.HasRepetitions)
        {
            var repetitions = field.Repetitions();
            for (var i = 0; i < repetitions.Count; i++)
            {
                var fieldPrefix = repetitions.Count == 1
                    ? $"{segmentPrefix}.{fieldNumber}"
                    : $"{segmentPrefix}.{fieldNumber}({i + 1})";
                RenderFieldValue(lines, fieldPrefix, repetitions[i]);
            }
            return;
        }

        RenderFieldValue(lines, $"{segmentPrefix}.{fieldNumber}", field);
    }

    private static void RenderFieldValue(List<Hl7RenderedLine> lines, string fieldPrefix, Field field)
    {
        if (field.IsComponentized)
        {
            var components = field.Components();
            for (var i = 0; i < components.Count; i++)
            {
                var value = components[i].Value;
                if (string.IsNullOrEmpty(value)) continue;
                lines.Add(new Hl7RenderedLine($"{fieldPrefix}.{i + 1}", value));
            }
            return;
        }

        if (string.IsNullOrEmpty(field.Value)) return;
        lines.Add(new Hl7RenderedLine(fieldPrefix, field.Value));
    }
}
