using System.Reflection;
using System.Text.Json;
using Aspire.Hosting;

namespace DevEcho.Aspire.Hosting.Tests;

/// <summary>The generated DevEchoTemplates class matches the seeds/ folder it was built from.</summary>
public sealed class TemplateTests
{
    private static string SeedsFolder
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "seeds")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("No seeds/ folder above the test output."), "seeds");
        }
    }

    private static List<string> SeedIds() =>
        Directory.EnumerateFiles(SeedsFolder, "*.json", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(SeedsFolder, file).Replace('\\', '/')[..^".json".Length])
            .Order(StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void Every_seed_file_is_a_template_sorted_by_id()
    {
        Assert.Equal(SeedIds(), DevEchoTemplates.All.Select(t => t.Id).ToList());
    }

    [Fact]
    public void Template_json_is_the_seed_file()
    {
        foreach (var template in DevEchoTemplates.All)
        {
            var file = File.ReadAllText(Path.Combine(SeedsFolder, template.Id + ".json"));
            Assert.Equal(file.Replace("\r\n", "\n").TrimEnd(), template.Json.TrimEnd());

            using var document = JsonDocument.Parse(template.Json);
            var flow = document.RootElement[0];
            Assert.Equal(flow.GetProperty("name").GetString(), template.Name);
            Assert.Equal(flow.GetProperty("method").GetString(), template.Method);
            Assert.Equal(flow.GetProperty("pathTemplate").GetString(), template.Path);
        }
    }

    [Fact]
    public void Groups_and_members_follow_the_folders()
    {
        var stripe = DevEchoTemplates.Payments.Stripe.CreatePaymentIntent;
        Assert.Equal("payments/stripe/create-payment-intent", stripe.Id);
        Assert.Equal("POST", stripe.Method);
        Assert.Equal(DevEchoTemplateIds.Payments.Stripe.CreatePaymentIntent, stripe.Id);

        Assert.Equal(3, DevEchoTemplates.Payments.Stripe.All.Count);
        Assert.All(DevEchoTemplates.Payments.All, t => Assert.StartsWith("payments/", t.Id, StringComparison.Ordinal));
        Assert.Equal(SeedIds().Count(id => id.StartsWith("payments/", StringComparison.Ordinal)), DevEchoTemplates.Payments.All.Count);
        Assert.Equal("email/sendgrid", DevEchoTemplates.Email.SendGrid.Id);
        Assert.Equal("uk/dvla-vehicle-enquiry", DevEchoTemplates.UK.DvlaVehicleEnquiry.Id);
        Assert.Equal("identity/entra-id/token", DevEchoTemplates.Identity.EntraId.Token.Id);
    }

    [Fact]
    public void Every_group_All_list_is_complete()
    {
        // Walk the nested classes: each All holds exactly the templates declared at or below it.
        static List<DevEchoTemplate> Declared(Type type) =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Static)
                .Where(p => p.PropertyType == typeof(DevEchoTemplate))
                .Select(p => (DevEchoTemplate)p.GetValue(null)!)
                .Concat(type.GetNestedTypes().SelectMany(Declared))
                .ToList();

        static IEnumerable<Type> Groups(Type type) => new[] { type }.Concat(type.GetNestedTypes().SelectMany(Groups));

        foreach (var group in Groups(typeof(DevEchoTemplates)))
        {
            var all = (IReadOnlyList<DevEchoTemplate>)group.GetProperty("All")!.GetValue(null)!;
            Assert.All(all, Assert.NotNull);
            Assert.Equal(
                Declared(group).Select(t => t.Id).Order(StringComparer.Ordinal),
                all.Select(t => t.Id));
        }
    }

    [Fact]
    public void Id_constants_match_templates()
    {
        static IEnumerable<string> Constants(Type type) =>
            type.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral)
                .Select(f => (string)f.GetRawConstantValue()!)
                .Concat(type.GetNestedTypes().SelectMany(Constants));

        Assert.Equal(SeedIds(), Constants(typeof(DevEchoTemplateIds)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("email/sendgrid")]
    [InlineData("/email/sendgrid.json")]
    [InlineData("Email\\SendGrid")]
    public void Find_takes_ids_loosely(string id)
    {
        Assert.Same(DevEchoTemplates.Email.SendGrid, DevEchoTemplate.Find(id));
    }

    [Fact]
    public void Find_returns_null_for_unknown_ids()
    {
        Assert.Null(DevEchoTemplate.Find("email/nope"));
    }
}
