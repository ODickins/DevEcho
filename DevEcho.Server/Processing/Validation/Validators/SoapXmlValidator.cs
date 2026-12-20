using System.Xml.XPath;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Each value has a vars name used once and an XPath that compiles.</summary>
public sealed class SoapXmlValidator : IProcessorValidator
{
    public string Type => SoapXmlProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("values"))
        {
            if (row.IsEmpty("name") && row.IsEmpty("xpath"))
            {
                continue;
            }

            if (!row.Required("name", "Give this value a name, or remove the row."))
            {
                continue;
            }

            row.Identifier("name");
            if (row.Required("xpath", "Write the XPath to read, e.g. //Body/*[1]/id."))
            {
                row.Check("xpath", value =>
                {
                    try
                    {
                        XPathExpression.Compile(value.Trim());
                        return null;
                    }
                    catch (XPathException ex)
                    {
                        return $"This XPath doesn't work: {ex.Message}";
                    }
                });
            }
        }

        s.UniqueInRows("values", "name", name => $"{name} is already read in an earlier row. Use another name.");
    }
}
