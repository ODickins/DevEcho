using System.Text.RegularExpressions;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>A written method looks like package.Service/Method; a reply written out (no {{ }}) must be a JSON object.</summary>
public sealed partial class GrpcValidator : IProcessorValidator
{
    public string Type => GrpcProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Literal("method"))
        {
            s.Check("method", value => MethodPattern().IsMatch(value.Trim().TrimStart('/'))
                ? null
                : "Write it as package.Service/Method, e.g. greet.Greeter/SayHello, or leave it empty to use the request path.");
        }

        s.Json("response");
    }

    [GeneratedRegex(@"^([_A-Za-z][_0-9A-Za-z]*\.)*[_A-Za-z][_0-9A-Za-z]*/[_A-Za-z][_0-9A-Za-z]*$")]
    private static partial Regex MethodPattern();
}
