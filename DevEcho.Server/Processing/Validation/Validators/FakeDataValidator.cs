using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Each value row has a name (used once) and a kind we can make; for a random count, At least is no more than At most.</summary>
public sealed class FakeDataValidator : IProcessorValidator
{
    public string Type => FakeDataProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.IsVisible("min"))
        {
            s.NotMoreThan("min", "max", "At least can't be more than At most.");
        }

        foreach (var row in s.Rows("values"))
        {
            if (row.IsEmpty("name"))
            {
                row.Error("name", "Name this value, e.g. email, or remove the row.");
            }
            else
            {
                row.Literal("name");
            }

            var kind = row.Value("kind");
            if (kind.Length > 0 && !FakeData.IsKnownKind(kind))
            {
                row.Error("kind", $"We can't make \"{kind}\". Pick a kind from the list.");
            }
        }

        s.UniqueInRows("values", "name", name => $"{name} is already in an earlier row. Use another name, or remove one.");
    }
}
